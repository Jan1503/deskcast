using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using DeskCast.Capture;
using PixPlane;

namespace DeskCast.Streaming;

/// <summary>What can change while streaming.</summary>
public sealed record LiveOptions
{
    public SourceKind Source { get; init; }
    public string MonitorDevice { get; init; } = "";
    public Rectangle Area { get; init; }
    public IntPtr Window { get; init; }
    public FitMode Fit { get; init; }
    public int Fps { get; init; } = 30;
    public bool ShowCursor { get; init; } = true;
    public int CursorSize { get; init; } = 20;
    public PanelColorSettings Color { get; init; } = new();
}

/// <summary>What is fixed for one streaming session.</summary>
public sealed record SessionOptions
{
    public IReadOnlyList<WallPanel> Panels { get; init; } = [];
    public int ColorBits { get; init; } = 14;
    public double TargetMbps { get; init; } = 19;
    public IReadOnlyList<SeamColumn> Seam { get; init; } = [];
}

public sealed record PanelStat(string Label, bool Rgb, double Fps, double Mbps, double? AckMs, bool Acked, long Frames, string? Error);

public sealed record EngineStats(
    double CaptureFps, double RenderMs, string Status, bool Healthy, bool Hdr, Size SourceSize, IReadOnlyList<PanelStat> Panels);

/// <summary>
///     Captures the chosen part of the desktop, fits it to the wall, paints the pointer in and hands the picture
///     to one sender thread per panel (PixPlane <see cref="PanelStreamer" /> for 256×128 panels,
///     <see cref="RgbStreamer" /> for verpixeld receivers). Every thread sleeps until there is work: the capture
///     until Windows reports a change, the senders until there is a new picture.
/// </summary>
public sealed class StreamEngine : IDisposable
{
    private readonly object _frameLock = new();
    private byte[] _published = [];
    private long _version;
    private Size _wall;
    private volatile LiveOptions _live = new();
    private PanelColorSettings _appliedColor = new();
    private CancellationTokenSource? _cts;
    private Thread? _capture;
    private readonly List<Pump> _pumps = [];
    private volatile string _status = "Stopped";
    private volatile bool _healthy;
    private volatile bool _hdr;
    private Size _sourceSize;
    private readonly RateMeter _captureRate = new();
    private double _renderMs;

    public bool Running => _capture != null;
    public Size WallSize => _wall;

    /// <summary>Open the senders and start capturing. Host names are resolved here, so call it off the UI thread.</summary>
    public void Start(SessionOptions session, LiveOptions live)
    {
        if (Running) throw new InvalidOperationException("Already streaming.");
        var panels = session.Panels.Where(p => p.Enabled).ToList();
        if (panels.Count == 0) throw new InvalidOperationException("Add at least one panel to stream to.");

        _wall = AppSettings.MeasureWall(panels);
        _published = new byte[_wall.Width * _wall.Height * 4];
        _version = 0;
        _live = live;
        _appliedColor = live.Color.Clone();

        try
        {
            foreach (var p in panels)
            {
                var pump = new Pump(this, p, Open(p, session, live.Color));
                lock (_pumps) _pumps.Add(pump);
            }
        }
        catch
        {
            lock (_pumps)
            {
                foreach (var p in _pumps) p.Dispose();
                _pumps.Clear();
            }

            throw;
        }

        _cts = new CancellationTokenSource();
        foreach (var p in _pumps) p.Start(_cts.Token);
        _status = "Starting…";
        _capture = new Thread(() => CaptureLoop(_cts.Token)) { IsBackground = true, Name = "deskcast-capture", Priority = ThreadPriority.AboveNormal };
        _capture.Start();
    }

    private static IPanelSender Open(WallPanel p, SessionOptions s, PanelColorSettings color)
    {
        var ip = Resolve(p.Host);
        if (p.Rgb) return new RgbStreamer(ip, p.Port, p.PixelWidth, p.PixelHeight, color.Clone());
        if (p.PixelWidth != WallPanel.PanelWidth || p.PixelHeight != WallPanel.PanelHeight)
            throw new NotSupportedException($"{p.Label}: a bit-plane panel must be 256 × 128.");
        return new PanelStreamer(new PanelStreamOptions
        {
            Host = ip,
            Port = p.Port,
            TargetMbps = s.TargetMbps,
            ColorBits = s.ColorBits,
            WallWidth = WallPanel.PanelWidth,
            WallHeight = WallPanel.PanelHeight,
            Color = color.Clone(),
            Seam = s.Seam.ToList()
        });
    }

