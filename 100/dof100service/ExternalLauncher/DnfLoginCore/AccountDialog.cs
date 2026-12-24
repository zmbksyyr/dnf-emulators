using System.Drawing.Drawing2D;
using System.Net;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Text.RegularExpressions;

namespace DnfLogin;

/// <summary>
/// 登录卡「注册账号 / 修改密码」的自绘小窗（与主登录器同一套深色玻璃风格）。
/// 注册走云服现有的 POST /api/register；改密走账号自助服务 POST /api/change-password（端口见 PasswordPort）。
/// </summary>
internal sealed class AccountDialog : Form
{
    public enum Mode { Register, ChangePassword }

    [DataContract]
    sealed class ChangePasswordRequest
    {
        [DataMember(Name = "account")] public string Account { get; set; } = "";
        [DataMember(Name = "oldPassword")] public string OldPassword { get; set; } = "";
        [DataMember(Name = "newPassword")] public string NewPassword { get; set; } = "";
    }

    sealed class Field
    {
        public string Label = "";
        public TextBox Box = null!;
        public int Top;
        public string Cue = "";
    }

    const int W = 520, Pad = 32, BoxH = 48, RowStep = 82, FirstTop = 128;
    const int SubmitW = 140, SubmitH = 46;
    const int FieldBoxOffset = 22;

    static readonly Regex AccountPattern = new("^[a-z0-9_]{2,16}$", RegexOptions.Compiled);
    static readonly Color PanelLine = Color.FromArgb(30, 255, 255, 255);

    readonly Mode _mode;
    readonly string _server;
    readonly int _httpPort, _passwordPort;
    readonly TextBox _account = NewBox(), _old = NewBox(), _new = NewBox(), _confirm = NewBox();
    readonly GlassButton _submit = new() { Text = "注册并填入" };
    readonly GlassLink _cancel = new() { Text = "取消" };
    readonly List<Field> _fields = new();
    readonly Font _titleFont = MakeFont(24f, FontStyle.Bold);
    readonly Font _subFont = MakeFont(12.5f);
    readonly Font _labelFont = MakeFont(12.5f);
    readonly Font _messageFont = MakeFont(12.5f);
    readonly Font _buttonFont = MakeFont(17f, FontStyle.Bold);
    RectangleF _closeRect;
    int _messageTop, _buttonsTop;
    string _messageText = "";
    Color _messageColor = UiTheme.Danger;
    bool _busy, _closeHover;

    public string Account => _account.Text.Trim().ToLowerInvariant();
    public string OldPassword => _old.Text;
    public string NewPassword => _new.Text;
    internal string MessageText => _messageText;

