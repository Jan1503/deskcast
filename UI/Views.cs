using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using DeskCast.Streaming;

namespace DeskCast.UI;

/// <summary>The panels of the wall, one row each.</summary>
internal sealed class PanelList : Ctl
{
    private int _hover = -1;
    private int _selected = -1;

    public PanelList()
    {
        TabStop = true;
    }

    public IReadOnlyList<WallPanel> Panels { get; private set; } = [];
    public Func<WallPanel, PanelStat?>? StatFor { get; set; }
    public bool Locked { get; set; }
    public event EventHandler? SelectionChanged;
    public event EventHandler<int>? RemoveClicked;

    public int Selected
    {
        get => _selected;
        set
        {
            value = Math.Clamp(value, -1, Panels.Count - 1);
            if (value == _selected) return;
            _selected = value;
            Invalidate();
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public void SetPanels(IReadOnlyList<WallPanel> panels)
    {
        Panels = panels;
        if (_selected >= panels.Count) _selected = panels.Count - 1;
        Invalidate();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private float RowH => 46 * S;
    private RectangleF Row(int i) => new(0, i * (RowH + 4 * S), Width - 1, RowH);
    private RectangleF RemoveBox(int i)
    {
        var r = Row(i);
        return new RectangleF(r.Right - 34 * S, r.Y + (r.Height - 26 * S) / 2, 26 * S, 26 * S);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Theme.Smooth(g);
        g.Clear(Canvas);
        if (Panels.Count == 0)
        {
            var r = new RectangleF(0, 0, Width - 1, Math.Min(Height - 1, 72 * S));
            using (var pen = new Pen(Theme.Border, 1.2f * S) { DashStyle = DashStyle.Dash })
            using (var path = Theme.Round(r, 10 * S))
                g.DrawPath(pen, path);
            Theme.Write(g, "No panels yet. Link verpixeld, scan the network or add one by address.",
                Theme.Font(12.5f, DeviceDpi), Theme.Muted, RectangleF.Inflate(r, -14 * S, 0), StringAlignment.Center);
            return;
        }

        for (var i = 0; i < Panels.Count; i++)
        {
            var p = Panels[i];
            var r = Row(i);
            var bg = i == _selected ? Theme.RaisedHover : i == _hover ? Theme.Mix(Theme.Raised, Theme.RaisedHover, 0.5f) : Theme.Raised;
            Theme.FillRound(g, bg, r, 8 * S);
            if (i == _selected && Focused) Theme.DrawRound(g, Theme.Mix(Theme.Accent, Theme.Surface, 0.4f), r, 8 * S);

            var stat = StatFor?.Invoke(p);
            var dot = !p.Enabled ? Theme.Faint
                : stat == null ? Theme.Faint
                : stat.Error != null ? Theme.Danger
                : stat.Acked || stat.Fps > 0 || stat.Frames > 0 ? Theme.Live : Theme.Warn;
            using (var b = new SolidBrush(dot)) g.FillEllipse(b, r.X + 14 * S, r.Y + r.Height / 2 - 4 * S, 8 * S, 8 * S);

            var textX = r.X + 32 * S;
            var textW = r.Width - textX - 44 * S;
            var title = p.Label + (p.Rgb ? "  ·  RGB receiver" : "");
            Theme.Write(g, title, Theme.Font(13.5f, DeviceDpi, FontStyle.Bold), p.Enabled ? Theme.Text : Theme.Faint,
                new RectangleF(textX, r.Y + 5 * S, textW, r.Height / 2 - 3 * S));
            var sub = $"{p.Host}:{p.Port}  ·  {p.PixelWidth} × {p.PixelHeight}  ·  at {p.X}, {p.Y}";
            if (stat?.Error is { } err) sub = err;
            else if (stat != null && stat.Fps > 0)
                sub = $"{stat.Fps:0} fps  ·  {stat.Mbps:0.0} Mbit/s" + (stat.AckMs is { } a ? $"  ·  ack {a:0.0} ms" : "");
            Theme.Write(g, sub, Theme.Font(12, DeviceDpi), stat?.Error != null ? Theme.Danger : Theme.Muted,
                new RectangleF(textX, r.Y + r.Height / 2, textW, r.Height / 2 - 5 * S));

            if (!Locked && (i == _hover || i == _selected))
            {
                var x = RemoveBox(i);
                if (x.Contains(PointToClient(MousePosition))) Theme.FillRound(g, Theme.Back, x, 6 * S);
                Theme.Write(g, "", Theme.Icons(11, DeviceDpi), Theme.Muted, x, StringAlignment.Center);
            }
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var i = Hit(e.Location);
        if (i != _hover) _hover = i;
        Invalidate();
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hover = -1;
        base.OnMouseLeave(e);
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        var i = Hit(e.Location);
        Focus();
        if (i >= 0 && !Locked && RemoveBox(i).Contains(e.Location))
        {
            RemoveClicked?.Invoke(this, i);
            return;
        }

        Selected = i;
        base.OnMouseClick(e);
    }

    private int Hit(Point p)
    {
        for (var i = 0; i < Panels.Count; i++)
            if (Row(i).Contains(p))
                return i;
        return -1;
    }

    protected override bool IsInputKey(Keys keyData) => keyData is Keys.Up or Keys.Down || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Up) Selected = Math.Max(0, Selected - 1);
        if (e.KeyCode == Keys.Down) Selected = Math.Min(Panels.Count - 1, Selected + 1);
        if (e.KeyCode == Keys.Delete && Selected >= 0 && !Locked) RemoveClicked?.Invoke(this, Selected);
        base.OnKeyDown(e);
    }

    public int PreferredRowsHeight(int rows) => (int)(Math.Max(1, rows) * (RowH + 4 * S));
}

/// <summary>
///     What the wall shows: the streamed picture scaled up pixel-exact, with a faint LED grid when there is room,
///     and the panel outlines. While stopped it shows the layout.
/// </summary>
internal sealed class WallPreview : Ctl
{
    private Bitmap? _frame;
    private Size _wall = new(256, 128);
    private TextureBrush? _grid;
    private int _gridCell;

    public IReadOnlyList<WallPanel> Panels { get; set; } = [];
    public bool Live { get; set; }
    public string Idle { get; set; } = "";

    public WallPreview()
    {
        BackColor = Theme.Surface;
    }

    /// <summary>Take a new BGRA picture of the wall.</summary>
    public void SetFrame(byte[] bgra, Size size)
    {
        if (_frame == null || _frame.Size != size)
        {
            _frame?.Dispose();
            _frame = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppRgb);
        }

        var data = _frame.LockBits(new Rectangle(Point.Empty, size), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
        try
        {
            for (var y = 0; y < size.Height; y++)
                Marshal.Copy(bgra, y * size.Width * 4, data.Scan0 + y * data.Stride, size.Width * 4);
        }
        finally
        {
            _frame.UnlockBits(data);
        }

        _wall = size;
        Invalidate();
    }

    public void SetWallSize(Size wall)
    {
        _wall = wall;
        Invalidate();
    }

    public void Clear()
    {
        _frame?.Dispose();
        _frame = null;
        Invalidate();
    }

    private RectangleF Screen(out float scale)
    {
        var pad = 2 * S;
        var avail = new SizeF(Width - 2 * pad, Height - 2 * pad);
        scale = Math.Min(avail.Width / _wall.Width, avail.Height / _wall.Height);
        if (scale >= 2) scale = (float)Math.Floor(scale);
        var w = _wall.Width * scale;
        var h = _wall.Height * scale;
        return new RectangleF((float)Math.Round((Width - w) / 2), (float)Math.Round((Height - h) / 2), w, h);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Canvas);
        var screen = Screen(out var scale);
        Theme.Smooth(g);
        Theme.FillRound(g, Color.FromArgb(6, 7, 9), RectangleF.Inflate(screen, 1, 1), 3 * S);

        if (_frame != null && Live)
        {
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.SmoothingMode = SmoothingMode.None;
            g.DrawImage(_frame, screen);
            var cell = (int)scale;
            if (cell >= 4 && Math.Abs(scale - cell) < 0.01f)
            {
                EnsureGrid(cell);
                _grid!.ResetTransform();
                _grid.TranslateTransform(screen.X, screen.Y);
                g.FillRectangle(_grid, screen);
            }
        }

        // panel outlines and names
        Theme.Smooth(g);
        using var pen = new Pen(Color.FromArgb(Live ? 70 : 120, 255, 255, 255), 1) { DashStyle = Live ? DashStyle.Dot : DashStyle.Solid };
        foreach (var p in Panels.Where(p => p.Enabled))
        {
            var r = new RectangleF(screen.X + p.X * scale, screen.Y + p.Y * scale, p.PixelWidth * scale, p.PixelHeight * scale);
            if (!Live) Theme.FillRound(g, Theme.Raised, RectangleF.Inflate(r, -2 * S, -2 * S), 4 * S);
            g.DrawRectangle(pen, r.X, r.Y, r.Width - 1, r.Height - 1);
            if (!Live)
            {
                Theme.Write(g, p.Label, Theme.Font(13, DeviceDpi, FontStyle.Bold), Theme.Text,
                    new RectangleF(r.X, r.Y + r.Height / 2 - 20 * S, r.Width, 20 * S), StringAlignment.Center);
                Theme.Write(g, $"{p.PixelWidth} × {p.PixelHeight}", Theme.Font(12, DeviceDpi), Theme.Muted,
                    new RectangleF(r.X, r.Y + r.Height / 2, r.Width, 20 * S), StringAlignment.Center);
            }
        }

        if (!Live && Idle.Length > 0)
        {
            var band = new RectangleF(screen.X, Math.Min(screen.Bottom + 8 * S, Height - 26 * S), screen.Width, 22 * S);
            Theme.Write(g, Idle, Theme.Font(12.5f, DeviceDpi), Theme.Muted, band, StringAlignment.Center);
        }
    }

    private void EnsureGrid(int cell)
    {
        if (_grid != null && _gridCell == cell) return;
        _grid?.Dispose();
        _gridCell = cell;
        using var tile = new Bitmap(cell, cell, PixelFormat.Format32bppArgb);
        var line = Color.FromArgb(cell >= 6 ? 150 : 110, 0, 0, 0);
        for (var i = 0; i < cell; i++)
        {
            tile.SetPixel(i, cell - 1, line);
            tile.SetPixel(cell - 1, i, line);
        }

        _grid = new TextureBrush(tile, WrapMode.Tile);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _frame?.Dispose();
            _grid?.Dispose();
        }

        base.Dispose(disposing);
    }
}

