using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace DnfConsole;

/// <summary>深色主题的颜色和几个自绘小控件。</summary>
internal static class Theme
{
    public static readonly Color Bg = Color.FromArgb(0x15, 0x17, 0x1C);
    public static readonly Color Side = Color.FromArgb(0x1B, 0x1E, 0x24);
    public static readonly Color Card = Color.FromArgb(0x22, 0x26, 0x2E);
    public static readonly Color CardHover = Color.FromArgb(0x2B, 0x30, 0x3A);
    public static readonly Color Border = Color.FromArgb(0x33, 0x39, 0x44);
    public static readonly Color Text = Color.FromArgb(0xE6, 0xE8, 0xEB);
    public static readonly Color Sub = Color.FromArgb(0x9A, 0xA0, 0xA8);
    public static readonly Color Dim = Color.FromArgb(0x6B, 0x71, 0x7A);
    public static readonly Color Accent = Color.FromArgb(0xF5, 0xB9, 0x21);
    public static readonly Color AccentText = Color.FromArgb(0x1A, 0x1A, 0x1A);
    public static readonly Color Green = Color.FromArgb(0x3D, 0xD6, 0x8C);
    public static readonly Color Red = Color.FromArgb(0xF0, 0x61, 0x6D);
    public static readonly Color Yellow = Color.FromArgb(0xF5, 0xC5, 0x42);
    public static readonly Color Blue = Color.FromArgb(0x5A, 0xA9, 0xFF);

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
            BackColor = accent ? Accent : Card, ForeColor = accent ? AccentText : Text,
            Font = new Font("Microsoft YaHei UI", 10f, accent ? FontStyle.Bold : FontStyle.Regular),
            UseVisualStyleBackColor = false,
        };
        if (width > 0) b.Width = width; else { b.AutoSize = true; b.Padding = new Padding(14, 0, 14, 0); b.MinimumSize = new Size(110, 38); }
        b.FlatAppearance.BorderColor = accent ? Accent : Border;
        b.FlatAppearance.MouseOverBackColor = accent ? Color.FromArgb(0xFF, 0xC8, 0x3D) : CardHover;
        b.FlatAppearance.MouseDownBackColor = accent ? Color.FromArgb(0xD9, 0xA2, 0x1A) : Border;
        if (accent)
            // 自定义背景色的按钮禁用后仍是黄色，看起来像能点；禁用时换成普通卡片色。
            b.EnabledChanged += (_, _) =>
            {
                b.BackColor = b.Enabled ? Accent : Card;
                b.FlatAppearance.BorderColor = b.Enabled ? Accent : Border;
            };
        return b;
    }

    public static Label Label(string text, float size = 10f, Color? color = null, bool bold = false) => new()
    {
        Text = text, AutoSize = true, ForeColor = color ?? Text, BackColor = Color.Transparent,
        Font = new Font("Microsoft YaHei UI", size, bold ? FontStyle.Bold : FontStyle.Regular), Margin = new Padding(0, 0, 0, 6),
    };

    public static TextBox TextBox(int width, bool password = false) => new()
    {
        Width = width, BackColor = Card, ForeColor = Text, BorderStyle = BorderStyle.FixedSingle,
        Font = new Font("Microsoft YaHei UI", 10.5f), UseSystemPasswordChar = password, Margin = new Padding(0, 0, 10, 10),
    };

    public static RichTextBox LogBox() => new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, BorderStyle = BorderStyle.None, BackColor = Card, ForeColor = Text,
        Font = new Font("Consolas", 9.75f), DetectUrls = false, HideSelection = false, WordWrap = true,
    };

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    /// <summary>Win10 1809+/Win11 的深色标题栏。</summary>
    public static void DarkTitleBar(IntPtr handle)
    {
        int on = 1;
        if (DwmSetWindowAttribute(handle, 20, ref on, 4) != 0) DwmSetWindowAttribute(handle, 19, ref on, 4);
    }
}

/// <summary>圆角卡片。</summary>
internal sealed class Card : Panel
{
    public Card()
    {
        BackColor = Theme.Card; Padding = new Padding(18); Margin = new Padding(0, 0, 0, 14);
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.Clear(Parent?.BackColor ?? Theme.Bg);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = Round(new Rectangle(0, 0, Width - 1, Height - 1), 10);
        using var fill = new SolidBrush(BackColor);
        using var pen = new Pen(Theme.Border);
        e.Graphics.FillPath(fill, path);
        e.Graphics.DrawPath(pen, path);
    }

    static GraphicsPath Round(Rectangle r, int radius)
    {
        var p = new GraphicsPath(); int d = radius * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure(); return p;
    }
}

/// <summary>左侧菜单按钮：图标 + 文字，选中时左边一条强调色。</summary>
internal sealed class NavButton : Control
{
    public string Glyph { get; }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Selected { get => _selected; set { _selected = value; Invalidate(); } }
    bool _selected, _hover;

    public NavButton(string glyph, string text)
    {
        Glyph = glyph; Text = text; Height = 72; Dock = DockStyle.Top; Cursor = Cursors.Hand;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(_selected ? Theme.Card : _hover ? Color.FromArgb(0x22, 0x25, 0x2C) : Theme.Side);
        if (_selected) using (var bar = new SolidBrush(Theme.Accent)) g.FillRectangle(bar, 0, 10, 3 * DeviceDpi / 96, Height - 20);
        var color = _selected ? Theme.Accent : _hover ? Theme.Text : Theme.Sub;
        using var icon = new Font(Theme.IconFont, 17f);
        using var label = new Font("Microsoft YaHei UI", 9f);
        TextRenderer.DrawText(g, Glyph, icon, new Rectangle(0, 8, Width, Height / 2), color, TextFormatFlags.HorizontalCenter | TextFormatFlags.Bottom);
        TextRenderer.DrawText(g, Text, label, new Rectangle(0, Height / 2 + 6, Width, Height / 2 - 6), color, TextFormatFlags.HorizontalCenter | TextFormatFlags.Top);
    }
}
