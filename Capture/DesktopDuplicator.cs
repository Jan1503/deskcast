using System.Runtime.InteropServices;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;
using static Vortice.Direct3D11.D3D11;
using Point = System.Drawing.Point;
using Rectangle = System.Drawing.Rectangle;
using RectangleF = System.Drawing.RectangleF;
using Size = System.Drawing.Size;

namespace DeskCast.Capture;

public enum FrameResult
{
    /// <summary>Nothing changed within the timeout.</summary>
    Timeout,

    /// <summary>A frame is held: the desktop, the pointer or both changed.</summary>
    Frame,

    /// <summary>The duplication is gone (mode change, secure desktop, driver reset): make a new one.</summary>
    Lost
}

/// <summary>
///     Desktop Duplication for one monitor. Windows wakes it only when the screen or the mouse changed, so a
///     still desktop costs nothing. A changed frame is cut to the wanted area on the GPU, shrunk there through a
///     mip chain (a true area average), and only the small result comes back to the CPU, where
///     <see cref="FrameScaler" /> fits it to the wall. The pointer is not part of the picture: its position and
///     shape come separately and are kept here.
/// </summary>
public sealed class DesktopDuplicator : IDisposable
{
    private readonly ID3D11Device _device;
    private readonly ID3D11DeviceContext _ctx;
    private readonly IDXGIOutputDuplication _dup;
    private readonly FrameScaler _scaler = new();
    private Format _format;
    private readonly double _white;

    private ID3D11Texture2D? _frame;
    private bool _held;
    private ID3D11Texture2D? _mips;
    private ID3D11ShaderResourceView? _mipView;
    private int _mipW, _mipH;
    private ID3D11Texture2D? _staging;
    private int _stagingW, _stagingH;
    private float[] _level = [];
    private byte[] _shapeBuf = new byte[64 * 64 * 4];

    public DesktopDuplicator(MonitorInfo monitor)
    {
        Monitor = monitor;
        using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
        for (uint a = 0; factory.EnumAdapters1(a, out var adapter).Success; a++)
        {
            using (adapter)
            {
                for (uint o = 0; adapter.EnumOutputs(o, out var output).Success; o++)
                {
                    using (output)
                    {
                        var d = output.Description;
                        if (!string.Equals(d.DeviceName, monitor.DeviceName, StringComparison.OrdinalIgnoreCase)) continue;
                        if (d.Rotation is not (ModeRotation.Identity or ModeRotation.Unspecified))
                            throw new NotSupportedException("Rotated monitors are not supported.");

                        D3D11CreateDevice(adapter, DriverType.Unknown, DeviceCreationFlags.BgraSupport,
                            [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0, FeatureLevel.Level_10_1, FeatureLevel.Level_10_0],
                            out _device, out _ctx).CheckError();
                        // DuplicateOutput1 hands an HDR desktop over as linear FP16, which DeskCast tone maps itself; the
                        // older DuplicateOutput would clip it to 8 bit and look washed out
                        // (it needs a per-monitor DPI aware process, which DeskCast is)
                        IDXGIOutputDuplication? dup = null;
                        using (var output5 = output.QueryInterfaceOrNull<IDXGIOutput5>())
                        {
                            if (output5 != null)
                            {
                                try
                                {
                                    Format[] formats = [Format.R16G16B16A16_Float, Format.B8G8R8A8_UNorm];
                                    dup = output5.DuplicateOutput1(_device, formats.AsSpan());
                                }
                                catch (SharpGen.Runtime.SharpGenException)
                                {
                                    dup = null;
                                }
                            }
                        }

                        if (dup == null)
                        {
                            using var output1 = output.QueryInterface<IDXGIOutput1>();
                            dup = output1.DuplicateOutput(_device);
                        }

                        _dup = dup;

                        _white = DisplayConfig.For(monitor.DeviceName)?.SdrWhiteScale ?? 2.5;
                        if (_white < 1) _white = 1;
                        Size = new Size((int)_dup.Description.ModeDescription.Width, (int)_dup.Description.ModeDescription.Height);
                        return;
                    }
                }
            }
        }

        throw new InvalidOperationException($"Monitor {monitor.DeviceName} is gone.");
    }

    public MonitorInfo Monitor { get; }

