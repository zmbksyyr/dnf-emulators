using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Net;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;

namespace DnfLogin;

/// <summary>
/// 外网登录器：账号密码 → 云服 HTTP /api/login 换令牌 → 本机 127.0.0.2 开频道转发 →
/// 精简启动器带令牌和转发端口启动游戏。游戏端口由服务端下发公网地址，客户端直连云服。
/// 频道转发要一直开着（回选角、切频道会重新走 7001），所以玩的时候不要关这个窗口。
/// 界面：清晰底图 + 近黑半透明玻璃卡片，只保留公告、账号、密码、记住密码、进入游戏。
/// 展示文案可由七牛 dnf100-login/ui.json 下发（品牌 / 游戏名 / 区服 / 副标题 / 公告）。
/// </summary>
internal sealed class LoginForm : Form, IMessageFilter
{
    [DataContract]
    internal sealed class LoginSettings
    {
        [DataMember(Name = "Server")] public string Server { get; set; } = "";
        [DataMember(Name = "HttpPort")] public int HttpPort { get; set; } = 7000;
        // 账号自助服务（改密）端口；云服 7002。0/缺省以外的无效值会回退 7002。
        [DataMember(Name = "PasswordPort")] public int PasswordPort { get; set; } = 7002;
        [DataMember(Name = "Account")] public string Account { get; set; } = "";
        [DataMember(Name = "ClientDir")] public string ClientDir { get; set; } = @"";
        // 已接受过的七牛引导档 issued；防止 CDN 旧缓存把更新状态倒回去。
        [DataMember(Name = "BootstrapIssued")] public long BootstrapIssued { get; set; }
        // 记住密码：勾选后登录成功才把密码用 DPAPI（当前 Windows 用户）加密后写入本文件。
        [DataMember(Name = "RememberPassword")] public bool RememberPassword { get; set; }
        [DataMember(Name = "SavedPassword")] public string SavedPassword { get; set; } = "";
        // 本地公告兜底（远端 ui.json 不可用、也没有缓存时才用）；通常由程序维护。
        [DataMember(Name = "Notices")] public string[] Notices { get; set; } = Array.Empty<string>();
    }

    [DataContract]
    internal sealed class AuthRequest
    {
        [DataMember(Name = "account")] public string Account { get; set; } = "";
        [DataMember(Name = "password")] public string Password { get; set; } = "";
    }

    [DataContract]
    internal sealed class AuthResponse
    {
        [DataMember(Name = "ok")] public bool Ok { get; set; }
        [DataMember(Name = "message")] public string? Message { get; set; }
        [DataMember(Name = "ticket")] public string? Ticket { get; set; }
        [DataMember(Name = "channelPort")] public int ChannelPort { get; set; }
    }

    internal sealed class HttpResult
    {
        public int Status;
        public string Body = "";
    }

    // ── 版式（逻辑像素，窗口按比例缩到实际 ClientSize） ──────────────────────────
    const int DesignW = 1447, DesignH = 785;
    const float PanelTop = 146f, PanelW = 372f, PanelH = 558f, PanelRadius = 20f, PadX = 32f;
    const float InnerW = PanelW - PadX * 2f;
    static readonly RectangleF NoticeRect = new(636f, PanelTop, PanelW, PanelH);
    // 登录卡片与公告卡片同高：内容按舒适间距重新分布，不再挤在卡片上半截。
    static readonly RectangleF LoginRect = new(1032f, PanelTop, PanelW, PanelH);
    static readonly RectangleF MinimizeRect = new(DesignW - 112f, 16f, 44f, 32f);
    static readonly RectangleF CloseRect = new(DesignW - 62f, 16f, 44f, 32f);
    // 右上角常驻的「导出诊断包」入口：不用先点登录，日志没展开也能导出。
    static readonly RectangleF DiagRect = new(DesignW - 112f - 12f - 116f, 16f, 116f, 32f);
    // 登录开始后在左侧展开的大幅日志区；默认隐藏，不挡右侧登录卡片和公告卡片。
    static readonly RectangleF LogPanelRect = new(36f, 110f, 578f, 622f);
    static readonly RectangleF LogCloseRect = new(LogPanelRect.Right - 72f, LogPanelRect.Y + 10f, 54f, 30f);

    // 卡片内相对坐标。参考 WeGame 的纵向节奏：表单略下移、主按钮收在卡片下部，
    // 底边留约 96px；登录提示放在按钮上方，既不压按钮，也不在按钮下方另起一块空区。
    const float RelBoxAccount = 146f, RelBoxPassword = 218f, InputH = 58f;
    const float RelRemember = 286f, RelStatus = 326f, RelStatusH = 56f;
    const float RelButton = 400f, RelButtonH = 62f;
    // 系统切换全屏 / 最小化 / 跨屏移动时，窗口可能瞬时报告 0 宽；界面字体不能跟着变成 0。
    const float MinUiScale = 0.05f;

    // ── 状态 ────────────────────────────────────────────────────────────────────
    readonly string _home;
    readonly string _settingsPath;
    readonly string _uiCachePath;
    readonly LoginSettings _s;
    readonly string[] _startupArgs;
    readonly bool _wasUpdated;
    UiTexts _ui = new();
    readonly TextBox _account = new()
    {
        BorderStyle = BorderStyle.None, BackColor = UiTheme.InputBack, ForeColor = UiTheme.TextPrimary,
        MaxLength = 16,
    };
    readonly TextBox _password = new()
    {
        BorderStyle = BorderStyle.None, BackColor = UiTheme.InputBack, ForeColor = UiTheme.TextPrimary,
        MaxLength = 64, UseSystemPasswordChar = true,
    };
    readonly GlassCheckBox _remember = new() { Text = "记住密码" };
    readonly GlassButton _start = new() { Text = "进入游戏" };
    readonly GlassLink _registerLink = new() { Text = "注册账号", AccessibleName = "注册账号" };
    readonly GlassLink _changePasswordLink = new() { Text = "修改密码", AccessibleName = "修改密码" };

    ChannelGateway? _gateway;
    bool _busy;
    bool _checkingUpdate;
    // 1.6.0 起强制更新：检查更新成功并确认已是最新之前，不允许登录。
    bool _updateBlocked = true;
    string _updateGateText = "正在检查更新，完成后才能进入游戏…";
    readonly System.Windows.Forms.Timer _updateRetryTimer = new() { Interval = 8000 };
    bool _exiting;
    bool _diagHover;
    bool _exportingDiag;
    readonly DateTime _startedAt = DateTime.Now;
    readonly List<DiagEntry> _diagLog = new();   // 本次会话全量日志，界面清空 / 收起都不影响它
    string? _lastUpdateStatus;
    int? _launcherExitCode;
    int _lastChannelPort;
    bool _launcherRunning;
    string? _sessionTicket;                     // 只为导出诊断包时做字面量脱敏，从不写日志

    float _scale = 1f;
    string _statusText = "";
    Color _statusColor = UiTheme.TextTertiary;
    float _noticeScroll, _noticeMaxScroll;
    readonly List<LogEntry> _logEntries = new();
    bool _logVisible, _logFollow = true, _logDragging, _logCloseHover;
    float _logScroll, _logMaxScroll, _logDragOffset;
    RectangleF _logTrackPx, _logThumbPx;
    Bitmap? _bgCache;
    int _titleHover; // 0 无、1 最小化、2 关闭
    readonly Dictionary<(int Px, FontStyle Style, string Family), Font> _fonts = new();

    sealed class LogEntry
    {
        public string Time = "";
        public string Text = "";
        public Color Color;
    }

    sealed class DiagEntry
    {
        public string Time = "";
        public string Text = "";
        public bool Diagnostic;
    }

