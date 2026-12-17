namespace DeskCast.Capture;

public enum FitMode
{
    /// <summary>Show the whole source, black bars where the shapes differ.</summary>
    Fit,

    /// <summary>Fill the wall, cut off what sticks out.</summary>
    Fill,

    /// <summary>Fill the wall and distort the picture.</summary>
    Stretch
}

/// <summary>Where a source picture lands on the wall.</summary>
public readonly record struct Placement(RectangleF SourceCrop, Rectangle Dest)
{
    /// <summary>
    ///     Which part of a <paramref name="source"/>-sized picture (in its own pixels) goes to which part of the
    ///     <paramref name="wall"/>.
    /// </summary>
    public static Placement Of(Size source, Size wall, FitMode fit)
    {
        if (source.Width <= 0 || source.Height <= 0 || wall.Width <= 0 || wall.Height <= 0)
            return new Placement(RectangleF.Empty, Rectangle.Empty);

        var full = new RectangleF(0, 0, source.Width, source.Height);
        var all = new Rectangle(0, 0, wall.Width, wall.Height);
        double sx = (double)wall.Width / source.Width, sy = (double)wall.Height / source.Height;
        switch (fit)
        {
            case FitMode.Stretch:
                return new Placement(full, all);
            case FitMode.Fill:
            {
                var s = Math.Max(sx, sy);
                var w = wall.Width / s;
                var h = wall.Height / s;
                return new Placement(new RectangleF((float)((source.Width - w) / 2), (float)((source.Height - h) / 2), (float)w, (float)h), all);
            }
            default:
            {
                var s = Math.Min(sx, sy);
                var w = Math.Clamp((int)Math.Round(source.Width * s), 1, wall.Width);
                var h = Math.Clamp((int)Math.Round(source.Height * s), 1, wall.Height);
                return new Placement(full, new Rectangle((wall.Width - w) / 2, (wall.Height - h) / 2, w, h));
            }
        }
    }

    /// <summary>Wall position of a point given in source pixels.</summary>
    public PointF ToWall(PointF p) => new(
        Dest.X + (p.X - SourceCrop.X) * Dest.Width / SourceCrop.Width,
        Dest.Y + (p.Y - SourceCrop.Y) * Dest.Height / SourceCrop.Height);

    /// <summary>Wall pixels per source pixel (vertical).</summary>
    public float Scale => SourceCrop.Height > 0 ? Dest.Height / SourceCrop.Height : 1;
}

/// <summary>
///     Resamples a small float RGB picture (what the GPU mip chain left) to its place on the wall: an area
///     average when it shrinks, bilinear when it grows. Then encodes to 8-bit BGRA, either as is (the
///     picture is already sRGB) or with the sRGB curve (the picture is linear light, from an HDR desktop).
/// </summary>
public sealed class FrameScaler
{
    private static readonly byte[] SrgbLut = BuildSrgbLut();
    private const int SrgbLutMax = 4095;

    private Kernel? _kx, _ky;
    private (int, float, float, int) _keyX, _keyY;
    private float[] _tmp = [];

    /// <summary>
    ///     Scale <paramref name="src"/> (<paramref name="sw"/> × <paramref name="sh"/>, RGB floats, row after row)
    ///     from <paramref name="crop"/> into <paramref name="dest"/> of the BGRA <paramref name="wall"/>
    ///     (<paramref name="wallWidth"/> wide).
    /// </summary>
    public void Scale(float[] src, int sw, int sh, RectangleF crop, Rectangle dest, bool linear,
        byte[] wall, int wallWidth)
    {
        if (dest.Width <= 0 || dest.Height <= 0 || sw <= 0 || sh <= 0) return;
        var kx = KernelFor(ref _kx, ref _keyX, sw, crop.X, crop.Width, dest.Width);
        var ky = KernelFor(ref _ky, ref _keyY, sh, crop.Y, crop.Height, dest.Height);

        // horizontal pass, only for the source rows the vertical pass reads
        int rowLo = ky.MinIndex, rowHi = ky.MaxIndex;
        var rows = rowHi - rowLo + 1;
        var need = rows * dest.Width * 3;
        if (_tmp.Length < need) _tmp = new float[need];
        var tmp = _tmp;
        for (var r = 0; r < rows; r++)
        {
            var srow = (rowLo + r) * sw * 3;
            var trow = r * dest.Width * 3;
            for (var x = 0; x < dest.Width; x++)
            {
                float cr = 0, cg = 0, cb = 0;
                int start = kx.Start[x], n = kx.Count[x], wo = x * kx.Taps;
                for (var t = 0; t < n; t++)
                {
                    var w = kx.Weights[wo + t];
                    var si = srow + (start + t) * 3;
                    cr += src[si] * w;
                    cg += src[si + 1] * w;
                    cb += src[si + 2] * w;
                }

                var ti = trow + x * 3;
                tmp[ti] = cr;
                tmp[ti + 1] = cg;
                tmp[ti + 2] = cb;
            }
        }

        // vertical pass and encode
        for (var y = 0; y < dest.Height; y++)
        {
            int start = ky.Start[y] - rowLo, n = ky.Count[y], wo = y * ky.Taps;
            var drow = ((dest.Y + y) * wallWidth + dest.X) * 4;
            for (var x = 0; x < dest.Width; x++)
            {
                float cr = 0, cg = 0, cb = 0;
                for (var t = 0; t < n; t++)
                {
                    var w = ky.Weights[wo + t];
                    var ti = ((start + t) * dest.Width + x) * 3;
                    cr += tmp[ti] * w;
                    cg += tmp[ti + 1] * w;
                    cb += tmp[ti + 2] * w;
                }

                var di = drow + x * 4;
                wall[di] = Encode(cb, linear);
                wall[di + 1] = Encode(cg, linear);
                wall[di + 2] = Encode(cr, linear);
                wall[di + 3] = 255;
            }
        }
    }

