using System.Diagnostics;
using DeskCast.Capture;
using DeskCast.Streaming;
using Microsoft.Win32;
using PixPlane;

namespace DeskCast.UI;

internal sealed class MainForm : Form
{
    private readonly AppSettings _s;
    private readonly StreamEngine _engine = new();
    private readonly System.Windows.Forms.Timer _tick = new() { Interval = 100 };
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private List<MonitorInfo> _monitors = [];
    private List<WindowInfo> _windows = [];
    private IntPtr _window;
    private AreaFrame? _frame;
    private bool _busy;
    private bool _pausedVerpixeld;
    private bool _closeWhenStopped;
    private long _previewVersion;
    private byte[] _previewBuf = [];
    private double _lastStatsAt;
    private TimeSpan _lastCpu;
    private double _lastCpuAt;
    private double _cpuPercent;
    private EngineStats? _stats;
    private List<VerpixeldWall> _walls = [];
    private System.Windows.Forms.Timer? _saveTimer;

    // layout
    private readonly TopBar _top = new();
    private readonly Card _sourceCard = new("Source");
    private readonly Card _pictureCard = new("Picture");
    private readonly Card _wallCard = new("Wall");
    private readonly Card _linkCard = new("verpixeld");
    private readonly Card _panelsCard = new("Panels");

    // source
    private readonly Segmented _sourceKind = new("Screen", "Area", "Window");
    private readonly Choice _monitor = new("Choose a monitor");
    private readonly Choice _windowChoice = new("Choose a window");
    private readonly Btn _pickArea = new("Select area…", BtnKind.Secondary, "");
    private readonly Caption _areaInfo = new();
    private readonly Toggle _showFrame = new("Show a frame around the area");
    private readonly Caption _windowHint = new("Whatever covers the window covers it on the wall too.") { Wrap = true };
    private readonly Caption _fitLabel = new("Fit to the wall", 13.5f, muted: false);
    private readonly Segmented _fit = new("Fit", "Fill", "Stretch");
    private readonly Toggle _hideSelf = new("Hide DeskCast from the picture", "Its window stays on your screen, not on the wall");

    // picture
    private readonly Slider _fps = new("Frame rate", 5, 60, 1, v => $"{v:0} fps");
    private readonly Slider _brightness = new("Brightness", 5, 100, 1, v => $"{v:0} %");
    private readonly Slider _gamma = new("Gamma", 1, 3, 0.05, v => v <= 1.001 ? "off" : $"{v:0.00}");
    private readonly Toggle _cursor = new("Show the mouse pointer");
    private readonly Slider _cursorSize = new("Pointer size", 8, 64, 1, v => $"{v:0} px");

    // wall
    private readonly WallPreview _preview = new();
    private readonly StatStrip _statStrip = new();

    // verpixeld
    private readonly Field _vpUrl = new("Address, like nas.local:5006");
    private readonly Btn _vpConnect = new("Link", BtnKind.Secondary, "");
    private readonly Choice _vpWall = new("Wall");
    private readonly Btn _vpImport = new("Take over its panels", BtnKind.Secondary, "");
    private readonly Toggle _vpPause = new("Pause verpixeld while streaming", "Resumed when you stop");
    private readonly Caption _vpInfo = new("Optional. DeskCast streams to the panels itself; verpixeld just steps aside.") { Wrap = true };

    // panels
    private readonly PanelList _panels = new();
    private readonly Btn _scan = new("Scan", BtnKind.Secondary, "");
    private readonly Btn _add = new("Add", BtnKind.Secondary, "");
    private readonly Caption _posLabel = new("Position");
    private readonly Field _posX = new("x");
    private readonly Field _posY = new("y");

    private readonly bool _autoStart;

    public MainForm(AppSettings settings, bool autoStart = false)
    {
        _s = settings;
        _autoStart = autoStart;
        Text = "DeskCast";
        Icon = Theme.AppIcon();
        BackColor = Theme.Back;
        ForeColor = Theme.Text;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        DoubleBuffered = true;

        _wallCard.Hint = "what the wall shows";
        Controls.AddRange([_top, _sourceCard, _pictureCard, _wallCard, _linkCard, _panelsCard]);
        _sourceCard.Controls.AddRange([_sourceKind, _monitor, _windowChoice, _pickArea, _areaInfo, _showFrame, _windowHint, _fitLabel, _fit, _hideSelf]);
        _pictureCard.Controls.AddRange([_fps, _brightness, _gamma, _cursor, _cursorSize]);
        _wallCard.Controls.AddRange([_preview, _statStrip]);
        _linkCard.Controls.AddRange([_vpUrl, _vpConnect, _vpWall, _vpImport, _vpPause, _vpInfo]);
        _panelsCard.Controls.AddRange([_panels, _scan, _add, _posLabel, _posX, _posY]);

        LoadValues();
        Wire();
        PlaceWindow();
    }

    private float S => DeviceDpi / 96f;
    private int D(float dip) => (int)Math.Round(dip * S);

    // ---- start-up --------------------------------------------------------------------------------------------

