using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace DnfConsole;

/// <summary>
/// 玻璃风格：整个窗口铺壁纸（加一层白纱变淡），菜单、卡片、状态栏、日志都是“毛玻璃”——
/// 画下面那块壁纸的模糊版，再盖一层半透明白，边上一圈亮线。
/// </summary>
internal static class Theme
{
    public static readonly Color Text = Color.FromArgb(0x2B, 0x22, 0x38);
    public static readonly Color Sub = Color.FromArgb(0x6E, 0x65, 0x80);
    public static readonly Color Dim = Color.FromArgb(0x9C, 0x93, 0xAA);
    /// <summary>直接压在背景上的字（页面标题）用的颜色：背景深用白字，背景浅用深字。</summary>
    public static Color OnWall { get; set; } = Color.White;
    /// <summary>玻璃不透明度系数，1 = 设计默认（66%）。</summary>
    public static float GlassFactor { get; set; } = 1f;

    public static Color ParseColor(string? hex, Color fallback)
    {
        try { return string.IsNullOrWhiteSpace(hex) ? fallback : ColorTranslator.FromHtml(hex); } catch { return fallback; }
    }

    public static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    public static Color Mix(Color a, Color b, float t) =>
        Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));

    public static bool IsDark(Color c) => 0.299 * c.R + 0.587 * c.G + 0.114 * c.B < 150;

    /// <summary>Win10“个性化 → 颜色”里的那套色板（挑了 24 个）。</summary>
    public static readonly string[] Palette =
    [
        "#FFB900", "#F7630C", "#DA3B01", "#E81123", "#EA005E", "#C30052", "#E3008C", "#BF0077",
        "#B146C2", "#881798", "#744DA9", "#6B69D6", "#0078D7", "#0063B1", "#2D7D9A", "#038387",
        "#00B294", "#018574", "#10893E", "#498205", "#7E735F", "#4C4A48", "#515C6B", "#2B2B2B",
    ];
    public static readonly Color Accent = Color.FromArgb(0xD7, 0x33, 0x5A);
    public static readonly Color AccentHover = Color.FromArgb(0xE4, 0x4D, 0x72);
    public static readonly Color AccentDown = Color.FromArgb(0xB8, 0x25, 0x4A);
    public static readonly Color Field = Color.White;
    public static readonly Color Line = Color.FromArgb(0xE2, 0xDA, 0xEC);
    public static readonly Color Hover = Color.FromArgb(0xF4, 0xEF, 0xFA);
    public static readonly Color Green = Color.FromArgb(0x1E, 0x8A, 0x54);
    public static readonly Color Yellow = Color.FromArgb(0xB7, 0x79, 0x1F);
    public static readonly Color Red = Color.FromArgb(0xD7, 0x33, 0x5A);
    public static readonly Color Blue = Color.FromArgb(0x3B, 0x63, 0xB8);
    public static readonly Color Caption = Color.FromArgb(0x2A, 0x16, 0x40);

    public const string FontName = "Microsoft YaHei UI";
    public static readonly string IconFont =
        FontFamily.Families.Any(f => f.Name == "Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";

    public static Color Of(LogKind k) => k switch
    {
        LogKind.Ok => Green,
        LogKind.Warn => Yellow,
        LogKind.Error => Red,
        LogKind.Server => Blue,
        LogKind.Muted => Dim,
        _ => Text,
    };

    public static Button Button(string text, bool accent = false, int width = 0)
    {
        var b = new Button
        {
            Text = text, FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand, Height = 38, Margin = new Padding(0, 0, 10, 10),
            BackColor = accent ? Accent : Color.White, ForeColor = accent ? Color.White : Text,
            Font = new Font(FontName, 10f, accent ? FontStyle.Bold : FontStyle.Regular), UseVisualStyleBackColor = false,
        };
        if (width > 0) b.Width = width; else { b.AutoSize = true; b.Padding = new Padding(14, 0, 14, 0); b.MinimumSize = new Size(108, 38); }
        b.FlatAppearance.BorderColor = accent ? Accent : Line;
        b.FlatAppearance.MouseOverBackColor = accent ? AccentHover : Hover;
        b.FlatAppearance.MouseDownBackColor = accent ? AccentDown : Line;
        // 自定义背景色的按钮禁用后颜色不变，看起来像能点；禁用时换成灰色。
        b.EnabledChanged += (_, _) =>
        {
            b.BackColor = !b.Enabled ? Color.FromArgb(0xEE, 0xEA, 0xF2) : accent ? Accent : Color.White;
            b.FlatAppearance.BorderColor = !b.Enabled ? Line : accent ? Accent : Line;
        };
        return b;
    }

    public static Label Label(string text, float size = 10f, Color? color = null, bool bold = false) => new()
    {
        Text = text, AutoSize = true, ForeColor = color ?? Text, BackColor = Color.Transparent,
        Font = new Font(FontName, size, bold ? FontStyle.Bold : FontStyle.Regular), Margin = new Padding(0, 0, 0, 6),
    };

    public static TextBox TextBox(int width, bool password = false) => new()
    {
        Width = width, BackColor = Field, ForeColor = Text, BorderStyle = BorderStyle.FixedSingle,
        Font = new Font(FontName, 10.5f), UseSystemPasswordChar = password, Margin = new Padding(0, 0, 10, 10),
    };

    public static ListView List() => new()
    {
        Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false, BorderStyle = BorderStyle.None,
        BackColor = Color.White, ForeColor = Text, HeaderStyle = ColumnHeaderStyle.Nonclickable, HideSelection = false,
        Font = new Font(FontName, 10f),
    };

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    /// <summary>Win11 标题栏染成深紫、白字（Win10 上没有效果）。</summary>
    public static void TitleBar(IntPtr handle)
    {
        int caption = Caption.R | (Caption.G << 8) | (Caption.B << 16), text = 0xFFFFFF, dark = 1;
        DwmSetWindowAttribute(handle, 20, ref dark, 4);
        DwmSetWindowAttribute(handle, 35, ref caption, 4);
        DwmSetWindowAttribute(handle, 36, ref text, 4);
    }

    public static GraphicsPath Round(RectangleF r, float radius)
    {
        var p = new GraphicsPath();
        if (radius <= 0) { p.AddRectangle(r); return p; }
        float d = radius * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure(); return p;
    }

    public static Image? Resource(string name)
    {
        using var s = typeof(Theme).Assembly.GetManifestResourceStream(name);
        if (s == null) return null;
        using var m = new MemoryStream(); s.CopyTo(m);
        return Image.FromStream(new MemoryStream(m.ToArray()));
    }
}