    public LoginForm(string? home = null, bool wasUpdated = false, string[]? startupArgs = null)
    {
        _home = Directory.Exists(home) ? Path.GetFullPath(home!) : AppContext.BaseDirectory;
        _settingsPath = Path.Combine(_home, "dnflogin.local.json");
        _uiCachePath = Path.Combine(_home, "dnflogin.ui.cache.json");
        _startupArgs = startupArgs ?? Array.Empty<string>();
        _wasUpdated = wasUpdated;
        _s = LoadSettings();

        // 文案的优先级：内置默认 → 本地兜底 → 上次成功的远端缓存；启动后再用远端最新值覆盖。
        _ui = new UiTexts();
        if (_s.Notices != null && _s.Notices.Length > 0) _ui.Notices = (string[])_s.Notices.Clone();
        var cached = RemoteUi.LoadCache(_uiCachePath);
        if (cached != null) _ui.Apply(cached);

        Text = WindowTitle();
        Font = new Font(UiTheme.FontName, 9f);
        AutoScaleMode = AutoScaleMode.None;
        ClientSize = new Size(DesignW, DesignH);
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.None;
        MaximizeBox = false;
        MinimizeBox = false;
        KeyPreview = true;
        BackColor = Color.FromArgb(11, 12, 15);
        DoubleBuffered = true;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        try { Icon = Icon.ExtractAssociatedIcon(SelfUpdate.ExecutablePath) ?? Icon; } catch { /* 用默认图标 */ }

        _account.TabIndex = 0;
        _password.TabIndex = 1;
        _remember.TabIndex = 2;
        _start.TabIndex = 3;
        _remember.AccessibleName = "记住密码";
        _start.AccessibleName = "进入游戏";
        _account.AccessibleName = "账号";
        _password.AccessibleName = "密码";

        Controls.AddRange(new Control[] { _account, _password, _remember, _registerLink, _changePasswordLink, _start });

        _account.Text = _s.Account ?? "";
        _remember.Checked = _s.RememberPassword;
        if (_s.RememberPassword && !string.IsNullOrEmpty(_s.SavedPassword))
        {
            string? pwd = UnprotectPassword(_s.SavedPassword);
            if (!string.IsNullOrEmpty(pwd)) _password.Text = pwd;
        }

        _account.HandleCreated += (_, _) => SetCue(_account, "请输入账号");
        _password.HandleCreated += (_, _) => SetCue(_password, "请输入密码");
        _account.Enter += (_, _) => Invalidate();
        _account.Leave += (_, _) => Invalidate();
        _password.Enter += (_, _) => Invalidate();
        _password.Leave += (_, _) => Invalidate();
        _remember.CheckedChanged += (_, _) => OnRememberChanged();
        _start.Click += async (_, _) => await Run();
        _registerLink.Click += (_, _) => ShowRegisterDialog();
        _changePasswordLink.Click += (_, _) => ShowChangePasswordDialog();
        _updateRetryTimer.Tick += async (_, _) =>
        {
            if (!_updateBlocked || _checkingUpdate || _busy || _gateway != null) return;
            await CheckForUpdatesAsync(manual: false);
        };

        Shown += async (_, _) =>
        {
            Diag($"界面启动：v{Program.Version}，目录 {_home}，已更新={_wasUpdated}，参数 {DescribeStartupArgs()}");
            if (_wasUpdated) Append($"已更新到 v{Program.Version}。", Color.LimeGreen);
            _ = RefreshUiAsync();
            await CheckForUpdatesAsync(manual: false);
        };
        FormClosing += OnClosing;
        // 批处理用 -WindowStyle Hidden 隐藏 dotnet 黑窗时窗体也会继承隐藏状态，建好句柄后显式显示（同 MainForm）。
        HandleCreated += (_, _) => BeginInvoke((Action)(() => { ShowWindow(Handle, 5); SetForegroundWindow(Handle); }));
        // 滚轮由窗体按指针位置路由，输入框有焦点时也能滚左侧日志；不依赖窗体先拿到焦点。
        Application.AddMessageFilter(this);

        LayoutChildren();
        _statusText = "";
    }

    string WindowTitle() => $"{_ui.GameName} · {_ui.ZoneName} · 外网登录器 v{Program.Version}";

    protected override CreateParams CreateParams
    {
        get { var cp = base.CreateParams; cp.ClassStyle |= 0x20000; return cp; } // CS_DROPSHADOW
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Application.RemoveMessageFilter(this);
            _updateRetryTimer.Stop();
            _updateRetryTimer.Dispose();
        }
        base.Dispose(disposing);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (!IsHandleCreated || _account == null) return;
        // 最小化或窗口短暂变成 0 尺寸时保留上一份有效布局，等恢复到有效尺寸再重排。
        if (WindowState == FormWindowState.Minimized || ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
        _bgCache?.Dispose();
        _bgCache = null;
        LayoutChildren();
        Invalidate();
    }

    float ResolveScale()
    {
        float s = ClientSize.Width / (float)DesignW;
        if (float.IsNaN(s) || float.IsInfinity(s) || s < MinUiScale) s = MinUiScale;
        return s;
    }

    void LayoutChildren()
    {
        _scale = ResolveScale();

        _account.Font = UiFont(17f);
        _password.Font = UiFont(17f);
        _remember.Font = UiFont(14f);
        _start.Font = UiFont(25f, FontStyle.Bold);
        _registerLink.Font = UiFont(12.5f);
        _changePasswordLink.Font = UiFont(12.5f);

        float tbx = LoginRect.X + PadX + 46f;
        float tbw = InnerW - 46f - 16f;
        int ah = _account.Height, ph = _password.Height;
        _account.SetBounds(Px(tbx), Px(LoginRect.Y + RelBoxAccount) + (Px(InputH) - ah) / 2, Px(tbw), ah);
        _password.SetBounds(Px(tbx), Px(LoginRect.Y + RelBoxPassword) + (Px(InputH) - ph) / 2, Px(tbw), ph);
        _remember.SetBounds(Px(LoginRect.X + PadX - 2f), Px(LoginRect.Y + RelRemember), Px(108f), Px(32f));
        // 记住密码同一行、靠右：修改密码 · 注册账号（不挡输入框和主按钮）。
        const float regW = 60f, changeW = 68f, linkGap = 4f;
        float regX = LoginRect.X + PadX + InnerW - regW;
        _registerLink.SetBounds(Px(regX), Px(LoginRect.Y + RelRemember), Px(regW), Px(32f));
        _changePasswordLink.SetBounds(Px(regX - linkGap - changeW), Px(LoginRect.Y + RelRemember), Px(changeW), Px(32f));
        _start.SetBounds(Px(LoginRect.X + PadX), Px(LoginRect.Y + RelButton), Px(InnerW), Px(RelButtonH));
    }

    // ── 自绘 ────────────────────────────────────────────────────────────────────
    Font UiFont(float px, FontStyle style = FontStyle.Regular, string? family = null)
    {
        string fam = family ?? UiTheme.FontName;
        // key 至少为 1（0.1px）；Font 的 emSize=0 会直接抛 ArgumentException 中断界面消息循环。
        int key = Math.Max(1, (int)Math.Round(px * 10f * _scale));
        if (!_fonts.TryGetValue((key, style, fam), out var f))
        {
            try { f = new Font(fam, key / 10f, style, GraphicsUnit.Pixel); }
            catch (ArgumentException) { f = new Font(FontFamily.GenericSansSerif, key / 10f, style, GraphicsUnit.Pixel); }
            _fonts[(key, style, fam)] = f;
        }
        return f;
    }

    int Px(float v) => (int)Math.Round(v * _scale);
    RectangleF Px(RectangleF r) => new(r.X * _scale, r.Y * _scale, r.Width * _scale, r.Height * _scale);

    protected override void OnPaint(PaintEventArgs e)
    {
        if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        g.Clear(BackColor);

        DrawWallpaper(g);
        if (!_logVisible) DrawHero(g);
        DrawTopBar(g);
        DrawTitleButtons(g);
        DrawNoticePanel(g);
        DrawLoginPanel(g);
        if (_logVisible) DrawLogPanel(g);
    }