    private static byte Encode(float v, bool linear)
    {
        if (!(v > 0)) return 0;   // also NaN
        if (v >= 1) return 255;
        return linear ? SrgbLut[(int)(v * SrgbLutMax + 0.5f)] : (byte)(v * 255f + 0.5f);
    }

    private static byte[] BuildSrgbLut()
    {
        var lut = new byte[SrgbLutMax + 1];
        for (var i = 0; i <= SrgbLutMax; i++)
        {
            var l = i / (double)SrgbLutMax;
            var s = l <= 0.0031308 ? 12.92 * l : 1.055 * Math.Pow(l, 1 / 2.4) - 0.055;
            lut[i] = (byte)Math.Clamp((int)Math.Round(s * 255), 0, 255);
        }

        return lut;
    }

    private static Kernel KernelFor(ref Kernel? cache, ref (int, float, float, int) key, int size, float from, float length, int outSize)
    {
        var k = (size, from, length, outSize);
        if (cache != null && key == k) return cache;
        key = k;
        cache = Kernel.Build(size, from, length, outSize);
        return cache;
    }

    /// <summary>Taps and weights per output pixel along one axis.</summary>
    internal sealed class Kernel
    {
        public int Taps;
        public int[] Start = [];
        public int[] Count = [];
        public float[] Weights = [];
        public int MinIndex, MaxIndex;

        public static Kernel Build(int size, float from, float length, int outSize)
        {
            var step = length / outSize;
            var k = new Kernel { Start = new int[outSize], Count = new int[outSize] };
            if (step > 1)
            {
                k.Taps = (int)Math.Ceiling(step) + 2;
                k.Weights = new float[outSize * k.Taps];
                for (var i = 0; i < outSize; i++)
                {
                    double a = from + i * step, b = a + step;
                    a = Math.Clamp(a, 0, size);
                    b = Math.Clamp(b, 0, size);
                    var first = Math.Min((int)Math.Floor(a), size - 1);
                    var last = Math.Max(first, Math.Min((int)Math.Ceiling(b) - 1, size - 1));
                    var n = Math.Min(last - first + 1, k.Taps);
                    double sum = 0;
                    for (var t = 0; t < n; t++)
                    {
                        var p = first + t;
                        var cover = Math.Min(b, p + 1) - Math.Max(a, p);
                        var w = Math.Max(0, cover);
                        k.Weights[i * k.Taps + t] = (float)w;
                        sum += w;
                    }

                    Normalise(k, i, n, sum);
                    k.Start[i] = first;
                    k.Count[i] = n;
                }
            }
            else
            {
                k.Taps = 2;
                k.Weights = new float[outSize * 2];
                for (var i = 0; i < outSize; i++)
                {
                    var c = from + (i + 0.5) * step - 0.5;
                    c = Math.Clamp(c, 0, size - 1);
                    var p0 = (int)Math.Floor(c);
                    var p1 = Math.Min(p0 + 1, size - 1);
                    var f = (float)(c - p0);
                    k.Start[i] = p0;
                    if (p1 == p0)
                    {
                        k.Count[i] = 1;
                        k.Weights[i * 2] = 1;
                    }
                    else
                    {
                        k.Count[i] = 2;
                        k.Weights[i * 2] = 1 - f;
                        k.Weights[i * 2 + 1] = f;
                    }
                }
            }

            k.MinIndex = int.MaxValue;
            k.MaxIndex = 0;
            for (var i = 0; i < outSize; i++)
            {
                k.MinIndex = Math.Min(k.MinIndex, k.Start[i]);
                k.MaxIndex = Math.Max(k.MaxIndex, k.Start[i] + k.Count[i] - 1);
            }

            return k;
        }

        private static void Normalise(Kernel k, int i, int n, double sum)
        {
            if (sum <= 0)
            {
                k.Weights[i * k.Taps] = 1;
                return;
            }

            for (var t = 0; t < n; t++) k.Weights[i * k.Taps + t] = (float)(k.Weights[i * k.Taps + t] / sum);
        }
    }
}