/// <summary>透明容器：背景交给父控件画（这样壁纸、玻璃能透上来）。</summary>
internal class Clear : Panel
{
    public Clear()
    {
        SetStyle(ControlStyles.SupportsTransparentBackColor | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Color.Transparent;
    }
}

/// <summary>窗口底板：按“铺满裁切”画壁纸并蒙一层白纱；同时备一份模糊版给玻璃用。</summary>
internal sealed class Backdrop : Panel
{
    Image? _image;
    Color _base = Color.FromArgb(0x74, 0x4D, 0xA9);
    Bitmap? _sharp, _blur;

    /// <summary>纯色模式的底色（Image 为空时用）。</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Color Base { get => _base; set { _base = value; Reset(); Invalidate(true); } }

    public Backdrop()
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
        BackColor = Theme.Caption;
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Image? Image { get => _image; set { _image = value; Reset(); Invalidate(true); } }

    void Reset() { _sharp?.Dispose(); _blur?.Dispose(); _sharp = _blur = null; }

    protected override void OnResize(EventArgs e) { Reset(); base.OnResize(e); Invalidate(true); }

    void Ensure()
    {
        if (_sharp != null || Width <= 0 || Height <= 0) return;
        _sharp = new Bitmap(Width, Height);
        using (var g = Graphics.FromImage(_sharp))
        {
            if (_image == null)
            {
                // 纯色：同一个颜色左上略亮、右下略暗，再点几团柔光，玻璃下面才有层次
                using var grad = new LinearGradientBrush(new Rectangle(0, 0, Width, Height), Theme.Mix(_base, Color.White, 0.18f), Theme.Mix(_base, Color.Black, 0.28f), 35f);
                g.FillRectangle(grad, 0, 0, Width, Height);
                Glow(g, Width * 0.22f, Height * 0.3f, Math.Max(Width, Height) * 0.45f, Theme.Mix(_base, Color.White, 0.45f), 90);
                Glow(g, Width * 0.85f, Height * 0.8f, Math.Max(Width, Height) * 0.4f, Theme.Mix(_base, Color.Black, 0.4f), 110);
            }
            else
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                float scale = Math.Max((float)Width / _image.Width, (float)Height / _image.Height);
                float w = _image.Width * scale, h = _image.Height * scale;
                g.DrawImage(_image, (Width - w) / 2, (Height - h) / 2, w, h);
            }
            if (_image != null)
            {
                using var veil = new SolidBrush(Color.FromArgb(56, 255, 255, 255)); // 半透明：壁纸淡一点
                g.FillRectangle(veil, 0, 0, Width, Height);
            }
        }
        // 模糊：缩小再放大两次
        int sw = Math.Max(1, Width / 18), sh = Math.Max(1, Height / 18);
        using var small = new Bitmap(sw, sh);
        using (var g = Graphics.FromImage(small)) { g.InterpolationMode = InterpolationMode.HighQualityBilinear; g.DrawImage(_sharp, 0, 0, sw, sh); }
        _blur = new Bitmap(Width, Height);
        using (var g = Graphics.FromImage(_blur))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(small, new Rectangle(0, 0, Width, Height));
        }
    }

    static void Glow(Graphics g, float cx, float cy, float r, Color c, int alpha)
    {
        using var path = new GraphicsPath();
        path.AddEllipse(cx - r, cy - r, 2 * r, 2 * r);
        using var br = new PathGradientBrush(path) { CenterColor = Color.FromArgb(alpha, c), SurroundColors = [Color.FromArgb(0, c)] };
        g.FillPath(br, path);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        Ensure();
        if (_sharp != null) e.Graphics.DrawImageUnscaled(_sharp, 0, 0); else e.Graphics.Clear(Theme.Caption);
    }

    /// <summary>把模糊壁纸画到某个子控件的画布上（offset = 子控件在底板上的位置）。</summary>
    public void DrawBlur(Graphics g, Point offset)
    {
        Ensure();
        if (_blur != null) g.DrawImageUnscaled(_blur, -offset.X, -offset.Y);
    }

    public static Backdrop? Of(Control c)
    {
        for (var p = c.Parent; p != null; p = p.Parent) if (p is Backdrop b) return b;
        return null;
    }
}