    [DllImport("user32.dll")] static extern bool ReleaseCapture();
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);

    static Font MakeFont(float px, FontStyle style = FontStyle.Regular)
    {
        try { return new Font("Microsoft YaHei UI", px, style, GraphicsUnit.Pixel); }
        catch (ArgumentException) { return new Font(FontFamily.GenericSansSerif, px, style, GraphicsUnit.Pixel); }
    }

    static TextBox NewBox() => new()
    {
        BorderStyle = BorderStyle.None,
        BackColor = Color.FromArgb(19, 20, 25),
        ForeColor = UiTheme.TextPrimary,
        Font = new Font("Microsoft YaHei UI", 15f, FontStyle.Regular, GraphicsUnit.Pixel),
        UseSystemPasswordChar = false,
        TabStop = true,
    };

    public AccountDialog(Mode mode, string account, string oldPassword, string newPassword,
        string server, int httpPort, int passwordPort)
    {
        _mode = mode;
        _server = server;
        _httpPort = httpPort;
        _passwordPort = passwordPort;

        Text = mode == Mode.Register ? "注册账号" : "修改密码";
        Font = new Font("Microsoft YaHei UI", 10f);
        BackColor = Color.FromArgb(15, 16, 21);
        ForeColor = UiTheme.TextPrimary;
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        KeyPreview = true;
        DoubleBuffered = true;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);

        _account.Text = account ?? "";
        _old.Text = oldPassword ?? "";
        _new.Text = newPassword ?? "";
        _old.UseSystemPasswordChar = true;
        _new.UseSystemPasswordChar = true;
        _confirm.UseSystemPasswordChar = true;

        int top = FirstTop;
        _fields.Add(new Field { Label = "账号", Box = _account, Top = top, Cue = "2~16 位小写字母/数字/下划线" });
        top += RowStep;
        if (mode == Mode.ChangePassword)
        {
            _fields.Add(new Field { Label = "原密码", Box = _old, Top = top, Cue = "请输入原密码" });
            top += RowStep;
        }
        _fields.Add(new Field { Label = mode == Mode.Register ? "密码" : "新密码", Box = _new, Top = top, Cue = mode == Mode.Register ? "4~64 位密码" : "4~64 位新密码" });
        top += RowStep;
        _fields.Add(new Field { Label = "确认密码", Box = _confirm, Top = top, Cue = "再输入一次密码" });

        _messageTop = top + RowStep - 2;
        _buttonsTop = _messageTop + 41;
        ClientSize = new Size(W, _buttonsTop + SubmitH + 24);

        _closeRect = new RectangleF(W - 54f, 18f, 32f, 32f);
        _submit.Text = mode == Mode.Register ? "注册并填入" : "确认修改";
        _submit.Font = _buttonFont;
        _cancel.Font = _subFont;
        _submit.TabIndex = 0;
        _cancel.TabIndex = 1;
        _cancel.AccessibleName = "取消";

        foreach (var f in _fields)
        {
            Controls.Add(f.Box);
            f.Box.Enter += (_, _) => Invalidate();
            f.Box.Leave += (_, _) => Invalidate();
            f.Box.TextChanged += (_, _) =>
            {
                if (_messageText.Length > 0) { _messageText = ""; Invalidate(); }
            };
            string cue = f.Cue;
            f.Box.HandleCreated += (_, _) => { try { SendMessage(f.Box.Handle, 0x1501, (IntPtr)1, cue); } catch { } };
        }
        Controls.Add(_submit);
        Controls.Add(_cancel);

        _submit.BackColor = UiTheme.Accent;
        _submit.Click += async (_, _) => await SubmitAsync();
        _cancel.Click += (_, _) => { if (!_busy) { DialogResult = DialogResult.Cancel; Close(); } };

        LayoutFields();
    }

    void LayoutFields()
    {
        foreach (var f in _fields)
        {
            int th = f.Box.PreferredHeight;
            f.Box.SetBounds(Pad + 16, f.Top + FieldBoxOffset + (BoxH - th) / 2, W - Pad * 2 - 32, th);
        }
        _submit.SetBounds(W - Pad - SubmitW, _buttonsTop, SubmitW, SubmitH);
        _cancel.SetBounds(W - Pad - SubmitW - 96, _buttonsTop, 80, SubmitH);
    }

    protected override CreateParams CreateParams
    {
        get { var cp = base.CreateParams; cp.ClassStyle |= 0x20000; return cp; }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        using var path = UiTheme.RoundRect(new RectangleF(0, 0, Width, Height), 16f);
        Region = new Region(path);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (string.IsNullOrEmpty(_account.Text)) _account.Focus();
        else if (_mode == Mode.ChangePassword && _old.Text.Length == 0) _old.Focus();
        else _new.Focus();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _titleFont.Dispose(); _subFont.Dispose(); _labelFont.Dispose();
            _messageFont.Dispose(); _buttonFont.Dispose();
        }
        base.Dispose(disposing);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

        using (var bg = new LinearGradientBrush(new Rectangle(0, 0, Math.Max(1, Width), Math.Max(1, Height)),
                   Color.FromArgb(25, 26, 34), Color.FromArgb(12, 13, 17), 90f))
            g.FillRectangle(bg, ClientRectangle);

        // 标题：红色竖条 + 大标题 + 灰色说明。
        using (var bar = new SolidBrush(UiTheme.Accent))
            g.FillRectangle(bar, Pad, 28, 4, 26);
        TextRenderer.DrawText(g, _mode == Mode.Register ? "注册新账号" : "修改登录密码", _titleFont,
            new Rectangle(Pad + 14, 24, W - Pad * 2 - 60, 36), UiTheme.TextPrimary,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);

        string subtitle = _mode == Mode.Register
            ? "账号 2~16 位小写字母/数字/下划线，密码 4~64 位。\n注册成功后，账号和密码会自动填入登录框。"
            : "先验证原密码，再设置新密码。\n改密成功后，请用新密码重新进入游戏。";
        TextRenderer.DrawText(g, subtitle, _subFont,
            new Rectangle(Pad, 68, W - Pad * 2, 42), UiTheme.TextTertiary,
            TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);

        using (var line = new Pen(PanelLine, 1f))
            g.DrawLine(line, Pad, 116, W - Pad, 116);

        foreach (var f in _fields)
        {
            TextRenderer.DrawText(g, f.Label, _labelFont, new Rectangle(Pad, f.Top, W - Pad * 2, 20),
                UiTheme.TextSecondary, TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
            var box = new RectangleF(Pad, f.Top + FieldBoxOffset, W - Pad * 2, BoxH);
            bool focus = f.Box.Focused;
            UiTheme.FillRound(g, box, 10f, UiTheme.InputBack);
            UiTheme.DrawRound(g, box, 10f,
                focus ? Color.FromArgb(225, UiTheme.Accent) : Color.FromArgb(36, 255, 255, 255),
                focus ? 1.6f : 1f);
        }

        if (_messageText.Length > 0)
        {
            TextRenderer.DrawText(g, _messageText, _messageFont,
                new Rectangle(Pad, _messageTop, W - Pad * 2, 26), _messageColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis |
                TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
        }

        // 自绘关闭按钮（悬停有圆角底）。
        if (_closeHover) UiTheme.FillRound(g, _closeRect, 8f, Color.FromArgb(30, 255, 255, 255));
        using (var pen = new Pen(_closeHover ? UiTheme.TextPrimary : UiTheme.TextTertiary, 1.7f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
        {
            float cx = _closeRect.X + _closeRect.Width / 2f, cy = _closeRect.Y + _closeRect.Height / 2f;
            g.DrawLine(pen, cx - 5f, cy - 5f, cx + 5f, cy + 5f);
            g.DrawLine(pen, cx + 5f, cy - 5f, cx - 5f, cy + 5f);
        }
        using (var border = new Pen(Color.FromArgb(46, 255, 255, 255), 1f))
            g.DrawRectangle(border, 0.5f, 0.5f, Width - 1f, Height - 1f);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape)
        {
            if (!_busy) { DialogResult = DialogResult.Cancel; Close(); }
            return true;
        }
        if (keyData == Keys.Enter)
        {
            if (!_busy) _ = SubmitAsync();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        bool hover = _closeRect.Contains(e.Location);
        var wanted = hover ? Cursors.Hand : Cursors.Default;
        if (Cursor != wanted) Cursor = wanted;
        if (hover != _closeHover) { _closeHover = hover; Invalidate(); }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_closeHover) { _closeHover = false; Invalidate(); }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        if (_closeRect.Contains(e.Location))
        {
            if (!_busy) { DialogResult = DialogResult.Cancel; Close(); }
            return;
        }
        ReleaseCapture();
        SendMessage(Handle, 0xA1, (IntPtr)0x2, IntPtr.Zero);
    }

    void ShowError(string text)
    {
        _messageColor = UiTheme.Danger;
        _messageText = text ?? "";
        Invalidate();
    }

    void ShowStatus(string text, Color color)
    {
        _messageColor = color;
        _messageText = text ?? "";
        Invalidate();
    }

    async Task SubmitAsync()
    {
        if (_busy) return;
        string account = _account.Text.Trim().ToLowerInvariant();
        string next = _new.Text;
        if (!AccountPattern.IsMatch(account)) { ShowError("账号需 2~16 位小写字母/数字/下划线。"); _account.Focus(); return; }
        if (next.Length is < 4 or > 64) { ShowError("密码需 4~64 位。"); _new.Focus(); return; }
        if (next != _confirm.Text) { ShowError("两次输入的密码不一致。"); _confirm.Focus(); return; }
        if (_mode == Mode.ChangePassword && _old.Text.Length == 0) { ShowError("请输入原密码。"); _old.Focus(); return; }

        _busy = true;
        _submit.Enabled = false;
        _cancel.Enabled = false;
        ShowStatus(_mode == Mode.Register ? "正在注册…" : "正在修改密码…", UiTheme.TextSecondary);
        try
        {
            string url, json;
            if (_mode == Mode.Register)
            {
                url = $"http://{_server}:{_httpPort}/api/register";
                json = LoginForm.ToJson(new LoginForm.AuthRequest { Account = account, Password = next });
            }
            else
            {
                url = $"http://{_server}:{_passwordPort}/api/change-password";
                json = LoginForm.ToJson(new ChangePasswordRequest
                {
                    Account = account, OldPassword = _old.Text, NewPassword = next,
                });
            }

            var result = await Task.Run(() => LoginForm.PostJson(url, json));
            LoginForm.AuthResponse? root = null;
            try { root = LoginForm.FromJson<LoginForm.AuthResponse>(result.Body); }
            catch (SerializationException) { }
            if (root == null)
            {
                ShowError(_mode == Mode.ChangePassword && result.Status == 404
                    ? "服务器还没有改密接口（HTTP 404），请联系服主更新服务端。"
                    : $"服务器返回异常（HTTP {result.Status}）。");
                return;
            }
            if (!root.Ok)
            {
                ShowError(root.Message ?? $"请求失败（HTTP {result.Status}）。");
                return;
            }

            _busy = false;
            DialogResult = DialogResult.OK;
            Close();
        }
        catch (Exception ex) when (ex is WebException or IOException or System.Net.Sockets.SocketException)
        {
            ShowError("连不上服务器：" + ex.Message);
        }
        catch (Exception ex)
        {
            ShowError("操作失败：" + ex.Message);
        }
        finally
        {
            _busy = false;
            if (!IsDisposed) { _submit.Enabled = true; _cancel.Enabled = true; }
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (_busy) { e.Cancel = true; return; }
        base.OnFormClosing(e);
    }
}