/// <summary>A row of figures under the preview.</summary>
internal sealed class StatStrip : Ctl
{
    private (string Label, string Value, Color? Tint)[] _cells = [];

    public void Set(params (string Label, string Value, Color? Tint)[] cells)
    {
        _cells = cells;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Theme.Smooth(g);
        g.Clear(Canvas);
        if (_cells.Length == 0) return;
        var gap = 8 * S;
        var w = (Width - gap * (_cells.Length - 1)) / _cells.Length;
        for (var i = 0; i < _cells.Length; i++)
        {
            var r = new RectangleF(i * (w + gap), 0, w, Height - 1);
            Theme.FillRound(g, Theme.Back, r, 8 * S);
            var (label, value, tint) = _cells[i];
            Theme.Write(g, label, Theme.Font(11.5f, DeviceDpi), Theme.Faint, new RectangleF(r.X + 12 * S, r.Y + 6 * S, r.Width - 16 * S, 16 * S));
            Theme.Write(g, value, Theme.Font(17, DeviceDpi, FontStyle.Bold, display: true), tint ?? Theme.Text,
                new RectangleF(r.X + 12 * S, r.Y + 22 * S, r.Width - 16 * S, r.Height - 26 * S));
        }
    }
}

/// <summary>The bar at the top: name, status and the start button.</summary>
internal sealed class TopBar : Ctl
{
    public readonly Btn Start = new("Start streaming", BtnKind.Primary, "") { FontPx = 14 };
    private string _status = "Ready";
    private Color _statusColor = Theme.Faint;
    private readonly Icon _icon = Theme.AppIcon();

