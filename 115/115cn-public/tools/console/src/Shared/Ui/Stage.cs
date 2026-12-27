using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace Dnf115;

/// <summary>界面颜色，控制台和玩家登录器一致。</summary>
internal static class Ink
{
    public static readonly Color Text = Color.White;
    public static readonly Color Mute = Color.FromArgb(0xC9, 0xCE, 0xD6);
    public static readonly Color Dim = Color.FromArgb(0x9A, 0xA1, 0xAC);
    public static readonly Color Gold = Color.FromArgb(0xFF, 0xC5, 0x3D);
    public static readonly Color GoldHover = Color.FromArgb(0xFF, 0xD5, 0x69);
    public static readonly Color OnGold = Color.FromArgb(0x24, 0x19, 0x00);
    public static readonly Color Red = Color.FromArgb(0xFF, 0xB3, 0xA8);
    public static readonly Color Green = Color.FromArgb(0x4F, 0xE0, 0x8A);
    public static readonly Color Bad = Color.FromArgb(0xFF, 0x5A, 0x45);
    public static readonly Color Line = Color.FromArgb(0x20, 255, 255, 255);
    public static readonly Color Edge = Color.FromArgb(0x38, 255, 255, 255);
    /// <summary>输入框底色。系统输入框不能半透明，所以框和里面用同一个实色。</summary>
    public static readonly Color Field = Color.FromArgb(0x10, 0x13, 0x1A);
}

internal enum Look { Plain, Main, Red }

/// <summary>画面上的一块：位置用 1447×785 的设计坐标。</summary>
internal sealed class Node
{
    public RectangleF Box;
    public Action<Pen2, bool>? Draw;
    public Action? Click;
    /// <summary>右键松开时的设计坐标，可直接传给 DropDown。</summary>
    public Action<float, float>? RightClick;
    public Action<int>? Wheel = null;
    public int Layer;
}

/// <summary>
/// 整窗自绘的底子：底图铺满、半透明磨砂面板、方正按钮。窗口比例照原来的外网登录器（1447×785），按屏幕和缩放整体放大缩小。
/// 子类在 Compose 里按当前状态把整页摆一遍；状态变了调 Rebuild。
/// </summary>
internal abstract partial class Stage : Form
{
    public const int W = 1447, H = 785;
    public const string FontName = "Microsoft YaHei UI";
    readonly List<Node> _nodes = new();
    readonly Dictionary<string, TextBox> _boxes = new();
    readonly HashSet<string> _used = new();
    readonly Dictionary<(string, float, bool), Font> _fonts = new();
    float _k = 1;
    Bitmap? _back;
    TextureBrush? _frost;
    Node? _hover, _down, _rightDown;
    int _layer;
    Action? _dialog;
    Action? _dialogClosed;
    Action? _enter;

