using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Reflection;

namespace DnfLogin;

/// <summary>
/// 「贴图」皮肤（参考资源下载器 资源目录 与新版登录器的质感）：
/// 整张底图清晰垫底、不做模糊；卡片用近黑的半透明薄底 + 极细亮边把底图透出来。
/// 配色只留中性黑白灰 + 一个暖红强调色，少即是多。
/// </summary>
internal static class UiTheme
{
    public const string FontName = "Microsoft YaHei UI";
    public static readonly string FontNameLight = Pick("Microsoft YaHei UI Light", FontName);
    public const string LatinFont = "Segoe UI";

    public static readonly Color TextPrimary = Color.FromArgb(245, 246, 249);
    public static readonly Color TextSecondary = Color.FromArgb(196, 201, 211);
    public static readonly Color TextTertiary = Color.FromArgb(136, 143, 156);
    public static readonly Color Accent = Color.FromArgb(211, 68, 57);
    public static readonly Color AccentLight = Color.FromArgb(237, 110, 97);
    public static readonly Color Success = Color.FromArgb(78, 201, 144);
    public static readonly Color Warning = Color.FromArgb(227, 163, 84);
    public static readonly Color Danger = Color.FromArgb(244, 112, 102);
    public static readonly Color Gold = Color.FromArgb(211, 68, 57);
    public static readonly Color InputBack = Color.FromArgb(255, 19, 20, 25);

    /// <summary>内嵌底图（资源目录\1600.jpg）。加载失败时为 null，窗口退化为深色纯底，不影响登录。</summary>
    public static readonly Image? Background = LoadBackground();

    static string Pick(string preferred, string fallback)
    {
        try
        {
            using var col = new InstalledFontCollection();
            foreach (var f in col.Families)
                if (string.Equals(f.Name, preferred, StringComparison.OrdinalIgnoreCase)) return preferred;
        }
        catch { }
        return fallback;
    }

    static Image? LoadBackground()
    {
        try
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("DnfLogin.Resources.bg.jpg");
            if (stream == null) return null;
            using var img = Image.FromStream(stream);
            return new Bitmap(img);
        }
        catch
        {
            return null;
        }
    }

    public static GraphicsPath RoundRect(RectangleF r, float radius)
    {
        var p = new GraphicsPath();
        float max = Math.Min(r.Width, r.Height) * 0.5f;
        float d = Math.Max(0.5f, Math.Min(radius, max) * 2f);
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    public static void FillRound(Graphics g, RectangleF r, float radius, Color color)
    {
        if (r.Width <= 0 || r.Height <= 0) return;
        using var p = RoundRect(r, radius);
        using var b = new SolidBrush(color);
        g.FillPath(b, p);
    }

    public static void FillRoundGradient(Graphics g, RectangleF r, float radius, Color top, Color bottom)
    {
        if (r.Width <= 0 || r.Height <= 0) return;
        using var p = RoundRect(r, radius);
        using var b = new LinearGradientBrush(new PointF(r.Left, r.Top - 0.01f), new PointF(r.Left, r.Bottom + 0.01f), top, bottom);
        g.FillPath(b, p);
    }

    public static void DrawRound(Graphics g, RectangleF r, float radius, Color color, float width = 1f)
    {
        using var p = RoundRect(r, radius);
        using var pen = new Pen(color, width);
        g.DrawPath(pen, p);
    }

    public static void DrawRoundGradient(Graphics g, RectangleF r, float radius, Color top, Color bottom, float width = 1f)
    {
        using var p = RoundRect(r, radius);
        using var b = new LinearGradientBrush(new PointF(r.Left, r.Top - 0.01f), new PointF(r.Left, r.Bottom + 0.01f), top, bottom);
        using var pen = new Pen(b, width);
        g.DrawPath(pen, p);
    }

    /// <summary>用逐层放大的黑色圆角矩形叠出柔和投影（GDI+ 没有真正的模糊笔刷）。</summary>
    public static void DrawShadow(Graphics g, RectangleF r, float radius, float spread)
    {
        const int steps = 16;
        for (int i = steps; i >= 1; i--)
        {
            float t = i / (float)steps;
            float grow = spread * t;
            var rr = RectangleF.Inflate(r, grow, grow);
            rr.Offset(0, spread * 0.50f * t);
            using var path = RoundRect(rr, radius + grow);
            using var brush = new SolidBrush(Color.FromArgb((int)(2 + 11 * (1f - t)), 0, 0, 0));
            g.FillPath(brush, path);
        }
    }

    /// <summary>把整张底图按「等比铺满、居中裁切」画进窗口。</summary>
    public static void DrawCover(Graphics g, Image image, Rectangle target)
    {
        float scale = Math.Max(target.Width / (float)image.Width, target.Height / (float)image.Height);
        float w = image.Width * scale, h = image.Height * scale;
        float x = target.X + (target.Width - w) / 2f;
        // 稍微偏上：保留人物头部，裁掉底部日历。
        float y = target.Y + (target.Height - h) * 0.20f;
        var old = g.InterpolationMode;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        using var attr = new ImageAttributes();
        attr.SetWrapMode(WrapMode.TileFlipXY);
        g.DrawImage(image, new Rectangle((int)Math.Floor(x), (int)Math.Floor(y), (int)Math.Ceiling(w), (int)Math.Ceiling(h)),
            0, 0, image.Width, image.Height, GraphicsUnit.Pixel, attr);
        g.InterpolationMode = old;
    }
}