    public TopBar()
    {
        BackColor = Theme.Back;
        Controls.Add(Start);
    }

    public void SetStatus(string text, Color color)
    {
        if (_status == text && _statusColor == color) return;
        _status = text;
        _statusColor = color;
        Invalidate();
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        var bw = (int)(190 * S);
        var bh = (int)(40 * S);
        Start.SetBounds(Width - bw - (int)(20 * S), (Height - bh) / 2, bw, bh);
        base.OnLayout(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Theme.Smooth(g);
        g.Clear(BackColor);
        var x = 20 * S;
        var size = (int)(34 * S);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        using (var bmp = _icon.ToBitmap()) g.DrawImage(bmp, x, (Height - size) / 2f, size, size);
        x += size + 12 * S;
        Theme.Write(g, "DeskCast", Theme.Font(21, DeviceDpi, FontStyle.Bold, display: true), Theme.Text,
            new RectangleF(x, 0, 200 * S, Height * 0.58f), StringAlignment.Near, StringAlignment.Far);
        Theme.Write(g, "Your desktop on the LED wall", Theme.Font(12.5f, DeviceDpi), Theme.Muted,
            new RectangleF(x, Height * 0.58f, 260 * S, Height * 0.42f), StringAlignment.Near, StringAlignment.Near);

        // status pill, left of the button
        var font = Theme.Font(13, DeviceDpi, FontStyle.Bold);
        var tw = g.MeasureString(_status, font).Width;
        var pw = tw + 40 * S;
        var ph = 32 * S;
        var pill = new RectangleF(Start.Left - pw - 16 * S, (Height - ph) / 2, pw, ph);
        Theme.FillRound(g, Theme.Mix(Theme.Back, _statusColor, 0.14f), pill, ph / 2);
        using (var b = new SolidBrush(_statusColor)) g.FillEllipse(b, pill.X + 14 * S, pill.Y + ph / 2 - 4 * S, 8 * S, 8 * S);
        Theme.Write(g, _status, font, Theme.Mix(_statusColor, Color.White, 0.35f), new RectangleF(pill.X + 28 * S, pill.Y, tw + 8 * S, ph));
    }
}