    void DrawWallpaper(Graphics g)
    {
        if (UiTheme.Background == null) return;
        if (_bgCache == null || _bgCache.Size != ClientSize)
        {
            _bgCache?.Dispose();
            _bgCache = new Bitmap(ClientSize.Width, ClientSize.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            using var cg = Graphics.FromImage(_bgCache);
            cg.Clear(BackColor);
            UiTheme.DrawCover(cg, UiTheme.Background, new Rectangle(Point.Empty, ClientSize));
        }
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode = PixelOffsetMode.None;
        g.DrawImageUnscaled(_bgCache, 0, 0);
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        // 顶部压暗（放顶栏），左侧一点暗角（让左下标题浮出来），右侧压暗（让两张卡片沉下去），底部压暗（放页脚）。
        var top = new Rectangle(0, 0, ClientSize.Width, Px(116));
        using (var b = new LinearGradientBrush(new Point(0, 0), new Point(0, Math.Max(1, top.Height)),
                   Color.FromArgb(148, 8, 9, 12), Color.FromArgb(0, 8, 9, 12)))
            g.FillRectangle(b, top);
        using (var b = new LinearGradientBrush(new Point(0, 0), new Point(Math.Max(1, Px(520)), 0),
                   Color.FromArgb(96, 8, 9, 12), Color.FromArgb(0, 8, 9, 12)))
            g.FillRectangle(b, new Rectangle(0, 0, Px(520), ClientSize.Height));
        using (var b = new LinearGradientBrush(new Point(Px(520), 0), new Point(ClientSize.Width, 0),
                   Color.FromArgb(0, 8, 9, 12), Color.FromArgb(92, 8, 9, 12)))
            g.FillRectangle(b, new Rectangle(Px(520), 0, ClientSize.Width - Px(520), ClientSize.Height));
        int bh = Px(236);
        using (var b = new LinearGradientBrush(new Point(0, ClientSize.Height - bh), new Point(0, ClientSize.Height),
                   Color.FromArgb(0, 8, 9, 12), Color.FromArgb(212, 8, 9, 12)))
            g.FillRectangle(b, new Rectangle(0, ClientSize.Height - bh, ClientSize.Width, bh));
    }

    /// <summary>左上角：小红点 + 品牌字。区服名放到副标题里，不在顶栏重复。</summary>
    void DrawTopBar(Graphics g)
    {
        float k = _scale;
        float x = 44f * k, top = 24f * k;
        UiTheme.FillRound(g, new RectangleF(x, top + 13f * k, 7f * k, 7f * k), 1.5f * k, UiTheme.Accent);

        var brandFont = UiFont(22f, FontStyle.Bold, UiTheme.LatinFont);
        var brandSize = TextRenderer.MeasureText(g, _ui.Brand, brandFont, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding);
        var brandRect = new Rectangle((int)(x + 18f * k), (int)top, brandSize.Width + Px(2f), brandSize.Height);
        TextRenderer.DrawText(g, _ui.Brand, brandFont, brandRect, UiTheme.TextPrimary,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
    }

    /// <summary>左下角主标题：细红短线 + 粗体大标题（第一版的字重）+ 一行副标题。只做装饰，不带点击入口。</summary>
    void DrawHero(Graphics g)
    {
        float k = _scale;
        float x = 46f * k;
        float top = 616f * k;

        UiTheme.FillRound(g, new RectangleF(x, top, 26f * k, 3f * k), 1.5f * k, UiTheme.Accent);

        float px = 40f;
        Font heroFont = UiFont(px, FontStyle.Bold);
        Size heroSize = TextRenderer.MeasureText(g, _ui.GameName, heroFont, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding);
        while (heroSize.Width > 560f * k && px > 24f)
        {
            px -= 2f;
            heroFont = UiFont(px, FontStyle.Bold);
            heroSize = TextRenderer.MeasureText(g, _ui.GameName, heroFont, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding);
        }
        float heroTop = top + 16f * k;
        TextRenderer.DrawText(g, _ui.GameName, heroFont, new Point((int)x, (int)heroTop), UiTheme.TextPrimary,
            TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
        TextRenderer.DrawText(g, _ui.Subtitle, UiFont(13.5f), new Point((int)x, (int)(heroTop + heroSize.Height + 2f * k)),
            Color.FromArgb(222, 211, 216, 226), TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
    }

    void DrawTitleButtons(Graphics g)
    {
        float k = _scale;
        var min = Px(MinimizeRect);
        var close = Px(CloseRect);
        if (_titleHover == 1) UiTheme.FillRound(g, min, 6f * k, Color.FromArgb(24, 255, 255, 255));
        if (_titleHover == 2) UiTheme.FillRound(g, close, 6f * k, Color.FromArgb(200, 178, 48, 40));
        if (_diagHover) UiTheme.FillRound(g, Px(DiagRect), 6f * k, Color.FromArgb(30, 255, 255, 255));
        DrawCentered(g, _exportingDiag ? "正在导出…" : "导出诊断包", UiFont(12.5f), DiagRect,
            _diagHover ? UiTheme.TextPrimary : UiTheme.TextSecondary);

        using var pen = new Pen(_titleHover == 2 ? Color.White : Color.FromArgb(195, 225, 228, 235), Math.Max(1.2f, 1.4f * k))
        {
            StartCap = LineCap.Round, EndCap = LineCap.Round,
        };
        float mcx = min.X + min.Width / 2f, mcy = min.Y + min.Height / 2f;
        g.DrawLine(pen, mcx - 6f * k, mcy, mcx + 6f * k, mcy);
        float ccx = close.X + close.Width / 2f, ccy = close.Y + close.Height / 2f;
        float d = 5f * k;
        g.DrawLine(pen, ccx - d, ccy - d, ccx + d, ccy + d);
        g.DrawLine(pen, ccx + d, ccy - d, ccx - d, ccy + d);
    }

    void DrawCard(Graphics g, RectangleF logical, int topAlpha, int bottomAlpha)
    {
        float k = _scale;
        var r = Px(logical);
        UiTheme.DrawShadow(g, r, PanelRadius * k, 20f * k);
        UiTheme.FillRoundGradient(g, r, PanelRadius * k,
            Color.FromArgb(topAlpha, 15, 16, 21), Color.FromArgb(bottomAlpha, 15, 16, 21));
        UiTheme.DrawRoundGradient(g, r, PanelRadius * k,
            Color.FromArgb(52, 255, 255, 255), Color.FromArgb(18, 255, 255, 255), Math.Max(1f, k));
    }

    void DrawNoticePanel(Graphics g)
    {
        float k = _scale;
        DrawCard(g, NoticeRect, 206, 138);
        float lx = NoticeRect.X, ly = NoticeRect.Y;

        // 标题：红色细竖条 + 全服公告
        UiTheme.FillRound(g, new RectangleF((lx + 30f) * k, (ly + 26f) * k, 3f * k, 15f * k), 1.5f * k, UiTheme.Accent);
        TextRenderer.DrawText(g, "全服公告", UiFont(16f, FontStyle.Bold), new Rectangle(Px(lx + 42f), Px(ly + 17f), Px(220f), Px(31f)),
            UiTheme.TextPrimary, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);

        using (var line = new Pen(Color.FromArgb(20, 255, 255, 255), Math.Max(1f, k)))
            g.DrawLine(line, (lx + 30f) * k, (ly + 57f) * k, (lx + 342f) * k, (ly + 57f) * k);

        // 公告条目：小红点、自动换行文本、行间细分隔线；超出可滚轮滚动。
        var textFont = UiFont(14f);
        var flags = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.TextBoxControl;
        float left = (lx + 30f) * k, right = (lx + 342f) * k;
        float textLeft = (lx + 46f) * k;
        float contentTop = (ly + 76f) * k, contentBottom = (ly + PanelH - 24f) * k;
        int textW = Math.Max(20, (int)(right - textLeft));

        var lines = new List<string>();
        foreach (var n in _ui.Notices ?? Array.Empty<string>())
            if (!string.IsNullOrWhiteSpace(n)) lines.Add(n);

        float totalLogical = 0f;
        var heights = new int[lines.Count];
        for (int i = 0; i < lines.Count; i++)
        {
            heights[i] = TextRenderer.MeasureText(g, lines[i], textFont, new Size(textW, int.MaxValue), flags).Height + Px(22f);
            totalLogical += heights[i] / k;
        }
        float viewLogical = (contentBottom - contentTop) / k;
        _noticeMaxScroll = Math.Max(0f, totalLogical - viewLogical);
        if (_noticeScroll > _noticeMaxScroll) _noticeScroll = _noticeMaxScroll;
        if (_noticeScroll < 0f) _noticeScroll = 0f;

        var clip = g.Clip;
        g.SetClip(new RectangleF(left - 4f * k, contentTop, right - left + 8f * k, contentBottom - contentTop));
        float y = contentTop - _noticeScroll * k;
        for (int i = 0; i < lines.Count; i++)
        {
            int h = heights[i];
            if (y + h >= contentTop && y <= contentBottom)
            {
                int textH = h - Px(22f);
                using (var dot = new SolidBrush(UiTheme.Accent))
                    g.FillEllipse(dot, left + 2f * k, y + 11f * k + textH / 2f - 2f * k, 4f * k, 4f * k);
                TextRenderer.DrawText(g, lines[i], textFont,
                    new Rectangle((int)Math.Round(textLeft), (int)Math.Round(y + 11f * k), textW, h), UiTheme.TextPrimary, flags);
                if (i < lines.Count - 1)
                {
                    using var sep = new Pen(Color.FromArgb(15, 255, 255, 255), Math.Max(1f, k));
                    g.DrawLine(sep, left, y + h - 0.5f, right, y + h - 0.5f);
                }
            }
            y += h;
        }
        g.Clip = clip;

        if (_noticeMaxScroll > 0f)
        {
            float trackTop = contentTop, trackH = contentBottom - contentTop;
            float thumbH = Math.Max(28f * k, trackH * viewLogical / Math.Max(1f, totalLogical));
            float thumbY = trackTop + (trackH - thumbH) * (_noticeScroll / _noticeMaxScroll);
            UiTheme.FillRound(g, new RectangleF((lx + 352f) * k, thumbY, 3f * k, thumbH), 1.5f * k,
                Color.FromArgb(90, 255, 255, 255));
        }
    }

    void DrawLoginPanel(Graphics g)
    {
        float k = _scale;
        DrawCard(g, LoginRect, 218, 154);
        float lx = LoginRect.X, ly = LoginRect.Y;
        float cx = (lx + PanelW / 2f) * k;

        // 游戏名：粗体大字（第一版的字重），过长时自动缩小到卡片宽度以内。
        float namePx = 32f;
        Font nameFont = UiFont(namePx, FontStyle.Bold);
        Size nsz = TextRenderer.MeasureText(g, _ui.GameName, nameFont, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding);
        while (nsz.Width > 300f * k && namePx > 18f)
        {
            namePx -= 1f;
            nameFont = UiFont(namePx, FontStyle.Bold);
            nsz = TextRenderer.MeasureText(g, _ui.GameName, nameFont, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding);
        }
        TextRenderer.DrawText(g, _ui.GameName, nameFont,
            new Rectangle((int)Math.Round(cx - nsz.Width / 2f), Px(ly + 38f), nsz.Width, nsz.Height),
            UiTheme.TextPrimary, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);

        UiTheme.FillRound(g, new RectangleF(cx - 14f * k, (ly + 97f) * k, 28f * k, 2f * k), 1f * k, UiTheme.Accent);

        DrawField(g, RelBoxAccount, _account, lockIcon: false);
        DrawField(g, RelBoxPassword, _password, lockIcon: true);

        if (!string.IsNullOrEmpty(_statusText))
        {
            var sr = new Rectangle(Px(lx + PadX), Px(ly + RelStatus), Px(InnerW), Px(RelStatusH));
            TextRenderer.DrawText(g, _statusText, UiFont(12.5f), sr, _statusColor,
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding |
                TextFormatFlags.TextBoxControl | TextFormatFlags.EndEllipsis);
        }

    }

    void DrawLogPanel(Graphics g)
    {
        float k = _scale;
        var r = Px(LogPanelRect);
        DrawCard(g, LogPanelRect, 244, 249);

        // 标题栏：小红条 + 启动日志 + 收起按钮 + 跟随状态。
        UiTheme.FillRound(g, new RectangleF((LogPanelRect.X + 22f) * k, (LogPanelRect.Y + 16f) * k, 3f * k, 15f * k),
            1.5f * k, UiTheme.Accent);
        TextRenderer.DrawText(g, "启动日志", UiFont(16f, FontStyle.Bold),
            new Rectangle(Px(LogPanelRect.X + 34f), Px(LogPanelRect.Y + 10f), Px(250f), Px(30f)), UiTheme.TextPrimary,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
            TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);

        if (_logCloseHover) UiTheme.FillRound(g, Px(LogCloseRect), 6f * k, Color.FromArgb(34, 255, 255, 255));
        DrawCentered(g, "收起", UiFont(12.5f), LogCloseRect,
            _logCloseHover ? UiTheme.TextPrimary : UiTheme.TextSecondary);

        string follow = _logFollow ? $"自动跟随 · {_logEntries.Count} 条" : "已上翻 · 滚到底继续跟随";
        var hintFont = UiFont(12f);
        Size hintSize = TextRenderer.MeasureText(g, follow, hintFont, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding);
        int hintX = Math.Max(Px(LogPanelRect.X + 170f), Px(LogCloseRect.X - 12f) - hintSize.Width);
        TextRenderer.DrawText(g, follow, hintFont, new Point(hintX, Px(LogPanelRect.Y + 16f)), UiTheme.TextTertiary,
            TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);

        using (var line = new Pen(Color.FromArgb(22, 255, 255, 255), Math.Max(1f, k)))
            g.DrawLine(line, (LogPanelRect.X + 22f) * k, (LogPanelRect.Y + 46f) * k,
                (LogPanelRect.Right - 22f) * k, (LogPanelRect.Y + 46f) * k);

        // 日志正文：按宽度折行排版，把所有行接成一份可滚动内容。
        float contentLeft = r.X + 22f * k;
        float textLeft = contentLeft + 12f * k;
        float contentTop = Px(LogPanelRect.Y + 56f);
        float contentBottom = r.Bottom - 18f * k;
        int textW = Math.Max(40, (int)Math.Floor(r.Right - 42f * k - textLeft));
        float viewH = Math.Max(0f, contentBottom - contentTop);

        var logFont = UiFont(13.5f);
        var flags = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix |
                    TextFormatFlags.NoPadding | TextFormatFlags.TextBoxControl;
        var heights = new List<int>(_logEntries.Count);
        float total = 0f;
        foreach (var entry in _logEntries)
        {
            string full = entry.Time + "  " + entry.Text;
            int h = TextRenderer.MeasureText(g, full, logFont, new Size(textW, int.MaxValue), flags).Height + Px(6f);
            heights.Add(h);
            total += h;
        }

        _logMaxScroll = Math.Max(0f, total - viewH);
        if (_logFollow) _logScroll = _logMaxScroll;
        _logScroll = Math.Max(0f, Math.Min(_logScroll, _logMaxScroll));

        var clip = g.Clip;
        g.SetClip(new RectangleF(contentLeft, contentTop, r.Right - contentLeft - 4f * k, viewH));
        float y = contentTop - _logScroll;
        for (int i = 0; i < _logEntries.Count; i++)
        {
            float h = heights[i];
            if (y + h >= contentTop && y <= contentBottom)
            {
                var entry = _logEntries[i];
                using (var dot = new SolidBrush(entry.Color))
                    g.FillEllipse(dot, contentLeft, y + 7f * k, 4f * k, 4f * k);
                TextRenderer.DrawText(g, entry.Time + "  " + entry.Text, logFont,
                    new Rectangle((int)Math.Round(textLeft), (int)Math.Round(y), textW, heights[i]),
                    entry.Color, flags);
            }
            y += h;
            if (y > contentBottom) break;
        }
        g.Clip = clip;

        if (_logMaxScroll > 0f)
        {
            float trackW = 4f * k;
            float trackX = r.Right - 21f * k;
            float thumbH = Math.Max(28f * k, viewH * viewH / Math.Max(1f, total));
            float thumbY = contentTop + (viewH - thumbH) * (_logScroll / _logMaxScroll);
            _logTrackPx = new RectangleF(r.Right - 30f * k, contentTop, 24f * k, viewH);
            _logThumbPx = new RectangleF(trackX, thumbY, trackW, thumbH);
            UiTheme.FillRound(g, new RectangleF(trackX, contentTop, trackW, viewH), trackW / 2f,
                Color.FromArgb(22, 255, 255, 255));
            UiTheme.FillRound(g, _logThumbPx, trackW / 2f,
                _logDragging ? Color.FromArgb(190, 255, 255, 255) : Color.FromArgb(106, 255, 255, 255));
        }
        else
        {
            _logTrackPx = RectangleF.Empty;
            _logThumbPx = RectangleF.Empty;
        }
    }

    void DrawCentered(Graphics g, string text, Font font, RectangleF logical, Color color)
    {
        TextRenderer.DrawText(g, text, font, Rectangle.Round(Px(logical)), color,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
            TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
    }

    void DrawField(Graphics g, float relBoxY, TextBox tb, bool lockIcon)
    {
        float k = _scale;
        var box = new RectangleF((LoginRect.X + PadX) * k, (LoginRect.Y + relBoxY) * k, InnerW * k, InputH * k);
        bool focus = tb.Focused;
        UiTheme.FillRound(g, box, 10f * k, UiTheme.InputBack);
        UiTheme.DrawRound(g, box, 10f * k,
            focus ? Color.FromArgb(225, UiTheme.Accent) : Color.FromArgb(24, 255, 255, 255),
            focus ? Math.Max(1.4f, 1.5f * k) : Math.Max(1f, k));

        // 输入框左侧的小图标（自绘，无外部图片）
        float ix = box.X + 24f * k, iy = box.Y + box.Height / 2f;
        Color ic = focus ? UiTheme.AccentLight : Color.FromArgb(150, 160, 169, 184);
        using var pen = new Pen(ic, Math.Max(1.2f, 1.5f * k)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        if (lockIcon)
        {
            UiTheme.DrawRound(g, new RectangleF(ix - 7f * k, iy - 1f * k, 14f * k, 11f * k), 2.5f * k, ic, Math.Max(1.2f, 1.5f * k));
            g.DrawArc(pen, ix - 4.8f * k, iy - 8.5f * k, 9.6f * k, 12f * k, 180f, 180f);
            g.DrawLine(pen, ix - 4.8f * k, iy - 2.5f * k, ix - 4.8f * k, iy - 1f * k);
            g.DrawLine(pen, ix + 4.8f * k, iy - 2.5f * k, ix + 4.8f * k, iy - 1f * k);
            using var kb = new SolidBrush(ic);
            g.FillEllipse(kb, ix - 1.3f * k, iy + 3.2f * k, 2.6f * k, 2.6f * k);
        }
        else
        {
            float r = 4.2f * k;
            g.DrawEllipse(pen, ix - r, iy - 9.5f * k, r * 2f, r * 2f);
            g.DrawArc(pen, ix - 8.5f * k, iy - 0.5f * k, 17f * k, 16f * k, 200f, 140f);
        }
    }

    // ── 鼠标 / 键盘 ─────────────────────────────────────────────────────────────
    PointF ToLogical(MouseEventArgs e) => new(e.X / _scale, e.Y / _scale);

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        var p = ToLogical(e);
        if (DiagRect.Contains(p)) { BeginInvoke((Action)ExportDiagnosticsClick); return; }
        if (MinimizeRect.Contains(p)) { WindowState = FormWindowState.Minimized; return; }
        if (CloseRect.Contains(p)) { Close(); return; }
        if (_logVisible)
        {
            if (LogCloseRect.Contains(p)) { HideLog(); return; }
            if (_logMaxScroll > 0f && _logTrackPx.Contains(e.Location))
            {
                _logDragging = true;
                _logDragOffset = _logThumbPx.Contains(e.Location)
                    ? e.Y - _logThumbPx.Top
                    : _logThumbPx.Height / 2f;
                SetLogThumb(e.Y - _logDragOffset);
                Capture = true;
                Invalidate();
                return;
            }
            // 日志面板内不启动整窗拖动，避免看日志时把窗口拖走。
            if (LogPanelRect.Contains(p)) return;
        }
        // 无边框窗口：空白处按住即拖动。
        ReleaseCapture();
        SendMessage(Handle, 0xA1 /* WM_NCLBUTTONDOWN */, (IntPtr)0x2 /* HTCAPTION */, IntPtr.Zero);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button == MouseButtons.Left && _logDragging)
        {
            _logDragging = false;
            Capture = false;
            Invalidate();
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_logDragging)
        {
            if (e.Button == MouseButtons.Left) SetLogThumb(e.Y - _logDragOffset);
            return;
        }
        if (e.Button != MouseButtons.None) return;
        var p = ToLogical(e);
        int h = MinimizeRect.Contains(p) ? 1 : CloseRect.Contains(p) ? 2 : 0;
        bool closeHover = _logVisible && LogCloseRect.Contains(p);
        bool diagHover = DiagRect.Contains(p);
        bool hand = closeHover || diagHover || (_logVisible && _logMaxScroll > 0f && _logTrackPx.Contains(e.Location));
        bool changed = false;
        if (h != _titleHover) { _titleHover = h; changed = true; }
        if (closeHover != _logCloseHover) { _logCloseHover = closeHover; changed = true; }
        if (diagHover != _diagHover) { _diagHover = diagHover; changed = true; }
        var wantedCursor = hand ? Cursors.Hand : Cursors.Default;
        if (Cursor != wantedCursor) Cursor = wantedCursor;
        if (changed) Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_logDragging) return;
        bool changed = false;
        if (_titleHover != 0) { _titleHover = 0; changed = true; }
        if (_logCloseHover) { _logCloseHover = false; changed = true; }
        if (_diagHover) { _diagHover = false; changed = true; }
        Cursor = Cursors.Default;
        if (changed) Invalidate();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if (!HandleWheelAt(PointToClient(Cursor.Position), e.Delta)) base.OnMouseWheel(e);
    }

    // 输入框持有焦点时 WM_MOUSEWHEEL 不会自然落到窗体；按消息里的屏幕坐标路由给左侧日志。
    public bool PreFilterMessage(ref Message m)
    {
        if (m.Msg != 0x020A /* WM_MOUSEWHEEL */ || !IsHandleCreated || WindowState == FormWindowState.Minimized) return false;
        long wp = m.WParam.ToInt64(), lp = m.LParam.ToInt64();
        int delta = unchecked((short)((wp >> 16) & 0xFFFF));
        int x = unchecked((short)(lp & 0xFFFF));
        int y = unchecked((short)((lp >> 16) & 0xFFFF));
        return delta != 0 && HandleWheelAt(PointToClient(new Point(x, y)), delta);
    }

    bool HandleWheelAt(Point clientPoint, int delta)
    {
        var p = new PointF(clientPoint.X / _scale, clientPoint.Y / _scale);
        if (_logVisible && LogPanelRect.Contains(p))
        {
            if (_logMaxScroll > 0f) ScrollLogBy(delta);
            return true;
        }
        if (NoticeRect.Contains(p))
        {
            if (_noticeMaxScroll > 0f) ScrollNoticeBy(delta);
            return true;
        }
        return false;
    }

    void ScrollLogBy(int delta)
    {
        if (_logMaxScroll <= 0f) return;
        _logScroll = Math.Max(0f, Math.Min(_logMaxScroll, _logScroll - Math.Sign(delta) * 62f * _scale));
        _logFollow = _logScroll >= _logMaxScroll - 0.5f;
        Invalidate();
    }

    void ScrollNoticeBy(int delta)
    {
        _noticeScroll = Math.Max(0f, Math.Min(_noticeMaxScroll, _noticeScroll - Math.Sign(delta) * 48f));
        Invalidate();
    }

    void SetLogThumb(float thumbTop)
    {
        if (_logMaxScroll <= 0f) return;
        float travel = Math.Max(1f, _logTrackPx.Height - _logThumbPx.Height);
        float ratio = Math.Max(0f, Math.Min(1f, (thumbTop - _logTrackPx.Top) / travel));
        _logScroll = ratio * _logMaxScroll;
        _logFollow = ratio >= 0.999f;
        Invalidate();
    }

    void HideLog()
    {
        _logVisible = false;
        _logDragging = false;
        _logCloseHover = false;
        _logTrackPx = RectangleF.Empty;
        _logThumbPx = RectangleF.Empty;
        if (Capture) Capture = false;
        Cursor = Cursors.Default;
        Invalidate();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Enter)
        {
            if (!_busy) _ = Run();
            return true;
        }
        if (keyData == Keys.Escape)
        {
            Close();
            return true;
        }
        if (keyData == (Keys.Control | Keys.D))
        {
            ExportDiagnosticsClick();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    // ── 诊断包（右上角「导出诊断包」/ Ctrl+D） ─────────────────────────────────
    void ExportDiagnosticsClick()
    {
        if (_exportingDiag || IsDisposed) return;
        string path;
        using (var dlg = new SaveFileDialog
        {
            Title = "导出诊断包",
            Filter = "ZIP 压缩包 (*.zip)|*.zip",
            FileName = "DNF100-login-diagnostics-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".zip",
            AddExtension = true,
            OverwritePrompt = true,
            RestoreDirectory = true,
        })
        {
            try
            {
                string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                if (!string.IsNullOrEmpty(desktop) && Directory.Exists(desktop)) dlg.InitialDirectory = desktop;
            }
            catch { }
            try { if (dlg.ShowDialog(this) != DialogResult.OK) return; }
            catch (Exception ex) { Append("✘ 导出诊断包失败：" + ex.Message, Color.IndianRed); return; }
            path = dlg.FileName;
            if (string.IsNullOrWhiteSpace(path)) return;
        }

        _exportingDiag = true;
        Invalidate();
        try
        {
            string? error = ExportDiagnostics(path);
            if (error == null)
            {
                DialogResult open = DialogResult.No;
                try
                {
                    open = MessageBox.Show(this,
                        "诊断包已导出：\n" + path + "\n\n要打开所在文件夹吗？",
                        "导出诊断包", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
                }
                catch { }
                if (open == DialogResult.Yes) RevealInExplorer(path);
            }
            else
            {
                try { MessageBox.Show(this, "导出诊断包失败：\n" + error, "导出诊断包", MessageBoxButtons.OK, MessageBoxIcon.Error); } catch { }
            }
        }
        finally
        {
            _exportingDiag = false;
            Invalidate();
        }
    }

    static void RevealInExplorer(string path)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + path + "\"") { UseShellExecute = true }); } catch { }
    }

    /// <summary>
    /// 生成并落盘诊断包。成功返回 null；失败返回错误文案（同时写进界面日志与诊断日志，不弹窗，方便自动化直接调用）。
    /// </summary>
    internal string? ExportDiagnostics(string path)
    {
        try
        {
            var files = BuildDiagnosticsExtraFiles();
            var info = BuildDiagnosticsInfo();
            info.Add(new KeyValuePair<string, string>("附加日志",
                files.Count == 0 ? "(未找到 minilauncher.log / dnflogin-error.log)" : string.Join("、", files.Select(f => f.Key))));
            string runtimeLog = BuildRuntimeLogText();

            // 字面量兜底：密码、DPAPI 密文、本次登录票据即使某天被别的日志带出来，也不会进包。
            var secrets = new List<string>();
            if (_password.Text.Length > 0) secrets.Add(_password.Text);
            if (!string.IsNullOrEmpty(_s.SavedPassword)) secrets.Add(_s.SavedPassword);
            if (!string.IsNullOrEmpty(_sessionTicket)) secrets.Add(_sessionTicket!);

            string written = DiagnosticsPack.Create(path, "DNF100 外网登录器", Program.Version,
                runtimeLog, info, files, secrets);
            Append("诊断包已导出：" + written, Color.LimeGreen);
            return null;
        }
        catch (Exception ex)
        {
            Diag("导出诊断包失败：" + ex);
            Append("✘ 导出诊断包失败：" + ex.Message, Color.IndianRed);
            return ex.Message;
        }
    }

    string BuildRuntimeLogText()
    {
        var sb = new StringBuilder();
        sb.Append("DNF100 外网登录器 v").Append(Program.Version)
          .Append(" 运行日志（本次会话；[诊断] 级条目只进诊断包，不显示在界面）").Append(Environment.NewLine);
        sb.Append("启动时间: ").Append(_startedAt.ToString("yyyy-MM-dd HH:mm:ss")).Append(Environment.NewLine);
        int count = 0;
        lock (_diagLog)
        {
            foreach (var entry in _diagLog)
            {
                string text = (entry.Text ?? "").Replace("\r\n", "\n").Replace('\r', '\n');
                text = text.Replace("\n", Environment.NewLine + "        ");
                sb.Append(entry.Time).Append("  ").Append(entry.Diagnostic ? "[诊断] " : "").Append(text).Append(Environment.NewLine);
                count++;
            }
        }
        if (count == 0) sb.Append("(尚无日志)").Append(Environment.NewLine);
        return sb.ToString();
    }

    List<KeyValuePair<string, string>> BuildDiagnosticsInfo()
    {
        var info = new List<KeyValuePair<string, string>>();
        void Add(string key, string value) => info.Add(new KeyValuePair<string, string>(key, value ?? ""));

        Add("登录阶段", _busy ? "登录中" : (_gateway != null ? "频道转发已开启" : "空闲"));
        if (!string.IsNullOrEmpty(_statusText)) Add("最后状态", _statusText);
        Add("登录服务器", string.IsNullOrWhiteSpace(_s.Server) ? "(未配置)" : _s.Server + ":" + _s.HttpPort);
        string account = (_account.Text ?? "").Trim();
        Add("账号", account.Length == 0 ? "(未填写)" : MaskAccount(account));
        Add("记住密码", _remember.Checked ? "开" : "关");
        Add("已保存密码", string.IsNullOrEmpty(_s.SavedPassword) ? "无" : "有（DPAPI 密文不导出）");

        string clientDir = _s.ClientDir ?? "";
        Add("客户端目录", clientDir);
        try
        {
            bool dirOk = clientDir.Length > 0 && Directory.Exists(clientDir);
            Add("客户端目录存在", dirOk ? "是" : "否");
            string dnf = dirOk ? Path.Combine(clientDir, "DNF.exe") : "";
            bool dnfOk = dnf.Length > 0 && File.Exists(dnf);
            Add("DNF.exe 存在", dnfOk ? "是" : "否");
            if (dnfOk)
            {
                try { Add("DNF.exe 大小", (new FileInfo(dnf).Length / (1024 * 1024)) + " MB"); } catch { }
                try
                {
                    var vi = FileVersionInfo.GetVersionInfo(dnf);
                    Add("DNF.exe 版本", (vi.FileVersion ?? "") + " / " + (vi.ProductVersion ?? ""));
                }
                catch { }
            }
        }
        catch (Exception ex) { Add("客户端检查", "失败：" + ex.Message); }

        try { Add("DNF 进程", DescribeDnfProcesses()); } catch (Exception ex) { Add("DNF 进程", "查询失败：" + ex.Message); }

        Add("频道转发", _gateway == null
            ? "未开启"
            : "127.0.0.2:" + _gateway.LocalPort + " → " + _s.Server + ":" + _lastChannelPort);
        Add("启动器退出码", _launcherRunning ? "运行中" : (_launcherExitCode.HasValue ? _launcherExitCode.Value.ToString() : "本次尚未启动"));
        Add("最近更新检查", _lastUpdateStatus ?? "尚未完成");
        Add("启动方式", _wasUpdated ? "自更新后重启" : "直接启动");
        Add("启动参数", DescribeStartupArgs());
        Add("资源快照", ResourceSnapshot());
        return info;
    }

    List<KeyValuePair<string, string>> BuildDiagnosticsExtraFiles()
    {
        var files = new List<KeyValuePair<string, string>>();
        string? mini = FindExistingLog("minilauncher.log");
        if (mini != null) AppendLogTail(files, "minilauncher.log", mini, 500);
        string? err = FindExistingLog(CrashLog.FileName);
        if (err != null) AppendLogTail(files, CrashLog.FileName, err, 300);
        return files;
    }

    string? FindExistingLog(string name)
    {
        try
        {
            var candidates = new List<string> { Path.Combine(_home, name), Path.Combine(AppContext.BaseDirectory, name) };
            if (!string.IsNullOrWhiteSpace(_s.ClientDir)) candidates.Add(Path.Combine(_s.ClientDir!, name));
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string c in candidates)
            {
                string full;
                try { full = Path.GetFullPath(c); } catch { continue; }
                if (!seen.Add(full)) continue;
                if (File.Exists(full)) return full;
            }
        }
        catch { }
        return null;
    }

