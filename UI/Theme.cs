using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace DeskCast.UI;

/// <summary>Colours, fonts and drawing helpers for the dark UI. Sizes are in DIPs and scaled by the caller.</summary>
internal static class Theme
{
    public static readonly Color Back = Color.FromArgb(15, 17, 21);
    public static readonly Color Surface = Color.FromArgb(24, 27, 33);
    public static readonly Color Raised = Color.FromArgb(34, 38, 46);
    public static readonly Color RaisedHover = Color.FromArgb(44, 49, 59);
    public static readonly Color Border = Color.FromArgb(46, 51, 61);
    public static readonly Color Text = Color.FromArgb(232, 234, 238);
    public static readonly Color Muted = Color.FromArgb(150, 157, 170);
    public static readonly Color Faint = Color.FromArgb(98, 105, 118);
    public static readonly Color Accent = Color.FromArgb(77, 141, 255);
    public static readonly Color AccentHover = Color.FromArgb(103, 160, 255);
    public static readonly Color Live = Color.FromArgb(34, 197, 94);
    public static readonly Color Warn = Color.FromArgb(245, 166, 35);
    public static readonly Color Danger = Color.FromArgb(239, 83, 80);
    public static readonly Color DangerHover = Color.FromArgb(246, 112, 109);

    private static readonly Dictionary<(float, FontStyle, bool), Font> Fonts = new();

    private static readonly string Family = PickFamily("Segoe UI Variable Text", "Segoe UI");
    private static readonly string DisplayFamily = PickFamily("Segoe UI Variable Display", "Segoe UI");
    public static readonly string IconFamily = PickFamily("Segoe Fluent Icons", "Segoe MDL2 Assets");

    private static string PickFamily(params string[] names)
    {
        using var all = new System.Drawing.Text.InstalledFontCollection();
        foreach (var n in names)
            if (all.Families.Any(f => f.Name == n))
                return n;
        return names[^1];
    }

    /// <summary>A font <paramref name="px" /> DIP tall at this <paramref name="dpi" />.</summary>
    public static Font Font(float px, int dpi, FontStyle style = FontStyle.Regular, bool display = false)
    {
        var size = px * dpi / 96f;
        var key = (size, style, display);
        if (!Fonts.TryGetValue(key, out var f))
            Fonts[key] = f = new Font(display ? DisplayFamily : Family, size, style, GraphicsUnit.Pixel);
        return f;
    }

    public static Font Icons(float px, int dpi)
    {
        var size = px * dpi / 96f;
        var key = (size, FontStyle.Regular, true);
        var k2 = (size + 10000f, key.Item2, key.Item3);
        if (!Fonts.TryGetValue(k2, out var f)) Fonts[k2] = f = new Font(IconFamily, size, FontStyle.Regular, GraphicsUnit.Pixel);
        return f;
    }

    public static GraphicsPath Round(RectangleF r, float radius)
    {
        var p = new GraphicsPath();
        var d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        if (d <= 0.5f)
        {
            p.AddRectangle(r);
            return p;
        }

        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    public static void FillRound(Graphics g, Color c, RectangleF r, float radius)
    {
        using var path = Round(r, radius);
        using var b = new SolidBrush(c);
        g.FillPath(b, path);
    }

    public static void DrawRound(Graphics g, Color c, RectangleF r, float radius, float width = 1)
    {
        using var path = Round(r, radius);
        using var pen = new Pen(c, width);
        g.DrawPath(pen, path);
    }

    public static void Smooth(Graphics g)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
    }

    public static void Write(Graphics g, string text, Font font, Color color, RectangleF r,
        StringAlignment h = StringAlignment.Near, StringAlignment v = StringAlignment.Center)
    {
        using var sf = new StringFormat(StringFormatFlags.NoWrap) { Alignment = h, LineAlignment = v, Trimming = StringTrimming.EllipsisCharacter };
        using var b = new SolidBrush(color);
        g.DrawString(text, font, b, r, sf);
    }

    public static Color Mix(Color a, Color b, float t) => Color.FromArgb(
        (int)(a.A + (b.A - a.A) * t), (int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));

    // ---- window chrome ----

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    /// <summary>Dark title bar in the app's colour (Windows 11; dark only on Windows 10).</summary>
    public static void DarkTitleBar(IntPtr hwnd)
    {
        var on = 1;
        DwmSetWindowAttribute(hwnd, 20, ref on, sizeof(int));
        var caption = Back.R | Back.G << 8 | Back.B << 16;
        DwmSetWindowAttribute(hwnd, 35, ref caption, sizeof(int));
        var border = Back.R | Back.G << 8 | Back.B << 16;
        DwmSetWindowAttribute(hwnd, 34, ref border, sizeof(int));
    }

    [DllImport("user32.dll")]
    private static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);

    /// <summary>Keep a window out of screen captures (Windows 10 2004+); it stays visible on the monitor.</summary>
    public static void ExcludeFromCapture(IntPtr hwnd, bool exclude) => SetWindowDisplayAffinity(hwnd, exclude ? 0x11u : 0u);

    /// <summary>The app icon: a small LED wall.</summary>
    public static Icon AppIcon()
    {
        using var bmp = new Bitmap(64, 64);
        using (var g = Graphics.FromImage(bmp))
        {
            Smooth(g);
            g.Clear(Color.Transparent);
            FillRound(g, Color.FromArgb(28, 32, 40), new RectangleF(2, 10, 60, 44), 9);
            Color[] cols = [Accent, Live, Color.FromArgb(168, 85, 247), Warn];
            for (var y = 0; y < 4; y++)
            for (var x = 0; x < 6; x++)
            {
                var c = (x + y) % 3 == 0 ? cols[(x + y) % 4] : Color.FromArgb(70, 80, 98);
                using var b = new SolidBrush(c);
                g.FillEllipse(b, 9 + x * 8.2f, 17 + y * 8.2f, 6, 6);
            }
        }

        return Icon.FromHandle(bmp.GetHicon());
    }
}