    private static string Resolve(string host)
    {
        host = host.Trim();
        if (IPAddress.TryParse(host, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork) return ip.ToString();
        var found = Dns.GetHostAddresses(host).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork)
                    ?? throw new InvalidOperationException($"Cannot find {host} on the network.");
        return found.ToString();
    }

    /// <summary>Stop capturing and close the senders. <paramref name="blank" /> sends one black picture first.</summary>
    public void Stop(bool blank)
    {
        if (!Running) return;
        _cts!.Cancel();
        _capture!.Join(3000);
        _capture = null;
        if (blank)
        {
            lock (_frameLock)
            {
                Array.Clear(_published);
                _version++;
            }
        }

        Pump[] pumps;
        lock (_pumps)
        {
            pumps = _pumps.ToArray();
            _pumps.Clear();
        }

        foreach (var p in pumps) p.StopAndDrain(blank);
        foreach (var p in pumps) p.Dispose();
        _cts.Dispose();
        _cts = null;
        _status = "Stopped";
        _healthy = false;
    }

    /// <summary>Change source, fit, frame rate, pointer or colour while streaming.</summary>
    public void Update(LiveOptions live)
    {
        _live = live;
        if (!Running || SameColor(live.Color, _appliedColor)) return;
        _appliedColor = live.Color.Clone();
        lock (_pumps)
            foreach (var p in _pumps) p.UpdateColor(_appliedColor);
    }

    private static bool SameColor(PanelColorSettings a, PanelColorSettings b) =>
        a.Curve == b.Curve && a.Gamma.Equals(b.Gamma) && a.Contrast.Equals(b.Contrast) && a.Brightness.Equals(b.Brightness)
        && a.GainR.Equals(b.GainR) && a.GainG.Equals(b.GainG) && a.GainB.Equals(b.GainB) && a.SwapRedBlue == b.SwapRedBlue
        && a.Dither == b.Dither;

    /// <summary>Copy the newest wall picture if it is newer than <paramref name="version" />.</summary>
    public bool CopyPreview(ref long version, ref byte[] buffer, out Size size)
    {
        lock (_frameLock)
        {
            size = _wall;
            if (_version == version || _published.Length == 0) return false;
            if (buffer.Length != _published.Length) buffer = new byte[_published.Length];
            Buffer.BlockCopy(_published, 0, buffer, 0, _published.Length);
            version = _version;
            return true;
        }
    }

    public EngineStats Stats()
    {
        Pump[] pumps;
        lock (_pumps) pumps = _pumps.ToArray();
        return new EngineStats(_captureRate.PerSecond, Volatile.Read(ref _renderMs), _status, _healthy, _hdr, _sourceSize,
            pumps.Select(p => p.Stat()).ToList());
    }

    // ---- capture ------------------------------------------------------------------------------------------