    static void AppendLogTail(List<KeyValuePair<string, string>> files, string entryName, string path, int maxLines)
    {
        try
        {
            string? body = ReadTail(path, maxLines, out int lines, out bool truncated);
            if (body == null) return;
            string header = "# 来源: " + path + Environment.NewLine
                + "# 最近 " + lines + " 行" + (truncated ? "（更早内容已截断）" : "") + Environment.NewLine + Environment.NewLine;
            files.Add(new KeyValuePair<string, string>(entryName, header + body));
        }
        catch { }
    }

    static string? ReadTail(string path, int maxLines, out int lineCount, out bool truncated)
    {
        lineCount = 0;
        truncated = false;
        try
        {
            const int maxBytes = 2 * 1024 * 1024;
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            bool cutHead = false;
            if (fs.Length > maxBytes) { fs.Seek(-maxBytes, SeekOrigin.End); cutHead = true; }
            using var sr = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            string text = sr.ReadToEnd();
            if (cutHead)
            {
                int nl = text.IndexOf('\n');
                text = nl >= 0 ? text.Substring(nl + 1) : "";
                truncated = true;
            }
            string[] all = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            int end = all.Length;
            while (end > 0 && all[end - 1].Length == 0) end--;
            int take = Math.Min(maxLines, end);
            if (take < end) truncated = true;
            lineCount = take;
            if (take <= 0) return "";
            return string.Join(Environment.NewLine, all, end - take, take);
        }
        catch { return null; }
    }