    protected Stage(string title)
    {
        Text = title;
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterScreen;
        MaximizeBox = false;
        KeyPreview = true;
        BackColor = Color.FromArgb(0x11, 0x11, 0x11);
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        // 不能用 CreateGraphics：它会提前建窗口，按默认小尺寸居中，之后再放大就偏到右下角
        using (var g = Graphics.FromHwnd(IntPtr.Zero)) _k = g.DpiX / 96f;
        var area = Screen.FromPoint(Cursor.Position).WorkingArea; // CenterScreen 也是按鼠标所在的屏幕居中
        _k = Math.Min(_k, Math.Min(area.Width * 0.96f / W, area.Height * 0.96f / H));
        ClientSize = new Size((int)Math.Round(W * _k), (int)Math.Round(H * _k));
        try { Icon = Icon.ExtractAssociatedIcon(AppInfo.ExecutablePath); } catch { }
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ClassStyle |= 0x20000;          // 阴影
            cp.Style |= 0x20000 | 0x80000;     // 任务栏点一下能最小化
            return cp;
        }
    }

    /// <summary>按当前状态摆出整页。</summary>
    protected abstract void Compose();
    protected virtual void OnEscape() { }

    // ───────────────────────── 底图 ─────────────────────────
    object? _backKey;
    protected static Image DefaultBackground()
    {
        var image = new Bitmap(640, 360);
        using var g = Graphics.FromImage(image);
        using var gradient = new LinearGradientBrush(new Rectangle(0, 0, 640, 360),
            Color.FromArgb(31, 48, 68), Color.FromArgb(12, 17, 25), 35f);
        g.FillRectangle(gradient, 0, 0, 640, 360);
        return image;
    }

    protected void SetBackground(object key, Func<Image> load)
    {
        if (Equals(_backKey, key)) return;
        Image image;
        try { image = load(); } catch { image = DefaultBackground(); }
        _backKey = key;
        using (image)
        {
            int w = ClientSize.Width, h = ClientSize.Height;
            var back = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(back))
            {
                float s = Math.Max((float)w / image.Width, (float)h / image.Height);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(image, (w - image.Width * s) / 2, (h - image.Height * s) / 2, image.Width * s, image.Height * s);
                var top = new Rectangle(0, 0, w, (int)(150 * _k));
                using var shade = new LinearGradientBrush(top, Color.FromArgb(0x99, 0x0B, 0x0E, 0x13), Color.FromArgb(0, 0x0B, 0x0E, 0x13), 90f) { WrapMode = WrapMode.TileFlipXY };
                g.FillRectangle(shade, top);
            }
            var frost = Frost.Make(back);
            _frost?.Dispose();
            _frost = new TextureBrush(frost, WrapMode.Clamp);
            frost.Dispose();
            _back?.Dispose();
            _back = back;
        }
        Invalidate();
    }

    // ───────────────────────── 摆放 ─────────────────────────
    public void Rebuild()
    {
        if (IsDisposed) return;
        _nodes.Clear(); _used.Clear(); _hover = _down = _rightDown = null; _layer = 0; _enter = null;
        Compose();
        if (_dialog != null)
        {
            _layer = 1; _enter = null;
            Add(new RectangleF(0, 0, W, H), (p, _) => p.Fill(new RectangleF(0, 0, W, H), Color.FromArgb(0x99, 0, 0, 0)));
            _dialog();
        }
        foreach (var pair in _boxes) if (!_used.Contains(pair.Key)) pair.Value.Visible = false;
        Invalidate();
    }

    protected bool DialogOpen => _dialog != null;
    protected void ShowDialogBody(Action compose, Action? onClose = null)
    {
        _dialogClosed?.Invoke(); _dialogClosed = onClose;
        _dialog = compose; Rebuild();
    }
    protected void CloseDialog()
    {
        _dialog = null;
        _dialogClosed?.Invoke(); _dialogClosed = null;
        Rebuild();
    }

    protected Node Add(RectangleF box, Action<Pen2, bool> draw, Action? click = null, Action<float, float>? rightClick = null)
    {
        var n = new Node { Box = box, Draw = draw, Click = click, RightClick = rightClick, Layer = _layer };
        _nodes.Add(n);
        return n;
    }

    protected static RectangleF R(float x, float y, float w, float h) => new(x, y, w, h);

    protected void Label(string text, float x, float y, float w, float h, float size, Color? color = null, bool bold = false,
        ContentAlignment align = ContentAlignment.MiddleLeft, string? font = null) =>
        Add(R(x, y, w, h), (p, _) => p.Text(text, R(x, y, w, h), size, color ?? Ink.Text, bold, align, font));

    /// <summary>自动换行的一段话，返回占用高度。</summary>
    protected float Para(string text, float x, float y, float w, float size = 14, float line = 24, Color? color = null)
    {
        var lines = WrapText(text, w, size);
        Add(R(x, y, w, lines.Count * line), (p, _) =>
        {
            for (int i = 0; i < lines.Count; i++) p.Text(lines[i], R(x, y + i * line, w + 20, line), size, color ?? Ink.Mute, false);
        });
        return lines.Count * line;
    }

    protected float Measure(string text, float size, bool bold = false) =>
        TextRenderer.MeasureText(text, FontOf(size, bold), Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Width / _k;

    protected void Panel(RectangleF box, int alpha = 0xB3) =>
        Add(box, (p, _) => { p.Glass(box, Color.FromArgb(alpha, 0x12, 0x16, 0x1D)); p.Stroke(box, Color.FromArgb(0x1F, 255, 255, 255)); });

    protected void Rule(float x, float y, float w) => Add(R(x, y, w, 1), (p, _) => p.Fill(R(x, y, w, 1), Ink.Line, 0));

    protected void Button(string text, float x, float y, float w, float h, Action? click, Look look = Look.Plain, float size = 15, bool enter = false)
    {
        bool on = click != null;
        if (on && (enter || look == Look.Main)) _enter = click;
        Add(R(x, y, w, h), (p, hover) =>
        {
            var box = R(x, y, w, h);
            if (look == Look.Main && on) p.Fill(box, hover ? Ink.GoldHover : Ink.Gold, 4);
            else { p.Fill(box, hover && on ? Color.FromArgb(0xD9, 0x39, 0x41, 0x4E) : Color.FromArgb(0xC4, 0x1D, 0x23, 0x2D), 4); p.Stroke(box, Ink.Edge, 4); }
            p.Text(text, box, size, !on ? Ink.Dim : look == Look.Main ? Ink.OnGold : look == Look.Red ? Ink.Red : Ink.Text, true, ContentAlignment.MiddleCenter);
        }, click);
    }

    /// <summary>按文字宽度定宽的按钮，right 是右边缘，返回左边缘。</summary>
    protected float ButtonLeft(string text, float right, float y, float h, Action? click, Look look = Look.Plain, float size = 15, float pad = 20)
    {
        float w = (float)Math.Ceiling(Measure(text, size, true)) + pad * 2;
        Button(text, right - w, y, w, h, click, look, size);
        return right - w;
    }

    /// <summary>下划线文字链接；right 给了就靠右对齐到 x。返回宽度。</summary>
    protected float Link(string text, float x, float y, Action click, bool right = false, float size = 14, Color? color = null)
    {
        float w = Measure(text, size) + 2, left = right ? x - w : x;
        Add(R(left, y, w, 26), (p, hover) =>
        {
            p.Text(text, R(left, y, w + 4, 22), size, color ?? Ink.Text, false);
            p.Fill(R(left, y + 22, w - 1, 1), Color.FromArgb(hover ? 255 : 0x80, 255, 255, 255), 0);
        }, click);
        return w;
    }

    protected void Check(string text, float x, float y, bool on, Action click)
    {
        float w = text.Length == 0 ? 18 : 27 + Measure(text, 14);
        Add(R(x, y, w, 24), (p, hover) =>
        {
            var box = R(x, y + 3, 18, 18);
            if (on) { p.Fill(box, Ink.Gold, 3); p.Lines(Ink.OnGold, 2, new PointF(x + 4, y + 12), new PointF(x + 8, y + 16), new PointF(x + 14, y + 8)); }
            else { p.Fill(box, Ink.Field, 3); p.Stroke(box, hover ? Ink.Text : Ink.Edge, 3); }
            if (text.Length > 0) p.Text(text, R(x + 27, y, w, 24), 14, Ink.Text, false);
        }, click);
    }

    /// <summary>输入框。同一个 id 一直是同一个控件，切页回来内容还在。</summary>
    protected TextBox Input(string id, string label, float x, float y, float w, float h = 58, string? initial = null, bool password = false,
        bool lines = false, float size = 17, bool enabled = true, string? hint = null, float tail = 0)
    {
        float lead = label.Length == 0 ? 0 : Measure(label, 15) + 16;
        if (!_boxes.TryGetValue(id, out var box))
        {
            box = new TextBox { BorderStyle = BorderStyle.None, BackColor = Ink.Field, ForeColor = Ink.Text, Visible = false, AccessibleName = label.Length == 0 ? hint : label, Text = initial ?? "" };
            box.Enter += (_, _) => Invalidate(); box.Leave += (_, _) => Invalidate();
            _boxes[id] = box;
            Controls.Add(box);
        }
        box.Multiline = lines;
        box.AcceptsReturn = lines;
        box.Font = FontOf(size, false);
        if (box.UseSystemPasswordChar != password) box.UseSystemPasswordChar = password;
        float left = x + 18 + lead, top = lines ? y + 12 : 0;
        int height = lines ? Px(h - 24) : box.PreferredHeight;
        box.Bounds = new Rectangle(Px(left), lines ? Px(top) : Px(y + h / 2) - height / 2, Px(x + w - 16 - tail - left), height);
        bool live = enabled && (_dialog == null || _layer == 1);
        if (live) { _used.Add(id); box.TabIndex = _used.Count; if (!box.Visible) box.Visible = true; }
        var control = box;
        Add(R(x, y, w, h), (p, _) =>
        {
            p.Fill(R(x, y, w, h), Ink.Field, 4);
            p.Stroke(R(x, y, w, h), live && control.Focused ? Ink.Gold : Ink.Edge, 4);
            if (label.Length > 0) p.Text(label, R(x + 18, y, lead, h), 15, Ink.Mute, false);
            var inside = R(left, y, x + w - 16 - tail - left, h);
            if (!enabled) p.Text(hint ?? "", inside, size, Ink.Dim, false);
            else if (!live) p.Text(password ? new string('●', Math.Min(control.TextLength, 12)) : control.Text.Replace("\r\n", "  "), inside, size, Ink.Text, false);
        }, live ? () => control.Focus() : null);
        if (live && hint != null) SetCue(control, hint);
        return box;
    }

    /// <summary>账号框右侧的下拉箭头。</summary>
    protected void DropArrow(float x, float y, float w, Action open) => Add(R(x + w - 52, y, 52, 58), (p, hover) =>
    {
        float cx = x + w - 24, cy = y + 28;
        p.Lines(hover ? Ink.Gold : Ink.Text, 2, new PointF(cx - 6, cy - 2), new PointF(cx, cy + 4), new PointF(cx + 6, cy - 2));
    }, open);

    protected string Value(string id) => _boxes.TryGetValue(id, out var b) ? b.Text : "";
    protected void SetValue(string id, string text) { if (_boxes.TryGetValue(id, out var b)) b.Text = text; }
    protected void FocusInput(string id) { if (_boxes.TryGetValue(id, out var b)) { b.Focus(); b.SelectAll(); } }
    protected void ForgetInput(params string[] ids)
    {
        foreach (var id in ids) if (_boxes.TryGetValue(id, out var b)) { _boxes.Remove(id); Controls.Remove(b); b.Dispose(); }
    }

    /// <summary>右侧固定卡片：标题、一句话、内容、主按钮、次按钮，每页位置都一样。</summary>
    protected const float CardX = 1032, CardY = 146, CardW = 372, CardH = 558, InX = CardX + 32, InW = CardW - 64;
    protected void Card(string title, string sub, bool bad = false)
    {
        Panel(R(CardX, CardY, CardW, CardH));
        if (bad) Add(R(CardX, CardY, CardW, 126), (p, _) => p.Fill(R(CardX, CardY, CardW, 126), Color.FromArgb(0xD9, 0xA8, 0x2A, 0x1B), 5));
        Label(title, InX, CardY + 36, InW + 24, 42, 30, bold: true);
        Label(sub, InX, CardY + 82, InW + 24, 24, 15, bad ? Ink.Text : Ink.Mute);
    }
    protected void CardMain(string text, Action? click, Look look = Look.Main) => Button(text, InX, CardY + 400, InW, 62, click, look, 22, enter: true);
    protected void CardSecond(string text, Action? click) => Button(text, InX, CardY + 478, InW, 46, click);

    /// <summary>进度：百分比、正在做什么、进度条、一句说明。数值由 read 实时取，只重画这一块。</summary>
    Node? _progress;
    protected void Progress(Func<(double Percent, string Text)> read, string hint)
    {
        float y = CardY + 146;
        _progress = Add(R(InX, y, InW, 126), (p, _) =>
        {
            var (percent, text) = read();
            p.Text($"{(int)percent}%", R(InX, y, InW, 64), 52, Ink.Text, true);
            p.Text(text, R(InX, y + 66, InW, 28), 18, Ink.Text, true);
            p.Fill(R(InX, y + 112, InW, 10), Color.FromArgb(0x2E, 255, 255, 255), 2);
            float w = (float)(InW * Math.Max(0, Math.Min(100, percent)) / 100);
            if (w >= 4) p.Fill(R(InX, y + 112, w, 10), Ink.Gold, 2);
        });
        Para(hint, InX, y + 138, InW);
    }
    protected void TickProgress() { if (_progress != null && _nodes.Contains(_progress)) Invalidate(ToPx(_progress.Box)); }

    /// <summary>居中的弹窗外框，返回内容区左上角。</summary>
    protected PointF DialogFrame(float w, float h, string title)
    {
        var box = R((W - w) / 2, (H - h) / 2, w, h);
        Add(box, (p, _) => { p.Glass(box, Color.FromArgb(0xE0, 0x17, 0x1C, 0x25)); p.Stroke(box, Color.FromArgb(0x2B, 255, 255, 255)); });
        Label(title, box.X + 36, box.Y + 34, w - 72, 36, 24, bold: true);
        return new PointF(box.X + 36, box.Y + 82);
    }

    /// <summary>右上角最小化和关闭。</summary>
    protected void WindowButtons()
    {
        void Glyph(float x, bool close) => Add(R(x, 6, 52, 44), (p, hover) =>
        {
            if (hover) p.Fill(R(x, 6, 52, 44), close ? Color.FromArgb(0xD0, 0xC4, 0x2B, 0x1C) : Color.FromArgb(0x30, 255, 255, 255), 0);
            float cx = x + 26, cy = 28;
            if (close) { p.Lines(Ink.Text, 1.6f, new PointF(cx - 6, cy - 6), new PointF(cx + 6, cy + 6)); p.Lines(Ink.Text, 1.6f, new PointF(cx + 6, cy - 6), new PointF(cx - 6, cy + 6)); }
            else p.Lines(Ink.Text, 1.6f, new PointF(cx - 6, cy), new PointF(cx + 6, cy));
        }, close ? Close : () => WindowState = FormWindowState.Minimized);
        Glyph(W - 114, false); Glyph(W - 60, true);
    }

    /// <summary>深色下拉菜单，在设计坐标 (x, y) 弹出。</summary>
    protected void DropDown(float x, float y, float w, IEnumerable<(string Text, bool Checked, Action Click)> items)
    {
        var menu = new ContextMenuStrip { Renderer = new DarkMenu(), ShowImageMargin = false, BackColor = Ink.Field, ForeColor = Ink.Text, Font = FontOf(16, false), Padding = new Padding(1) };
        foreach (var (text, on, click) in items)
        {
            var item = new ToolStripMenuItem(text) { AutoSize = false, Size = new Size(Px(w) - 2, Px(46)), ForeColor = on ? Ink.Gold : Ink.Text, Padding = new Padding(Px(10), 0, 0, 0) };
            item.Click += (_, _) => click();
            menu.Items.Add(item);
        }
        menu.Closed += (_, _) => BeginInvoke((Action)menu.Dispose);
        menu.Show(this, new Point(Px(x), Px(y)));
    }

    sealed class DarkMenu : ToolStripProfessionalRenderer
    {
        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            using var b = new SolidBrush(e.Item.Selected ? Color.FromArgb(0x39, 0x41, 0x4E) : Ink.Field);
            e.Graphics.FillRectangle(b, new Rectangle(Point.Empty, e.Item.Size));
        }
        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            using var p = new Pen(Color.FromArgb(0x55, 0x5C, 0x68));
            e.Graphics.DrawRectangle(p, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
        }
    }

    // ───────────────────────── 文字换行 ─────────────────────────
    protected List<string> WrapText(string text, float width, float size)
    {
        var result = new List<string>();
        foreach (var raw in text.Replace("\r", "").Split('\n'))
        {
            var lines = Break(raw, width, size);
            // 收窄到同样行数的最小宽度，免得最后一行只剩一两个字
            if (lines.Count > 1)
                for (float w = width - 8; w > width * 0.6f; w -= 8)
                {
                    var next = Break(raw, w, size);
                    if (next.Count != lines.Count) break;
                    lines = next;
                }
            result.AddRange(lines);
        }
        return result;
    }

    List<string> Break(string text, float width, float size)
    {
        var lines = new List<string>();
        string line = "";
        int i = 0;
        while (i < text.Length)
        {
            int n = 1;
            if (text[i] < 0x80 && text[i] != ' ') while (i + n < text.Length && text[i + n] < 0x80 && text[i + n] != ' ') n++;
            while (i + n < text.Length && "，。、！？：；）」”’".IndexOf(text[i + n]) >= 0) n++;
            string word = text.Substring(i, n);
            if (line.Length > 0 && Measure(line + word, size) > width) { lines.Add(line.TrimEnd()); line = word.TrimStart(); }
            else line += word;
            i += n;
        }
        if (line.Length > 0 || lines.Count == 0) lines.Add(line);
        return lines;
    }

    // ───────────────────────── 绘制和输入 ─────────────────────────
    int Px(float v) => (int)Math.Round(v * _k);
    Rectangle ToPx(RectangleF r) => Rectangle.FromLTRB((int)Math.Floor(r.Left * _k) - 2, (int)Math.Floor(r.Top * _k) - 2, (int)Math.Ceiling(r.Right * _k) + 3, (int)Math.Ceiling(r.Bottom * _k) + 3);

    internal Font FontOf(float size, bool bold, string? name = null)
    {
        var key = (name ?? FontName, size, bold);
        if (!_fonts.TryGetValue(key, out var f)) _fonts[key] = f = new Font(key.Item1, Math.Max(1, size * _k), bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
        return f;
    }

    protected override void OnPaintBackground(PaintEventArgs e) { }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        if (_back != null) g.DrawImage(_back, e.ClipRectangle, e.ClipRectangle, GraphicsUnit.Pixel); else g.Clear(BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        var pen = new Pen2(this, g, _k, _frost);
        foreach (var n in _nodes)
            if (ToPx(n.Box).IntersectsWith(e.ClipRectangle)) n.Draw?.Invoke(pen, ReferenceEquals(n, _hover));
    }

    Node? Hit(Point at, Func<Node, bool> want)
    {
        float x = at.X / _k, y = at.Y / _k;
        int layer = _dialog != null ? 1 : 0;
        for (int i = _nodes.Count - 1; i >= 0; i--)
            if (_nodes[i].Layer == layer && want(_nodes[i]) && _nodes[i].Box.Contains(x, y)) return _nodes[i];
        return null;
    }

    void Hover(Node? n)
    {
        if (ReferenceEquals(n, _hover)) return;
        if (_hover != null) Invalidate(ToPx(_hover.Box));
        _hover = n;
        if (n != null) Invalidate(ToPx(n.Box));
        Cursor = n != null ? Cursors.Hand : Cursors.Default;
    }

    protected override void OnMouseMove(MouseEventArgs e) { Hover(Hit(e.Location, n => n.Click != null)); base.OnMouseMove(e); }
    protected override void OnMouseLeave(EventArgs e) { Hover(null); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Right)
        {
            _rightDown = Hit(e.Location, n => n.RightClick != null);
            return;
        }
        if (e.Button != MouseButtons.Left) return;
        _down = Hit(e.Location, n => n.Click != null);
        if (_down == null) { ActiveControl = null; ReleaseCapture(); SendMessage(Handle, 0xA1, (IntPtr)2, IntPtr.Zero); }
    }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button == MouseButtons.Right)
        {
            var row = _rightDown; _rightDown = null;
            if (row != null && ReferenceEquals(row, Hit(e.Location, n => n.RightClick != null)))
                row.RightClick?.Invoke(e.X / _k, e.Y / _k);
            return;
        }
        var hit = Hit(e.Location, n => n.Click != null);
        var down = _down; _down = null;
        if (e.Button == MouseButtons.Left && hit != null && ReferenceEquals(hit, down)) hit.Click!();
    }
    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        Hit(e.Location, n => n.Wheel != null)?.Wheel!(-Math.Sign(e.Delta));
    }
    protected override bool ProcessCmdKey(ref Message msg, Keys key)
    {
        if (key == Keys.Enter && !(ActiveControl is TextBox { Multiline: true }) && _enter != null) { _enter(); return true; }
        if (key == Keys.Escape) { OnEscape(); return true; }
        return base.ProcessCmdKey(ref msg, key);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _back?.Dispose(); _frost?.Dispose(); foreach (var f in _fonts.Values) f.Dispose(); _fonts.Clear(); }
        base.Dispose(disposing);
    }

    static void SetCue(TextBox box, string text) { try { SendMessage(box.Handle, 0x1501, (IntPtr)1, text); } catch { } }
    [DllImport("user32.dll")] static extern bool ReleaseCapture();
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr w, string l);
}

