using System.Diagnostics;

namespace DnfConsole;

/// <summary>
/// 主窗口：整窗壁纸 + 毛玻璃。左菜单 / 中间内容 / 右边缘“日志”小签（点开是浮层抽屉，自动收起）。
/// 菜单：首页、账号、工具、设置、公网（占位）。
/// </summary>
internal sealed partial class MainForm : Form, IPrompt
{
    readonly Core _core;
    readonly Backdrop _backdrop = new() { Dock = DockStyle.Fill };
    readonly Clear _center = new() { Dock = DockStyle.Fill, Padding = new Padding(28, 14, 66, 16) }; // 右边留给“日志”小签
    readonly Clear _host = new() { Dock = DockStyle.Fill };
    readonly Label _pageTitle = Theme.Label("", 18f, Theme.OnWall, bold: true);
    readonly List<(NavButton Button, Control Page, string Title)> _pages = [];

    // 首页
    readonly Label _serverState = Theme.Label("● 已停止", 20f, Theme.Dim, bold: true);
    readonly Label _serverDetail = Theme.Label("", 10f, Theme.Sub);
    readonly Label _lastMessage = Theme.Label("", 10f, Theme.Sub);
    readonly Button _start = Theme.Button("▶  启动服务器", accent: true);
    readonly Button _stop = Theme.Button("停止服务器");
    readonly Button _restart = Theme.Button("重启服务器");
    readonly Button _game = Theme.Button("进入游戏", accent: true);
    readonly Button _stopGame = Theme.Button("停止游戏进程");
    readonly Button _gm = Theme.Button("GM 工具");
    readonly CheckBox _autoGame = new()
    {
        Text = "服务器启动后自动进游戏（单机调试用）", AutoSize = true, ForeColor = Theme.Text, BackColor = Color.Transparent,
        Font = new Font(Theme.FontName, 10f), Margin = new Padding(0, 6, 0, 0), Cursor = Cursors.Hand,
    };