    static string DescribeDnfProcesses()
    {
        Process[] ps;
        try { ps = Process.GetProcessesByName("DNF"); }
        catch (Exception ex) { return "枚举失败：" + ex.Message; }
        try
        {
            if (ps.Length == 0) return "未运行";
            var sb = new StringBuilder(ps.Length + " 个");
            foreach (var p in ps)
            {
                try
                {
                    string started = "";
                    try { started = "，启动于 " + p.StartTime.ToString("yyyy-MM-dd HH:mm:ss"); } catch { }
                    string mem = "";
                    try { mem = "，内存 " + (p.WorkingSet64 / (1024 * 1024)) + " MB"; } catch { }
                    sb.Append("；PID ").Append(p.Id).Append(started).Append(mem);
                }
                catch { sb.Append("；PID ").Append(p.Id).Append("（详情读取失败）"); }
            }
            return sb.ToString();
        }
        finally { foreach (var p in ps) p.Dispose(); }
    }

    static string ResourceSnapshot()
    {
        try
        {
            using var p = Process.GetCurrentProcess();
            long ws = 0;
            int handles = -1;
            try { ws = p.WorkingSet64; } catch { }
            try { handles = p.HandleCount; } catch { }
            double mins = 0;
            try { mins = Math.Max(0, (DateTime.Now - p.StartTime).TotalMinutes); } catch { }
            return "工作集 " + (ws / (1024 * 1024)) + " MB · 线程 " + p.Threads.Count
                + (handles >= 0 ? " · 句柄 " + handles : "") + " · 已运行 " + ((int)mins) + " 分钟";
        }
        catch { return "(取不到)"; }
    }