/// <summary>毛玻璃面板。</summary>
internal class Glass : Clear
{
    public float Radius { get; set; } = 16;
    public int Tint { get; set; } = 168;
    public bool Outline { get; set; } = true;

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        base.OnPaintBackground(e); // 圆角外面露出父控件
        var bd = Backdrop.Of(this);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float k = DeviceDpi / 96f;
        using var path = Theme.Round(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), Radius * k);
        var state = g.Save();
        g.SetClip(path);
        if (bd != null) bd.DrawBlur(g, bd.PointToClient(PointToScreen(Point.Empty)));
        using (var tint = new SolidBrush(Color.FromArgb(Math.Clamp((int)(Tint * Theme.GlassFactor), 40, 250), 255, 255, 255))) g.FillPath(tint, path);
        g.Restore(state);
        if (Outline)
        {
            using var pen = new Pen(Color.FromArgb(170, 255, 255, 255), 1.2f);
            g.DrawPath(pen, path);
        }
    }
}

/// <summary>卡片 = 圆角玻璃。</summary>
internal sealed class Card : Glass
{
    public Card() { Padding = new Padding(20); Margin = new Padding(0, 0, 0, 14); }
}

/// <summary>透明底的滑块（系统 TrackBar 不支持透明背景，在玻璃上会露出一块色块）。</summary>
internal sealed class Slider : Control
{
    int _value;
    public int Minimum { get; set; }
    public int Maximum { get; set; } = 100;
    public int Value { get => _value; set { int v = Math.Clamp(value, Minimum, Maximum); if (v == _value) return; _value = v; Invalidate(); ValueChanged?.Invoke(this, EventArgs.Empty); } }
    public event EventHandler? ValueChanged;