/// <summary>按设计坐标画东西。</summary>
internal sealed class Pen2
{
    readonly Stage _stage; readonly float _k; readonly TextureBrush? _frost;
    public Graphics G { get; }
    public Pen2(Stage stage, Graphics g, float k, TextureBrush? frost) { _stage = stage; G = g; _k = k; _frost = frost; }

    RectangleF S(RectangleF r) => new((float)Math.Round(r.X * _k), (float)Math.Round(r.Y * _k), (float)Math.Round(r.Width * _k), (float)Math.Round(r.Height * _k));

    static GraphicsPath Round(RectangleF r, float radius)
    {
        var path = new GraphicsPath();
        float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        if (d < 1) { path.AddRectangle(r); return path; }
        path.AddArc(r.X, r.Y, d, d, 180, 90); path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public void Fill(RectangleF r, Color c, float radius = 0)
    {
        using var b = new SolidBrush(c);
        if (radius <= 0) { var s = S(r); G.FillRectangle(b, s.X, s.Y, Math.Max(1, s.Width), Math.Max(1, s.Height)); return; }
        using var path = Round(S(r), radius * _k);
        G.FillPath(b, path);
    }

    public void Stroke(RectangleF r, Color c, float radius = 6, float width = 1)
    {
        var s = S(r); s.Inflate(-0.5f, -0.5f);
        using var path = Round(s, radius * _k); using var pen = new Pen(c, width * _k);
        G.DrawPath(pen, path);
    }

    /// <summary>磨砂玻璃：底图的模糊版 + 一层半透明深色。</summary>
    public void Glass(RectangleF r, Color tint, float radius = 6)
    {
        using var path = Round(S(r), radius * _k);
        if (_frost != null) G.FillPath(_frost, path);
        using var b = new SolidBrush(tint);
        G.FillPath(b, path);
    }

    public void Lines(Color c, float width, params PointF[] points)
    {
        using var pen = new Pen(c, width * _k) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        G.DrawLines(pen, points.Select(p => new PointF(p.X * _k, p.Y * _k)).ToArray());
    }

    /// <summary>24×24 的线条小图标。</summary>
    public void Icon(string name, float x, float y, float size, Color color)
    {
        using var path = new GraphicsPath();
        void Line(params float[] v)
        {
            path.StartFigure();
            path.AddLines(Enumerable.Range(0, v.Length / 2).Select(i => new PointF(v[i * 2], v[i * 2 + 1])).ToArray());
        }
        void Ring(float cx, float cy, float rx, float ry) => path.AddEllipse(cx - rx, cy - ry, rx * 2, ry * 2);
        void Arc(float l, float t, float w, float h, float from, float sweep) { path.StartFigure(); path.AddArc(l, t, w, h, from, sweep); }
        void Rect(float l, float t, float w, float h) => path.AddRectangle(new RectangleF(l, t, w, h));
        switch (name)
        {
            case "plugin": Line(8, 3, 8, 8); Line(16, 3, 16, 8); Line(5, 8, 19, 8, 19, 13, 15, 17, 9, 17, 5, 13, 5, 8); Line(12, 17, 12, 22); break;
            case "user": Ring(12, 8, 4, 4); Arc(4, 14, 16, 14, 180, 180); break;
            case "lan": Rect(8, 3, 8, 6); Rect(2, 15, 8, 6); Rect(14, 15, 8, 6); Line(12, 9, 12, 12); Line(6, 15, 6, 12, 18, 12, 18, 15); break;
            case "globe": Ring(12, 12, 9, 9); Ring(12, 12, 4, 9); Line(3, 12, 21, 12); break;
            case "web": Rect(3, 4, 18, 16); Line(3, 9, 21, 9); Line(7, 14, 13, 14); break;
            case "users": Ring(9, 8, 3.5f, 3.5f); Arc(2, 14, 14, 12, 180, 180); Arc(13, 5, 6, 6.5f, -80, 170); Arc(13, 14, 9, 12, -75, 75); break;
            case "tune": Line(4, 7, 13, 7); Line(17, 7, 20, 7); Line(4, 17, 7, 17); Line(11, 17, 20, 17); Ring(15, 7, 2, 2); Ring(9, 17, 2, 2); break;
            case "down": Line(12, 3, 12, 14); Line(8, 10, 12, 14, 16, 10); Line(4, 17, 4, 21, 20, 21, 20, 17); break;
            case "ticket": Line(3, 7, 21, 7, 21, 11, 19, 13, 21, 15, 21, 18, 3, 18, 3, 15, 5, 13, 3, 11, 3, 7); Line(14, 10, 14, 12); Line(14, 14, 14, 16); break;
            case "again": Arc(4, 4, 16, 16, 0, 315); Line(20, 3, 20, 8, 15, 8); break;
            case "plus": Line(12, 4, 12, 20); Line(4, 12, 20, 12); break;
            case "star": case "favorite":
                Line(12, 2, 15, 8.5f, 22, 9.5f, 17, 14.5f, 18, 22, 12, 18.5f, 6, 22, 7, 14.5f, 2, 9.5f, 9, 8.5f);
                path.CloseFigure(); break;
            case "play": Line(6, 3, 21, 12, 6, 21); path.CloseFigure(); break;
        }
        using var m = new Matrix(size / 24 * _k, 0, 0, size / 24 * _k, x * _k, y * _k);
        path.Transform(m);
        if (name is "favorite" or "play") { using var fill = new SolidBrush(color); G.FillPath(fill, path); return; }
        using var pen = new Pen(color, 1.8f * size / 24 * _k) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        G.DrawPath(pen, path);
    }

    public void Image(Image image, RectangleF r)
    {
        var old = G.InterpolationMode; G.InterpolationMode = InterpolationMode.HighQualityBicubic;
        G.DrawImage(image, S(r)); G.InterpolationMode = old;
    }

    public void Text(string text, RectangleF r, float size, Color color, bool bold, ContentAlignment align = ContentAlignment.MiddleLeft, string? font = null)
    {
        var flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter |
            TextFormatFlags.EndEllipsis | TextFormatFlags.PreserveGraphicsClipping |
            (align == ContentAlignment.MiddleCenter ? TextFormatFlags.HorizontalCenter : align == ContentAlignment.MiddleRight ? TextFormatFlags.Right : TextFormatFlags.Left);
        TextRenderer.DrawText(G, text, _stage.FontOf(size, bold, font), Rectangle.Round(S(r)), color, flags);
    }
}

/// <summary>底图的模糊加饱和版本，给磨砂面板用。换底图时算一次。</summary>
internal static class Frost
{
    public static Bitmap Make(Bitmap source)
    {
        const int shrink = 8;
        int w = Math.Max(8, source.Width / shrink), h = Math.Max(8, source.Height / shrink);
        using var small = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(small))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBilinear; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(source, new Rectangle(0, 0, w, h));
        }
        var data = small.LockBits(new Rectangle(0, 0, w, h), System.Drawing.Imaging.ImageLockMode.ReadWrite, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        var px = new byte[data.Stride * h];
        Marshal.Copy(data.Scan0, px, 0, px.Length);
        for (int pass = 0; pass < 3; pass++) { Box(px, data.Stride, w, h, 4, 2); Box(px, 4, h, w, data.Stride, 2); }
        for (int i = 0; i + 3 < px.Length; i += 4)
        {
            float b = px[i], gr = px[i + 1], r = px[i + 2], y = 0.114f * b + 0.587f * gr + 0.299f * r;
            px[i] = Clip(y + (b - y) * 1.4f); px[i + 1] = Clip(y + (gr - y) * 1.4f); px[i + 2] = Clip(y + (r - y) * 1.4f); px[i + 3] = 255;
        }
        Marshal.Copy(px, 0, data.Scan0, px.Length);
        small.UnlockBits(data);
        var result = new Bitmap(source.Width, source.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(result))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            using var edge = new System.Drawing.Imaging.ImageAttributes();
            edge.SetWrapMode(WrapMode.TileFlipXY);
            g.DrawImage(small, new Rectangle(0, 0, result.Width, result.Height), 0, 0, w, h, GraphicsUnit.Pixel, edge);
        }
        return result;
    }

    static byte Clip(float v) => v < 0 ? (byte)0 : v > 255 ? (byte)255 : (byte)v;

    /// <summary>沿一个方向做均值模糊：rowStep 是换行步长，step 是沿线步长。</summary>
    static void Box(byte[] px, int rowStep, int length, int rows, int step, int radius)
    {
        var line = new byte[length * 3];
        for (int r = 0; r < rows; r++)
        {
            int at = r * rowStep;
            for (int i = 0; i < length; i++) for (int c = 0; c < 3; c++) line[i * 3 + c] = px[at + i * step + c];
            for (int c = 0; c < 3; c++)
            {
                int sum = 0;
                for (int i = -radius; i <= radius; i++) sum += line[Math.Max(0, Math.Min(length - 1, i)) * 3 + c];
                for (int i = 0; i < length; i++)
                {
                    px[at + i * step + c] = (byte)(sum / (radius * 2 + 1));
                    sum += line[Math.Min(length - 1, i + radius + 1) * 3 + c] - line[Math.Max(0, i - radius) * 3 + c];
                }
            }
        }
    }
}