    internal static string MaskAccount(string account)
    {
        account ??= "";
        if (account.Length <= 2) return new string('*', account.Length);
        if (account.Length <= 4) return account[0] + new string('*', account.Length - 2) + account[account.Length - 1];
        return account.Substring(0, 2) + new string('*', account.Length - 4) + account.Substring(account.Length - 2);
    }

    string DescribeStartupArgs()
    {
        if (_startupArgs.Length == 0) return "(无)";
        var known = new List<string>();
        for (int i = 0; i < _startupArgs.Length; i++)
        {
            string a = _startupArgs[i] ?? "";
            if (a == "--updated") known.Add("--updated");
            else if (a == "--login") { known.Add("--login <目录>"); i++; }
            else known.Add("(其它参数已省略)");
        }
        return string.Join(" ", known);
    }

    // ── 远端界面配置（七牛 ui.json） ───────────────────────────────────────────
    async Task RefreshUiAsync()
    {
        try
        {
            string url = RemoteUi.Url;
            var dto = await Task.Run(() => RemoteUi.Fetch(url));
            if (dto == null)
            {
                Diag("远端界面配置：返回为空，沿用缓存 / 内置默认。");
                return;
            }
            _ui.Apply(dto);
            RemoteUi.SaveCache(_uiCachePath, _ui);
            string title = WindowTitle();
            if (Text != title) Text = title;
            Diag($"远端界面配置：已刷新（{_ui.Brand} / {_ui.GameName} / {_ui.ZoneName}）。");
            Invalidate();
        }
        catch (Exception ex)
        {
            /* 离线 / 七牛未配置 / 返回格式不对：保留缓存或内置默认，不影响登录；详情只进诊断包 */
            Diag("远端界面配置：拉取失败（" + ex.GetType().Name + ": " + ex.Message + "），沿用缓存 / 内置默认。");
        }
    }

