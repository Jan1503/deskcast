using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace DeskCast.UI;

/// <summary>Base for the owner-drawn controls: double buffered, DPI-aware, tracks hover.</summary>
internal abstract class Ctl : Control
{
    protected Ctl()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Theme.Surface;
        ForeColor = Theme.Text;
    }

    protected float S => DeviceDpi / 96f;

    /// <summary>What is behind the control: the card's surface inside a card, else the parent's colour.</summary>
    protected Color Canvas => Parent is Card ? Theme.Surface : Parent?.BackColor ?? Theme.Surface;

    protected bool Hover { get; private set; }
    protected bool Pressed { get; private set; }

    protected override void OnMouseEnter(EventArgs e)
    {
        Hover = true;
        Invalidate();
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        Hover = false;
        Pressed = false;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left) Pressed = true;
        Invalidate();
        base.OnMouseDown(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        Pressed = false;
        Invalidate();
        base.OnMouseUp(e);
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        Invalidate();
        base.OnEnabledChanged(e);
    }

    protected override void OnGotFocus(EventArgs e)
    {
        Invalidate();
        base.OnGotFocus(e);
    }

    protected override void OnLostFocus(EventArgs e)
    {
        Invalidate();
        base.OnLostFocus(e);
    }

    protected void FocusRing(Graphics g, RectangleF r, float radius)
    {
        if (Focused && ShowFocusCues) Theme.DrawRound(g, Theme.Mix(Theme.Accent, Theme.Surface, 0.25f), RectangleF.Inflate(r, -1, -1), radius, 1.5f * S);
    }
}

/// <summary>A rounded section with a title.</summary>
internal sealed class Card : Panel
{
    public Card(string title)
    {
        Title = title;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Back;
        Padding = Padding.Empty;
    }

    public string Title { get; set; }
    public string Hint { get; set; } = "";

    private float S => DeviceDpi / 96f;

    /// <summary>Top of the content area, below the title.</summary>
    public int ContentTop => (int)(46 * S);

    public int Inset => (int)(18 * S);

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Theme.Smooth(g);
        var r = new RectangleF(0.5f, 0.5f, Width - 1, Height - 1);
        Theme.FillRound(g, Theme.Surface, r, 12 * S);
        Theme.DrawRound(g, Theme.Border, r, 12 * S);
        var head = new RectangleF(Inset, 12 * S, Width - 2 * Inset, 24 * S);
        Theme.Write(g, Title.ToUpperInvariant(), Theme.Font(11.5f, DeviceDpi, FontStyle.Bold), Theme.Muted, head);
        if (Hint.Length > 0) Theme.Write(g, Hint, Theme.Font(12, DeviceDpi), Theme.Faint, head, StringAlignment.Far);
    }
}

internal enum BtnKind
{
    Secondary,
    Primary,
    Danger,
    Ghost
}

internal sealed class Btn : Ctl
{
    private BtnKind _kind;
    private string _icon = "";

    public Btn(string text, BtnKind kind = BtnKind.Secondary, string icon = "")
    {
        Text = text;
        _kind = kind;
        _icon = icon;
        Cursor = Cursors.Hand;
        TabStop = true;
    }

    public BtnKind Kind
    {
        get => _kind;
        set
        {
            _kind = value;
            Invalidate();
        }
    }

    public string Icon
    {
        get => _icon;
        set
        {
            _icon = value;
            Invalidate();
        }
    }

    public float FontPx { get; set; } = 13.5f;

