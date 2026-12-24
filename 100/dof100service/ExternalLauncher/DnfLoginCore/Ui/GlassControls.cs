using System.Drawing.Drawing2D;

namespace DnfLogin;

/// <summary>金色渐变「开始游戏」按钮（样式照新版登录器参考图）。</summary>
internal sealed class GlassButton : Control
{
    bool _hover, _down;

    public GlassButton()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Cursor = Cursors.Hand;
        TabStop = true;
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; _down = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { _down = true; Invalidate(); } base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { _down = false; Invalidate(); } base.OnMouseUp(e); }
    protected override void OnEnabledChanged(EventArgs e) { _hover = false; _down = false; Invalidate(); base.OnEnabledChanged(e); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
    protected override bool IsInputKey(Keys keyData) => keyData == Keys.Space || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Space && Enabled)
        {
            OnClick(EventArgs.Empty);
            e.Handled = true;
            return;
        }
        base.OnKeyDown(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        float k = Height / 68f;
        float inset = Math.Max(1f, 1.2f * k);
        var r = new RectangleF(inset, inset, Width - inset * 2f, Height - inset * 2f);

        // 红色按钮（白字），四角是直角，不做圆角。
        Color top, bottom, borderTop, borderBottom, text;
        if (!Enabled)
        {
            top = Color.FromArgb(94, 72, 68); bottom = Color.FromArgb(62, 45, 42);
            borderTop = Color.FromArgb(126, 97, 91); borderBottom = Color.FromArgb(83, 60, 55);
            text = Color.FromArgb(208, 190, 184);
        }
        else if (_down)
        {
            top = Color.FromArgb(150, 42, 36); bottom = Color.FromArgb(96, 24, 20);
            borderTop = Color.FromArgb(205, 103, 86); borderBottom = Color.FromArgb(118, 36, 30);
            text = Color.FromArgb(255, 242, 236);
        }
        else if (_hover)
        {
            top = Color.FromArgb(213, 69, 58); bottom = Color.FromArgb(140, 36, 30);
            borderTop = Color.FromArgb(255, 150, 130); borderBottom = Color.FromArgb(168, 58, 48);
            text = Color.FromArgb(255, 250, 247);
        }
        else
        {
            top = Color.FromArgb(190, 56, 48); bottom = Color.FromArgb(122, 30, 26);
            borderTop = Color.FromArgb(235, 122, 104); borderBottom = Color.FromArgb(143, 45, 38);
            text = Color.FromArgb(255, 244, 238);
        }

        // 轻微的下沉投影，让按钮从玻璃卡片上浮起来。
        using (var shadow = new SolidBrush(Color.FromArgb(64, 0, 0, 0)))
            g.FillRectangle(shadow, r.X, r.Y + 4f * k, r.Width, r.Height);
        using (var b = new LinearGradientBrush(new PointF(r.Left, r.Top - 0.01f), new PointF(r.Left, r.Bottom + 0.01f), top, bottom))
            g.FillRectangle(b, r);
        using (var b = new LinearGradientBrush(new PointF(r.Left, r.Top - 0.01f), new PointF(r.Left, r.Bottom + 0.01f), borderTop, borderBottom))
        using (var pen = new Pen(b, Math.Max(1f, 1.3f * k)))
            g.DrawRectangle(pen, r.X, r.Y, r.Width, r.Height);

        if (Focused && Enabled)
        {
            using var fp = new Pen(Color.FromArgb(130, 255, 220, 210), Math.Max(1f, k));
            g.DrawRectangle(fp, r.X + 2f * k, r.Y + 2f * k, r.Width - 4f * k, r.Height - 4f * k);
        }

        TextRenderer.DrawText(g, Text, Font, ClientRectangle, text,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
            TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
    }
}

/// <summary>透明底的自绘复选框（WinForms 原生 CheckBox 不能透明，会把玻璃底挡住）。</summary>
internal sealed class GlassCheckBox : Control
{
    bool _checked, _hover;

    public event EventHandler? CheckedChanged;

    public bool Checked
    {
        get => _checked;
        set
        {
            if (_checked == value) return;
            _checked = value;
            Invalidate();
        }
    }

    public GlassCheckBox()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor |
                 ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, true);
        BackColor = Color.Transparent;
        Cursor = Cursors.Hand;
        TabStop = true;
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
    protected override bool IsInputKey(Keys keyData) => keyData == Keys.Space || base.IsInputKey(keyData);

    protected override void OnClick(EventArgs e)
    {
        _checked = !_checked;
        Invalidate();
        CheckedChanged?.Invoke(this, EventArgs.Empty);
        base.OnClick(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Space)
        {
            OnClick(EventArgs.Empty);
            e.Handled = true;
            return;
        }
        base.OnKeyDown(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        float k = Height / 32f;
        float box = 18f * k;
        float left = 2f * k;
        var r = new RectangleF(left, (Height - box) / 2f, box, box);
        float rad = 4.5f * k;

        if (_checked)
        {
            UiTheme.FillRoundGradient(g, r, rad, UiTheme.AccentLight, UiTheme.Accent);
            using var pen = new Pen(Color.White, Math.Max(1.6f, 2f * k))
            {
                StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round,
            };
            g.DrawLines(pen, new[]
            {
                new PointF(r.Left + r.Width * 0.24f, r.Top + r.Height * 0.52f),
                new PointF(r.Left + r.Width * 0.44f, r.Top + r.Height * 0.72f),
                new PointF(r.Left + r.Width * 0.78f, r.Top + r.Height * 0.28f),
            });
        }
        else
        {
            UiTheme.FillRound(g, r, rad, Color.FromArgb(26, 255, 255, 255));
            UiTheme.DrawRound(g, r, rad,
                _hover || Focused ? Color.FromArgb(190, 143, 162, 255) : Color.FromArgb(84, 255, 255, 255),
                Math.Max(1f, 1.1f * k));
        }

        if (Focused)
            UiTheme.DrawRound(g, RectangleF.Inflate(r, 3f * k, 3f * k), rad + 3f * k,
                Color.FromArgb(120, 143, 162, 255), Math.Max(1f, k));

        var textRect = new Rectangle((int)Math.Ceiling(r.Right + 10f * k), 0, Width, Height);
        TextRenderer.DrawText(g, Text, Font, textRect,
            _hover || _checked ? UiTheme.TextPrimary : UiTheme.TextSecondary,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
            TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
    }
}

/// <summary>登录卡上的普通文字链接（注册账号 / 修改密码）。透明底、悬停变亮。</summary>
internal sealed class GlassLink : Control
{
    bool _hover;

    public GlassLink()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor |
                 ControlStyles.ResizeRedraw, true);
        BackColor = Color.Transparent;
        Cursor = Cursors.Hand;
        TabStop = false;
        AccessibleRole = AccessibleRole.Link;
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        TextRenderer.DrawText(g, Text, Font, ClientRectangle,
            _hover ? UiTheme.TextPrimary : UiTheme.TextSecondary,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
            TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
    }
}