    // ── 登录逻辑（沿用原版） ────────────────────────────────────────────────────
    async Task Run()
    {
        if (_busy) return;
        BeginLog();
        if (_updateBlocked)
        {
            // 强制更新门：未完成检查 / 有新版未更新 / 检查失败时，一律不让走到输入校验和登录请求。
            Append(_updateGateText, Color.Orange);
            if (!_checkingUpdate) _ = CheckForUpdatesAsync(manual: false);
            return;
        }
        string server = (_s.Server ?? "").Trim();
        int httpPort = _s.HttpPort;
        string account = _account.Text.Trim().ToLowerInvariant();
        string password = _password.Text;

        if (server.Length == 0 || httpPort is < 1 or > 65535)
        {
            Append("✘ 登录配置有误：请检查 dnflogin.local.json 的 Server / HttpPort。", Color.IndianRed);
            return;
        }
        if (account.Length == 0 || password.Length == 0)
        {
            Append("✘ 请输入账号和密码。", Color.IndianRed);
            if (account.Length == 0) _account.Focus(); else _password.Focus();
            return;
        }

        _s.Server = server;
        _s.Account = account;
        if (string.IsNullOrWhiteSpace(_s.ClientDir)) _s.ClientDir = @"";
        Save();

        _busy = true;
        _start.Enabled = false;
        _start.Text = "正在登录…";
        try
        {
            Append("正在登录…", Color.DeepSkyBlue);
            Diag($"登录请求：POST http://{server}:{httpPort}/api/login（账号 {MaskAccount(account)}）");
            var request = new AuthRequest { Account = account, Password = password };
            string url = $"http://{server}:{httpPort}/api/login";
            HttpResult result = await Task.Run(() => PostJson(url, ToJson(request)));

            AuthResponse? root;
            try { root = FromJson<AuthResponse>(result.Body); }
            catch (SerializationException)
            {
                Append(result.Status == 403
                    ? "✘ 服务器拒绝了本机 IP（不在白名单），请让服主放行本机公网 IP。"
                    : $"✘ 登录服务返回异常（HTTP {result.Status}），端口是否填成了游戏端口？", Color.IndianRed);
                return;
            }
            if (root == null || !root.Ok)
            {
                Append("✘ " + (root?.Message ?? $"服务器拒绝（HTTP {result.Status}）"), Color.IndianRed);
                return;
            }
            if (string.IsNullOrEmpty(root.Ticket) || root.ChannelPort is < 1 or > 65535)
            {
                Append("✘ 登录服务返回的资料不完整（缺少 ticket 或 channelPort）。", Color.IndianRed);
                return;
            }

            // 记住密码：登录成功后才把密码加密存盘；没勾就清掉旧的保存。
            _s.RememberPassword = _remember.Checked;
            _s.SavedPassword = _remember.Checked ? ProtectPassword(password) : "";
            Save();

            _sessionTicket = root.Ticket;
            Append($"✔ 登录成功（账号 {MaskAccount(account)}）", Color.LimeGreen);
            _start.Text = "正在启动…";
            await StartGame(server, root.ChannelPort, root.Ticket!);
        }
        catch (Exception e) when (e is WebException or IOException or System.Net.Sockets.SocketException)
        {
            Diag("登录请求异常：" + e);
            Append($"✘ 连不上登录服务 {server}:{httpPort}：{e.Message}", Color.IndianRed);
        }
        catch (Exception e)
        {
            Diag("登录流程异常：" + e);
            Append("✘ " + e.Message, Color.IndianRed);
        }
        finally
        {
            _busy = false;
            _start.Text = "进入游戏";
            _start.Enabled = true;
        }
    }

    void OnRememberChanged()
    {
        _s.RememberPassword = _remember.Checked;
        if (!_remember.Checked) _s.SavedPassword = "";
        Save();
        Invalidate();
    }