    protected override void OnTextChanged(EventArgs e)
    {
        Invalidate();
        base.OnTextChanged(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Theme.Smooth(g);
        g.Clear(Canvas);
        var (bg, fg) = _kind switch
        {
            BtnKind.Primary => (Hover ? Theme.AccentHover : Theme.Accent, Color.White),
            BtnKind.Danger => (Hover ? Theme.DangerHover : Theme.Danger, Color.White),
            BtnKind.Ghost => (Hover ? Theme.Raised : Color.Transparent, Theme.Text),
            _ => (Hover ? Theme.RaisedHover : Theme.Raised, Theme.Text)
        };
        if (Pressed) bg = Theme.Mix(bg, Color.Black, 0.15f);
        if (!Enabled)
        {
            bg = _kind == BtnKind.Ghost ? Color.Transparent : Theme.Mix(bg, Theme.Surface, 0.6f);
            fg = Theme.Faint;
        }

        var r = new RectangleF(0, 0, Width - 1, Height - 1);
        if (bg.A > 0) Theme.FillRound(g, bg, r, 8 * S);
        FocusRing(g, r, 8 * S);

        var font = Theme.Font(FontPx, DeviceDpi, _kind is BtnKind.Primary or BtnKind.Danger ? FontStyle.Bold : FontStyle.Regular);
        if (_icon.Length == 0)
        {
            Theme.Write(g, Text, font, fg, r, StringAlignment.Center);
            return;
        }

        var iconFont = Theme.Icons(FontPx + 1, DeviceDpi);
        var tw = Text.Length > 0 ? g.MeasureString(Text, font).Width : 0;
        var iw = 16 * S;
        var gap = Text.Length > 0 ? 6 * S : 0;
        var x = (Width - (iw + gap + tw)) / 2;
        Theme.Write(g, _icon, iconFont, fg, new RectangleF(x, 0, iw, Height), StringAlignment.Center);
        if (Text.Length > 0) Theme.Write(g, Text, font, fg, new RectangleF(x + iw + gap - 2 * S, 0, tw + 4 * S, Height));
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode is Keys.Enter or Keys.Space) OnClick(EventArgs.Empty);
        base.OnKeyDown(e);
    }
}

/// <summary>A row of mutually exclusive options.</summary>
internal sealed class Segmented : Ctl
{
    private int _selected;
    private int _hoverIndex = -1;

    public Segmented(params string[] items)
    {
        Items = items;
        Cursor = Cursors.Hand;
        TabStop = true;
    }

    public string[] Items { get; }
    public event EventHandler? Changed;

    public int Selected
    {
        get => _selected;
        set
        {
            value = Math.Clamp(value, 0, Items.Length - 1);
            if (_selected == value) return;
            _selected = value;
            Invalidate();
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private RectangleF Cell(int i)
    {
        var pad = 3 * S;
        var w = (Width - 2 * pad) / Items.Length;
        return new RectangleF(pad + i * w, pad, w, Height - 2 * pad);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Theme.Smooth(g);
        g.Clear(Canvas);
        var r = new RectangleF(0, 0, Width - 1, Height - 1);
        Theme.FillRound(g, Theme.Back, r, 8 * S);
        Theme.DrawRound(g, Theme.Border, r, 8 * S);
        FocusRing(g, r, 8 * S);
        for (var i = 0; i < Items.Length; i++)
        {
            var c = Cell(i);
            var on = i == _selected;
            if (on) Theme.FillRound(g, Enabled ? Theme.Raised : Theme.Surface, c, 6 * S);
            else if (i == _hoverIndex && Enabled) Theme.FillRound(g, Theme.Mix(Theme.Back, Theme.Raised, 0.5f), c, 6 * S);
            var fg = !Enabled ? Theme.Faint : on ? Theme.Text : Theme.Muted;
            Theme.Write(g, Items[i], Theme.Font(13, DeviceDpi, on ? FontStyle.Bold : FontStyle.Regular), fg, c, StringAlignment.Center);
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var i = Hit(e.Location);
        if (i != _hoverIndex)
        {
            _hoverIndex = i;
            Invalidate();
        }

        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hoverIndex = -1;
        base.OnMouseLeave(e);
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        var i = Hit(e.Location);
        if (i >= 0) Selected = i;
        base.OnMouseClick(e);
    }

    private int Hit(Point p)
    {
        for (var i = 0; i < Items.Length; i++)
            if (Cell(i).Contains(p))
                return i;
        return -1;
    }

    protected override bool IsInputKey(Keys keyData) => keyData is Keys.Left or Keys.Right || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Left) Selected--;
        if (e.KeyCode == Keys.Right) Selected++;
        base.OnKeyDown(e);
    }
}

/// <summary>A label with an on/off switch at the right.</summary>
internal sealed class Toggle : Ctl
{
    private bool _on;

    public Toggle(string text, string hint = "")
    {
        Text = text;
        Hint = hint;
        Cursor = Cursors.Hand;
        TabStop = true;
    }