    public Slider()
    {
        SetStyle(ControlStyles.SupportsTransparentBackColor | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Color.Transparent; Height = 30; Width = 260; Cursor = Cursors.Hand;
    }

    float K => DeviceDpi / 96f;
    RectangleF Track => new(10 * K, Height / 2f - 2 * K, Width - 20 * K, 4 * K);

    void SetFrom(int x) { var t = Track; Value = Minimum + (int)Math.Round((Maximum - Minimum) * Math.Clamp((x - t.X) / t.Width, 0, 1)); }
    protected override void OnMouseDown(MouseEventArgs e) { SetFrom(e.X); base.OnMouseDown(e); }
    protected override void OnMouseMove(MouseEventArgs e) { if (e.Button == MouseButtons.Left) SetFrom(e.X); base.OnMouseMove(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
        var t = Track; float frac = Maximum == Minimum ? 0 : (float)(_value - Minimum) / (Maximum - Minimum);
        using (var bg = new SolidBrush(Color.FromArgb(120, 255, 255, 255))) using (var path = Theme.Round(t, t.Height / 2)) g.FillPath(bg, path);
        var done = new RectangleF(t.X, t.Y, Math.Max(t.Height, t.Width * frac), t.Height);
        using (var fill = new SolidBrush(Theme.Accent)) using (var path = Theme.Round(done, t.Height / 2)) g.FillPath(fill, path);
        float r = 8 * K, cx = t.X + t.Width * frac, cy = Height / 2f;
        using var knob = new SolidBrush(Color.White);
        using var ring = new Pen(Theme.Accent, 2 * K);
        g.FillEllipse(knob, cx - r, cy - r, 2 * r, 2 * r);
        g.DrawEllipse(ring, cx - r, cy - r, 2 * r, 2 * r);
    }
}

/// <summary>左侧菜单按钮：透明底，选中时一块白色圆角玻璃 + 红字。</summary>
internal sealed class NavButton : Control
{
    public string Glyph { get; }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Selected { get => _selected; set { _selected = value; Invalidate(); } }
    bool _selected, _hover;

    public NavButton(string glyph, string text)
    {
        Glyph = glyph; Text = text; Height = 70; Dock = DockStyle.Top; Cursor = Cursors.Hand;
        SetStyle(ControlStyles.SupportsTransparentBackColor | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Color.Transparent;
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float k = DeviceDpi / 96f;
        if (_selected || _hover)
        {
            using var path = Theme.Round(new RectangleF(10 * k, 4 * k, Width - 20 * k, Height - 8 * k), 12 * k);
            using var bg = new SolidBrush(_selected ? Color.FromArgb(235, 255, 255, 255) : Color.FromArgb(110, 255, 255, 255));
            g.FillPath(bg, path);
        }
        var color = _selected ? Theme.Accent : Theme.Text;
        using var icon = new Font(Theme.IconFont, 16f);
        using var label = new Font(Theme.FontName, 9f, _selected ? FontStyle.Bold : FontStyle.Regular);
        TextRenderer.DrawText(g, Glyph, icon, new Rectangle(0, (int)(8 * k), Width, Height / 2), color, TextFormatFlags.HorizontalCenter | TextFormatFlags.Bottom);
        TextRenderer.DrawText(g, Text, label, new Rectangle(0, Height / 2 + (int)(6 * k), Width, Height / 2), color, TextFormatFlags.HorizontalCenter | TextFormatFlags.Top);
    }
}