    static string ProtectPassword(string plain)
    {
        try
        {
            byte[] data = ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), null, DataProtectionScope.CurrentUser);
            return Convert.ToBase64String(data);
        }
        catch { return ""; }
    }

    static string? UnprotectPassword(string token)
    {
        try
        {
            byte[] data = ProtectedData.Unprotect(Convert.FromBase64String(token), null, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(data);
        }
        catch { return null; }
    }

    internal static string ToJson<T>(T value)
    {
        var serializer = new DataContractJsonSerializer(typeof(T));
        using var ms = new MemoryStream();
        serializer.WriteObject(ms, value);
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    internal static T? FromJson<T>(string json) where T : class
    {
        var serializer = new DataContractJsonSerializer(typeof(T));
        using var ms = new MemoryStream(Encoding.UTF8.GetBytes(json));
        return serializer.ReadObject(ms) as T;
    }

    /// <summary>同步 HTTP POST；由 Task.Run 包住，避免 .NET Framework 的 UI 线程等待卡界面。</summary>
    internal static HttpResult PostJson(string url, string json)
    {
        var req = (HttpWebRequest)WebRequest.Create(url);
        req.Method = "POST";
        req.ContentType = "application/json; charset=utf-8";
        req.Timeout = 10000;
        req.ReadWriteTimeout = 10000;
        byte[] data = Encoding.UTF8.GetBytes(json);
        req.ContentLength = data.Length;
        using (var s = req.GetRequestStream()) s.Write(data, 0, data.Length);
        HttpWebResponse response;
        try
        {
            response = (HttpWebResponse)req.GetResponse();
        }
        catch (WebException we) when (we.Response is HttpWebResponse errorResponse)
        {
            response = errorResponse;
        }
        using (response)
        using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
            return new HttpResult { Status = (int)response.StatusCode, Body = reader.ReadToEnd() };
    }

    /// <summary>拦住登录并把原因显示在登录卡片提示区；计时器会不断重试，直到可以放行。</summary>
    void SetUpdateGate(string text)
    {
        _updateBlocked = true;
        if (_updateGateText != text)
        {
            _updateGateText = text;
            Append(text, Color.Orange);
        }
        if (!_updateRetryTimer.Enabled) _updateRetryTimer.Start();
    }

    void OpenUpdateGate()
    {
        _updateBlocked = false;
        _updateGateText = "";
        if (_updateRetryTimer.Enabled) _updateRetryTimer.Stop();
    }

    async Task CheckForUpdatesAsync(bool manual)
    {
        if (_checkingUpdate) { if (manual) Append("正在检查更新…", Color.Gray); return; }
        if (_busy || _gateway != null) { if (manual) Append("正在登录/启动游戏，稍后再检查更新。", Color.Gray); return; }
        _checkingUpdate = true;
        if (manual) Append("正在检查更新…", Color.Gray);
        Diag("更新检查：开始（1.6.0 起强制更新：检查通过且无新版才允许登录）。");
        try
        {
            UpdateInfo info;
            try { info = await Task.Run(() => SelfUpdate.Fetch(_s.BootstrapIssued)); }
            catch (Exception ex)
            {
                _lastUpdateStatus = "失败：" + ex.Message + "（" + DateTime.Now.ToString("HH:mm:ss") + "）";
                Diag("更新检查失败：" + ex + "；登录已阻止，稍后自动重试。");
                SetUpdateGate("✘ 无法检查更新：" + ex.Message + "。正在自动重试…");
                return;
            }
            if (info.Issued > _s.BootstrapIssued) { _s.BootstrapIssued = info.Issued; Save(); }
            bool required = SelfUpdate.IsUpdateRequired(info);
            if (!required)
            {
                _lastUpdateStatus = $"已是最新（v{Program.Version}，{DateTime.Now.ToString("HH:mm:ss")}）";
                Diag($"更新检查：{_lastUpdateStatus}；允许登录。");
                OpenUpdateGate();
                return;
            }
            _lastUpdateStatus = $"必须更新到 v{info.Version}（当前 v{Program.Version}，{DateTime.Now.ToString("HH:mm:ss")}）";
            Diag($"更新检查：{_lastUpdateStatus}。");
            if (Process.GetProcessesByName("DNF").Length > 0)
            {
                Diag("更新检查：DNF 正在运行，不能替换登录器；等待游戏退出后自动更新。");
                SetUpdateGate($"发现新版本 v{info.Version}，请先退出正在运行的 DNF 游戏，关闭后会自动更新。");
                return;
            }
            SetUpdateGate($"发现新版本 v{info.Version}，正在强制更新（不更新不能进入游戏）…");
            using var dialog = new UpdateDialog(info, _startupArgs, mandatory: true);
            if (dialog.ShowDialog(this) == DialogResult.OK)
            {
                Diag("强制更新：更新完成，旧登录器退出，由新版接管。");
                _exiting = true;
                Close();
            }
        }
        finally { _checkingUpdate = false; }
    }

    void ShowRegisterDialog()
    {
        if (_busy || _gateway != null) { Append("正在登录/启动游戏，稍后再试。", Color.Gray); return; }
        using var dialog = new AccountDialog(AccountDialog.Mode.Register, _account.Text.Trim(), "", "",
            _s.Server ?? "", _s.HttpPort, _s.PasswordPort);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        _account.Text = dialog.Account;
        _password.Text = dialog.NewPassword;
        _s.Account = dialog.Account;
        if (_remember.Checked) _s.SavedPassword = ProtectPassword(dialog.NewPassword);
        Save();
        Append($"✔ 账号 {dialog.Account} 注册成功，已填入登录框；点「进入游戏」即可。", Color.LimeGreen);
        _password.Focus();
    }

    void ShowChangePasswordDialog()
    {
        if (_busy || _gateway != null) { Append("正在登录/启动游戏，稍后再试。", Color.Gray); return; }
        using var dialog = new AccountDialog(AccountDialog.Mode.ChangePassword, _account.Text.Trim(), _password.Text, "",
            _s.Server ?? "", _s.HttpPort, _s.PasswordPort);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        _account.Text = dialog.Account;
        _password.Text = dialog.NewPassword;
        _s.Account = dialog.Account;
        _s.SavedPassword = _remember.Checked ? ProtectPassword(dialog.NewPassword) : "";
        Save();
        Append("✔ 密码已修改，请用新密码进入游戏。", Color.LimeGreen);
        _password.Focus();
    }

    async Task StartGame(string server, int channelPort, string ticket)
    {
        if (Process.GetProcessesByName("DNF").Length > 0) { Append("✘ 已有 DNF.exe 在运行，先关掉再登录。", Color.IndianRed); return; }
        _gateway?.Dispose();
        _gateway = new ChannelGateway(server, channelPort, s => BeginInvoke((Action)(() => Append(s, Color.Gray))));
        _lastChannelPort = channelPort;
        Append($"频道转发：127.0.0.2:{_gateway.LocalPort} → {server}:{channelPort}", Color.Gray);

        // 用本 exe 自身以 --launcher 模式拉起精简启动器（net48 单 exe，不依赖系统 .NET 10）。
        var psi = new ProcessStartInfo(SelfUpdate.ExecutablePath)
        {
            WorkingDirectory = AppContext.BaseDirectory, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        psi.Arguments = SelfUpdate.JoinArguments(new[]
            { "--launcher", _s.ClientDir, "--ticket", ticket, "--channel-port", _gateway.LocalPort.ToString() });
        using var p = new Process { StartInfo = psi };
        p.OutputDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) BeginInvoke((Action)(() => Append("启动器: " + Strip(e.Data), Color.Gainsboro))); };
        p.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) BeginInvoke((Action)(() => Append("启动器错误: " + e.Data, Color.IndianRed))); };
        Append("启动游戏…", Color.DeepSkyBlue);
        _launcherRunning = true;
        try
        {
            p.Start(); p.BeginOutputReadLine(); p.BeginErrorReadLine();
            Diag("启动器进程已创建：PID " + p.Id);
            await Task.Run(() => p.WaitForExit());
            _launcherExitCode = p.ExitCode;
            Diag("启动器进程已退出：exit " + p.ExitCode);
        }
        finally { _launcherRunning = false; }
        if (p.ExitCode == 0) Append("✔ 游戏已启动。玩的时候不要关这个窗口（频道转发在这里）。", Color.LimeGreen);
        else if (IsDnfClientRunning()) Append($"游戏已启动；附加兼容补丁未完成（exit {p.ExitCode}）。已进游戏无需重登。", Color.Orange);
        else Append($"✘ 游戏启动失败 (exit {p.ExitCode})，详见启动器日志 minilauncher.log。", Color.IndianRed);
    }

    bool IsDnfClientRunning()
    {
        try
        {
            string expected = Path.GetFullPath(Path.Combine(_s.ClientDir ?? "", "DNF.exe"));
            foreach (Process process in Process.GetProcessesByName("DNF"))
            {
                using (process)
                {
                    try
                    {
                        if (string.Equals(process.MainModule?.FileName, expected, StringComparison.OrdinalIgnoreCase))
                            return true;
                    }
                    catch { }
                }
            }
        }
        catch { }
        return false;
    }

    static string Strip(string line) =>
        line.Length > 13 && line[2] == ':' && line[5] == ':' && line[8] == '.' && line[12] == ' ' ? line.Substring(13) : line;

    void OnClosing(object? sender, FormClosingEventArgs e)
    {
        if (!_exiting && _gateway != null && Process.GetProcessesByName("DNF").Length > 0 &&
            MessageBox.Show(this, "游戏还在运行，关掉登录器后回选角/切频道会断线。确定关闭？", "退出",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
        { e.Cancel = true; return; }
        Diag("窗口关闭：释放频道转发。");
        _gateway?.Dispose();
    }

    void Append(string text, Color color)
    {
        if (IsDisposed) return;
        _statusText = text;
        _statusColor = TintStatusColor(color);
        RememberDiag(text, false);
        if (_logVisible)
        {
            _logEntries.Add(new LogEntry
            {
                Time = DateTime.Now.ToString("HH:mm:ss"),
                Text = text ?? "",
                Color = _statusColor,
            });
            if (_logEntries.Count > 600) _logEntries.RemoveRange(0, _logEntries.Count - 600);
        }
        Invalidate();
    }

    /// <summary>只进诊断包的日志（类似 GeZi 的诊断级）：不上屏、不改状态栏，界面日志收起 / 清空也不丢。</summary>
    void Diag(string text) => RememberDiag(text, true);

    void RememberDiag(string text, bool diagnostic)
    {
        lock (_diagLog)
        {
            _diagLog.Add(new DiagEntry
            {
                Time = DateTime.Now.ToString("HH:mm:ss.fff"),
                Text = text ?? "",
                Diagnostic = diagnostic,
            });
            if (_diagLog.Count > 5000) _diagLog.RemoveRange(0, _diagLog.Count - 5000);
        }
    }

    void BeginLog()
    {
        _logEntries.Clear();
        _logScroll = 0f;
        _logMaxScroll = 0f;
        _logFollow = true;
        _logDragging = false;
        _logCloseHover = false;
        _logTrackPx = RectangleF.Empty;
        _logThumbPx = RectangleF.Empty;
        _logVisible = true;
        Invalidate();
    }

    static Color TintStatusColor(Color c)
    {
        if (c == Color.DeepSkyBlue) return Color.FromArgb(185, 194, 222);
        if (c == Color.IndianRed) return UiTheme.Danger;
        if (c == Color.LimeGreen) return UiTheme.Success;
        if (c == Color.DarkOrange || c == Color.Orange) return UiTheme.Warning;
        if (c == Color.Gray || c == Color.Gainsboro) return UiTheme.TextTertiary;
        return c;
    }

    LoginSettings LoadSettings()
    {
        LoginSettings s = new();
        try
        {
            if (File.Exists(_settingsPath))
            {
                var serializer = new DataContractJsonSerializer(typeof(LoginSettings));
                using var fs = new FileStream(_settingsPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                s = (serializer.ReadObject(fs) as LoginSettings) ?? new LoginSettings();
            }
        }
        catch { s = new LoginSettings(); }
        // 登录器放在客户端目录（或其子目录）里时，直接用那个客户端，不用手填。
        if (FindClientNearLauncher() is { } near) s.ClientDir = near;
        if (string.IsNullOrWhiteSpace(s.Server)) s.Server = "";
        if (s.HttpPort is < 1 or > 65535) s.HttpPort = 7000;
        if (s.PasswordPort is < 1 or > 65535) s.PasswordPort = 7002;
        if (string.IsNullOrWhiteSpace(s.ClientDir)) s.ClientDir = @"";
        s.Account ??= "";
        s.SavedPassword ??= "";
        if (!s.RememberPassword) s.SavedPassword = "";
        if (s.Notices == null || s.Notices.Length == 0) s.Notices = UiTexts.DefaultNotices();
        return s;
    }

    string? FindClientNearLauncher()
    {
        var dir = new DirectoryInfo(_home);
        for (int i = 0; i < 2 && dir != null; i++, dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "DNF.exe"))) return dir.FullName;
        return null;
    }

    void Save()
    {
        try
        {
            File.WriteAllText(_settingsPath, ToJson(_s), new UTF8Encoding(false));
        }
        catch { }
    }

    // ── Win32 ──────────────────────────────────────────────────────────────────
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] static extern bool ReleaseCapture();
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);

    void SetCue(TextBox box, string text)
    {
        try { SendMessage(box.Handle, 0x1501 /* EM_SETCUEBANNER */, (IntPtr)1, text); } catch { }
    }
}