    private void PlaceWindow()
    {
        var b = _s.WindowBounds;
        var screen = Screen.FromPoint(b.Width > 0 ? b.Location : Cursor.Position).WorkingArea;
        if (b.Width > 200 && b.Height > 200 && screen.IntersectsWith(b))
        {
            Bounds = b;
            return;
        }

        var scale = DeviceDpi / 96f;
        var w = Math.Min((int)(1280 * scale), screen.Width - 40);
        var h = Math.Min((int)(880 * scale), screen.Height - 40);
        Bounds = new Rectangle(screen.X + (screen.Width - w) / 2, screen.Y + (screen.Height - h) / 2, w, h);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Theme.DarkTitleBar(Handle);
        Theme.ExcludeFromCapture(Handle, _s.HideSelf);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        MinimumSize = new Size(D(1100), D(780));
        RefreshMonitors();
        UpdateSourceRows();
        UpdateAreaFrame();
        _tick.Tick += (_, _) => OnTick();
        _tick.Start();
        SystemEvents.DisplaySettingsChanged += OnDisplaysChanged;
        if (_s.Source == SourceKind.Window) FindSavedWindow();
        PerformLayout();
        _ = StartupAsync();
    }

    private async Task StartupAsync()
    {
        if (_s.VerpixeldUrl.Length > 0) await LinkAsync(importIfEmpty: false, quiet: true);
        if (_autoStart && !_engine.Running) await ToggleStreamingAsync();
    }

    private void LoadValues()
    {
        _sourceKind.Selected = (int)_s.Source;
        _showFrame.Checked = _s.ShowAreaFrame;
        _fit.Selected = (int)_s.Fit;
        _hideSelf.Checked = _s.HideSelf;
        _fps.Value = _s.Fps;
        _brightness.Value = Math.Round(_s.Brightness * 100);
        _gamma.Value = _s.Gamma;
        _cursor.Checked = _s.ShowCursor;
        _cursorSize.Value = _s.CursorSize;
        _cursorSize.Enabled = _s.ShowCursor;
        _vpUrl.Text = _s.VerpixeldUrl;
        _vpPause.Checked = _s.PauseVerpixeld;
        _vpWall.Enabled = false;
        _vpImport.Enabled = false;
        _panels.SetPanels(_s.Panels);
        _panels.StatFor = p => _stats?.Panels.FirstOrDefault(s => s.Label == p.Label);
        UpdateAreaInfo();
        UpdatePositionFields();
        UpdatePreviewIdle();
    }

    private void Wire()
    {
        _top.Start.Click += async (_, _) => await ToggleStreamingAsync();

        _sourceKind.Changed += (_, _) =>
        {
            _s.Source = (SourceKind)_sourceKind.Selected;
            if (_s.Source == SourceKind.Window && _window == IntPtr.Zero) FindSavedWindow();
            UpdateSourceRows();
            SourceChanged();
        };
        _monitor.Changed += (_, _) =>
        {
            if (_monitor.Selected < 0 || _monitor.Selected >= _monitors.Count) return;
            var m = _monitors[_monitor.Selected];
            _s.MonitorDevice = m.DeviceName;
            if (_s.Source == SourceKind.Area && !m.Bounds.IntersectsWith(_s.Area)) _s.Area = Rectangle.Empty;
            UpdateAreaInfo();
            SourceChanged();
        };
        _pickArea.Click += (_, _) => PickArea();
        _showFrame.Changed += (_, _) =>
        {
            _s.ShowAreaFrame = _showFrame.Checked;
            UpdateAreaFrame();
            SaveSoon();
        };
        _windowChoice.Opening += (_, _) => RefreshWindows();
        _windowChoice.Changed += (_, _) =>
        {
            if (_windowChoice.Selected < 0 || _windowChoice.Selected >= _windows.Count) return;
            var w = _windows[_windowChoice.Selected];
            _window = w.Handle;
            _s.WindowTitle = w.Title;
            _s.WindowProcess = w.Process;
            SourceChanged();
        };
        _fit.Changed += (_, _) =>
        {
            _s.Fit = (FitMode)_fit.Selected;
            SourceChanged();
        };
        _hideSelf.Changed += (_, _) =>
        {
            _s.HideSelf = _hideSelf.Checked;
            Theme.ExcludeFromCapture(Handle, _s.HideSelf);
            SaveSoon();
        };

        _fps.Changed += (_, _) =>
        {
            _s.Fps = (int)_fps.Value;
            SourceChanged();
        };
        _brightness.Changed += (_, _) =>
        {
            _s.Brightness = _brightness.Value / 100.0;
            SourceChanged();
        };
        _gamma.Changed += (_, _) =>
        {
            _s.Gamma = _gamma.Value;
            SourceChanged();
        };
        _cursor.Changed += (_, _) =>
        {
            _s.ShowCursor = _cursor.Checked;
            _cursorSize.Enabled = _cursor.Checked;
            SourceChanged();
        };
        _cursorSize.Changed += (_, _) =>
        {
            _s.CursorSize = (int)_cursorSize.Value;
            SourceChanged();
        };

        _vpConnect.Click += async (_, _) =>
        {
            if (_walls.Count > 0 && _vpUrl.Text.Trim() == _s.VerpixeldUrl) Unlink();
            else await LinkAsync(importIfEmpty: true, quiet: false);
        };
        _vpUrl.Box.KeyDown += async (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            await LinkAsync(importIfEmpty: true, quiet: false);
        };
        _vpUrl.Box.TextChanged += (_, _) => UpdateLinkButton();
        _vpWall.Changed += async (_, _) =>
        {
            if (_vpWall.Selected < 0 || _vpWall.Selected >= _walls.Count) return;
            _s.VerpixeldWall = _walls[_vpWall.Selected].Id;
            SaveSoon();
            await ShowVerpixeldStateAsync();
        };
        _vpImport.Click += async (_, _) => await ImportAsync();
        _vpPause.Changed += (_, _) =>
        {
            _s.PauseVerpixeld = _vpPause.Checked;
            SaveSoon();
        };

        _panels.SelectionChanged += (_, _) => UpdatePositionFields();
        _panels.RemoveClicked += (_, i) =>
        {
            if (_engine.Running || i < 0 || i >= _s.Panels.Count) return;
            _s.Panels.RemoveAt(i);
            PanelsChanged();
        };
        _scan.Click += async (_, _) => await ScanAsync();
        _add.Click += async (_, _) => await AddByAddressAsync();
        foreach (var f in new[] { _posX, _posY })
        {
            f.Box.KeyDown += (_, e) =>
            {
                if (e.KeyCode != Keys.Enter) return;
                e.SuppressKeyPress = true;
                ApplyPosition();
            };
            f.Box.Leave += (_, _) => ApplyPosition();
        }
    }

