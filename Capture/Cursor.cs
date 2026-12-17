using Vortice.DXGI;

namespace DeskCast.Capture;

/// <summary>
///     A mouse pointer picture: straight-alpha BGRA plus an "invert" mask for the parts that flip the screen
///     colour (the text I-beam does that). Desktop Duplication leaves the pointer out of the picture, so DeskCast
///     keeps its shape and paints it in itself.
/// </summary>
public sealed class CursorImage
{
    public int Width { get; init; }
    public int Height { get; init; }
    public int HotX { get; init; }
    public int HotY { get; init; }

    /// <summary>B, G, R, A per pixel, straight alpha.</summary>
    public byte[] Bgra { get; init; } = [];

    /// <summary>255 where the pointer inverts what is under it.</summary>
    public byte[] Invert { get; init; } = [];

    /// <summary>Converts the shape Desktop Duplication hands over.</summary>
    public static CursorImage? FromShape(byte[] buf, OutduplPointerShapeInfo info)
    {
        int w = (int)info.Width, pitch = (int)info.Pitch;
        var type = (PointerShapeType)info.Type;
        var h = type == PointerShapeType.Monochrome ? (int)info.Height / 2 : (int)info.Height;
        if (w <= 0 || h <= 0 || w > 512 || h > 512) return null;

        var bgra = new byte[w * h * 4];
        var inv = new byte[w * h];
        for (var y = 0; y < h; y++)
        for (var x = 0; x < w; x++)
        {
            var o = y * w + x;
            switch (type)
            {
                case PointerShapeType.Monochrome:
                {
                    var bit = 0x80 >> (x & 7);
                    var and = (buf[y * pitch + x / 8] & bit) != 0;
                    var xor = (buf[(y + h) * pitch + x / 8] & bit) != 0;
                    if (!and)
                        Set(bgra, o, xor ? (byte)255 : (byte)0, 255);
                    else if (xor) inv[o] = 255;
                    break;
                }
                case PointerShapeType.Color:
                {
                    var s = y * pitch + x * 4;
                    bgra[o * 4] = buf[s];
                    bgra[o * 4 + 1] = buf[s + 1];
                    bgra[o * 4 + 2] = buf[s + 2];
                    bgra[o * 4 + 3] = buf[s + 3];
                    break;
                }
                default: // masked colour: alpha 0 = this colour, 0xFF = XOR with the screen
                {
                    var s = y * pitch + x * 4;
                    var rgb = buf[s] | buf[s + 1] << 8 | buf[s + 2] << 16;
                    if (buf[s + 3] == 0)
                    {
                        bgra[o * 4] = buf[s];
                        bgra[o * 4 + 1] = buf[s + 1];
                        bgra[o * 4 + 2] = buf[s + 2];
                        bgra[o * 4 + 3] = 255;
                    }
                    else if (rgb != 0) inv[o] = 255;

                    break;
                }
            }
        }

        return new CursorImage
        {
            Width = w, Height = h, Bgra = bgra, Invert = inv,
            HotX = Math.Clamp(info.HotSpot.X, 0, w - 1), HotY = Math.Clamp(info.HotSpot.Y, 0, h - 1)
        };
    }

    private static void Set(byte[] bgra, int o, byte grey, byte a)
    {
        bgra[o * 4] = bgra[o * 4 + 1] = bgra[o * 4 + 2] = grey;
        bgra[o * 4 + 3] = a;
    }

    /// <summary>The classic arrow, for the moment before Windows has sent the real shape.</summary>
    public static CursorImage Arrow { get; } = BuildArrow();

