using System.Diagnostics;

namespace DnfConsole;

/// <summary>
/// 主窗口：左边菜单，右边内容。
/// 首页（启停、进游戏、GM）/ 账号 / 日志 / 工具（占位）/ 设置 / 公网模式（占位）。
/// </summary>
internal sealed class MainForm : Form, IPrompt
{
    readonly Core _core;
    readonly Panel _host = new() { Dock = DockStyle.Fill, BackColor = Theme.Bg };
    readonly Label _pageTitle = Theme.Label("", 16f, bold: true);
    readonly List<(NavButton Button, Control Page, string Title)> _pages = [];

    // 首页
    readonly Label _serverState = Theme.Label("● 已停止", 18f, Theme.Dim, bold: true);
    readonly Label _serverDetail = Theme.Label("", 9.5f, Theme.Sub);
    readonly Button _start = Theme.Button("▶  启动服务器", accent: true);
    readonly Button _stop = Theme.Button("■  停止服务器");
    readonly Button _game = Theme.Button("进入游戏");
    readonly Button _stopGame = Theme.Button("停止游戏进程");
    readonly Button _gm = Theme.Button("GM 工具");
    readonly CheckBox _autoGame = new()
    {
        Text = "服务器启动后自动进游戏（单机调试用）", AutoSize = true, ForeColor = Theme.Text, FlatStyle = FlatStyle.Flat,
        Font = new Font("Microsoft YaHei UI", 10f), Margin = new Padding(0, 4, 0, 0), Cursor = Cursors.Hand,
    };
    readonly RichTextBox _miniLog = Theme.LogBox();