    /// <summary>The desktop arrives as linear HDR light (scRGB) and gets tone mapped to SDR. Known after the first frame.</summary>
    public bool Hdr { get; private set; }

    /// <summary>Size of the duplicated desktop in pixels.</summary>
    public Size Size { get; }

    /// <summary>Pointer position on this monitor (shape top-left, monitor pixels), and whether it is shown here.</summary>
    public Point PointerPosition { get; private set; }

    public bool PointerVisible { get; private set; }

    /// <summary>Last pointer shape Windows sent; null until it sent one.</summary>
    public CursorImage? PointerShape { get; private set; }

    /// <summary>The held frame has a new desktop picture (not only a pointer move).</summary>
    public bool DesktopChanged { get; private set; }

    /// <summary>The held frame moved or changed the pointer.</summary>
    public bool PointerChanged { get; private set; }

    /// <summary>Wait up to <paramref name="timeoutMs"/> for a change and hold it until <see cref="Release" />.</summary>
    public FrameResult Acquire(int timeoutMs)
    {
        Release();
        var hr = _dup.AcquireNextFrame((uint)Math.Max(0, timeoutMs), out var info, out var resource);
        if (hr.Code == Vortice.DXGI.ResultCode.WaitTimeout.Code) return FrameResult.Timeout;
        if (hr.Failure) return FrameResult.Lost;

        _held = true;
        using (resource)
        {
            DesktopChanged = info.LastPresentTime != 0 || info.AccumulatedFrames > 0;
            if (DesktopChanged)
            {
                _frame = resource.QueryInterface<ID3D11Texture2D>();
                // trust the texture, not the mode description: they can differ on an HDR monitor
                var format = _frame.Description.Format;
                if (format != _format)
                {
                    if (format is not (Format.B8G8R8A8_UNorm or Format.R16G16B16A16_Float))
                        throw new NotSupportedException($"Desktop format {format} is not supported.");
                    _format = format;
                    Hdr = format == Format.R16G16B16A16_Float;
                    DropTextures();
                }
            }
        }

        PointerChanged = false;
        if (info.LastMouseUpdateTime != 0)
        {
            PointerChanged = true;
            PointerVisible = info.PointerPosition.Visible;
            if (PointerVisible) PointerPosition = new Point(info.PointerPosition.Position.X, info.PointerPosition.Position.Y);
        }

        if (info.PointerShapeBufferSize > 0) ReadShape(info.PointerShapeBufferSize);
        return FrameResult.Frame;
    }

    private unsafe void ReadShape(uint size)
    {
        if (_shapeBuf.Length < size) _shapeBuf = new byte[size];
        fixed (byte* p = _shapeBuf)
        {
            var hr = _dup.GetFramePointerShape(size, (IntPtr)p, out _, out var shape);
            if (hr.Failure) return;
            var img = CursorImage.FromShape(_shapeBuf, shape);
            if (img != null)
            {
                PointerShape = img;
                PointerChanged = true;
            }
        }
    }

    public void Release()
    {
        _frame?.Dispose();
        _frame = null;
        if (!_held) return;
        _held = false;
        try { _dup.ReleaseFrame(); }
        catch (SharpGen.Runtime.SharpGenException) { /* lost: the next Acquire says so */ }
    }