    private void CaptureLoop(CancellationToken ct)
    {
        using var clock = new FrameClock();
        var monitors = Monitors.All();
        DesktopDuplicator? dup = null;
        var wall = _wall;
        var baseFrame = new byte[wall.Width * wall.Height * 4];   // the desktop picture, without pointer
        var composed = new byte[baseFrame.Length];
        var haveBase = false;
        object? lastKey = null;
        double pendingSince = -1;
        var next = clock.NowMs;
        var lastPointer = (Visible: false, Pos: PointF.Empty, Shape: (CursorImage?)null, Size: 0f);

        try
        {
            while (!ct.IsCancellationRequested)
            {
                var live = _live;
                if (!ResolveSource(live, monitors, out var monitor, out var area, out var why))
                {
                    Status(why, false);
                    ct.WaitHandle.WaitOne(250);
                    if (live.Source == SourceKind.Monitor) monitors = Monitors.All();
                    continue;
                }

                if (dup == null || dup.Monitor.DeviceName != monitor!.DeviceName)
                {
                    dup?.Dispose();
                    dup = null;
                    try
                    {
                        dup = new DesktopDuplicator(monitor!);
                        haveBase = false;
                        lastKey = null;
                    }
                    catch (Exception ex)
                    {
                        Status("Cannot capture this monitor: " + Short(ex), false);
                        monitors = Monitors.All();
                        ct.WaitHandle.WaitOne(1000);
                        continue;
                    }
                }

                var local = area;
                local.Offset(-dup.Monitor.Bounds.X, -dup.Monitor.Bounds.Y);
                local.Intersect(new Rectangle(Point.Empty, dup.Size));
                if (local.Width < 2 || local.Height < 2)
                {
                    Status("The area is not on a monitor.", false);
                    ct.WaitHandle.WaitOne(250);
                    continue;
                }

                _sourceSize = local.Size;
                var place = Placement.Of(local.Size, wall, live.Fit);
                var key = (dup.Monitor.DeviceName, local, live.Fit);
                var keyChanged = !key.Equals(lastKey);
                if (keyChanged)
                {
                    lastKey = key;
                    pendingSince = clock.NowMs;
                }

                clock.SleepUntil(next, ct);
                if (ct.IsCancellationRequested) break;

                var res = dup.Acquire(pendingSince >= 0 ? 40 : 200);
                if (res == FrameResult.Lost)
                {
                    dup.Dispose();
                    dup = null;
                    Status("Screen changed, reconnecting…", false);
                    ct.WaitHandle.WaitOne(150);
                    continue;
                }

                if (res == FrameResult.Timeout)
                {
                    // the picture has to change (new area or fit) but the screen is still: a fresh duplication
                    // starts with the whole desktop
                    if (pendingSince >= 0 && clock.NowMs - pendingSince > 30)
                    {
                        dup.Dispose();
                        dup = null;
                    }
                    else if (haveBase) Status(null, true);

                    continue;
                }

                var started = clock.NowMs;
                var rendered = false;
                try
                {
                    if (dup.DesktopChanged)
                    {
                        if (pendingSince >= 0 || !haveBase) Array.Clear(baseFrame);
                        rendered = dup.Render(local, place, baseFrame, wall.Width);
                        _hdr = dup.Hdr;
                        if (rendered)
                        {
                            haveBase = true;
                            pendingSince = -1;
                        }
                    }
                }
                finally
                {
                    dup.Release();
                }

                if (!haveBase) continue;

                // where the pointer is on the wall
                var shape = dup.PointerShape ?? CursorImage.Arrow;
                var pointer = (Visible: false, Pos: PointF.Empty, Shape: shape, Size: (float)live.CursorSize);
                if (live.ShowCursor && dup.PointerVisible)
                {
                    var hot = new PointF(dup.PointerPosition.X + shape.HotX - local.X, dup.PointerPosition.Y + shape.HotY - local.Y);
                    pointer = (true, place.ToWall(hot), shape, live.CursorSize);
                }

                var pointerChanged = pointer.Visible != lastPointer.Visible
                                     || (pointer.Visible && (pointer.Pos != lastPointer.Pos || pointer.Shape != lastPointer.Shape || pointer.Size != lastPointer.Size));
                if (!rendered && !pointerChanged) continue;
                lastPointer = pointer;

                Buffer.BlockCopy(baseFrame, 0, composed, 0, baseFrame.Length);
                if (pointer.Visible)
                    CursorPainter.Paint(composed, wall.Width, wall.Height, pointer.Shape, pointer.Pos, pointer.Size, place.Dest);
                Publish(ref composed);
                _captureRate.Tick();
                Volatile.Write(ref _renderMs, clock.NowMs - started);
                Status(null, true);

                var period = 1000.0 / Math.Clamp(live.Fps, 1, 120);
                next = Math.Max(next + period, clock.NowMs);
            }
        }
        catch (Exception ex)
        {
            Status("Capture stopped: " + Short(ex), false);
        }
        finally
        {
            dup?.Dispose();
        }
    }

    private void Status(string? text, bool healthy)
    {
        _status = text ?? (_hdr ? "Streaming · HDR desktop" : "Streaming");
        _healthy = healthy;
    }

    private static string Short(Exception ex) => ex.Message.Split('\n')[0].Trim();

    private static bool ResolveSource(LiveOptions live, List<MonitorInfo> monitors, out MonitorInfo? monitor, out Rectangle area, out string why)
    {
        monitor = null;
        area = Rectangle.Empty;
        why = "";
        switch (live.Source)
        {
            case SourceKind.Window:
            {
                var r = WindowFinder.ClientArea(live.Window);
                if (r == null)
                {
                    why = live.Window == IntPtr.Zero ? "Pick a window." : "The window is minimised or closed.";
                    return false;
                }

                area = r.Value;
                monitor = Monitors.Containing(monitors, area);
                break;
            }
            case SourceKind.Area:
                area = live.Area;
                if (area.Width < 2 || area.Height < 2)
                {
                    why = "Select an area.";
                    return false;
                }

                monitor = Monitors.Containing(monitors, area);
                break;
            default:
                monitor = monitors.FirstOrDefault(m => m.DeviceName == live.MonitorDevice)
                          ?? monitors.FirstOrDefault(m => m.Primary) ?? monitors.FirstOrDefault();
                area = monitor?.Bounds ?? Rectangle.Empty;
                break;
        }

        if (monitor == null)
        {
            why = "No monitor found.";
            return false;
        }

        area.Intersect(monitor.Bounds);
        return true;
    }