    private static CursorImage BuildArrow()
    {
        string[] rows =
        [
            "B...........",
            "BB..........",
            "BWB.........",
            "BWWB........",
            "BWWWB.......",
            "BWWWWB......",
            "BWWWWWB.....",
            "BWWWWWWB....",
            "BWWWWWWWB...",
            "BWWWWWWWWB..",
            "BWWWWWWWWWB.",
            "BWWWWWWBBBBB",
            "BWWWBWWB....",
            "BWWBBWWB....",
            "BWB..BWWB...",
            "BB...BWWB...",
            "B.....BWWB..",
            "......BWWB..",
            ".......BB..."
        ];
        // a 32-pixel box like the real ones, so the size setting means the same for both
        const int box = 32;
        var bgra = new byte[box * box * 4];
        for (var y = 0; y < rows.Length; y++)
        for (var x = 0; x < rows[y].Length; x++)
        {
            var c = rows[y][x];
            if (c == '.') continue;
            Set(bgra, y * box + x, c == 'W' ? (byte)255 : (byte)0, 255);
        }

        return new CursorImage { Width = box, Height = box, Bgra = bgra, Invert = new byte[box * box] };
    }
}

/// <summary>Paints a <see cref="CursorImage"/> onto a BGRA wall picture at any size, smoothed.</summary>
public static class CursorPainter
{
    private const int Samples = 4;

    /// <summary>
    ///     Paint <paramref name="cursor"/> with its hot spot at <paramref name="hot"/> (wall pixels), scaled so its
    ///     box is <paramref name="boxPx"/> wall pixels tall.
    /// </summary>
    public static void Paint(byte[] wall, int wallW, int wallH, CursorImage cursor, PointF hot, float boxPx, Rectangle clip)
    {
        if (boxPx <= 0) return;
        var k = boxPx / Math.Max(cursor.Width, cursor.Height);
        var ox = hot.X - cursor.HotX * k;
        var oy = hot.Y - cursor.HotY * k;
        clip = Rectangle.Intersect(clip, new Rectangle(0, 0, wallW, wallH));
        var x0 = Math.Max(clip.Left, (int)Math.Floor(ox));
        var y0 = Math.Max(clip.Top, (int)Math.Floor(oy));
        var x1 = Math.Min(clip.Right, (int)Math.Ceiling(ox + cursor.Width * k));
        var y1 = Math.Min(clip.Bottom, (int)Math.Ceiling(oy + cursor.Height * k));
        const float n2 = Samples * Samples;

        for (var y = y0; y < y1; y++)
        for (var x = x0; x < x1; x++)
        {
            float pb = 0, pg = 0, pr = 0, pa = 0, pi = 0;
            for (var sy = 0; sy < Samples; sy++)
            {
                var cy = (int)Math.Floor((y + (sy + 0.5f) / Samples - oy) / k);
                if ((uint)cy >= (uint)cursor.Height) continue;
                for (var sx = 0; sx < Samples; sx++)
                {
                    var cx = (int)Math.Floor((x + (sx + 0.5f) / Samples - ox) / k);
                    if ((uint)cx >= (uint)cursor.Width) continue;
                    var o = cy * cursor.Width + cx;
                    if (cursor.Invert[o] != 0)
                    {
                        pi += 1;
                        continue;
                    }

                    var a = cursor.Bgra[o * 4 + 3] / 255f;
                    if (a <= 0) continue;
                    pb += cursor.Bgra[o * 4] * a;
                    pg += cursor.Bgra[o * 4 + 1] * a;
                    pr += cursor.Bgra[o * 4 + 2] * a;
                    pa += a;
                }
            }

            if (pa <= 0 && pi <= 0) continue;
            pb /= n2;
            pg /= n2;
            pr /= n2;
            pa /= n2;
            pi /= n2;
            var keep = Math.Max(0, 1 - pa - pi);
            var d = (y * wallW + x) * 4;
            wall[d] = Mix(wall[d], pb, keep, pi);
            wall[d + 1] = Mix(wall[d + 1], pg, keep, pi);
            wall[d + 2] = Mix(wall[d + 2], pr, keep, pi);
        }
    }

    private static byte Mix(byte under, float over, float keep, float invert)
    {
        var v = over + under * keep + (255 - under) * invert;
        return (byte)Math.Clamp((int)(v + 0.5f), 0, 255);
    }
}