    /// <summary>
    ///     Draw the held desktop picture: <paramref name="area" /> (monitor pixels) placed by
    ///     <paramref name="place" /> (relative to <paramref name="area" />) into the BGRA <paramref name="wall" />.
    ///     False when no picture is held.
    /// </summary>
    public bool Render(Rectangle area, Placement place, byte[] wall, int wallW)
    {
        if (_frame == null || place.Dest.Width <= 0 || place.Dest.Height <= 0) return false;

        // the part of the screen actually needed, whole pixels, on this monitor
        var crop = place.SourceCrop;
        var box = Rectangle.FromLTRB(
            area.X + (int)Math.Floor(crop.Left), area.Y + (int)Math.Floor(crop.Top),
            area.X + (int)Math.Ceiling(crop.Right), area.Y + (int)Math.Ceiling(crop.Bottom));
        box.Intersect(new Rectangle(Point.Empty, Size));
        if (box.Width < 1 || box.Height < 1) return false;

        EnsureMips(box.Width, box.Height);
        _ctx.CopySubresourceRegion(_mips!, 0, 0, 0, 0, _frame, 0,
            new Box { Left = box.Left, Top = box.Top, Front = 0, Right = box.Right, Bottom = box.Bottom, Back = 1 });

        // the smallest mip level that is still at least as big as the destination
        var level = 0;
        while (Math.Max(1, box.Width >> (level + 1)) >= place.Dest.Width
               && Math.Max(1, box.Height >> (level + 1)) >= place.Dest.Height
               && level + 1 < _mipLevels)
            level++;
        if (level > 0) _ctx.GenerateMips(_mipView!);
        int lw = Math.Max(1, box.Width >> level), lh = Math.Max(1, box.Height >> level);

        EnsureStaging(lw, lh);
        _ctx.CopySubresourceRegion(_staging!, 0, 0, 0, 0, _mips!, (uint)level,
            new Box { Left = 0, Top = 0, Front = 0, Right = lw, Bottom = lh, Back = 1 });
        ReadLevel(lw, lh);

        // the crop in the coordinates of that level
        float fx = (float)lw / box.Width, fy = (float)lh / box.Height;
        var levelCrop = new RectangleF(
            (area.X + crop.X - box.X) * fx, (area.Y + crop.Y - box.Y) * fy, crop.Width * fx, crop.Height * fy);
        _scaler.Scale(_level, lw, lh, levelCrop, place.Dest, Hdr, wall, wallW);
        return true;
    }

    private int _mipLevels;

    private void EnsureMips(int w, int h)
    {
        if (_mips != null && _mipW == w && _mipH == h) return;
        _mipView?.Dispose();
        _mips?.Dispose();
        _mipW = w;
        _mipH = h;
        _mips = _device.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)w, Height = (uint)h, MipLevels = 0, ArraySize = 1, Format = _format,
            SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default,
            BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget, MiscFlags = ResourceOptionFlags.GenerateMips
        });
        _mipLevels = (int)_mips.Description.MipLevels;
        _mipView = _device.CreateShaderResourceView(_mips);
    }

    private void EnsureStaging(int w, int h)
    {
        if (_staging != null && _stagingW == w && _stagingH == h) return;
        _staging?.Dispose();
        _stagingW = w;
        _stagingH = h;
        _staging = _device.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)w, Height = (uint)h, MipLevels = 1, ArraySize = 1, Format = _format,
            SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Staging,
            CPUAccessFlags = CpuAccessFlags.Read
        });
    }

    private unsafe void ReadLevel(int w, int h)
    {
        var need = w * h * 3;
        if (_level.Length < need) _level = new float[need];
        var map = _ctx.Map(_staging!, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
        try
        {
            var dst = _level;
            if (Hdr)
            {
                var inv = (float)(1.0 / _white);
                for (var y = 0; y < h; y++)
                {
                    var row = (Half*)((byte*)map.DataPointer + y * map.RowPitch);
                    var o = y * w * 3;
                    for (var x = 0; x < w; x++)
                    {
                        dst[o++] = (float)row[x * 4] * inv;
                        dst[o++] = (float)row[x * 4 + 1] * inv;
                        dst[o++] = (float)row[x * 4 + 2] * inv;
                    }
                }
            }
            else
            {
                const float k = 1f / 255f;
                for (var y = 0; y < h; y++)
                {
                    var row = (byte*)map.DataPointer + y * map.RowPitch;
                    var o = y * w * 3;
                    for (var x = 0; x < w; x++)
                    {
                        dst[o++] = row[x * 4 + 2] * k;
                        dst[o++] = row[x * 4 + 1] * k;
                        dst[o++] = row[x * 4] * k;
                    }
                }
            }
        }
        finally
        {
            _ctx.Unmap(_staging!, 0);
        }
    }

    private void DropTextures()
    {
        _staging?.Dispose();
        _staging = null;
        _mipView?.Dispose();
        _mipView = null;
        _mips?.Dispose();
        _mips = null;
    }

    public void Dispose()
    {
        Release();
        DropTextures();
        _dup?.Dispose();
        _ctx?.Dispose();
        _device?.Dispose();
    }
}
