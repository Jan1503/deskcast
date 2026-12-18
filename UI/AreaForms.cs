using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace DeskCast.UI;

/// <summary>
///     Full-screen area picker on one monitor: a dimmed still of the screen, drag a rectangle, the selection shows
///     undimmed. Shift keeps the wall's shape, Esc cancels, Enter takes the whole monitor.
/// </summary>
internal sealed class AreaPicker : Form
{
    private readonly Rectangle _monitor;
    private readonly Size _wall;
    private readonly Bitmap _shot;
    private readonly Bitmap _dim;
    private Point? _start;
    private Rectangle _sel;

    public AreaPicker(Rectangle monitor, Size wall, Rectangle current)
    {
        _monitor = monitor;
        _wall = wall;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        KeyPreview = true;
        Cursor = Cursors.Cross;
        DoubleBuffered = true;
        Bounds = monitor;

        _shot = new Bitmap(monitor.Width, monitor.Height, PixelFormat.Format32bppRgb);
        using (var g = Graphics.FromImage(_shot)) g.CopyFromScreen(monitor.Location, Point.Empty, monitor.Size);
        _dim = new Bitmap(_shot);
        using (var g = Graphics.FromImage(_dim))
        using (var b = new SolidBrush(Color.FromArgb(150, 8, 10, 14)))
            g.FillRectangle(b, 0, 0, _dim.Width, _dim.Height);

        var inside = Rectangle.Intersect(current, monitor);
        if (inside.Width > 8 && inside.Height > 8)
            _sel = inside with { X = inside.X - monitor.X, Y = inside.Y - monitor.Y };
    }

    /// <summary>The chosen area on the virtual desktop.</summary>
    public Rectangle Result { get; private set; }

    private float S => DeviceDpi / 96f;

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        Bounds = _monitor;
        Activate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
        {
            _start = e.Location;
            _sel = new Rectangle(e.Location, Size.Empty);
            Invalidate();
        }
        else if (e.Button == MouseButtons.Right) Cancel();

        base.OnMouseDown(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_start is { } s)
        {
            int dx = e.X - s.X, dy = e.Y - s.Y;
            if ((ModifierKeys & Keys.Shift) != 0 && _wall.Width > 0 && _wall.Height > 0)
            {
                var aspect = (double)_wall.Width / _wall.Height;
                var w = Math.Max(Math.Abs(dx), (int)(Math.Abs(dy) * aspect));
                var h = (int)(w / aspect);
                dx = Math.Sign(dx == 0 ? 1 : dx) * w;
                dy = Math.Sign(dy == 0 ? 1 : dy) * h;
            }

            var r = Rectangle.FromLTRB(Math.Min(s.X, s.X + dx), Math.Min(s.Y, s.Y + dy), Math.Max(s.X, s.X + dx), Math.Max(s.Y, s.Y + dy));
            _sel = Rectangle.Intersect(r, new Rectangle(Point.Empty, Size));
            Invalidate();
        }

        base.OnMouseMove(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left && _start != null)
        {
            _start = null;
            if (_sel.Width >= 16 && _sel.Height >= 8) Accept(_sel);
            else Invalidate();
        }

        base.OnMouseUp(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape) Cancel();
        if (e.KeyCode == Keys.Enter) Accept(_sel.Width >= 16 ? _sel : new Rectangle(Point.Empty, Size));
        base.OnKeyDown(e);
    }

    private void Accept(Rectangle local)
    {
        Result = local with { X = local.X + _monitor.X, Y = local.Y + _monitor.Y };
        DialogResult = DialogResult.OK;
        Close();
    }

    private void Cancel()
    {
        DialogResult = DialogResult.Cancel;
        Close();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.DrawImageUnscaled(_dim, 0, 0);
        if (_sel.Width > 0 && _sel.Height > 0)
        {
            g.DrawImage(_shot, _sel, _sel, GraphicsUnit.Pixel);
            using var pen = new Pen(Theme.Accent, Math.Max(2, 2 * S));
            g.DrawRectangle(pen, _sel);
            var label = $"{_sel.Width} × {_sel.Height}";
            var font = Theme.Font(13, DeviceDpi, FontStyle.Bold);
            var size = g.MeasureString(label, font);
            var box = new RectangleF(_sel.X, _sel.Bottom + 8 * S, size.Width + 20 * S, 28 * S);
            if (box.Bottom > Height) box.Y = _sel.Y - box.Height - 8 * S;
            Theme.Smooth(g);
            Theme.FillRound(g, Theme.Accent, box, 6 * S);
            Theme.Write(g, label, font, Color.White, box, StringAlignment.Center);
        }

        // instructions at the top
        Theme.Smooth(g);
        var hint = "Drag to select the area   ·   Shift keeps the wall's shape   ·   Enter takes the whole monitor   ·   Esc cancels";
        var hf = Theme.Font(14, DeviceDpi);
        var hs = g.MeasureString(hint, hf);
        var hb = new RectangleF((Width - hs.Width) / 2 - 20 * S, 28 * S, hs.Width + 40 * S, 40 * S);
        Theme.FillRound(g, Color.FromArgb(235, Theme.Surface), hb, 20 * S);
        Theme.Write(g, hint, hf, Theme.Text, hb, StringAlignment.Center);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _shot.Dispose();
            _dim.Dispose();
        }

        base.Dispose(disposing);
    }
}

/// <summary>
///     A thin frame around the captured area. Clicks go through it, and it is kept out of the capture, so it shows
///     on the monitor but never on the wall.
/// </summary>
internal sealed class AreaFrame : Form
{
    private static readonly Color Key = Color.FromArgb(1, 2, 3);
    private Rectangle _area;
    private bool _live;

    public AreaFrame()
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        BackColor = Key;
        TransparencyKey = Key;
        DoubleBuffered = true;
    }

    private int Thick => Math.Max(2, (int)(3 * DeviceDpi / 96f));

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x20 | 0x80000 | 0x80 | 0x08000000; // transparent, layered, tool window, no activate
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Theme.ExcludeFromCapture(Handle, true);
    }

    /// <summary>Put the frame around <paramref name="area" /> (virtual desktop pixels).</summary>
    public void Place(Rectangle area, bool live)
    {
        if (area == _area && live == _live && Visible) return;
        _area = area;
        _live = live;
        var t = Thick;
        Bounds = Rectangle.Inflate(area, t, t);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Key);
        var t = Thick;
        using var b = new SolidBrush(_live ? Theme.Live : Theme.Accent);
        g.FillRectangle(b, 0, 0, Width, t);
        g.FillRectangle(b, 0, Height - t, Width, t);
        g.FillRectangle(b, 0, 0, t, Height);
        g.FillRectangle(b, Width - t, 0, t, Height);
    }
}