    public string Hint { get; set; }
    public event EventHandler? Changed;

    public bool Checked
    {
        get => _on;
        set
        {
            if (_on == value) return;
            _on = value;
            Invalidate();
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Theme.Smooth(g);
        g.Clear(Canvas);
        float sw = 38 * S, sh = 22 * S;
        var track = new RectangleF(Width - sw - 1, (Height - sh) / 2, sw, sh);
        var on = _on && Enabled;
        Theme.FillRound(g, on ? Theme.Accent : Hover && Enabled ? Theme.RaisedHover : Theme.Raised, track, sh / 2);
        if (!on) Theme.DrawRound(g, Theme.Border, track, sh / 2);
        var d = sh - 6 * S;
        var kx = _on ? track.Right - d - 3 * S : track.X + 3 * S;
        using (var b = new SolidBrush(Enabled ? Color.White : Theme.Faint)) g.FillEllipse(b, kx, track.Y + 3 * S, d, d);
        FocusRing(g, track, sh / 2);

        var textArea = new RectangleF(0, 0, track.X - 10 * S, Height);
        if (Hint.Length == 0)
        {
            Theme.Write(g, Text, Theme.Font(13.5f, DeviceDpi), Enabled ? Theme.Text : Theme.Faint, textArea);
            return;
        }

        Theme.Write(g, Text, Theme.Font(13.5f, DeviceDpi), Enabled ? Theme.Text : Theme.Faint,
            new RectangleF(0, 0, textArea.Width, Height * 0.55f), StringAlignment.Near, StringAlignment.Far);
        Theme.Write(g, Hint, Theme.Font(11.5f, DeviceDpi), Theme.Faint,
            new RectangleF(0, Height * 0.55f, textArea.Width, Height * 0.45f), StringAlignment.Near, StringAlignment.Near);
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        if (Enabled) Checked = !Checked;
        base.OnMouseClick(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode is Keys.Space or Keys.Enter) Checked = !Checked;
        base.OnKeyDown(e);
    }
}

/// <summary>A labelled slider with the value at the right.</summary>
internal sealed class Slider : Ctl
{
    private double _value;
    private bool _drag;

    public Slider(string text, double min, double max, double step, Func<double, string> format)
    {
        Text = text;
        Min = min;
        Max = max;
        Step = step;
        Format = format;
        Cursor = Cursors.Hand;
        TabStop = true;
    }

    public double Min { get; }
    public double Max { get; }
    public double Step { get; }
    public Func<double, string> Format { get; }
    public event EventHandler? Changed;

    public double Value
    {
        get => _value;
        set
        {
            var v = Math.Clamp(Math.Round(value / Step) * Step, Min, Max);
            if (Math.Abs(v - _value) < Step / 1000) return;
            _value = v;
            Invalidate();
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private RectangleF Track => new(8 * S, Height - 14 * S, Width - 16 * S, 4 * S);

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Theme.Smooth(g);
        g.Clear(Canvas);
        var top = new RectangleF(0, 0, Width, Height - 24 * S);
        Theme.Write(g, Text, Theme.Font(13.5f, DeviceDpi), Enabled ? Theme.Text : Theme.Faint, top);
        Theme.Write(g, Format(_value), Theme.Font(13.5f, DeviceDpi, FontStyle.Bold), Enabled ? Theme.Text : Theme.Faint, top, StringAlignment.Far);

        var t = Track;
        var f = (float)((_value - Min) / (Max - Min));
        Theme.FillRound(g, Theme.Raised, t, t.Height / 2);
        var fill = t with { Width = t.Width * f };
        if (fill.Width > 0.5f) Theme.FillRound(g, Enabled ? Theme.Accent : Theme.Faint, fill, t.Height / 2);
        var d = (Hover || _drag ? 16 : 14) * S;
        var cx = t.X + t.Width * f;
        var knob = new RectangleF(cx - d / 2, t.Y + t.Height / 2 - d / 2, d, d);
        using (var b = new SolidBrush(Enabled ? Color.White : Theme.Faint)) g.FillEllipse(b, knob);
        if (Focused && ShowFocusCues)
            using (var p = new Pen(Theme.Accent, 2 * S))
                g.DrawEllipse(p, RectangleF.Inflate(knob, 2 * S, 2 * S));
    }

    private void SetFromX(int x)
    {
        var t = Track;
        var f = Math.Clamp((x - t.X) / t.Width, 0, 1);
        Value = Min + f * (Max - Min);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left && Enabled)
        {
            _drag = true;
            Focus();
            SetFromX(e.X);
        }

        base.OnMouseDown(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_drag) SetFromX(e.X);
        base.OnMouseMove(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        _drag = false;
        base.OnMouseUp(e);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if (Enabled && Focused) Value += Math.Sign(e.Delta) * Step;
        base.OnMouseWheel(e);
    }

    protected override bool IsInputKey(Keys keyData) => keyData is Keys.Left or Keys.Right || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Left) Value -= Step;
        if (e.KeyCode == Keys.Right) Value += Step;
        base.OnKeyDown(e);
    }
}

/// <summary>A drop-down list drawn in the app's style.</summary>
internal sealed class Choice : Ctl
{
    private int _selected = -1;
    private List<string> _items = [];