    private void Publish(ref byte[] frame)
    {
        lock (_frameLock)
        {
            (_published, frame) = (frame, _published);
            _version++;
        }

        lock (_pumps)
            foreach (var p in _pumps) p.Wake();
    }

    /// <summary>Copy this panel's part of the newest picture; false when there is nothing newer than <paramref name="seen" />.</summary>
    private bool TakeCrop(Rectangle r, byte[] crop, ref long seen, bool force)
    {
        lock (_frameLock)
        {
            if (_version == 0 || (_version == seen && !force)) return false;
            seen = _version;
            var wallStride = _wall.Width * 4;
            var rowBytes = r.Width * 4;
            for (var y = 0; y < r.Height; y++)
                Buffer.BlockCopy(_published, (r.Y + y) * wallStride + r.X * 4, crop, y * rowBytes, rowBytes);
            return true;
        }
    }

    public void Dispose() => Stop(blank: false);

    // ---- one sender per panel -----------------------------------------------------------------------------

    private sealed class Pump : IDisposable
    {
        private const int KeepAliveMs = 1000;
        private readonly StreamEngine _engine;
        private readonly WallPanel _panel;
        private readonly IPanelSender _sender;
        private readonly AutoResetEvent _wake = new(false);
        private readonly byte[] _crop;
        private Thread? _thread;
        private long _seen;
        private volatile string? _error;

        public Pump(StreamEngine engine, WallPanel panel, IPanelSender sender)
        {
            _engine = engine;
            _panel = panel.Clone();
            _sender = sender;
            _crop = new byte[panel.PixelWidth * panel.PixelHeight * 4];
        }

        public void Start(CancellationToken ct)
        {
            _thread = new Thread(() => Run(ct)) { IsBackground = true, Name = "deskcast-send-" + _panel.Host };
            _thread.Start();
        }

        public void Wake() => _wake.Set();

        public void UpdateColor(PanelColorSettings c)
        {
            try { _sender.UpdateColor(c.Clone()); }
            catch (Exception ex) { _error = ex.Message; }
        }

        private void Run(CancellationToken ct)
        {
            var last = Stopwatch.StartNew();
            while (!ct.IsCancellationRequested)
            {
                _wake.WaitOne(KeepAliveMs);
                if (ct.IsCancellationRequested) break;
                try
                {
                    _sender.WaitReady();
                    // a still picture goes out again once a second, so a panel that lost it gets it back
                    var force = last.ElapsedMilliseconds >= KeepAliveMs;
                    if (!_engine.TakeCrop(_panel.Bounds, _crop, ref _seen, force)) continue;
                    _sender.SendFrameBgra(_crop, _panel.PixelWidth * 4);
                    last.Restart();
                    _error = null;
                }
                catch (Exception ex)
                {
                    _error = Short(ex);
                    ct.WaitHandle.WaitOne(500);
                }
            }
        }

        public void StopAndDrain(bool sendLast)
        {
            _thread?.Join(2000);
            if (!sendLast) return;
            try
            {
                _sender.WaitReady();
                if (_engine.TakeCrop(_panel.Bounds, _crop, ref _seen, force: true))
                    _sender.SendFrameBgra(_crop, _panel.PixelWidth * 4);
                _sender.WaitReady();
            }
            catch (Exception)
            {
                // the panel is gone; nothing to blank
            }
        }

        public PanelStat Stat()
        {
            var s = (_sender as IPanelSendStats)?.GetStats();
            return new PanelStat(_panel.Label, _panel.Rgb, s?.Fps ?? 0, s?.SentMbps ?? 0, s?.AckRttMs, s?.FlowControl ?? false,
                s?.Frames ?? 0, _error);
        }

        public void Dispose()
        {
            try { _sender.Dispose(); }
            catch (Exception) { }
            _wake.Dispose();
        }
    }

    /// <summary>Events per second over the last second.</summary>
    private sealed class RateMeter
    {
        private readonly Stopwatch _sw = Stopwatch.StartNew();
        private readonly Queue<double> _times = new();
        private readonly object _lock = new();

        public void Tick()
        {
            lock (_lock)
            {
                var now = _sw.Elapsed.TotalSeconds;
                _times.Enqueue(now);
                while (_times.Count > 0 && now - _times.Peek() > 1) _times.Dequeue();
            }
        }

        public double PerSecond
        {
            get
            {
                lock (_lock)
                {
                    var now = _sw.Elapsed.TotalSeconds;
                    while (_times.Count > 0 && now - _times.Peek() > 1) _times.Dequeue();
                    return _times.Count;
                }
            }
        }
    }
}