    // 日志：右边缘一个“日志”玻璃小签，点开是浮在内容上面的玻璃抽屉；鼠标离开一会儿或窗口失去焦点就自动收起
    readonly Glass _logTab = new() { Radius = 14, Tint = 190, Cursor = Cursors.Hand };
    readonly Glass _logDrawer = new() { Radius = 18, Tint = 205, Visible = false, Padding = new Padding(14, 12, 12, 14) };
    readonly RichTextBox _log = new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, BorderStyle = BorderStyle.None, BackColor = Color.FromArgb(0xFC, 0xFB, 0xFE), ForeColor = Theme.Text,
        Font = new Font("Consolas", 9.5f), DetectUrls = false, HideSelection = false, WordWrap = true,
    };
    readonly List<(string Line, LogKind Kind)> _history = [];
    readonly ComboBox _filter = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 130, FlatStyle = FlatStyle.Flat, Margin = new Padding(0, 6, 8, 8) };
    readonly System.Windows.Forms.Timer _autoHide = new() { Interval = 250 };
    DateTime _outsideSince = DateTime.MaxValue;
    int _unseen, _unseenBad;
    bool _logOpen;

    // 账号
    readonly TextBox _newAccount = Theme.TextBox(130);
    readonly TextBox _newPassword = Theme.TextBox(130, password: true);
    readonly ListView _accounts = Theme.List();
    readonly ListView _characters = Theme.List();
    readonly Label _charTitle = Theme.Label("角色", 11.5f, bold: true);

    // 设置 / 状态栏
    readonly Label _clientFolder = Theme.Label("（未设置，进游戏时会让你选）", 10f, Theme.Sub);
    readonly Label _clientFound = Theme.Label("", 9.5f, Theme.Sub);
    readonly Label _statusServer = Theme.Label("", 9f, Theme.Sub);
    readonly Label _statusGame = Theme.Label("", 9f, Theme.Sub);
    readonly Label _statusAccount = Theme.Label("", 9f, Theme.Sub);

    readonly System.Windows.Forms.Timer _logTimer = new() { Interval = 400 };
    readonly System.Windows.Forms.Timer _statusTimer = new() { Interval = 1000 };
    bool _snapping;

    protected override CreateParams CreateParams
    {
        get { var cp = base.CreateParams; cp.ExStyle |= 0x02000000; return cp; } // WS_EX_COMPOSITED：壁纸 + 透明控件不闪
    }

    public MainForm(Core core)
    {
        _core = core;
        _core.Ui = this;
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        DoubleBuffered = true;
        Text = $"DNF100 控制台  v{Program.Version}";
        BackColor = Theme.Caption; ForeColor = Theme.Text;
        Size = new Size(1280, 780); MinimumSize = new Size(1000, 640);
        StartPosition = FormStartPosition.CenterScreen;
        try { Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!); } catch { }
        ApplyBackground();

        _pageTitle.Dock = DockStyle.Top; _pageTitle.AutoSize = false; _pageTitle.Height = 50;
        _center.Controls.Add(_host);
        _center.Controls.Add(_pageTitle);

        _backdrop.Controls.Add(_center);
        _backdrop.Controls.Add(BuildStatusBar());
        _backdrop.Controls.Add(BuildNav());
        BuildLog();
        Controls.Add(_backdrop);

        _logTimer.Tick += (_, _) => DrainLog();
        _statusTimer.Tick += async (_, _) => await RefreshStatus();
        Shown += async (_, _) =>
        {
            Log($"DNF100 控制台 v{Program.Version} 已就绪。", LogKind.Info);
            if (!File.Exists(_core.P.HostExe)) Log($"没找到服务端 {_core.P.HostExe}。这个控制台要放在 BUILD.bat 生成的 dist 目录里运行。", LogKind.Error);
            _logTimer.Start(); _statusTimer.Start();
            await RefreshStatus();
        };
        HandleCreated += (_, _) => Theme.TitleBar(Handle);
        Deactivate += (_, _) => ToggleLog(false);
        SelectPage(0);
    }

    /// <summary>按设置铺背景：纯色（默认）或图片；同时设玻璃不透明度和标题字色。</summary>
    void ApplyBackground()
    {
        var s = _core.S;
        Theme.GlassFactor = Math.Clamp(s.GlassOpacity, 30, 95) / 66f;
        var color = Theme.ParseColor(s.BackgroundColor, Color.FromArgb(0x74, 0x4D, 0xA9));
        Image? image = null;
        if (s.BackgroundMode == "image")
        {
            try
            {
                if (File.Exists(_core.P.CustomWallpaper))
                {
                    using var fs = File.OpenRead(_core.P.CustomWallpaper);
                    image = Image.FromStream(new MemoryStream(ReadAll(fs)));
                }
            }
            catch (Exception e) { Log("自选图片读不了，改用内置壁纸：" + e.Message, LogKind.Warn); }
            image ??= Theme.Resource("Assets.wallpaper.jpg");
        }
        _backdrop.Base = color;
        _backdrop.Image = image;
        Theme.OnWall = image != null || Theme.IsDark(color) ? Color.White : Theme.Text;
        _pageTitle.ForeColor = Theme.OnWall;
        _backdrop.Invalidate(true);
    }
    static byte[] ReadAll(Stream s) { using var m = new MemoryStream(); s.CopyTo(m); return m.ToArray(); }

    // ───────────────────────── 框架 ─────────────────────────
    Control BuildNav()
    {
        var nav = new Glass { Dock = DockStyle.Left, Width = 96, Radius = 0, Tint = 150, Outline = false };
        var logo = new PictureBox
        {
            Dock = DockStyle.Top, Height = 92, SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.Transparent,
            Image = Theme.Resource("Assets.app-256.png"), Margin = new Padding(0),
        };
        var logoBox = new Clear { Dock = DockStyle.Top, Height = 92, Padding = new Padding(24, 18, 24, 14) };
        logo.Dock = DockStyle.Fill;
        logoBox.Controls.Add(logo);
        var version = new Label
        {
            Dock = DockStyle.Bottom, Height = 40, Text = "v" + Program.Version, TextAlign = ContentAlignment.MiddleCenter,
            ForeColor = Theme.Sub, BackColor = Color.Transparent, Font = new Font(Theme.FontName, 7.5f),
        };
        var pages = new (string Glyph, string Text, string Title, Func<Control> Build)[]
        {
            ("\uE80F", "首页", "服务器", BuildHome),
            ("\uE716", "账号", "账号与角色", BuildAccounts),
            ("\uE90F", "工具", "常用工具", BuildTools),
            ("\uE713", "设置", "设置", BuildSettings),
            ("\uE774", "公网", "公网模式", BuildPublic),
        };
        foreach (var p in pages.Reverse()) // Dock=Top 后加的在上面
        {
            var b = new NavButton(p.Glyph, p.Text);
            var page = p.Build(); page.Dock = DockStyle.Fill; page.Visible = false;
            _host.Controls.Add(page);
            _pages.Insert(0, (b, page, p.Title));
            b.Click += (_, _) => SelectPage(_pages.FindIndex(x => x.Button == b));
            nav.Controls.Add(b);
        }
        nav.Controls.Add(logoBox);
        nav.Controls.Add(version);
        return nav;
    }

    void SelectPage(int index)
    {
        ToggleLog(false);
        for (int i = 0; i < _pages.Count; i++)
        {
            _pages[i].Button.Selected = i == index;
            _pages[i].Page.Visible = i == index;
        }
        _pageTitle.Text = _pages[index].Title;
        if (_pages[index].Page.Tag as string == "accounts") ReloadAccounts();
    }

    Control BuildStatusBar()
    {
        var bar = new Glass { Dock = DockStyle.Bottom, Height = 32, Radius = 0, Tint = 150, Outline = false };
        var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, BackColor = Color.Transparent, Padding = new Padding(18, 7, 16, 0), WrapContents = false };
        foreach (var l in new[] { _statusServer, _statusGame, _statusAccount }) { l.Margin = new Padding(0, 0, 28, 0); flow.Controls.Add(l); }
        bar.Controls.Add(flow);
        return bar;
    }

    static FlowLayoutPanel Flow(FlowDirection dir = FlowDirection.LeftToRight) => new()
    {
        FlowDirection = dir, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = dir == FlowDirection.LeftToRight,
        BackColor = Color.Transparent, Margin = new Padding(0), Dock = DockStyle.Top,
    };

    // ───────────────────────── 日志抽屉（永远默认收起） ─────────────────────────
    void BuildLog()
    {
        _logTab.Paint += (_, e) =>
        {
            var g = e.Graphics; float k = DeviceDpi / 96f;
            using var icon = new Font(Theme.IconFont, 13f);
            TextRenderer.DrawText(g, "\uE8A5", icon, new Rectangle(0, (int)(12 * k), _logTab.Width, (int)(24 * k)), Theme.Text, TextFormatFlags.HorizontalCenter);
            using var font = new Font(Theme.FontName, 9f);
            int y = (int)(42 * k);
            foreach (var ch in "日志")
            {
                TextRenderer.DrawText(g, ch.ToString(), font, new Rectangle(0, y, _logTab.Width, (int)(18 * k)), Theme.Text, TextFormatFlags.HorizontalCenter);
                y += (int)(18 * k);
            }
            if (_unseen > 0)
            {
                string n = _unseen > 99 ? "99+" : _unseen.ToString();
                using var badgeFont = new Font(Theme.FontName, 7.5f, FontStyle.Bold);
                int w = Math.Max(TextRenderer.MeasureText(n, badgeFont).Width + 6, (int)(20 * k));
                var r = new Rectangle((_logTab.Width - w) / 2, y + (int)(6 * k), w, (int)(18 * k));
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using var path = Theme.Round(r, r.Height / 2f);
                using var bg = new SolidBrush(_unseenBad > 0 ? Theme.Accent : Theme.Sub);
                g.FillPath(bg, path);
                TextRenderer.DrawText(g, n, badgeFont, r, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
        };
        _logTab.Click += (_, _) => ToggleLog(!_logOpen);

        var head = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 84, BackColor = Color.Transparent, Padding = new Padding(2, 2, 0, 0) };
        var title = Theme.Label("运行日志", 12f, bold: true); title.Margin = new Padding(0, 4, 0, 0);
        var spacer = new Label { Width = 176, Height = 1, BackColor = Color.Transparent };
        var hide = Theme.Button("收起", width: 70); hide.Height = 30; hide.Margin = new Padding(0);
        hide.Click += (_, _) => ToggleLog(false);
        _filter.Items.AddRange(["全部日志", "只看警告和错误"]);
        _filter.SelectedIndex = 0;
        _filter.SelectedIndexChanged += (_, _) => RenderLog();
        var copy = Theme.Button("复制", width: 64); copy.Height = 30;
        var clear = Theme.Button("清空", width: 64); clear.Height = 30;
        var folder = Theme.Button("文件夹", width: 72); folder.Height = 30;
        copy.Click += (_, _) => { if (_log.TextLength > 0) Clipboard.SetText(_log.Text); };
        clear.Click += (_, _) => { _history.Clear(); _log.Clear(); };
        folder.Click += (_, _) => OpenFolder(_core.P.LogDir);
        head.Controls.AddRange([title, spacer, hide, _filter, copy, clear, folder]);
        head.SetFlowBreak(hide, true);
        var box = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8), BackColor = Color.FromArgb(0xFC, 0xFB, 0xFE) };
        box.Controls.Add(_log);
        _logDrawer.Controls.Add(box);
        _logDrawer.Controls.Add(head);

        _backdrop.Controls.Add(_logDrawer);
        _backdrop.Controls.Add(_logTab);
        _backdrop.Resize += (_, _) => PlaceLog();
        PlaceLog();

        // 自动收起：鼠标离开抽屉和小签超过 1.5 秒就收
        _autoHide.Tick += (_, _) =>
        {
            if (!_logOpen) return;
            var pt = _backdrop.PointToClient(Cursor.Position);
            bool inside = _logDrawer.Bounds.Contains(pt) || _logTab.Bounds.Contains(pt) || _filter.DroppedDown;
            if (inside) { _outsideSince = DateTime.MaxValue; return; }
            if (_outsideSince == DateTime.MaxValue) _outsideSince = DateTime.Now;
            else if (DateTime.Now - _outsideSince > TimeSpan.FromSeconds(1.5)) ToggleLog(false);
        };
        _autoHide.Start();
    }

    void PlaceLog()
    {
        int margin = LogicalToDeviceUnits(12), tabW = LogicalToDeviceUnits(42), tabH = LogicalToDeviceUnits(118);
        int statusH = LogicalToDeviceUnits(32), drawerW = LogicalToDeviceUnits(430);
        _logTab.Bounds = new Rectangle(_backdrop.Width - tabW - LogicalToDeviceUnits(6), LogicalToDeviceUnits(70), tabW, tabH);
        _logDrawer.Bounds = new Rectangle(_logTab.Left - drawerW - LogicalToDeviceUnits(8), margin, drawerW, _backdrop.Height - statusH - 2 * margin);
        _logTab.BringToFront(); _logDrawer.BringToFront();
    }

    void ToggleLog(bool open)
    {
        if (_logOpen == open) return;
        _logOpen = open;
        _outsideSince = DateTime.MaxValue;
        _logDrawer.Visible = open;
        if (open)
        {
            PlaceLog();
            _unseen = 0; _unseenBad = 0;
            _log.SelectionStart = _log.TextLength; _log.ScrollToCaret();
        }
        _logTab.Invalidate();
    }
    // ───────────────────────── 首页 ─────────────────────────
    Control BuildHome()
    {
        var page = new Clear();
        var status = new Card { Dock = DockStyle.Top, Height = 250 };
        // 卡片高度跟着内容走（按钮换行时也不截字）
        status.Layout += (_, _) => { if (status.Controls.Count > 0) { int h = status.Controls[0].Bottom + status.Padding.Bottom; if (status.Height != h) status.Height = h; } };
        var inner = Flow(FlowDirection.TopDown);
        inner.Controls.Add(_serverState);
        inner.Controls.Add(_serverDetail);
        var buttons = Flow();
        buttons.Margin = new Padding(0, 14, 0, 0);
        foreach (var b in new[] { _start, _stop, _restart, _game, _stopGame, _gm }) buttons.Controls.Add(b);
        inner.Controls.Add(buttons);
        string studio=Path.Combine(_core.P.Root,"GM","GmStudio.exe");
        if(File.Exists(studio))
        {
            var full=Theme.Button("GM 完整版");
            var tools=Flow();
            tools.Controls.Add(full);
            tools.Controls.Add(Theme.Label("独立副本编辑，停服后可写回本服",9f,Theme.Sub));
            full.Click+=(_,_)=>{
                try
                {
                    Process.Start(new ProcessStartInfo(studio){WorkingDirectory=_core.P.Root,UseShellExecute=false});
                }
                catch(Exception ex){Log("无法启动 GM 完整版。"+ex.Message,LogKind.Error);}
            };
            inner.Controls.Add(tools);
        }
        inner.Controls.Add(_autoGame);
        _lastMessage.Margin = new Padding(0, 14, 0, 0);
        inner.Controls.Add(_lastMessage);
        status.Controls.Add(inner);

        _start.Click += async (_, _) => await Do(() => _core.StartServer());
        _stop.Click += async (_, _) => await Do(_core.StopServer);
        _restart.Click += async (_, _) => await Do(_core.RestartServer);
        _game.Click += async (_, _) => await Do(_core.LaunchGame);
        _stopGame.Click += async (_, _) => await Do(() => Task.FromResult(_core.StopGame()));
        _gm.Click += async (_, _) => await Do(async () => { await _core.OpenGm(); return true; });
        _autoGame.Checked = _core.S.AutoLaunchGame;
        _autoGame.CheckedChanged += (_, _) => { _core.S.AutoLaunchGame = _autoGame.Checked; _core.S.Save(); };

        page.Controls.Add(status);
        return page;
    }

    // ───────────────────────── 账号 ─────────────────────────
    Control BuildAccounts()
    {
        var page = new Clear { Tag = "accounts" };
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, BackColor = Color.Transparent };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 46));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 54));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        // 左：账号列表 + 注册 + 设为默认
        var left = new Card { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 8, 0) };
        _accounts.Columns.Add("账号", 150);
        _accounts.Columns.Add("角色", 60);
        _accounts.Columns.Add("", 80);
        _accounts.SelectedIndexChanged += (_, _) => ShowCharacters();
        var listWrap = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0, 6, 0, 6), BackColor = Color.White };
        listWrap.Controls.Add(_accounts);
        var actions = Flow(); actions.Dock = DockStyle.Bottom; actions.Margin = new Padding(0); actions.Padding = new Padding(0, 10, 0, 0);
        var setDefault = Theme.Button("设为默认", accent: true, width: 96);
        var pwd = Theme.Button("改密码", width: 78);
        var del = Theme.Button("删除", width: 62);
        foreach (var b in new[] { setDefault, pwd, del }) b.Margin = new Padding(0, 0, 8, 0);
        actions.Controls.AddRange([setDefault, pwd, del]);
        // 注册：两行，“账号 [____]” / “密码 [____] [注册]”，窄窗口也不换行
        var reg = new TableLayoutPanel { Dock = DockStyle.Top, Height = 84, ColumnCount = 3, RowCount = 2, BackColor = Color.Transparent, Padding = new Padding(0, 6, 0, 4) };
        reg.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        reg.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        reg.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var regBtn = Theme.Button("注册", width: 72); regBtn.Height = 30; regBtn.Margin = new Padding(8, 0, 0, 0);
        _newAccount.Dock = DockStyle.Fill; _newPassword.Dock = DockStyle.Fill;
        _newAccount.Margin = _newPassword.Margin = new Padding(0, 0, 0, 6);
        reg.Controls.Add(Theme.Label("账号", 10f, Theme.Sub).Also(l => l.Margin = new Padding(0, 4, 8, 0)), 0, 0);
        reg.Controls.Add(_newAccount, 1, 0);
        reg.Controls.Add(Theme.Label("密码", 10f, Theme.Sub).Also(l => l.Margin = new Padding(0, 4, 8, 0)), 0, 1);
        reg.Controls.Add(_newPassword, 1, 1);
        reg.Controls.Add(regBtn, 2, 1);
        var tip = Theme.Label("“默认”账号就是点“进入游戏”时登录的账号；所有账号都能在网页 GM 里管理。", 9f, Theme.Sub);
        tip.AutoSize = false; tip.Height = 40;
        var leftTitle = Theme.Label("本服账号", 11.5f, bold: true); leftTitle.Dock = DockStyle.Top;
        tip.Dock = DockStyle.Top;
        left.Controls.Add(listWrap);
        left.Controls.Add(actions);
        left.Controls.Add(reg);
        left.Controls.Add(tip);
        left.Controls.Add(leftTitle);

        regBtn.Click += (_, _) =>
        {
            string name = _newAccount.Text.Trim();
            if (_core.Accounts.Register(name, _newPassword.Text) is { } error) { Info(error); return; }
            Log($"已注册账号 {name}。", LogKind.Ok);
            _newAccount.Clear(); _newPassword.Clear();
            ReloadAccounts(name);
        };
        setDefault.Click += (_, _) => SetDefaultAccount();
        pwd.Click += (_, _) =>
        {
            if (SelectedAccount() is not { } name) { Info("先在列表里点一个账号。"); return; }
            if (name == AccountStore.LocalAccount) { Info("local 是本机单机账号，没有密码。"); return; }
            if (Ask($"给 {name} 设新密码", password: true) is not { } pass) return;
            if (_core.Accounts.SetPassword(name, pass) is { } error) { Info(error); return; }
            if (_core.S.DefaultAccount == name) { _core.S.DefaultPassword = pass; _core.S.Save(); }
            Log($"{name} 的密码已修改。", LogKind.Ok);
        };
        del.Click += (_, _) =>
        {
            if (SelectedAccount() is not { } name) { Info("先在列表里点一个账号。"); return; }
            if (name == AccountStore.LocalAccount) { Info("local 是本机单机账号，不能删除。"); return; }
            if (!Confirm($"删除账号 {name}？\n只删登录账号，角色存档保留。")) return;
            _core.Accounts.Delete(name);
            if (_core.S.DefaultAccount == name) { _core.S.DefaultAccount = AccountStore.LocalAccount; _core.S.DefaultPassword = ""; _core.S.Save(); }
            Log($"已删除账号 {name}。", LogKind.Ok);
            ReloadAccounts();
        };

        // 右：选中账号的全部角色
        var right = new Card { Dock = DockStyle.Fill, Margin = new Padding(8, 0, 0, 0) };
        _characters.Columns.Add("角色名", 170);
        _characters.Columns.Add("职业", 130);
        _characters.Columns.Add("等级", 60);
        _characters.Columns.Add("创建时间", 140);
        var charWrap = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0, 6, 0, 0), BackColor = Color.White };
        charWrap.Controls.Add(_characters);
        _charTitle.Dock = DockStyle.Top;
        right.Controls.Add(charWrap);
        right.Controls.Add(_charTitle);

        grid.Controls.Add(left, 0, 0);
        grid.Controls.Add(right, 1, 0);
        page.Controls.Add(grid);
        return page;
    }

    string? SelectedAccount() => _accounts.SelectedItems.Count == 1 ? _accounts.SelectedItems[0].Text : null;

    void SetDefaultAccount()
    {
        if (SelectedAccount() is not { } name) { Info("先在列表里点一个账号。"); return; }
        string password = "";
        if (name != AccountStore.LocalAccount)
        {
            if (Ask($"输入 {name} 的密码（进游戏时自动登录用，只存在本机）", password: true) is not { } pass) return;
            if (!_core.Accounts.Verify(name, pass)) { Info("密码不对。"); return; }
            password = pass;
        }
        _core.S.DefaultAccount = name; _core.S.DefaultPassword = password; _core.S.Save();
        Log($"默认账号改为 {name}。" + (_core.ServerProcess() != null ? "下次进游戏时会按需要重启服务端。" : ""), LogKind.Ok);
        ReloadAccounts(name);
    }

    List<CharacterStore.Character> _allCharacters = [];

    void ReloadAccounts(string? select = null)
    {
        try
        {
            select ??= SelectedAccount() ?? _core.S.DefaultAccount;
            _allCharacters = new CharacterStore(_core.P.CharactersDb).List();
            var names = new List<string> { AccountStore.LocalAccount };
            names.AddRange(_core.Accounts.List().Select(r => r.Account));
            names.AddRange(_allCharacters.Select(c => c.Account).Where(a => !names.Contains(a)).Distinct());
            _accounts.BeginUpdate();
            _accounts.Items.Clear();
            foreach (var n in names)
            {
                var item = new ListViewItem([n, _allCharacters.Count(c => c.Account == n).ToString(), n == _core.S.DefaultAccount ? "★ 默认" : ""]);
                if (n == _core.S.DefaultAccount) { item.ForeColor = Theme.Accent; item.Font = new Font(_accounts.Font, FontStyle.Bold); }
                _accounts.Items.Add(item);
                if (n == select) item.Selected = true;
            }
        }
        catch (Exception e) { Log("读取账号失败：" + e.Message, LogKind.Error); }
        finally { _accounts.EndUpdate(); }
        ShowCharacters();
    }

    void ShowCharacters()
    {
        var name = SelectedAccount();
        _charTitle.Text = name == null ? "角色" : $"{name} 的角色";
        _characters.BeginUpdate();
        _characters.Items.Clear();
        if (name != null)
            foreach (var c in _allCharacters.Where(c => c.Account == name))
                _characters.Items.Add(new ListViewItem([c.Name, CharacterStore.JobName(c.Job), "Lv." + c.Level, c.Created?.ToLocalTime().ToString("yyyy-MM-dd") ?? "—"]));
        if (name != null && _characters.Items.Count == 0)
            _characters.Items.Add(new ListViewItem(["（还没有角色，进游戏创建）", "", "", ""]) { ForeColor = Theme.Dim });
        _characters.EndUpdate();
    }

    // ───────────────────────── 工具 / 公网 / 设置 ─────────────────────────
    static Control Placeholder(string title, params string[] items)
    {
        var page = new Clear();
        var card = new Card { Dock = DockStyle.Top, Height = 80 + items.Length * 52 };
        var inner = Flow(FlowDirection.TopDown);
        inner.Controls.Add(Theme.Label(title, 10f, Theme.Sub));
        foreach (var item in items)
        {
            var b = Theme.Button(item, width: 200); b.Enabled = false; b.Margin = new Padding(0, 10, 0, 0);
            inner.Controls.Add(b);
        }
        card.Controls.Add(inner);
        page.Controls.Add(card);
        return page;
    }

    // ───────────────────────── 公网 ─────────────────────────
    Control BuildPublic()
    {
        var page = new Clear { AutoScroll = true };
        static Card Fit() { var card = new Card { Dock = DockStyle.Top, Height = 240 }; card.Layout += (_, _) => { if (card.Controls.Count > 0) { int h = card.Controls[0].Bottom + card.Padding.Bottom; if (card.Height != h) card.Height = h; } }; return card; }
        static Label Hint(string text) => Theme.Label(text, 9.5f, Theme.Sub).Also(x => x.Margin = new Padding(0, 8, 12, 0));

        // 开服：朋友连进来
        var host = Fit(); var h = Flow(FlowDirection.TopDown);
        h.Controls.Add(Theme.Label("开服（让朋友连进来）", 11.5f, bold: true));
        var open = new CheckBox
        {
            Text = "用开服模式启动服务器", AutoSize = true, ForeColor = Theme.Text, BackColor = Color.Transparent, Checked = _core.S.OpenServer,
            Font = new Font(Theme.FontName, 10f), Margin = new Padding(0, 6, 0, 0), Cursor = Cursors.Hand,
        };
        h.Controls.Add(open);
        var address = Theme.TextBox(160); address.Text = _core.S.PublicAddress;
        var allowed = Theme.TextBox(360); allowed.Text = _core.S.AllowedAddresses;
        var line = Flow(); line.Margin = new Padding(0, 8, 0, 0);
        var local = Theme.Button("填局域网 IP");
        local.Click += (_, _) => address.Text = LanAddress() ?? address.Text;
        line.Controls.AddRange([Hint("服务器 IP"), address, local]);
        h.Controls.Add(line);
        var rule = Flow();
        rule.Controls.AddRange([Hint("只允许这些来源"), allowed]);
        h.Controls.Add(rule);
        h.Controls.Add(Hint("同一局域网填局域网 IP，外网填公网 IP。来源可填 IP 或网段，用逗号分隔；留空表示谁都能连。"));
        h.Controls.Add(Hint("要放行的端口：TCP 7000、7001、10001-10501；UDP 12311-12312、30000-30499。防火墙和路由器映射需要自己设置。"));
        h.Controls.Add(Hint("账号可以由你在“账号”页注册，朋友也能用登录器自己注册。登录走明文 HTTP，不要用其他网站的密码。"));
        var save = Theme.Button("保存", accent: true); save.Margin = new Padding(0, 10, 0, 0);
        save.Click += (_, _) =>
        {
            string ip = address.Text.Trim(); var rules = Core.AllowedList(allowed.Text);
            if (open.Checked && !Core.IsServerAddress(ip)) { Info("服务器 IP 要填 IPv4，例如 192.168.1.10。"); return; }
            if (rules.FirstOrDefault(r => !Core.IsAllowedRule(r)) is { } bad) { Info($"来源“{bad}”不对，要填 IP 或 192.168.1.0/24 这样的网段。"); return; }
            if (open.Checked && !_core.S.OpenServer && rules.Length == 0
                && !Confirm("没有限制来源，能访问这台电脑的人都可以尝试登录。\n\n确定这样开服吗？")) return;
            _core.S.OpenServer = open.Checked; _core.S.PublicAddress = ip; _core.S.AllowedAddresses = string.Join(",", rules); _core.S.Save();
            allowed.Text = _core.S.AllowedAddresses;
            Log(open.Checked ? $"已保存：下次启动服务器使用开服模式（{ip}）。" : "已保存：下次启动服务器只在本机可用。", LogKind.Ok);
        };
        h.Controls.Add(save);
        host.Controls.Add(h);

        // 连接别人的服务器
        var join = Fit(); var j = Flow(FlowDirection.TopDown);
        j.Controls.Add(Theme.Label("连接服务器（去朋友那里玩）", 11.5f, bold: true));
        var target = Theme.TextBox(160); target.Text = _core.S.JoinAddress;
        var account = Theme.TextBox(130); account.Text = _core.S.JoinAccount;
        var password = Theme.TextBox(130, password: true); password.Text = _core.S.JoinPassword;
        var fields = Flow(); fields.Margin = new Padding(0, 8, 0, 0);
        fields.Controls.AddRange([Hint("服务器 IP"), target, Hint("账号"), account, Hint("密码"), password]);
        j.Controls.Add(fields);
        var go = Theme.Button("连接并进入游戏", accent: true);
        go.Click += async (_, _) =>
        {
            _core.S.JoinAddress = target.Text.Trim(); _core.S.JoinAccount = account.Text.Trim().ToLowerInvariant(); _core.S.JoinPassword = password.Text; _core.S.Save();
            await Do(_core.JoinServer);
        };
        j.Controls.Add(go);
        j.Controls.Add(Hint("账号向服主要。客户端版本要和服务器一致，不需要启动本机服务器。玩的时候不要关控制台。"));
        join.Controls.Add(j);

        page.Controls.Add(join);
        page.Controls.Add(new Clear { Dock = DockStyle.Top, Height = 14 });
        page.Controls.Add(host);
        return page;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing && _core.Forwarding
            && !Confirm("正在连接朋友的服务器，关掉控制台后回选角、切频道会断线。\n\n确定关闭吗？")) e.Cancel = true;
        base.OnFormClosing(e);
    }

    // 有默认网关的网卡才是能连到别的电脑的那一块。
    static string? LanAddress() => System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
        .Where(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up)
        .Select(n => n.GetIPProperties()).Where(p => p.GatewayAddresses.Any(g => Core.IsServerAddress(g.Address.ToString())))
        .SelectMany(p => p.UnicastAddresses).Select(a => a.Address.ToString()).FirstOrDefault(a => Core.IsServerAddress(a) && !a.StartsWith("169.254."));

    Control BuildSettings()
    {
        var page = new Clear { AutoScroll = true };

        var client = new Card { Dock = DockStyle.Top, Height = 168 };
        var c = Flow(FlowDirection.TopDown);
        c.Controls.Add(Theme.Label("游戏客户端文件夹", 11.5f, bold: true));
        c.Controls.Add(_clientFolder);
        c.Controls.Add(_clientFound);
        var pick = Theme.Button("选择文件夹…", accent: true);
        pick.Margin = new Padding(0, 8, 0, 0);
        pick.Click += (_, _) =>
        {
            if (PickFolder("选择游戏客户端所在的文件夹（会自动在里面找 DNF.exe）") is not { } folder) return;
            if (Core.FindDnf(folder) is null) { Info($"“{folder}”里没找到 DNF.exe，请重新选择。"); return; }
            _core.S.ClientFolder = folder; _core.S.Save();
            Log("客户端文件夹：" + folder, LogKind.Ok);
            UpdateClientLabels();
        };
        c.Controls.Add(pick);
        client.Controls.Add(c);

        var look = BuildPersonalize();
        var dirs = new Card { Dock = DockStyle.Top, Height = 140 };
        var d = Flow(FlowDirection.TopDown);
        d.Controls.Add(Theme.Label("目录", 11.5f, bold: true));
        d.Controls.Add(Theme.Label("服务端就在控制台旁边的 Server 文件夹里，不需要设置。", 9.5f, Theme.Sub));
        var row = Flow(); row.Margin = new Padding(0, 6, 0, 0);
        var root = Theme.Button("成品目录"); root.Click += (_, _) => OpenFolder(_core.P.Root);
        var save = Theme.Button("存档目录"); save.Click += (_, _) => OpenFolder(Path.Combine(_core.P.RuntimeDir, "data"));
        var logs = Theme.Button("服务端日志"); logs.Click += (_, _) => OpenFolder(_core.P.LogDir);
        var con = Theme.Button("控制台目录"); con.Click += (_, _) => OpenFolder(_core.P.ConsoleDir);
        row.Controls.AddRange([root, save, logs, con]);
        d.Controls.Add(row);
        dirs.Controls.Add(d);

        UpdateClientLabels();
        page.Controls.Add(dirs);
        page.Controls.Add(new Clear { Dock = DockStyle.Top, Height = 14 });
        page.Controls.Add(look);
        page.Controls.Add(new Clear { Dock = DockStyle.Top, Height = 14 });
        page.Controls.Add(client);
        return page;
    }

    /// <summary>学 Win10“个性化”：背景选纯色或图片，色板 + 自定义颜色，玻璃透明度滑块，改了立刻生效。</summary>
    Card BuildPersonalize()
    {
        var card = new Card { Dock = DockStyle.Top, Height = 300 };
        Action saveLook = () => { }; // 下面的控件都建好后再接上
        card.Layout += (_, _) => { if (card.Controls.Count > 0) { int h = card.Controls[0].Bottom + card.Padding.Bottom; if (card.Height != h) card.Height = h; } };
        var l = Flow(FlowDirection.TopDown);
        l.Controls.Add(Theme.Label("个性化", 11.5f, bold: true));

        var modeRow = Flow(); modeRow.Margin = new Padding(0, 4, 0, 0);
        modeRow.Controls.Add(Theme.Label("背景", 10f, Theme.Sub).Also(x => x.Margin = new Padding(0, 9, 12, 0)));
        var solid = Theme.Button("纯色", width: 86); var picture = Theme.Button("图片", width: 86);
        modeRow.Controls.AddRange([solid, picture]);
        l.Controls.Add(modeRow);

        // 纯色：色板 + 自定义
        var swatches = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = Color.Transparent, Margin = new Padding(0, 2, 0, 0), MaximumSize = new Size(12 * 40, 0) };
        var swatchButtons = new List<Button>();
        foreach (var hex in Theme.Palette)
        {
            var color = Theme.ParseColor(hex, Color.Gray);
            var b = new Button
            {
                Width = 34, Height = 34, FlatStyle = FlatStyle.Flat, BackColor = color, Margin = new Padding(0, 0, 6, 6), Cursor = Cursors.Hand,
                Tag = hex, UseVisualStyleBackColor = false,
            };
            b.FlatAppearance.MouseOverBackColor = Theme.Mix(color, Color.White, 0.2f);
            b.Click += (_, _) => { _core.S.BackgroundColor = hex; _core.S.BackgroundMode = "color"; saveLook(); };
            swatchButtons.Add(b);
            swatches.Controls.Add(b);
        }
        var custom = Theme.Button("自定义颜色…"); custom.Margin = new Padding(0, 4, 10, 0);
        custom.Click += (_, _) =>
        {
            using var dlg = new ColorDialog { FullOpen = true, Color = Theme.ParseColor(_core.S.BackgroundColor, Color.Purple) };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            _core.S.BackgroundColor = Theme.Hex(dlg.Color); _core.S.BackgroundMode = "color"; saveLook();
        };
        var colorPanel = Flow(FlowDirection.TopDown); colorPanel.Dock = DockStyle.None; colorPanel.Margin = new Padding(0, 6, 0, 0);
        colorPanel.Controls.Add(swatches);
        colorPanel.Controls.Add(custom);
        l.Controls.Add(colorPanel);

        // 图片：自选 / 内置
        var imagePanel = Flow(); imagePanel.Dock = DockStyle.None; imagePanel.Margin = new Padding(0, 6, 0, 0);
        var pickImage = Theme.Button("选择图片…");
        var builtIn = Theme.Button("用内置壁纸");
        pickImage.Click += (_, _) =>
        {
            using var dlg = new OpenFileDialog { Title = "选择背景图片", Filter = "图片|*.jpg;*.jpeg;*.png;*.bmp" };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                using (var test = Image.FromFile(dlg.FileName)) { }
                Directory.CreateDirectory(_core.P.ConsoleDir);
                File.Copy(dlg.FileName, _core.P.CustomWallpaper, true);
                _core.S.BackgroundMode = "image"; saveLook();
            }
            catch (Exception e) { Info("这张图片用不了：" + e.Message); }
        };
        builtIn.Click += (_, _) => { try { File.Delete(_core.P.CustomWallpaper); } catch { } _core.S.BackgroundMode = "image"; saveLook(); };
        imagePanel.Controls.AddRange([pickImage, builtIn]);
        l.Controls.Add(imagePanel);

        // 透明度
        var opacityRow = Flow(); opacityRow.Margin = new Padding(0, 8, 0, 0);
        opacityRow.Controls.Add(Theme.Label("玻璃透明度", 10f, Theme.Sub).Also(x => x.Margin = new Padding(0, 6, 12, 0)));
        var slider = new Slider { Minimum = 30, Maximum = 95, Margin = new Padding(0, 0, 0, 0) };
        slider.Value = Math.Clamp(_core.S.GlassOpacity, 30, 95);
        var value = Theme.Label("", 10f, Theme.Text).Also(x => x.Margin = new Padding(8, 6, 0, 0));
        opacityRow.Controls.AddRange([Theme.Label("透", 9f, Theme.Sub).Also(x => x.Margin = new Padding(0, 7, 4, 0)), slider, Theme.Label("实", 9f, Theme.Sub).Also(x => x.Margin = new Padding(4, 7, 0, 0)), value]);
        l.Controls.Add(opacityRow);
        var debounce = new System.Windows.Forms.Timer { Interval = 120 };
        debounce.Tick += (_, _) => { debounce.Stop(); saveLook(); };
        slider.ValueChanged += (_, _) => { _core.S.GlassOpacity = slider.Value; value.Text = slider.Value + "%"; debounce.Stop(); debounce.Start(); };

        void Sync()
        {
            bool isColor = _core.S.BackgroundMode != "image";
            Style(solid, isColor); Style(picture, !isColor);
            colorPanel.Visible = isColor; imagePanel.Visible = !isColor;
            foreach (var b in swatchButtons)
            {
                bool on = isColor && string.Equals((string)b.Tag!, _core.S.BackgroundColor, StringComparison.OrdinalIgnoreCase);
                b.FlatAppearance.BorderSize = on ? 3 : 1;
                b.FlatAppearance.BorderColor = on ? Theme.Text : Color.White;
            }
            value.Text = _core.S.GlassOpacity + "%";
        }
        static void Style(Button b, bool on)
        {
            b.BackColor = on ? Theme.Accent : Color.White; b.ForeColor = on ? Color.White : Theme.Text;
            b.FlatAppearance.BorderColor = on ? Theme.Accent : Theme.Line;
            b.FlatAppearance.MouseOverBackColor = on ? Theme.AccentHover : Theme.Hover;
        }
        void SaveLook() { _core.S.Save(); ApplyBackground(); Sync(); }
        saveLook = SaveLook;
        solid.Click += (_, _) => { _core.S.BackgroundMode = "color"; SaveLook(); };
        picture.Click += (_, _) => { _core.S.BackgroundMode = "image"; SaveLook(); };
        Sync();

        card.Controls.Add(l);
        return card;
    }
    void UpdateClientLabels()
    {
        var folder = _core.S.ClientFolder;
        _clientFolder.Text = string.IsNullOrWhiteSpace(folder) ? "（未设置，进游戏时会让你选）" : folder;
        var dnf = Core.FindDnf(folder);
        _clientFound.Text = dnf == null
            ? (string.IsNullOrWhiteSpace(folder) ? "" : "这个文件夹里没找到 DNF.exe")
            : "找到 " + Path.Combine(dnf, "DNF.exe");
        _clientFound.ForeColor = dnf == null ? Theme.Red : Theme.Green;
    }

    // ───────────────────────── 状态与日志 ─────────────────────────
    async Task RefreshStatus()
    {
        if (_snapping) return;
        _snapping = true;
        try
        {
            var s = await Task.Run(_core.Snap);
            (string text, Color color) = s.Ready ? ("● 运行中", Theme.Green)
                : s.ServerPid != null || s.Starting ? ("● 启动中…", Theme.Yellow)
                : ("● 已停止", Theme.Sub);
            _serverState.Text = text; _serverState.ForeColor = color;
            string mode = s.RunningAccountMode == true ? "账号登录方式" : s.RunningAccountMode == false ? "local 方式" : "";
            _serverDetail.Text = s.ServerPid is { } pid
                ? $"PID {pid}　频道 {Core.ChannelPort}　游戏 {Core.GamePort}　{mode}　GM {(s.GmUrl ?? "未就绪")}"
                : _core.S.OpenServer ? $"开服模式：朋友用 {_core.S.PublicAddress} 连接　默认账号 {_core.S.DefaultAccount}"
                : $"本机模式：服务端只在本机（127.0.0.1）可用　默认账号 {_core.S.DefaultAccount}";
            bool busy = s.Starting;
            _start.Enabled = s.ServerPid == null && !busy;
            _stop.Enabled = s.ServerPid != null && !busy;
            _restart.Enabled = s.ServerPid != null && !busy;
            _stopGame.Enabled = s.DnfCount > 0;
            _statusServer.Text = "服务端  " + text.TrimStart('●', ' ');
            _statusServer.ForeColor = color;
            _statusGame.Text = s.DnfCount > 0 ? $"游戏  运行中 ×{s.DnfCount}" : "游戏  未运行";
            _statusGame.ForeColor = s.DnfCount > 0 ? Theme.Green : Theme.Sub;
            _statusAccount.Text = "默认账号  " + _core.S.DefaultAccount;
            UpdateClientLabels();
        }
        catch { }
        finally { _snapping = false; }
    }

    void DrainLog()
    {
        try { _core.PumpLog(); } catch (Exception e) { Log("读服务端日志失败：" + e.Message, LogKind.Error); }
        while (_core.Pending.TryDequeue(out var item)) Log(item.Text, item.Kind);
    }

    void Log(string text, LogKind kind)
    {
        string line = $"[{DateTime.Now:HH:mm:ss}] {text}";
        _history.Add((line, kind));
        if (_history.Count > 5000) _history.RemoveRange(0, 1000);
        if (Shows(kind)) Append(line, kind, 5000);
        if (kind != LogKind.Muted && kind != LogKind.Server)
        {
            _lastMessage.Text = "最近：" + text;
            _lastMessage.ForeColor = kind == LogKind.Info ? Theme.Sub : Theme.Of(kind);
        }
        if (!_logOpen && kind != LogKind.Muted)
        {
            _unseen++;
            if (kind is LogKind.Error or LogKind.Warn) _unseenBad++;
            _logTab.Invalidate();
        }
    }

    bool Shows(LogKind kind) => _filter.SelectedIndex != 1 || kind is LogKind.Warn or LogKind.Error;

    void RenderLog()
    {
        _log.Clear();
        foreach (var (line, kind) in _history) if (Shows(kind)) Append(line, kind, int.MaxValue);
    }

    void Append(string line, LogKind kind, int maxLines)
    {
        if (_log.Lines.Length > maxLines)
        {
            _log.Select(0, _log.GetFirstCharIndexFromLine(maxLines / 5));
            _log.SelectedText = "";
        }
        _log.SelectionStart = _log.TextLength;
        _log.SelectionLength = 0;
        _log.SelectionColor = Theme.Of(kind);
        _log.AppendText(line + Environment.NewLine);
        if (_logOpen) _log.ScrollToCaret();
    }

    // ───────────────────────── 交互 ─────────────────────────
    async Task Do(Func<Task<bool>> action)
    {
        try { await action(); }
        catch (Exception e) { Log("出错了：" + e.Message, LogKind.Error); }
        await RefreshStatus();
        if (_pages.Find(p => p.Page.Visible).Page?.Tag as string == "accounts") ReloadAccounts();
    }

    public bool Confirm(string text) =>
        MessageBox.Show(this, text, "DNF100 控制台", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;

    void Info(string text) => MessageBox.Show(this, text, "DNF100 控制台", MessageBoxButtons.OK, MessageBoxIcon.Information);

    /// <summary>简单的单行输入框。</summary>
    string? Ask(string title, bool password = false)
    {
        using var dlg = new Form
        {
            Text = "DNF100 控制台", FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent,
            MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false, BackColor = Color.White,
            AutoScaleDimensions = new SizeF(96F, 96F), AutoScaleMode = AutoScaleMode.Dpi, ClientSize = new Size(400, 150),
        };
        var label = Theme.Label(title, 10f); label.Location = new Point(18, 16); label.MaximumSize = new Size(364, 0);
        var box = Theme.TextBox(364, password); box.Location = new Point(18, 58);
        var ok = Theme.Button("确定", accent: true, width: 90); ok.Location = new Point(196, 100); ok.DialogResult = DialogResult.OK;
        var cancel = Theme.Button("取消", width: 90); cancel.Location = new Point(292, 100); cancel.DialogResult = DialogResult.Cancel;
        dlg.Controls.AddRange([label, box, ok, cancel]);
        dlg.AcceptButton = ok; dlg.CancelButton = cancel;
        return dlg.ShowDialog(this) == DialogResult.OK && box.Text.Length > 0 ? box.Text : null;
    }

    public string? PickFolder(string title)
    {
        using var dlg = new FolderBrowserDialog { Description = title, UseDescriptionForTitle = true, ShowNewFolderButton = false };
        var current = _core.S.ClientFolder;
        if (Directory.Exists(current)) dlg.InitialDirectory = current;
        return dlg.ShowDialog(this) == DialogResult.OK ? dlg.SelectedPath : null;
    }

    void OpenFolder(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception e) { Log("打开文件夹失败：" + e.Message, LogKind.Error); }
    }
}

internal static class ControlExtensions
{
    public static T Also<T>(this T value, Action<T> action) { action(value); return value; }
}