    // ---- layout ----------------------------------------------------------------------------------------------

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (_top == null) return;
        var cw = ClientSize.Width;
        var ch = ClientSize.Height;
        int m = D(20), gap = D(16);
        _top.SetBounds(0, 0, cw, D(76));
        var top = D(76);
        var leftW = D(380);
        var rightX = m + leftW + gap;
        var rightW = cw - rightX - m;

        // left column
        var srcH = LayoutSource(m, top, leftW);
        _sourceCard.SetBounds(m, top, leftW, srcH);
        var picTop = top + srcH + gap;
        _pictureCard.SetBounds(m, picTop, leftW, Math.Max(D(200), ch - m - picTop));
        LayoutPicture();

        // right column: preview on top, link + panels below
        var bottomH = D(286);
        var wallH = Math.Max(D(260), ch - m - top - gap - bottomH);
        _wallCard.SetBounds(rightX, top, rightW, wallH);
        var inset = _wallCard.Inset;
        var statsH = D(58);
        _preview.SetBounds(inset, _wallCard.ContentTop, rightW - 2 * inset, wallH - _wallCard.ContentTop - statsH - D(14) - inset);
        _statStrip.SetBounds(inset, _preview.Bottom + D(14), rightW - 2 * inset, statsH);

        var rowTop = top + wallH + gap;
        var rowH = ch - m - rowTop;
        var linkW = (rightW - gap) * 9 / 20;
        _linkCard.SetBounds(rightX, rowTop, linkW, rowH);
        _panelsCard.SetBounds(rightX + linkW + gap, rowTop, rightW - linkW - gap, rowH);
        LayoutLink();
        LayoutPanels();
    }

    private int LayoutSource(int x, int y, int w)
    {
        var c = _sourceCard;
        var inner = w - 2 * c.Inset;
        var top = c.ContentTop;
        int row = D(38), gap = D(12);
        _sourceKind.SetBounds(c.Inset, top, inner, row);
        top += row + gap;

        var kind = _s.Source;
        if (kind == SourceKind.Window)
        {
            _windowChoice.SetBounds(c.Inset, top, inner, row);
            top += row + D(6);
            _windowHint.SetBounds(c.Inset, top, inner, D(20));
            top += D(20) + gap;
        }
        else
        {
            _monitor.SetBounds(c.Inset, top, inner, row);
            top += row + gap;
        }

        if (kind == SourceKind.Area)
        {
            var bw = D(150);
            _pickArea.SetBounds(c.Inset, top, bw, row);
            _areaInfo.SetBounds(c.Inset + bw + D(12), top, inner - bw - D(12), row);
            top += row + D(4);
            _showFrame.SetBounds(c.Inset, top, inner, D(36));
            top += D(36) + gap;
        }

        _fitLabel.SetBounds(c.Inset, top, D(120), D(36));
        _fit.SetBounds(c.Inset + D(124), top, inner - D(124), D(36));
        top += D(36) + D(6);
        _hideSelf.SetBounds(c.Inset, top, inner, D(48));
        top += D(48) + c.Inset - D(4);
        return top;
    }

    private void LayoutPicture()
    {
        var c = _pictureCard;
        var inner = c.Width - 2 * c.Inset;
        var top = c.ContentTop;
        int sh = D(50), gap = D(8);
        foreach (var s in new Control[] { _fps, _brightness, _gamma })
        {
            s.SetBounds(c.Inset, top, inner, sh);
            top += sh + gap;
        }

        _cursor.SetBounds(c.Inset, top, inner, D(36));
        top += D(36) + D(2);
        _cursorSize.SetBounds(c.Inset, top, inner, sh);
    }

    private void LayoutLink()
    {
        var c = _linkCard;
        var inner = c.Width - 2 * c.Inset;
        var top = c.ContentTop;
        int row = D(38), gap = D(10);
        var bw = D(96);
        _vpUrl.SetBounds(c.Inset, top, inner - bw - D(8), row);
        _vpConnect.SetBounds(c.Inset + inner - bw, top, bw, row);
        top += row + gap;
        var iw = D(190);
        _vpWall.SetBounds(c.Inset, top, inner - iw - D(8), row);
        _vpImport.SetBounds(c.Inset + inner - iw, top, iw, row);
        top += row + D(4);
        _vpPause.SetBounds(c.Inset, top, inner, D(46));
        top += D(46) + D(4);
        _vpInfo.SetBounds(c.Inset, top, inner, Math.Max(D(20), c.Height - top - D(10)));
    }

    private void LayoutPanels()
    {
        var c = _panelsCard;
        var inner = c.Width - 2 * c.Inset;
        var row = D(38);
        var bottom = c.Height - c.Inset - row;
        _panels.SetBounds(c.Inset, c.ContentTop, inner, bottom - D(12) - c.ContentTop);
        _scan.SetBounds(c.Inset, bottom, D(96), row);
        _add.SetBounds(_scan.Right + D(8), bottom, D(86), row);
        var fw = D(64);
        _posY.SetBounds(c.Inset + inner - fw, bottom, fw, row);
        _posX.SetBounds(_posY.Left - D(6) - fw, bottom, fw, row);
        _posLabel.SetBounds(_add.Right + D(8), bottom, Math.Max(0, _posX.Left - _add.Right - D(14)), row);
        _posLabel.Text = _posLabel.Width > D(60) ? "Position" : "";
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        PerformLayout();
        Invalidate(true);
    }

    // ---- source ----------------------------------------------------------------------------------------------

    private void OnDisplaysChanged(object? sender, EventArgs e)
    {
        if (IsDisposed) return;
        BeginInvoke(() =>
        {
            RefreshMonitors();
            UpdateAreaFrame();
        });
    }

    private void RefreshMonitors()
    {
        _monitors = Monitors.All();
        var i = _monitors.FindIndex(m => m.DeviceName == _s.MonitorDevice);
        if (i < 0) i = _monitors.FindIndex(m => m.Primary);
        if (i < 0 && _monitors.Count > 0) i = 0;
        if (i >= 0) _s.MonitorDevice = _monitors[i].DeviceName;
        _monitor.SetItems(_monitors.Select(m => m.Label), i);
    }

    private MonitorInfo? CurrentMonitor() =>
        _monitors.FirstOrDefault(m => m.DeviceName == _s.MonitorDevice) ?? _monitors.FirstOrDefault();

    private void RefreshWindows()
    {
        _windows = WindowFinder.List(Handle);
        var i = _windows.FindIndex(w => w.Handle == _window);
        _windowChoice.SetItems(_windows.Select(w => w.Label), i);
    }

    private void FindSavedWindow()
    {
        _window = WindowFinder.Find(_s.WindowTitle, _s.WindowProcess, Handle);
        RefreshWindows();
    }

    private void UpdateSourceRows()
    {
        var k = _s.Source;
        _monitor.Visible = k != SourceKind.Window;
        _windowChoice.Visible = _windowHint.Visible = k == SourceKind.Window;
        _pickArea.Visible = _areaInfo.Visible = _showFrame.Visible = k == SourceKind.Area;
        UpdateAreaFrame();
        PerformLayout();
        _sourceCard.Invalidate();
    }

    private void PickArea()
    {
        var m = CurrentMonitor();
        if (m == null) return;
        var restore = _frame?.Visible == true;
        _frame?.Hide();
        using var picker = new AreaPicker(m.Bounds, _engine.Running ? _engine.WallSize : _s.WallSize(), _s.Area);
        if (picker.ShowDialog(this) == DialogResult.OK)
        {
            _s.Area = picker.Result;
            UpdateAreaInfo();
            SourceChanged();
        }
        else if (restore) _frame?.Show();

        UpdateAreaFrame();
    }

    private void UpdateAreaInfo()
    {
        var a = _s.Area;
        _areaInfo.Text = a.Width > 0 ? $"{a.Width} × {a.Height} at {a.X}, {a.Y}" : "No area selected yet";
    }

    private void UpdateAreaFrame()
    {
        var want = _s.Source == SourceKind.Area && _s.ShowAreaFrame && _s.Area.Width > 1 && _s.Area.Height > 1;
        if (!want)
        {
            _frame?.Hide();
            return;
        }

        _frame ??= new AreaFrame();
        _frame.Place(_s.Area, _engine.Running);
        if (!_frame.Visible) _frame.Show();
    }

    private LiveOptions Live() => new()
    {
        Source = _s.Source,
        MonitorDevice = _s.MonitorDevice,
        Area = _s.Area,
        Window = _window,
        Fit = _s.Fit,
        Fps = _s.Fps,
        ShowCursor = _s.ShowCursor,
        CursorSize = _s.CursorSize,
        Color = _s.Color()
    };

    private void SourceChanged()
    {
        if (_engine.Running) _engine.Update(Live());
        SaveSoon();
    }

    // ---- streaming -------------------------------------------------------------------------------------------

    private async Task ToggleStreamingAsync()
    {
        if (_busy) return;
        _busy = true;
        _top.Start.Enabled = false;
        try
        {
            if (_engine.Running) await StopAsync();
            else await StartAsync();
        }
        finally
        {
            _busy = false;
            _top.Start.Enabled = true;
            UpdateStartButton();
        }
    }

    private async Task StartAsync()
    {
        var panels = _s.ActivePanels().Select(p => p.Clone()).ToList();
        if (panels.Count == 0)
        {
            _top.SetStatus("Add a panel first", Theme.Warn);
            return;
        }

        if (_s.Source == SourceKind.Area && _s.Area.Width < 2)
        {
            PickArea();
            if (_s.Area.Width < 2) return;
        }

        _top.SetStatus("Starting…", Theme.Accent);
        _pausedVerpixeld = false;
        if (_walls.Count > 0 && _s.PauseVerpixeld)
        {
            try
            {
                using var link = NewLink();
                if (await link.OutputEnabledAsync())
                {
                    await link.SetOutputEnabledAsync(false);
                    _pausedVerpixeld = true;
                }
            }
            catch (Exception ex)
            {
                var go = MessageBox.Show(this,
                    $"DeskCast could not pause verpixeld:\n\n{ex.Message}\n\nBoth would send to the panels at the same time. Stream anyway?",
                    "DeskCast", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                if (go != DialogResult.Yes)
                {
                    _top.SetStatus("Ready", Theme.Faint);
                    return;
                }
            }
        }

        var session = new SessionOptions { Panels = panels, ColorBits = _s.ColorBits, TargetMbps = _s.TargetMbps, Seam = _s.Seam };
        var live = Live();
        try
        {
            await Task.Run(() => _engine.Start(session, live));
        }
        catch (Exception ex)
        {
            _top.SetStatus("Could not start", Theme.Danger);
            await ResumeVerpixeldAsync();
            MessageBox.Show(this, ex.Message, "DeskCast", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        if (_walls.Count > 0) _ = ShowVerpixeldStateAsync();
        _previewVersion = 0;
        _preview.Live = true;
        _panels.Locked = true;
        SetTargetEditing(false);
        UpdateAreaFrame();
    }

    private async Task StopAsync()
    {
        _top.SetStatus("Stopping…", Theme.Accent);
        var blank = !_pausedVerpixeld;
        await Task.Run(() => _engine.Stop(blank));
        await ResumeVerpixeldAsync();
        _preview.Live = false;
        _preview.Clear();
        _panels.Locked = false;
        _stats = null;
        SetTargetEditing(true);
        UpdateAreaFrame();
        UpdatePreviewIdle();
        _panels.Invalidate();
        _top.SetStatus("Ready", Theme.Faint);
        if (_walls.Count > 0) await ShowVerpixeldStateAsync();
    }

    private async Task ResumeVerpixeldAsync()
    {
        if (!_pausedVerpixeld) return;
        try
        {
            using var link = NewLink();
            await link.SetOutputEnabledAsync(true);
            _pausedVerpixeld = false;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"DeskCast could not switch verpixeld's output back on:\n\n{ex.Message}\n\nTurn it on in verpixeld under Settings.",
                "DeskCast", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void SetTargetEditing(bool on)
    {
        foreach (var c in new Control[] { _scan, _add, _posX, _posY, _vpConnect, _vpUrl, _vpWall, _vpImport })
            c.Enabled = on && (c != _vpWall || _walls.Count > 1) && (c != _vpImport || _walls.Count > 0);
        _panels.Invalidate();
    }

    private void UpdateStartButton()
    {
        var running = _engine.Running;
        _top.Start.Text = running ? "Stop streaming" : "Start streaming";
        _top.Start.Icon = running ? "" : "";
        _top.Start.Kind = running ? BtnKind.Danger : BtnKind.Primary;
    }

    private void OnTick()
    {
        if (WindowState == FormWindowState.Minimized) return;
        if (!_engine.Running) return;

        if (_engine.CopyPreview(ref _previewVersion, ref _previewBuf, out var size))
            _preview.SetFrame(_previewBuf, size);

        var now = _clock.Elapsed.TotalSeconds;
        if (now - _lastStatsAt < 0.5) return;
        _lastStatsAt = now;
        MeasureCpu(now);
        _stats = _engine.Stats();
        var st = _stats;
        var sent = st.Panels.Count > 0 ? st.Panels.Min(p => p.Fps) : 0;
        var mbps = st.Panels.Sum(p => p.Mbps);
        var acks = st.Panels.Where(p => p.AckMs.HasValue).Select(p => p.AckMs!.Value).ToList();
        var err = st.Panels.FirstOrDefault(p => p.Error != null)?.Error;
        _statStrip.Set(
            ("Captured", $"{st.CaptureFps:0} fps", null),
            ("Sent", $"{sent:0} fps", null),
            ("Network", $"{mbps:0.0} Mbit/s", null),
            ("Panel ack", acks.Count > 0 ? $"{acks.Max():0.0} ms" : "–", null),
            ("DeskCast CPU", $"{_cpuPercent:0.0} %", _cpuPercent > 25 ? Theme.Warn : null));
        _panels.Invalidate();

        if (err != null) _top.SetStatus(Trim(err), Theme.Danger);
        else if (!st.Healthy) _top.SetStatus(Trim(st.Status), Theme.Warn);
        else _top.SetStatus(st.CaptureFps < 0.5 ? "Live · screen is still" : $"Live · {st.CaptureFps:0} fps" + (st.Hdr ? " · HDR" : ""), Theme.Live);
        _wallCard.Hint = $"{_engine.WallSize.Width} × {_engine.WallSize.Height} LEDs  ·  source {st.SourceSize.Width} × {st.SourceSize.Height}";
        _wallCard.Invalidate(new Rectangle(0, 0, _wallCard.Width, _wallCard.ContentTop));
    }

    private static string Trim(string s) => s.Length > 60 ? s[..57] + "…" : s;

    private void MeasureCpu(double now)
    {
        var cpu = Process.GetCurrentProcess().TotalProcessorTime;
        if (_lastCpuAt > 0)
            _cpuPercent = (cpu - _lastCpu).TotalSeconds / (now - _lastCpuAt) / Environment.ProcessorCount * 100;
        _lastCpu = cpu;
        _lastCpuAt = now;
    }

    // ---- verpixeld ------------------------------------------------------------------------------------------

    private VerpixeldLink NewLink() => new(_s.VerpixeldUrl, _s.VerpixeldWall);

    private async Task LinkAsync(bool importIfEmpty, bool quiet)
    {
        var address = _vpUrl.Text.Trim();
        if (address.Length == 0)
        {
            Unlink();
            return;
        }

        _vpConnect.Enabled = false;
        _vpInfo.Tint = null;
        _vpInfo.Text = "Linking…";
        try
        {
            using var probe = new VerpixeldLink(address, "");
            var walls = await probe.WallsAsync();
            _s.VerpixeldUrl = probe.BaseUrl;
            _vpUrl.Text = probe.BaseUrl;
            _walls = walls;
            var i = walls.FindIndex(w => w.Id == _s.VerpixeldWall);
            if (i < 0) i = Math.Max(0, walls.FindIndex(w => w.IsDefault));
            _s.VerpixeldWall = walls[i].Id;
            _vpWall.SetItems(walls.Select(w => w.Label), i);
            SetTargetEditing(!_engine.Running);
            SaveSoon();
            if (importIfEmpty && _s.Panels.Count == 0) await ImportAsync();
            else await ShowVerpixeldStateAsync();
        }
        catch (Exception ex)
        {
            _walls = [];
            _vpWall.SetItems([], -1);
            _vpInfo.Tint = Theme.Danger;
            _vpInfo.Text = quiet ? $"verpixeld is not reachable at {address}." : $"Cannot reach verpixeld: {Root(ex)}";
            SetTargetEditing(!_engine.Running);
        }
        finally
        {
            _vpConnect.Enabled = !_engine.Running;
            UpdateLinkButton();
        }
    }

    private static string Root(Exception ex)
    {
        while (ex.InnerException != null) ex = ex.InnerException;
        return ex.Message;
    }

    private void Unlink()
    {
        _walls = [];
        _s.VerpixeldUrl = "";
        _s.VerpixeldWall = "";
        _vpWall.SetItems([], -1);
        _vpInfo.Tint = null;
        _vpInfo.Text = "Not linked. DeskCast streams to the panels itself; verpixeld just steps aside.";
        SetTargetEditing(!_engine.Running);
        UpdateLinkButton();
        SaveSoon();
    }

    private void UpdateLinkButton()
    {
        var linked = _walls.Count > 0 && _vpUrl.Text.Trim() == _s.VerpixeldUrl;
        _vpConnect.Text = linked ? "Unlink" : "Link";
        _vpConnect.Icon = linked ? "" : "";
    }

    private async Task ShowVerpixeldStateAsync()
    {
        try
        {
            using var link = NewLink();
            var on = await link.OutputEnabledAsync();
            _vpInfo.Tint = null;
            _vpInfo.Text = (on, _engine.Running) switch
            {
                (false, true) => "Linked. Its output is paused while DeskCast streams.",
                (false, false) => "Linked. Its output is paused; switch it back on in verpixeld if you need it.",
                (true, true) => "Linked. Its output is on, so both send to the panels.",
                _ => _s.PauseVerpixeld
                    ? "Linked. Its output is on; DeskCast pauses it while streaming."
                    : "Linked. Its output is on and will not be paused."
            };
        }
        catch (Exception ex)
        {
            _vpInfo.Tint = Theme.Danger;
            _vpInfo.Text = "verpixeld: " + Root(ex);
        }
    }

    private async Task ImportAsync()
    {
        if (_engine.Running) return;
        _vpImport.Enabled = false;
        try
        {
            using var link = NewLink();
            var setup = await link.SetupAsync();
            if (setup.Panels.Count == 0)
            {
                _vpInfo.Tint = Theme.Warn;
                _vpInfo.Text = "This verpixeld wall has no network panels.";
                return;
            }

            _s.Panels = setup.Panels;
            _s.ColorBits = setup.ColorBits;
            _s.TargetMbps = setup.TargetMbps;
            _s.SwapRedBlue = setup.SwapRedBlue;
            _s.Seam = setup.Seam;
            if (setup.Gamma is { } g) _s.Gamma = g;
            if (setup.Contrast is { } c) _s.Contrast = c;
            if (setup.GainR is { } r) _s.GainR = r;
            if (setup.GainG is { } gg) _s.GainG = gg;
            if (setup.GainB is { } b) _s.GainB = b;
            if (setup.Brightness is { } br) _s.Brightness = Math.Clamp(br, 0.05, 1);
            _gamma.Value = Math.Clamp(_s.Gamma, 1, 3);
            _brightness.Value = Math.Round(_s.Brightness * 100);
            PanelsChanged();
            _vpInfo.Tint = null;
            var n = setup.Panels.Count;
            _vpInfo.Text = $"Took over {n} panel{(n == 1 ? "" : "s")}, {setup.ColorBits}-bit colour and its picture settings"
                           + (setup.Seam.Count > 0 ? " with seam correction." : ".");
        }
        catch (Exception ex)
        {
            _vpInfo.Tint = Theme.Danger;
            _vpInfo.Text = "Import failed: " + Root(ex);
        }
        finally
        {
            _vpImport.Enabled = _walls.Count > 0 && !_engine.Running;
        }
    }

    // ---- panels ------------------------------------------------------------------------------------------------

    private void PanelsChanged()
    {
        var sel = _panels.Selected;
        _panels.SetPanels(_s.Panels);
        _panels.Selected = Math.Min(sel, _s.Panels.Count - 1);
        UpdatePositionFields();
        UpdatePreviewIdle();
        SaveSoon();
    }

    private void UpdatePreviewIdle()
    {
        _preview.Panels = _s.Panels;
        var wall = _s.WallSize();
        _preview.SetWallSize(wall);
        _preview.Idle = _s.Panels.Count == 0 ? "" : "Press Start to stream";
        _wallCard.Hint = _s.Panels.Count == 0 ? "no panels yet" : $"{wall.Width} × {wall.Height} LEDs";
        _wallCard.Invalidate();
    }

    private void UpdatePositionFields()
    {
        var i = _panels.Selected;
        var has = i >= 0 && i < _s.Panels.Count;
        _posX.Enabled = _posY.Enabled = has && !_engine.Running;
        _posX.Text = has ? _s.Panels[i].X.ToString() : "";
        _posY.Text = has ? _s.Panels[i].Y.ToString() : "";
    }

    private void ApplyPosition()
    {
        var i = _panels.Selected;
        if (i < 0 || i >= _s.Panels.Count || _engine.Running) return;
        var p = _s.Panels[i];
        if (int.TryParse(_posX.Text.Trim(), out var x)) p.X = Math.Clamp(x, 0, 4096 - p.PixelWidth);
        if (int.TryParse(_posY.Text.Trim(), out var y)) p.Y = Math.Clamp(y, 0, 4096 - p.PixelHeight);
        PanelsChanged();
    }

    private WallPanel Place(PanelAnnouncement a)
    {
        var wall = _s.Panels.Count == 0 ? Size.Empty : AppSettings.MeasureWall(_s.Panels);
        return new WallPanel
        {
            Name = a.DisplayName == a.Host ? "" : a.DisplayName,
            Host = a.Host,
            Port = a.UdpPort > 0 ? a.UdpPort : 7777,
            Rgb = a.Rgb,
            Width = a.Rgb ? a.Width : 0,
            Height = a.Rgb ? a.Height : 0,
            X = wall.Width,
            Y = 0
        };
    }

    private async Task ScanAsync()
    {
        _scan.Enabled = false;
        _scan.Text = "Scanning";
        try
        {
            var found = await PanelDiscovery.ScanAsync(TimeSpan.FromSeconds(2));
            var menu = new DarkMenu();
            var fresh = found.Where(f => _s.Panels.All(p => p.Host != f.Host)).ToList();
            if (fresh.Count == 0)
                menu.Items.Add(new ToolStripMenuItem(found.Count == 0 ? "No panels answered" : "All panels found are on the list") { Enabled = false });
            foreach (var f in fresh)
            {
                var label = $"{f.DisplayName}   ·   {f.Host}   ·   {(f.Rgb ? $"RGB {f.Width} × {f.Height}" : $"{f.Width} × {f.Height}, {f.ColorBits}-bit")}";
                var item = new ToolStripMenuItem(label);
                item.Click += (_, _) =>
                {
                    _s.Panels.Add(Place(f));
                    if (!f.Rgb && f.ColorBits is 8 or 10 or 13 or 14) _s.ColorBits = f.ColorBits;
                    PanelsChanged();
                    _panels.Selected = _s.Panels.Count - 1;
                };
                menu.Items.Add(item);
            }

            menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
            menu.Show(_scan, new Point(0, _scan.Height + D(4)));
        }
        finally
        {
            _scan.Text = "Scan";
            _scan.Enabled = !_engine.Running;
        }
    }

    private async Task AddByAddressAsync()
    {
        var host = Prompt.Ask(this, "Add a panel", "IP address or name of the panel or receiver:");
        if (string.IsNullOrWhiteSpace(host)) return;
        host = host.Trim();
        _add.Enabled = false;
        try
        {
            var status = await PanelDiscovery.QueryStatusAsync(host);
            var panel = status != null ? Place(status) : new WallPanel { Host = host, X = _s.Panels.Count == 0 ? 0 : AppSettings.MeasureWall(_s.Panels).Width };
            panel.Host = host;
            if (status is { Rgb: false, ColorBits: 8 or 10 or 13 or 14 }) _s.ColorBits = status.ColorBits;
            _s.Panels.Add(panel);
            PanelsChanged();
            _panels.Selected = _s.Panels.Count - 1;
            if (status == null)
                MessageBox.Show(this, $"{host} did not answer. It was added as a 256 × 128 panel; check the address before streaming.",
                    "DeskCast", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        finally
        {
            _add.Enabled = !_engine.Running;
        }
    }

    // ---- saving and closing --------------------------------------------------------------------------------------

    private void SaveSoon()
    {
        if (_saveTimer == null)
        {
            _saveTimer = new System.Windows.Forms.Timer { Interval = 800 };
            _saveTimer.Tick += (_, _) =>
            {
                _saveTimer.Stop();
                Save();
            };
        }

        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void Save()
    {
        if (WindowState == FormWindowState.Normal) _s.WindowBounds = Bounds;
        _s.Save();
    }

    protected override void OnResizeEnd(EventArgs e)
    {
        base.OnResizeEnd(e);
        SaveSoon();
    }

    protected override async void OnFormClosing(FormClosingEventArgs e)
    {
        if (_engine.Running || _busy)
        {
            e.Cancel = true;
            if (_closeWhenStopped) return;
            _closeWhenStopped = true;
            while (_busy) await Task.Delay(50);
            if (_engine.Running) await ToggleStreamingAsync();
            Close();
            return;
        }

        _tick.Stop();
        SystemEvents.DisplaySettingsChanged -= OnDisplaysChanged;
        _frame?.Close();
        Save();
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _engine.Dispose();
            _tick.Dispose();
            _saveTimer?.Dispose();
        }

        base.Dispose(disposing);
    }
}

/// <summary>A one-line question in the app's style.</summary>
internal static class Prompt
{
    public static string? Ask(IWin32Window owner, string title, string text)
    {
        using var f = new Form
        {
            Text = title,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            MinimizeBox = false,
            MaximizeBox = false,
            ShowInTaskbar = false,
            BackColor = Theme.Surface,
            AutoScaleMode = AutoScaleMode.None
        };
        var s = f.DeviceDpi / 96f;
        int D(float v) => (int)(v * s);
        f.ClientSize = new Size(D(420), D(150));
        var label = new Caption(text, 13.5f, muted: false);
        var field = new Field("panel-1a2b3c.local or an IP address");
        var ok = new Btn("Add", BtnKind.Primary);
        var cancel = new Btn("Cancel");
        label.SetBounds(D(20), D(16), D(380), D(24));
        field.SetBounds(D(20), D(46), D(380), D(38));
        cancel.SetBounds(D(196), D(98), D(96), D(36));
        ok.SetBounds(D(304), D(98), D(96), D(36));
        ok.Click += (_, _) => f.DialogResult = DialogResult.OK;
        cancel.Click += (_, _) => f.DialogResult = DialogResult.Cancel;
        field.Box.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter) f.DialogResult = DialogResult.OK;
            if (e.KeyCode == Keys.Escape) f.DialogResult = DialogResult.Cancel;
        };
        f.Controls.AddRange([label, field, cancel, ok]);
        f.HandleCreated += (_, _) => Theme.DarkTitleBar(f.Handle);
        f.Shown += (_, _) => field.Box.Focus();
        return f.ShowDialog(owner) == DialogResult.OK ? field.Text : null;
    }
}