    // 日志
    readonly RichTextBox _log = Theme.LogBox();
    readonly List<(string Line, LogKind Kind)> _history = [];
    readonly ComboBox _filter = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 150, FlatStyle = FlatStyle.Flat, BackColor = Theme.Card, ForeColor = Theme.Text, Margin = new Padding(0, 6, 10, 10) };

    // 账号
    readonly TextBox _account = Theme.TextBox(200);
    readonly TextBox _password = Theme.TextBox(200, password: true);
    readonly ListView _accounts = new()
    {
        Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false, BorderStyle = BorderStyle.None,
        BackColor = Theme.Card, ForeColor = Theme.Text, OwnerDraw = true, HeaderStyle = ColumnHeaderStyle.Nonclickable,
    };

    // 设置 / 状态栏
    readonly Label _clientFolder = Theme.Label("（未设置，进游戏时会让你选）", 10f, Theme.Sub);
    readonly Label _clientFound = Theme.Label("", 9.5f, Theme.Sub);
    readonly Label _statusServer = Theme.Label("", 9f, Theme.Sub);
    readonly Label _statusGame = Theme.Label("", 9f, Theme.Sub);

    readonly System.Windows.Forms.Timer _logTimer = new() { Interval = 400 };
    readonly System.Windows.Forms.Timer _statusTimer = new() { Interval = 1000 };
    bool _snapping;

    public MainForm(Core core)
    {
        _core = core;
        _core.Ui = this;
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = $"DNF100 控制台  v{Program.Version}";
        BackColor = Theme.Bg; ForeColor = Theme.Text;
        Size = new Size(1100, 720); MinimumSize = new Size(920, 600);
        StartPosition = FormStartPosition.CenterScreen;
        try { Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!); } catch { }

        var content = new Panel { Dock = DockStyle.Fill, Padding = new Padding(26, 18, 26, 10), BackColor = Theme.Bg };
        _pageTitle.Dock = DockStyle.Top; _pageTitle.AutoSize = false; _pageTitle.Height = 46;
        content.Controls.Add(_host);
        content.Controls.Add(_pageTitle);

        Controls.Add(content);
        Controls.Add(BuildStatusBar());
        Controls.Add(BuildNav());

        _logTimer.Tick += (_, _) => DrainLog();
        _statusTimer.Tick += async (_, _) => await RefreshStatus();
        Shown += async (_, _) =>
        {
            Log($"DNF100 控制台 v{Program.Version} 已就绪。成品目录：{_core.P.Root}", LogKind.Info);
            if (!File.Exists(_core.P.HostExe)) Log($"没找到服务端 {_core.P.HostExe}。这个控制台要放在 BUILD.bat 生成的 dist 目录里运行。", LogKind.Error);
            _logTimer.Start(); _statusTimer.Start();
            await RefreshStatus();
        };
        HandleCreated += (_, _) => Theme.DarkTitleBar(Handle);
        FormClosing += (_, e) =>
        {
            if (_core.ServerProcess() is not null)
                Log("关闭控制台不会停止服务端；下次打开控制台会自动接上。", LogKind.Muted);
        };
        Select(0);
    }

    // ───────────────────────── 布局 ─────────────────────────
    Control BuildNav()
    {
        var nav = new Panel { Dock = DockStyle.Left, Width = 92, BackColor = Theme.Side };
        var logo = new Label
        {
            Dock = DockStyle.Top, Height = 78, Text = "DNF\n100", TextAlign = ContentAlignment.MiddleCenter,
            ForeColor = Theme.Accent, Font = new Font("Microsoft YaHei UI", 13f, FontStyle.Bold),
        };
        var version = new Label
        {
            Dock = DockStyle.Bottom, Height = 40, Text = "v" + Program.Version, TextAlign = ContentAlignment.MiddleCenter,
            ForeColor = Theme.Dim, Font = new Font("Microsoft YaHei UI", 7.5f),
        };
        var pages = new (string Glyph, string Text, string Title, Func<Control> Build)[]
        {
            ("", "首页", "服务器", BuildHome),
            ("", "账号", "账号", BuildAccounts),
            ("", "日志", "运行日志", BuildLog),
            ("", "工具", "常用工具", BuildTools),
            ("", "设置", "设置", BuildSettings),
            ("", "公网", "公网模式", BuildPublic),
        };
        // Dock=Top 后加的在上面，所以倒序加。
        foreach (var p in pages.Reverse())
        {
            var b = new NavButton(p.Glyph, p.Text);
            var page = p.Build(); page.Dock = DockStyle.Fill; page.Visible = false;
            _host.Controls.Add(page);
            _pages.Insert(0, (b, page, p.Title));
            b.Click += (_, _) => Select(_pages.FindIndex(x => x.Button == b));
            nav.Controls.Add(b);
        }
        nav.Controls.Add(logo);
        nav.Controls.Add(version);
        return nav;
    }

    void Select(int index)
    {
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
        var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 30, BackColor = Theme.Side, Padding = new Padding(16, 6, 16, 0), WrapContents = false };
        _statusServer.Margin = new Padding(0, 0, 28, 0);
        bar.Controls.Add(_statusServer);
        bar.Controls.Add(_statusGame);
        return bar;
    }

    static FlowLayoutPanel Flow(FlowDirection dir = FlowDirection.LeftToRight) => new()
    {
        FlowDirection = dir, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = dir == FlowDirection.LeftToRight,
        BackColor = Color.Transparent, Margin = new Padding(0), Dock = DockStyle.Top,
    };

    Control BuildHome()
    {
        var page = new Panel { BackColor = Theme.Bg };

        var status = new Card { Dock = DockStyle.Top, Height = 214 };
        var inner = Flow(FlowDirection.TopDown);
        inner.Controls.Add(_serverState);
        inner.Controls.Add(_serverDetail);
        var buttons = Flow();
        buttons.Margin = new Padding(0, 12, 0, 0);
        foreach (var b in new[] { _start, _stop, _game, _stopGame, _gm }) buttons.Controls.Add(b);
        inner.Controls.Add(buttons);
        inner.Controls.Add(_autoGame);
        status.Controls.Add(inner);

        _start.Click += async (_, _) => await Do(() => _core.StartServer());
        _stop.Click += async (_, _) => await Do(_core.StopServer);
        _game.Click += async (_, _) => await Do(_core.LaunchGame);
        _stopGame.Click += async (_, _) => await Do(() => Task.FromResult(_core.StopGame()));
        _gm.Click += async (_, _) => await Do(async () => { await _core.OpenGm(); return true; });
        _autoGame.Checked = _core.S.AutoLaunchGame;
        _autoGame.CheckedChanged += (_, _) => { _core.S.AutoLaunchGame = _autoGame.Checked; _core.S.Save(); };

        var logCard = new Card { Dock = DockStyle.Fill, Padding = new Padding(14) };
        logCard.Controls.Add(_miniLog);
        var gap = new Panel { Dock = DockStyle.Top, Height = 14, BackColor = Theme.Bg };

        page.Controls.Add(logCard);
        page.Controls.Add(gap);
        page.Controls.Add(status);
        return page;
    }

    Control BuildAccounts()
    {
        var page = new Panel { BackColor = Theme.Bg, Tag = "accounts" };
        var form = new Card { Dock = DockStyle.Top, Height = 170 };
        var inner = Flow(FlowDirection.TopDown);
        inner.Controls.Add(Theme.Label("本机单机进游戏用的是 local 账号，不用注册。这里注册的账号留给以后的公网模式登录用；服务端没开也能注册。", 9.5f, Theme.Sub));
        var row = Flow();
        row.Margin = new Padding(0, 8, 0, 0);
        row.Controls.Add(Theme.Label("账号", 10f, Theme.Sub).Also(l => l.Margin = new Padding(0, 6, 8, 0)));
        row.Controls.Add(_account);
        row.Controls.Add(Theme.Label("密码", 10f, Theme.Sub).Also(l => l.Margin = new Padding(6, 6, 8, 0)));
        row.Controls.Add(_password);
        inner.Controls.Add(row);
        var buttons = Flow();
        var reg = Theme.Button("注册", accent: true, width: 110);
        var pwd = Theme.Button("改密码", width: 110);
        var del = Theme.Button("删除账号", width: 110);
        buttons.Controls.AddRange([reg, pwd, del]);
        inner.Controls.Add(buttons);
        form.Controls.Add(inner);

        reg.Click += (_, _) => AccountAction(() => _core.Accounts.Register(_account.Text.Trim(), _password.Text), "注册成功");
        pwd.Click += (_, _) => AccountAction(() => _core.Accounts.SetPassword(_account.Text.Trim(), _password.Text), "密码已修改");
        del.Click += (_, _) =>
        {
            string name = _account.Text.Trim();
            if (name.Length == 0) { Info("先在账号框里填要删除的账号（或在列表里点一下）。"); return; }
            if (!Confirm($"删除账号 {name}？\n只删账号，不删角色存档。")) return;
            AccountAction(() => _core.Accounts.Delete(name) ? null : "账号不存在", "已删除");
        };

        _accounts.Columns.Add("账号", 200);
        _accounts.Columns.Add("注册时间", 200);
        _accounts.Columns.Add("最后登录", 200);
        _accounts.DrawColumnHeader += (_, e) =>
        {
            using var bg = new SolidBrush(Theme.Side);
            e.Graphics.FillRectangle(bg, e.Bounds);
            TextRenderer.DrawText(e.Graphics, e.Header?.Text, _accounts.Font, Rectangle.Inflate(e.Bounds, -8, 0), Theme.Sub, TextFormatFlags.VerticalCenter | TextFormatFlags.Left);
        };
        _accounts.DrawItem += (_, e) => e.DrawDefault = true;
        _accounts.DrawSubItem += (_, e) => e.DrawDefault = true;
        _accounts.SelectedIndexChanged += (_, _) => { if (_accounts.SelectedItems.Count == 1) _account.Text = _accounts.SelectedItems[0].Text; };

        var list = new Card { Dock = DockStyle.Fill, Padding = new Padding(2) };
        list.Controls.Add(_accounts);
        page.Controls.Add(list);
        page.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 14, BackColor = Theme.Bg });
        page.Controls.Add(form);
        return page;
    }

    void AccountAction(Func<string?> action, string done)
    {
        try
        {
            if (action() is { } error) { Info(error); return; }
            Log($"{done}：{_account.Text.Trim()}", LogKind.Ok);
            _password.Clear();
            ReloadAccounts();
        }
        catch (Exception e) { Log("账号库操作失败：" + e.Message, LogKind.Error); }
    }

    void ReloadAccounts()
    {
        try
        {
            _accounts.BeginUpdate();
            _accounts.Items.Clear();
            foreach (var r in _core.Accounts.List())
                _accounts.Items.Add(new ListViewItem([r.Account, r.Created.ToLocalTime().ToString("yyyy-MM-dd HH:mm"), r.LastLogin?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "从未"]));
        }
        catch (Exception e) { Log("读取账号库失败：" + e.Message, LogKind.Error); }
        finally { _accounts.EndUpdate(); }
    }

    Control BuildLog()
    {
        var page = new Panel { BackColor = Theme.Bg };
        var bar = Flow();
        _filter.Items.AddRange(["全部日志", "只看警告和错误"]);
        _filter.SelectedIndex = 0;
        _filter.SelectedIndexChanged += (_, _) => RenderLog();
        var copy = Theme.Button("复制", width: 90);
        var clear = Theme.Button("清空", width: 90);
        var folder = Theme.Button("打开日志文件夹");
        copy.Click += (_, _) => { if (_log.TextLength > 0) Clipboard.SetText(_log.Text); };
        clear.Click += (_, _) => { _history.Clear(); _log.Clear(); _miniLog.Clear(); };
        folder.Click += (_, _) => OpenFolder(_core.P.LogDir);
        bar.Controls.AddRange([_filter, copy, clear, folder]);
        var card = new Card { Dock = DockStyle.Fill, Padding = new Padding(14) };
        card.Controls.Add(_log);
        page.Controls.Add(card);
        page.Controls.Add(bar);
        return page;
    }

    static Control Placeholder(string title, params string[] items)
    {
        var page = new Panel { BackColor = Theme.Bg };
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

    static Control BuildTools() => Placeholder("占位，暂未开放。", "存档备份", "城镇陪练");
    static Control BuildPublic() => Placeholder("公网模式占位，暂未开放。现在只支持本机单机。");

    Control BuildSettings()
    {
        var page = new Panel { BackColor = Theme.Bg };

        var client = new Card { Dock = DockStyle.Top, Height = 168 };
        var c = Flow(FlowDirection.TopDown);
        c.Controls.Add(Theme.Label("游戏客户端文件夹", 11f, bold: true));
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

        var dirs = new Card { Dock = DockStyle.Top, Height = 150 };
        var d = Flow(FlowDirection.TopDown);
        d.Controls.Add(Theme.Label("目录", 11f, bold: true));
        d.Controls.Add(Theme.Label("服务端就在控制台旁边的 Server 文件夹里，不需要设置。", 9.5f, Theme.Sub));
        var row = Flow(); row.Margin = new Padding(0, 8, 0, 0);
        var root = Theme.Button("成品目录"); root.Click += (_, _) => OpenFolder(_core.P.Root);
        var save = Theme.Button("存档目录"); save.Click += (_, _) => OpenFolder(Path.Combine(_core.P.RuntimeDir, "data"));
        var logs = Theme.Button("服务端日志"); logs.Click += (_, _) => OpenFolder(_core.P.LogDir);
        var con = Theme.Button("控制台日志"); con.Click += (_, _) => OpenFolder(_core.P.ConsoleDir);
        row.Controls.AddRange([root, save, logs, con]);
        d.Controls.Add(row);
        dirs.Controls.Add(d);

        UpdateClientLabels();
        page.Controls.Add(dirs);
        page.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 14, BackColor = Theme.Bg });
        page.Controls.Add(client);
        return page;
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
                : ("● 已停止", Theme.Dim);
            _serverState.Text = text; _serverState.ForeColor = color;
            _serverDetail.Text = s.ServerPid is { } pid
                ? $"PID {pid}　频道 {Core.ChannelPort}　游戏 {Core.GamePort}　GM {(s.GmUrl ?? "未就绪")}"
                : "本机模式：服务端只在本机（127.0.0.1）可用";
            _start.Enabled = s.ServerPid == null && !s.Starting;
            _stop.Enabled = s.ServerPid != null;
            _stopGame.Enabled = s.DnfCount > 0;
            _statusServer.Text = "服务端  " + text.TrimStart('●', ' ');
            _statusServer.ForeColor = color;
            _statusGame.Text = s.DnfCount > 0 ? $"游戏  运行中 ×{s.DnfCount}" : "游戏  未运行";
            _statusGame.ForeColor = s.DnfCount > 0 ? Theme.Green : Theme.Sub;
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
        if (Shows(kind)) Append(_log, line, kind, 5000);
        if (kind != LogKind.Muted) Append(_miniLog, line, kind, 400);
    }

    bool Shows(LogKind kind) => _filter.SelectedIndex != 1 || kind is LogKind.Warn or LogKind.Error;

    void RenderLog()
    {
        _log.Clear();
        foreach (var (line, kind) in _history) if (Shows(kind)) Append(_log, line, kind, int.MaxValue);
    }

    static void Append(RichTextBox box, string line, LogKind kind, int maxLines)
    {
        if (box.Lines.Length > maxLines)
        {
            box.Select(0, box.GetFirstCharIndexFromLine(maxLines / 5));
            box.SelectedText = "";
        }
        box.SelectionStart = box.TextLength;
        box.SelectionLength = 0;
        box.SelectionColor = Theme.Of(kind);
        box.AppendText(line + Environment.NewLine);
        box.ScrollToCaret();
    }

    // ───────────────────────── 交互 ─────────────────────────
    async Task Do(Func<Task<bool>> action)
    {
        try { await action(); }
        catch (Exception e) { Log("出错了：" + e.Message, LogKind.Error); }
        await RefreshStatus();
    }

    public bool Confirm(string text) =>
        MessageBox.Show(this, text, "DNF100 控制台", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;

    void Info(string text) => MessageBox.Show(this, text, "DNF100 控制台", MessageBoxButtons.OK, MessageBoxIcon.Information);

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