    public Choice(string placeholder = "")
    {
        Placeholder = placeholder;
        Cursor = Cursors.Hand;
        TabStop = true;
    }

    public string Placeholder { get; set; }
    public event EventHandler? Changed;

    /// <summary>Fired just before the list opens, to refresh it.</summary>
    public event EventHandler? Opening;

    public void SetItems(IEnumerable<string> items, int selected)
    {
        _items = items.ToList();
        _selected = Math.Min(selected, _items.Count - 1);
        Invalidate();
    }

    public int Selected
    {
        get => _selected;
        set
        {
            if (value == _selected || value >= _items.Count) return;
            _selected = value;
            Invalidate();
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Theme.Smooth(g);
        g.Clear(Canvas);
        var r = new RectangleF(0, 0, Width - 1, Height - 1);
        Theme.FillRound(g, Hover && Enabled ? Theme.RaisedHover : Theme.Raised, r, 8 * S);
        FocusRing(g, r, 8 * S);
        var text = _selected >= 0 ? _items[_selected] : Placeholder;
        var fg = !Enabled ? Theme.Faint : _selected >= 0 ? Theme.Text : Theme.Muted;
        Theme.Write(g, text, Theme.Font(13.5f, DeviceDpi), fg, new RectangleF(12 * S, 0, Width - 40 * S, Height));
        Theme.Write(g, "", Theme.Icons(11, DeviceDpi), Enabled ? Theme.Muted : Theme.Faint,
            new RectangleF(Width - 30 * S, 0, 20 * S, Height), StringAlignment.Center);
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left && Enabled) Open();
        base.OnMouseClick(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode is Keys.Space or Keys.Enter or Keys.F4) Open();
        base.OnKeyDown(e);
    }

    private void Open()
    {
        Opening?.Invoke(this, EventArgs.Empty);
        var menu = new DarkMenu { MinimumSize = new Size(Width, 0) };
        if (_items.Count == 0) menu.Items.Add(new ToolStripMenuItem("(nothing to choose)") { Enabled = false });
        for (var i = 0; i < _items.Count; i++)
        {
            var index = i;
            var item = new ToolStripMenuItem(_items[i]) { Checked = i == _selected };
            item.Click += (_, _) => Selected = index;
            menu.Items.Add(item);
        }

        menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
        menu.Show(this, new Point(0, Height + (int)(4 * S)));
    }
}

/// <summary>A text box in a rounded frame.</summary>
internal sealed class Field : Ctl
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);

    public readonly TextBox Box = new()
    {
        BorderStyle = BorderStyle.None,
        BackColor = Theme.Raised,
        ForeColor = Theme.Text
    };

    private readonly string _placeholder;

    public Field(string placeholder = "")
    {
        _placeholder = placeholder;
        Controls.Add(Box);
        Box.GotFocus += (_, _) => Invalidate();
        Box.LostFocus += (_, _) => Invalidate();
        Cursor = Cursors.IBeam;
    }

    [System.Diagnostics.CodeAnalysis.AllowNull]
    public override string Text
    {
        get => Box.Text;
        set => Box.Text = value ?? "";
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        SendMessage(Box.Handle, 0x1501, 1, _placeholder); // EM_SETCUEBANNER
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        Box.Font = Theme.Font(13.5f, DeviceDpi);
        var h = Box.PreferredHeight;
        Box.SetBounds((int)(12 * S), (Height - h) / 2 + 1, Width - (int)(24 * S), h);
        base.OnLayout(e);
    }

    protected override void OnClick(EventArgs e)
    {
        Box.Focus();
        base.OnClick(e);
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        Box.Enabled = Enabled;
        base.OnEnabledChanged(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Theme.Smooth(g);
        g.Clear(Canvas);
        var r = new RectangleF(0, 0, Width - 1, Height - 1);
        Theme.FillRound(g, Theme.Raised, r, 8 * S);
        if (Box.Focused) Theme.DrawRound(g, Theme.Accent, RectangleF.Inflate(r, -0.5f, -0.5f), 8 * S, 1.5f * S);
    }
}

/// <summary>Plain text: a caption, a hint or a status line.</summary>
internal sealed class Caption : Ctl
{
    public Caption(string text = "", float px = 12.5f, bool muted = true)
    {
        Text = text;
        Px = px;
        Muted = muted;
        TabStop = false;
    }

    public float Px { get; set; }
    public bool Muted { get; set; }
    public bool Bold { get; set; }
    public Color? Tint { get; set; }
    public bool Wrap { get; set; }

    protected override void OnTextChanged(EventArgs e)
    {
        Invalidate();
        base.OnTextChanged(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Theme.Smooth(g);
        g.Clear(Canvas);
        var color = Tint ?? (Muted ? Theme.Muted : Theme.Text);
        var font = Theme.Font(Px, DeviceDpi, Bold ? FontStyle.Bold : FontStyle.Regular);
        if (!Wrap)
        {
            Theme.Write(g, Text, font, color, ClientRectangle);
            return;
        }

        using var b = new SolidBrush(color);
        using var sf = new StringFormat { Trimming = StringTrimming.EllipsisWord };
        g.DrawString(Text, font, b, ClientRectangle, sf);
    }
}

/// <summary>Context menu in the dark style.</summary>
internal sealed class DarkMenu : ContextMenuStrip
{
    public DarkMenu()
    {
        Renderer = new DarkRenderer();
        BackColor = Theme.Raised;
        ForeColor = Theme.Text;
        ShowImageMargin = false;
        ShowCheckMargin = true;
        DropShadowEnabled = true;
    }

    protected override void OnOpening(System.ComponentModel.CancelEventArgs e)
    {
        Font = Theme.Font(13.5f, DeviceDpi);
        foreach (ToolStripItem i in Items)
        {
            i.ForeColor = i.Enabled ? Theme.Text : Theme.Faint;
            i.Padding = new Padding(4, (int)(5 * DeviceDpi / 96f), 12, (int)(5 * DeviceDpi / 96f));
        }

        base.OnOpening(e);
    }

    private sealed class DarkRenderer : ToolStripProfessionalRenderer
    {
        public DarkRenderer() : base(new Colors()) => RoundedEdges = false;

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? Theme.Text : Theme.Faint;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            var g = e.Graphics;
            Theme.Smooth(g);
            var r = e.ImageRectangle;
            using var b = new SolidBrush(Theme.Accent);
            var d = Math.Min(r.Width, r.Height) * 0.45f;
            g.FillEllipse(b, r.X + (r.Width - d) / 2, r.Y + (r.Height - d) / 2, d, d);
        }
    }

    private sealed class Colors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => Theme.Raised;
        public override Color MenuBorder => Theme.Border;
        public override Color MenuItemBorder => Theme.RaisedHover;
        public override Color MenuItemSelected => Theme.RaisedHover;
        public override Color ImageMarginGradientBegin => Theme.Raised;
        public override Color ImageMarginGradientMiddle => Theme.Raised;
        public override Color ImageMarginGradientEnd => Theme.Raised;
        public override Color CheckBackground => Theme.Raised;
        public override Color CheckSelectedBackground => Theme.RaisedHover;
        public override Color CheckPressedBackground => Theme.RaisedHover;
        public override Color SeparatorDark => Theme.Border;
        public override Color SeparatorLight => Theme.Border;
    }
}
