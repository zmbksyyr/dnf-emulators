using System.Diagnostics;

namespace Dnf115;

/// <summary>
/// 控制台窗口。左边选页，右边一张卡片一个黄按钮：单机、局域网、公网、账号角色、网页 GM、设置。
/// 服务器给谁用由所在的页决定；出错时卡片变红，能自动处理的给一个「修好再开」。
/// </summary>
internal sealed partial class ConsoleWindow : Stage
{
    enum Page { Client, Single, Lan, Public, Accounts, Gm, Plugins, Cdk, Settings, More, Background }
    /// <summary>正在做的一件长事：开服或进游戏。</summary>
    sealed class Job(Page page, bool play) { public readonly Page Page = page; public readonly bool Play = play; public readonly CancellationTokenSource Stop = new(); public bool Cancelling; }

    readonly Core _core;
    readonly System.Windows.Forms.Timer _tick = new() { Interval = 100 };
    Page _page;
    Status _status = new(null, false, false, false, null, null);
    Job? _job;
    (Page Page, string Title, Trouble What, Action Retry)? _trouble;
    string _found = "", _publicIp = "", _note = "";
    Mode _clientFor = Mode.Lan;
    bool _searching, _polling, _busy, _closing;
    double _shown; int _ticks;
    string _picked = "", _account = "";
    int _accountTop, _roleTop, _logTop = -1;
    bool _loginTab;
    List<AccountStore.Row> _accounts = [];
    List<AccountStore.Character> _roles = [];
    Settings S => _core.S;

    public ConsoleWindow(Core core, bool playDefault = false) : base("DOF 115 台改控制台")
    {
        _core = core;
        _core.Ask = Ask;
        RefreshSingle();
        _page = Page.Single;
        _tick.Tick += (_, _) => Tick();
        Shown += async (_, _) =>
        {
            if (!ShowInTaskbar) return; // --shots 不启动服务或修改用户设置
            _core.Emit($"控制台 {AppInfo.DisplayVersion(ZipUpdate.CurrentText)}（{Program.Build}）打开");
            // Do this before the first-run shortcut can decide to create a new account.
            if (_core.Expanded && !File.Exists(_core.P.Database))
            {
                bool imported = false;
                if (!await Work(async () => imported = await Task.Run(() => LegacyImport.TryAuto(_core.P))) || IsDisposed)
                    return;
                if (imported)
                {
                    if (!await Work(() => Task.Run(() => ServerUpdate.Apply(_core.P)))) return;
                    RefreshSingle();
                    _note = "旧存档已复制并通过检查";
                    _core.Emit(_note, LogKind.Ok);
                    Rebuild();
                }
            }
            if (!playDefault && _feed != null && S.CheckUpdatesOnStart) CheckUpdates(automatic: true);
            if (playDefault) PlaySingle(manual: false);
        };
        Rebuild();
        _tick.Start();
    }

    // ───────────────────────── 每页的样子 ─────────────────────────
    protected override void Compose()
    {
        PickBackground();
        switch (_page)
        {
            case Page.Client: ClientPage(); break;
            case Page.Single or Page.Lan or Page.Public when _job is { } job && job.Page == _page: JobPage(job); break;
            case Page.Single or Page.Lan or Page.Public when _trouble is { } t && t.Page == _page: TroublePage(t); break;
            case Page.Single: SinglePage(); break;
            case Page.Lan or Page.Public: ServerPage(_page == Page.Lan ? Mode.Lan : Mode.Public); break;
            case Page.Accounts: AccountsPage(); break;
            case Page.Gm: GmPage(); break;
            case Page.Plugins: PluginsPage(); break;
            case Page.Cdk: CdkPage(); break;
            case Page.Settings: SettingsPage(); break;
            case Page.More: MorePage(); break;
            case Page.Background: BackgroundPage(); break;
        }
        Side();
        WindowButtons();
    }

    void PickBackground()
    {
        bool custom = S.Background == "custom" && File.Exists(_core.P.CustomBackground);
        var modified = custom ? File.GetLastWriteTimeUtc(_core.P.CustomBackground) : default;
        SetBackground((custom, modified), () => custom ? Open(_core.P.CustomBackground) : DefaultBackground());
    }
    static Image Open(string path) => Image.FromStream(new MemoryStream(File.ReadAllBytes(path)));

    void Side()
    {
        Add(R(0, 0, 216, H), (p, _) => p.Glass(R(0, 0, 216, H), Color.FromArgb(0xB3, 0x12, 0x16, 0x1D), 0));
        Label("DOF 115 台改", 28, 26, 180, 28, 19, bold: true);
        var (text, color) = _job != null && !_status.Ready || _status.Starting ? ("正在启动", Ink.Gold) : _trouble != null && !_status.Ready ? ("服务器异常", Ink.Bad)
            : _status.Ready ? ("服务器运行中", Ink.Green) : _status.ServerPid != null ? ("服务器无响应", Ink.Gold) : ("服务器未启动", Color.FromArgb(0xAE, 0xB5, 0xC0));
        Add(R(28, 60, 180, 24), (p, _) => { p.Fill(R(28, 68, 8, 8), color, 2); p.Text(text, R(44, 60, 160, 24), 14, Ink.Mute, false); });

        float y = 118;
        Nav("user", "单机", Page.Single, true);
        Nav("lan", "局域网", Page.Lan, true); Nav("globe", "公网", Page.Public, true);
        y += 8;
        Nav("users", "账号角色", Page.Accounts); Nav("web", "GM 工具", Page.Gm);
        Nav("plugin", "插件", Page.Plugins);
        Nav("ticket", "CDK 兑换", Page.Cdk);
        Item("tune", "设置", () => Go(Page.Settings), _page is Page.Settings or Page.More or Page.Background,
            false, _available != null ? "新" : null, _available != null);
        y = H - 20 - 46;
        Item("down", "导出诊断包", ExportDiagnostics, false, false);

        void Nav(string icon, string name, Page page, bool big = false) =>
            Item(icon, name, () => Go(page), _page == page || _page == Page.Client && page == (_clientFor == Mode.Public ? Page.Public : Page.Lan), big);
        void Item(string icon, string name, Action? click, bool on, bool big, string? tail = null, bool badge = false)
        {
            float top = y, h = big ? 44 : 40;
            y += h;
            Add(R(0, top, 216, h), (p, hover) =>
            {
                if (on) { p.Fill(R(0, top, 216, h), Color.FromArgb(0x24, 255, 255, 255)); p.Fill(R(0, top, 4, h), Ink.Gold); }
                else if (hover) p.Fill(R(0, top, 216, h), Color.FromArgb(0x14, 255, 255, 255));
                var color = click == null ? Ink.Dim : on || big ? Ink.Text : Color.FromArgb(0xDF, 0xE3, 0xE9);
                p.Icon(icon, 28, top + (h - 19) / 2, 19, color);
                p.Text(name, R(60, top, 120, h), big ? 17 : 15, color, big || on);
                if (badge) { p.Fill(R(170, top + h / 2 - 9, 18, 18), Color.FromArgb(0xE5, 0x43, 0x2F), 4); p.Text(tail!, R(170, top + h / 2 - 9, 18, 18), 12, Ink.Text, true, ContentAlignment.MiddleCenter); }
                else if (tail != null) p.Text(tail, R(136, top, 60, h), 12, color, false, ContentAlignment.MiddleRight);
            }, click);
        }
    }

    void Go(Page page)
    {
        _page = page; _note = "";
        _townDraft = null;
        if (page == Page.Accounts) LoadAccounts();
        if (page == Page.Public && _publicIp.Length == 0) FindPublicIp();
        Rebuild();
    }

    // ───────── 仅在启动局域网、公网服务器时检测游戏位置 ─────────
    void ClientPage()
    {
        if (_searching)
        {
            Card("正在查找游戏", "");
            Para("正在扫描硬盘里的 DOF 115 台改客户端。", InX, CardY + 146, InW);
            CardSecond("手动选择", PickClient);
        }
        else if (_found.Length > 0)
        {
            Card("找到游戏", "");
            Label("游戏位置", InX, CardY + 146, InW, 24, 14, Ink.Mute);
            Para(_found, InX, CardY + 174, InW, 18, 32, Ink.Text);
            CardMain("使用并启动服务器", () => UseClient(_found));
            CardSecond("选择其他位置", PickClient);
        }
        else
        {
            Card("选择游戏位置", _clientFor == Mode.Public ? "公网" : "局域网");
            Para("请选择完整的 DOF 115 台改游戏文件夹，也就是 DNF.exe 所在的位置。", InX, CardY + 140, InW, 16, 28, Ink.Text);
            Rule(InX, CardY + 214, InW);
            Para("这台电脑只开服、不玩游戏时不用选。", InX, CardY + 234, InW);
            Link("不选，直接启动服务器", InX, CardY + 264, () => StartServer(_clientFor, checkClient: false));
            if (_note.Length > 0) Para(_note, InX, CardY + 312, InW, color: Ink.Red);
            CardMain("选择游戏文件夹", PickClient);
            CardSecond("自动查找游戏", Search);
        }
        Link("返回", InX + InW, CardY + 44, () => Go(_clientFor == Mode.Public ? Page.Public : Page.Lan), right: true);
    }

    async void Search()
    {
        _searching = true; _note = ""; Rebuild();
        _found = await Task.Run(_core.SearchClient) ?? "";
        _searching = false;
        if (_page != Page.Client || IsDisposed) return;
        if (_found.Length == 0) _note = "未找到完整客户端，请手动选择。";
        Rebuild();
    }

    void UseClient(string folder)
    {
        S.ClientFolder = folder; S.Save();
        if (_page != Page.Client) { Rebuild(); return; }
        StartServer(_clientFor);
    }

    /// <summary>单机不检测也不搜索，没有可用位置时只让用户自己选一次。</summary>
    void PickAndPlay(bool manual)
    {
        using var d = new FolderBrowserDialog { Description = "选择游戏文件夹（DNF.exe 所在的文件夹）", UseDescriptionForTitle = true, InitialDirectory = S.ClientFolder };
        if (d.ShowDialog(this) != DialogResult.OK) return;
        if (Core.FindFullClient(d.SelectedPath, 3) is not { } folder)
        {
            NeedClient(manual, GameRun.Problem(d.SelectedPath) ?? "游戏文件夹缺少 ImagePacks2，请选择完整客户端。");
            return;
        }
        S.ClientFolder = folder; S.Save();
        PlaySingle(manual);
    }

    void NeedClient(bool manual, string text) =>
        Tell("请选择游戏位置", text, "选择游戏文件夹", () => { CloseDialog(); PickAndPlay(manual); });

    void PickClient()
    {
        using var d = new FolderBrowserDialog { Description = "选择游戏文件夹（DNF.exe 所在的文件夹）", UseDescriptionForTitle = true, InitialDirectory = S.ClientFolder };
        if (d.ShowDialog(this) != DialogResult.OK) return;
        if (_page != Page.Client) { UseClient(d.SelectedPath); return; }
        if (Core.FindFullClient(d.SelectedPath, 3) is { } folder) { UseClient(folder); return; }
        _found = "";
        _note = GameRun.Problem(d.SelectedPath) ?? "游戏文件夹缺少 ImagePacks2，请选择完整客户端。";
        Rebuild();
    }

    // ───────── 单机 ─────────
    string _loginError = "";
    bool _selecting, _manualLogin;
    // null：需要手动登录；空串：首次单机；其余：有本机已记密码的老账号。
    string? _quickAccount;
    bool CanQuick => !_status.Game && S.RememberPassword && _quickAccount != null &&
        (_quickAccount.Length > 0 || (S.CanCreateSingle && (_status.ServerPid == null || _status.Running?.Mode == Mode.Single)));
    bool Quick => !_manualLogin && CanQuick;

    void RefreshSingle()
    {
        _quickAccount = null;
        _account = S.DefaultAccount;
        _manualLogin = false;
        _loginError = "";
        ForgetInput("account", "password");
        try
        {
            var rows = _core.Accounts.List();
            if (rows.Count > 0)
            {
                if (!rows.Any(a => a.Account == _account)) _account = rows[0].Account;
                if (S.PasswordFor(_account).Length > 0) _quickAccount = _account;
            }
            else if (S.CanCreateSingle && (!File.Exists(_core.P.Database) || _core.Accounts.IsEmpty()))
                _quickAccount = "";
        }
        catch (Exception e) { _loginError = "读取存档失败：" + e.Message; }
    }

    void SinglePage()
    {
        bool playing = _status.Game;
        var active = _core.ActiveAccounts;
        string sub = playing ? active.Length > 0 ? "运行中 · " + string.Join("、", active) : "已有游戏运行" :
            _note.Length > 0 ? _note : _status.Ready ? "服务器运行中" : "登录时自动启动服务器";
        Card("单机", sub);
        GmLink();
        string? block = _core.LaunchBlock(_status, _account);
        if (Quick) QuickFields(_quickAccount!);
        else LoginFields(active, block);
        CardMain("进入游戏", block == null ? Play : null);
        if (playing)
        {
            Button(_status.GameCount > 1 ? "关闭全部游戏" : "关闭游戏", InX, CardY + 478, (InW - 12) / 2, 46, CloseGames);
            Button("停止服务器", InX + (InW + 12) / 2, CardY + 478, (InW - 12) / 2, 46, _status.ServerPid == null ? null : StopServer);
        }
        else if (_status.ServerPid == null) CardSecond("仅启动服务器", OnlyServer);
        else if (_status.Running is { Mode: not Mode.Single }) CardSecond("停止服务器", StopServer);
        else
        {
            Button("重启服务器", InX, CardY + 478, (InW - 12) / 2, 46, OnlyServer);
            Button("停止服务器", InX + (InW + 12) / 2, CardY + 478, (InW - 12) / 2, 46, StopServer);
        }
    }

    void QuickFields(string account)
    {
        bool first = account.Length == 0;
        float y = CardY + 176;
        Label("单机账号", InX, y - 34, 160, 24, 14, Ink.Mute);
        Link("手动登录", InX + InW, y - 34, () => UseAccount(""), right: true);
        var field = R(InX, y, InW, 58);
        void Choose()
        {
            if (first) { UseAccount(""); return; }
            var choices = Safe(_core.Accounts.List).OrderByDescending(a => a.Account == S.DefaultAccount).Take(12)
                .Select(a => (a.Account + (a.Account == S.DefaultAccount ? "  · 默认" : ""), a.Account == account,
                    (Action)(() => UseAccount(a.Account))));
            DropDown(InX, y + 60, InW, choices.Append(("手动输入账号", false, () => UseAccount(""))));
        }
        Add(field, (p, hover) =>
        {
            p.Fill(field, Ink.Field, 4);
            p.Stroke(field, hover ? Ink.Gold : Ink.Edge, 4);
            p.Icon("user", InX + 17, y + 19, 20, Ink.Gold);
            p.Text(first ? "默认账号" : account, R(InX + 51, y, InW - 104, 58), 18, Ink.Text, true);
        }, Choose);
        DropArrow(InX, y, InW, Choose);
        Para(first ? "首次进入会自动创建并记住账号，无需填写密码。" : "已记住密码。要更换密码，请前往「账号角色」。", InX, y + 78, InW);
    }

    void LoginFields(string[] active, string? block)
    {
        float y = CardY + 130;
        var box = Input("account", "账号", InX, y, InW, initial: _account, tail: 40);
        if (box.Tag == null)
        {
            box.Tag = this;
            box.TextChanged += (_, _) =>
            {
                if (_selecting) return;
                _manualLogin = true;
                _account = box.Text.Trim();
                _loginError = "";
                SetValue("password", S.PasswordFor(_account));
                Rebuild();
            };
        }
        DropArrow(InX, y, InW, () =>
        {
            var accounts = Safe(_core.Accounts.List);
            if (accounts.Count == 0) { _loginError = "还没有账号，直接输入数字账号和密码即可创建"; Rebuild(); return; }
            DropDown(InX, y + 60, InW, accounts.OrderByDescending(a => a.Account == S.DefaultAccount).Take(12)
                .Select(a => (a.Account + (a.Account == S.DefaultAccount ? "  · 默认" : "") + (active.Contains(a.Account) ? "  · 运行中" : ""),
                    a.Account == _account, (Action)(() => UseAccount(a.Account)))));
        });
        Input("password", "密码", InX, y + 72, InW, password: true, initial: S.PasswordFor(_account));
        Check("记住密码", InX, y + 150, S.RememberPassword, async () =>
        {
            if (S.RememberPassword && S.HasSavedPasswords &&
                !await Ask("关闭记住密码？", "这会清除本机记住的所有密码。自动创建的账号可在「账号角色」里重设密码，角色和存档不会删除。", "清除密码")) return;
            S.RememberPassword = !S.RememberPassword;
            if (!S.RememberPassword) { S.ClearPasswords(); _quickAccount = null; SetValue("password", ""); }
            S.Save(); Rebuild();
        });
        if (CanQuick) Link("返回一键进入", InX + InW, y + 150, RefreshAndShow, right: true);
        string hint = block ?? (_status.Game ? "可以换一个账号，再开一个窗口。" : "输入数字账号和密码，新账号会在确认后创建。");
        if (_loginError.Length > 0) Para(_loginError, InX, y + 198, InW, color: Ink.Red);
        else Para(hint, InX, y + 198, InW);
        void RefreshAndShow() { RefreshSingle(); Rebuild(); }
    }

    /// <summary>只开（或重启）单机服务器，不进游戏。</summary>
    void OnlyServer() => StartSingleServer(null);

    void StartSingleServer(Page? returnTo) => Start(Page.Single, false, async stop =>
    {
        _core.ServerDataDir();
        if (_status.ServerPid != null && !await _core.StopServer()) throw new OperationCanceledException();
        stop.ThrowIfCancellationRequested();
        await _core.StartServer(Mode.Single, stop);
    }, () => StartSingleServer(returnTo), () =>
    {
        if (returnTo is { } page && _page == Page.Single) Go(page);
    });

    void SetDefault(string account)
    {
        if (_trouble?.Page == Page.Single) _trouble = null;
        S.SetDefault(account); S.Save(); RefreshSingle(); Rebuild();
    }

    void UseAccount(string account)
    {
        if (_trouble?.Page == Page.Single) _trouble = null;
        _manualLogin = true;
        _account = account; _loginError = "";
        _selecting = true;
        try { SetValue("account", account); SetValue("password", S.PasswordFor(account)); }
        finally { _selecting = false; }
        Rebuild();
    }

    void LaunchPicked(string account)
    {
        if (_busy || _job != null || account.Length == 0) return;
        _picked = account; _trouble = null;
        Go(Page.Single);
        UseAccount(account);
        Play();
    }

    void Play() => PlaySingle(manual: true);

    async void PlaySingle(bool manual)
    {
        if (_job != null || _busy || DialogOpen) return;
        // 不检测、不搜索，只取要启动的位置。必须在首次建号、开服、保存账号之前完成。
        if (_core.ClientDir() is not { } client)
        {
            NeedClient(manual, "请选择 DNF.exe 所在的 DOF 115 台改游戏文件夹，只需要选一次。");
            return;
        }
        GameRun.Client = client;
        void Retry() => PlaySingle(manual);
        if (Quick && _quickAccount == "")
        {
            Start(Page.Single, true, async stop =>
            {
                try { await _core.CreateFirstSingle(stop); }
                finally { RefreshSingle(); }
                await _core.Play(S.DefaultAccount, S.Password, false, stop);
            }, Retry);
            return;
        }
        string account = Quick ? _quickAccount! : _account;
        string password = Quick ? S.PasswordFor(account) : Value("password");
        if (password.Length == 0) password = S.PasswordFor(account);
        bool create = false;
        _loginError = LoginApi.Check(account, password) ?? _core.LaunchBlock(_status, account) ?? "";
        if (_loginError.Length == 0)
            try
            {
                bool? right = _core.Accounts.Verify(account, password);
                if (right == false) _loginError = "密码错误。忘记密码可以在「账号角色」里重设。";
                create = right == null;
            }
            catch (Exception e) { _loginError = "读取存档失败：" + e.Message; }
        if (Quick && create) _loginError = "当前存档中找不到这个账号，请重新选择。";
        if (_loginError.Length > 0)
        {
            if (Quick) { _manualLogin = true; _account = account; ForgetInput("account", "password"); }
            Rebuild(); FocusInput(LoginApi.Check(account, "1234") != null ? "account" : "password"); return;
        }
        if (create && !await Ask($"新建账号 {account}？", "还没有这个账号，将用刚才输入的密码创建并进入游戏。", "新建并进入")) return;
        if (!Quick) S.Remember(account, password);
        if (S.DefaultAccount.Length == 0) S.SetDefault(account);
        S.Save();
        Start(Page.Single, true, stop => _core.Play(account, password, create, stop), Retry);
    }

    async void CloseGames()
    {
        if (_busy || _job != null) return;
        if (_status.GameCount > 1 && !await Ask("关闭全部游戏？", "只想关闭一个时，请在对应游戏窗口内退出。", "全部关闭")) return;
        await Work(() => Task.Run(GameRun.KillGame));
    }

    // ───────── 局域网、公网 ─────────
    void ServerPage(Mode mode)
    {
        bool lan = mode == Mode.Lan, mine = _status.Ready && _status.Running?.Mode == mode;
        string who = lan ? "朋友" : "玩家", ip = mine && _status.Running!.Address.Length > 0 ? _status.Running.Address : lan ? _core.LanAddress() : _publicIp;
        Card(mine ? "服务器运行中" : lan ? "局域网" : "公网", mine ? lan ? "局域网" : "公网" : lan ? "同一局域网内联机" : "互联网联机");
        GmLink();
        Label("服务器 IP", InX, CardY + 146, 160, 24, 14, Ink.Mute);
        if (!lan) Link("复制端口", InX + InW, CardY + 147, () => { Copy(_core.OpenPorts); Tell("已复制", "请在云服务器安全组或路由器端口转发中放行：\n" + _core.OpenPorts.Replace("\r\n", "\n")); }, right: true);
        else if (!mine && Core.LocalAddresses().Count > 1) Link("更换", InX + InW, CardY + 147, () =>
            DropDown(InX, CardY + 176, InW, Core.LocalAddresses().Take(10).Select(a => (a, a == ip, (Action)(() => { S.LanAddress = a; S.Save(); _note = ""; Rebuild(); })))), right: true);
        Label(ip.Length > 0 ? ip : lan ? "未联网" : "正在获取", InX, CardY + 170, InW, 44, 28, bold: true);
        Rule(InX, CardY + 232, InW);
        if (mine)
        {
            Label($"玩家登录器", InX, CardY + 248, 220, 28, 17, bold: true);
            Link("编辑登录器", InX + InW, CardY + 250, TextDialog, right: true);
            Para(_note.Length > 0 ? _note : $"把登录器发给{who}，放进 DOF 115 台改游戏文件夹，双击就能玩。", InX, CardY + 280, InW);
            CardMain("制作登录器", () => MakeLogin(mode, ip));
            CardSecond("停止服务器", StopServer);
            return;
        }
        float h = Para(_note.Length > 0 ? _note : _status.Ready ? "服务器正以其他模式运行，启动后会切换到当前模式。"
            : lan ? "可以先制作登录器发给同一局域网的朋友，开服后即可连接。" : "首次开服，请先在云服务器安全组或路由器里放行端口。", InX, CardY + 248, InW);
        if (!lan && Core.ProxyOn() && S.PublicAddress.Length == 0) h += Para("检测到代理软件，自动识别的 IP 可能不准确，请核对。", InX, CardY + 252 + h, InW, color: Ink.Gold) + 4;
        if (!lan) Link("手动填写 IP", InX, CardY + 256 + h, IpDialog);
        Link("编辑登录器", InX + InW, CardY + 256 + h, TextDialog, right: true);
        CardMain("启动服务器", () => StartServer(mode));
        Action? make = Core.IsServerAddress(ip) ? () => MakeLogin(mode, ip) : null;
        if (_status.ServerPid == null) CardSecond("制作登录器", make);
        else
        {
            Button("制作登录器", InX, CardY + 478, (InW - 12) / 2, 46, make);
            Button("停止服务器", InX + (InW + 12) / 2, CardY + 478, (InW - 12) / 2, 46, StopServer);
        }
    }

    void StartServer(Mode mode, bool checkClient = true)
    {
        if (_job != null || _busy) return;
        if (checkClient && _core.ClientDir() == null)
        {
            _clientFor = mode; _found = _note = "";
            Go(Page.Client);
            return;
        }
        Start(mode == Mode.Lan ? Page.Lan : Page.Public, false, async stop =>
        {
            // 在重启现有服务器或改防火墙之前，先确认有可用的开服数据。
            _core.ServerDataDir();
            if (_status.Ready && _core.ServerProcess() is { } running)
            {
                running.Dispose();
                if (!await Ask("需要重启服务器", (_status.Running is { Mode: not Mode.Single } ? "在线玩家会掉线，" : "正在运行的游戏会掉线，"), "重启")) throw new OperationCanceledException();
                if (!await _core.StopServer()) throw new OperationCanceledException();
            }
            if (!await _core.AllowFirewall()) _core.Emit("Windows 防火墙放行失败，玩家连不上时请检查防火墙设置。", LogKind.Warn);
            await _core.StartServer(mode, stop);
        }, () => StartServer(mode, checkClient));
    }

    async void FindPublicIp()
    {
        string address = await _core.PublicAddress();
        // 自动识别可能晚于手动填写完成，制作和开服必须使用同一地址。
        _publicIp = Core.IsServerAddress(S.PublicAddress) ? S.PublicAddress : address.Length > 0 ? address : "获取失败";
        if (_page == Page.Public) Rebuild();
    }

    void IpDialog()
    {
        string error = "";
        ForgetInput("ip");
        void Body()
        {
            var at = DialogFrame(560, 300, "手动填写 IP");
            Para("填写服务器的公网 IP，留空则自动识别。", at.X, at.Y - 4, 488);
            Input("ip", "公网 IP", at.X, at.Y + 36, 488, initial: S.PublicAddress, hint: "请输入服务器地址");
            if (error.Length > 0) Label(error, at.X, at.Y + 104, 488, 24, 14, Ink.Red);
            Actions(at.X + 488, at.Y + 146, ("保存", () =>
            {
                string ip = Value("ip").Trim();
                if (ip.Length > 0 && !Core.IsServerAddress(ip)) { error = "IP 格式不正确"; ShowDialogBody(Body); return; }
                S.PublicAddress = ip; S.Save(); _publicIp = _note = ""; CloseDialog(); FindPublicIp();
            }), ("取消", CloseDialog));
        }
        ShowDialogBody(Body); FocusInput("ip");
    }

    void MakeLogin(Mode mode, string ip)
    {
        try
        {
            byte[]? picture = S.LoginBackground == "custom" && File.Exists(_core.P.CustomLoginBackground) ? File.ReadAllBytes(_core.P.CustomLoginBackground)
                : null;
            string file = _core.MakeLogin(Path.Combine(_core.P.LoginOutput, mode == Mode.Lan ? "局域网" : "公网"), ip, picture);
            Reveal(file);
            _note = "已生成登录器，包含服务器地址与公开展示信息。";
        }
        catch (Exception e) { TellTrouble("制作失败", e); }
        Rebuild();
    }

    void TextDialog()
    {
        ForgetInput("t1", "t2", "t3");
        void Body()
        {
            var at = DialogFrame(560, 480, "编辑登录器");
            Label("保存后请重新制作登录器，再发给玩家。", at.X, at.Y - 4, 488, 24, 14, Ink.Mute);
            Label("服务器名", at.X, at.Y + 38, 96, 58, 15); Input("t1", "", at.X + 100, at.Y + 38, 388, initial: S.ServerName);
            Label("副标题", at.X, at.Y + 110, 96, 58, 15); Input("t2", "", at.X + 100, at.Y + 110, 388, initial: S.Subtitle);
            Label("公告", at.X, at.Y + 182, 96, 58, 15); Input("t3", "", at.X + 100, at.Y + 182, 388, 112, initial: string.Join("\r\n", S.Notices), lines: true, size: 16);
            Actions(at.X + 488, at.Y + 322, ("保存", () =>
            {
                if (Value("t1").Trim() is { Length: > 0 } name) S.ServerName = name;
                S.Subtitle = Value("t2").Trim();
                S.Notices = Value("t3").Replace("\r", "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToArray();
                S.Save(); _note = "已保存，请重新制作登录器。"; CloseDialog();
            }), ("取消", CloseDialog));
        }
        ShowDialogBody(Body); FocusInput("t1");
    }

    // ───────── 进度和出错 ─────────
    void JobPage(Job job)
    {
        bool slow = _core.Slow;
        Card(job.Play ? "正在进入游戏" : "正在启动服务器", job.Page switch { Page.Lan => "局域网", Page.Public => "公网", _ => "单机" });
        Progress(() => (_shown, Target().Step), slow ? "首次启动需要整理游戏数据，会比较久，请耐心等待。" : job.Play ? "游戏窗口稍后自动弹出。" : "大约需要二三十秒。");
        CardMain(job.Cancelling ? "正在取消" : "取消", job.Cancelling ? null : () => { job.Cancelling = true; job.Stop.Cancel(); Rebuild(); }, Look.Plain);
    }

    (double Percent, string Step) Target()
    {
        if (_job is not { Play: true }) return (_core.Percent, _core.Step);
        var game = _core.Game;
        return (_core.Percent * 0.6 + (game?.Percent ?? 0) * 0.4, _core.Percent < 100 || game == null ? _core.Step : game.Step);
    }

    async void Start(Page page, bool play, Func<CancellationToken, Task> work, Action retry, Action? then = null)
    {
        if (_job != null || _busy) return;
        var job = _job = new Job(page, play);
        _core.Reset(); _trouble = null; _note = ""; _shown = 0; _page = page;
        Rebuild();
        bool ok = false;
        try { await work(job.Stop.Token); ok = true; }
        catch (OperationCanceledException) { if (play) await _core.CancelGame(); }
        catch (Exception e)
        {
            var what = e as Trouble ?? new Trouble("发生错误", e.Message + "\n如果反复出现，请导出诊断包反馈。", "重试");
            _core.Emit($"{what.Sub}：{what.Text}", LogKind.Error);
            if (e is not Trouble) _core.Emit(e.ToString(), LogKind.Error);
            _trouble = (page, play ? "进入游戏失败" : "启动失败", what, retry);
        }
        _job = null;
        await Poll();
        if (IsDisposed) return;
        Rebuild();
        if (ok && !job.Cancelling) then?.Invoke();
    }

    void TroublePage((Page Page, string Title, Trouble What, Action Retry) t)
    {
        Card(t.Title, t.What.Sub, bad: true);
        if (t.What.Button != null) Link("返回", InX + InW, CardY + 44, () => { _trouble = null; Rebuild(); }, right: true);
        Para(t.What.Text, InX, CardY + 146, InW, 16, 28, Ink.Text);
        if (t.What.Button is { } button) CardMain(button, async () =>
        {
            if (_busy) return;
            bool go = true;
            if (t.What.Fix is { } fix) go = await Work(async () => go = await fix()) && go;
            if (!go) return;
            _trouble = null; await Poll(); t.Retry();
        });
        else CardMain("确定", () => { _trouble = null; Rebuild(); });
        CardSecond("查看日志", LogDialog);
    }

    async void StopServer()
    {
        if (_status.Game && !await Ask("停止服务器？", "正在运行的游戏会掉线，", "停止服务器")) return;
        if (!_status.Game && _status.Running is { Mode: not Mode.Single } && !await Ask("停止服务器？", "在线玩家会掉线，", "停止服务器")) return;
        await Work(_core.StopServer);
    }

    /// <summary>做一件短事：期间不让重复点，出错弹窗说明。</summary>
    async Task<bool> Work(Func<Task> work)
    {
        if (_busy) return false;
        _busy = true; UseWaitCursor = true;
        try { await work(); return true; }
        catch (Exception e) { TellTrouble("操作失败", e); return false; }
        finally { await Poll(); _busy = false; UseWaitCursor = false; if (!IsDisposed) Rebuild(); }
    }

    // ───────── 账号角色 ─────────
    const float PageX = 264, PageW = W - 264 - 43;
    float PageFrame(string title, string? button, Action? click, Look look = Look.Plain)
    {
        Label(title, PageX, 72, 600, 44, 30, bold: true);
        if (button != null) ButtonLeft(button, PageX + PageW, 72, 44, click, look);
        Panel(R(PageX, CardY, PageW, CardH));
        return CardY;
    }

    void LoadAccounts()
    {
        _accounts = Safe(_core.Accounts.List).OrderByDescending(a => a.Account == S.DefaultAccount).ToList();
        _roles = Safe(_core.Accounts.Characters);
        if (_accounts.All(a => a.Account != _picked)) _picked = _accounts.Count == 0 ? "" : _accounts[0].Account;
        _accountTop = _roleTop = 0;
    }
    List<T> Safe<T>(Func<List<T>> read)
    {
        try { return read(); } catch (Exception e) { _core.Emit("读取存档失败：" + e.Message, LogKind.Warn); return []; }
    }

    void Favorite(float cx, float cy, string name)
    {
        bool on = name.Length != 0 && name == S.DefaultAccount;
        Add(R(cx - 18, cy - 18, 36, 36), (p, hover) =>
        {
            if (hover) p.Fill(R(cx - 17, cy - 17, 34, 34), Color.FromArgb(26, 255, 255, 255), 5);
            p.Icon(on ? "favorite" : "star", cx - 10, cy - 10, 20, on || hover ? Ink.Gold : Ink.Mute);
        }, () =>
        {
            if (on) return;
            SetDefault(name);
            if (_page == Page.Accounts) { _picked = name; LoadAccounts(); Rebuild(); }
        });
    }

    void AccountsPage()
    {
        PageFrame("账号角色", "注册账号", () => AccountDialog(null), Look.Main);
        Label($"全服 {_accounts.Count} 个账号    ·    {_roles.Count} 个角色", PageX + 174, 75, 380, 42, 15, Ink.Mute);
        float x = PageX + 24, y = CardY + 24;
        bool Available(AccountStore.Row a) => _job == null && _core.LaunchBlock(_status, a.Account) == null;
        void Select(int i) { _picked = _accounts[i].Account; _roleTop = 0; Rebuild(); }
        void Menu(int i, float mx, float my)
        {
            Select(i);
            var row = _accounts[i];
            string name = row.Account;
            List<(string, bool, Action)> items = [
                ("设为默认", S.DefaultAccount == name, () => { SetDefault(name); LoadAccounts(); Rebuild(); }),
                ("修改密码", false, () => AccountDialog(name))];
            if (Available(row)) items.Insert(0, ("进入游戏", false, () => LaunchPicked(name)));
            DropDown(mx, my, 200, items);
        }
        var groups = _roles.ToLookup(r => r.Uid);
        var rows = _accounts.Select((a, i) => new[] { (i+1).ToString(), a.Account, a.Uid.ToString(), groups[a.Uid].Count().ToString(), "", "" }).ToList();
        Table(x, y, [("序号", 12), ("账号", 60), ("UID", 221), ("角色", 305), ("默认", 359), ("启动", 439)], 506, rows,
            _accounts.FindIndex(a => a.Account == _picked), _accountTop, t => { _accountTop = t; Rebuild(); }, Select, Menu,
            (i, at) =>
            {
                var row = _accounts[i];
                Favorite(x + 374, at + 27, row.Account);
                bool available = Available(row);
                Add(R(x + 406, at + 10, 92, 34), (p, hover) =>
                {
                    var area = R(x + 406, at + 10, 92, 34);
                    p.Fill(area, available && hover ? Ink.Gold : Color.FromArgb(112, 16, 19, 26), 4);
                    p.Stroke(area, available ? Color.FromArgb(110, Ink.Gold) : Ink.Edge, 4);
                    var ink = !available ? Ink.Dim : hover ? Ink.OnGold : Ink.Gold;
                    p.Icon("play", area.X + 6, at + 20, 14, ink);
                    p.Text("进入游戏", R(area.X + 24, at, 66, 54), 14, ink, false);
                }, available ? () => LaunchPicked(row.Account) : null);
            });
        var selected = _accounts.FirstOrDefault(a => a.Account == _picked);
        var roles = selected == null ? [] : groups[selected.Uid].ToList();
        Table(x + 534, y, [("序号", 8), ("角色 ID", 55), ("角色名", 136), ("职业", 324), ("等级", 495)], PageW - 48 - 534,
            roles.Select((r, i) => new[] { (i+1).ToString(), r.Id.ToString(), r.Name, AccountStore.JobName(r.Job), r.Level.ToString() }).ToList(),
            -1, _roleTop, t => { _roleTop = t; Rebuild(); }, null);
        if (roles.Count == 0) Label("暂无角色", x + 542, y + 42, 260, 54, 15, Ink.Mute);
        if (selected == null) { Label("请先注册账号", x + 14, y + 42, 300, 54, 15, Ink.Mute); return; }
        y = CardY + CardH - 28 - 44;
        float left = x;
        Foot("进入游戏", Available(selected) ? () => LaunchPicked(_picked) : null, Look.Main);
        Foot("修改密码", () => AccountDialog(_picked));
        Label(S.DefaultAccount.Length == 0 ? "点击星标设为默认账号" : "默认账号：" + S.DefaultAccount, left + 18, y, 365, 44, 14, Ink.Mute);
        void Foot(string text, Action? click, Look look = Look.Plain)
        {
            float w = (float)Math.Ceiling(Measure(text, 15, true)) + 40;
            Button(text, left, y, w, 44, click, look); left += w + 12;
        }
    }

    void Table(float x, float y, (string Name, float At)[] columns, float w, List<string[]> rows, int on, int top, Action<int> scroll, Action<int>? pick, Action<int, float, float>? menu = null, Action<int, float>? controls = null)
    {
        const int visible = 7; const float line = 54;
        foreach (var c in columns) Label(c.Name, x + c.At, y, w - c.At, 42, 14, Ink.Mute);
        top = Math.Max(0, Math.Min(top, rows.Count - visible));
        for (int i = top; i < Math.Min(rows.Count, top + visible); i++)
        {
            int index = i; float at = y + 42 + (i - top) * line;
            Add(R(x, at, w, line), (p, hover) =>
            {
                p.Fill(R(x, at, w, 1), Ink.Line);
                if (index == on) { p.Fill(R(x, at, w, line), Color.FromArgb(0x20, 255, 255, 255)); p.Fill(R(x, at, 4, line), Ink.Gold); }
                else if (hover) p.Fill(R(x, at, w, line), Color.FromArgb(0x10, 255, 255, 255));
                for (int c = 0; c < columns.Length; c++)
                    p.Text(rows[index][c], R(x + columns[c].At, at, (c + 1 < columns.Length ? columns[c + 1].At : w - 12) - columns[c].At - 8, line), 15, Ink.Text, index == on);
            }, pick == null ? null : () => pick(index),
                rightClick: menu == null ? null : (mx, my) => menu(index, mx, my));
            controls?.Invoke(index, at);
        }
        var area = R(x, y, w, 42 + visible * line);
        var node = Add(area, (p, _) =>
        {
            if (rows.Count <= visible) return;
            float h = visible * line, bar = h * visible / rows.Count;
            p.Fill(R(x + w - 5, y + 42 + (h - bar) * top / (rows.Count - visible), 4, bar), Color.FromArgb(0x60, 255, 255, 255), 2);
        });
        node.Wheel = d => { int next = Math.Max(0, Math.Min(top + d * 2, rows.Count - visible)); if (next != top) scroll(next); };
    }

    /// <summary>注册（account 为空）或给 account 重设密码。</summary>
    void AccountDialog(string? account)
    {
        if (account == null && !_status.Ready) { Tell("服务器未启动", "注册账号要先启动服务器。也可以直接在「单机」页输入新账号和密码，点「进入游戏」自动创建。"); return; }
        string error = "";
        ForgetInput("a1", "a2", "a3");
        void Body()
        {
            var at = DialogFrame(560, account == null ? 440 : 368, account == null ? "注册账号" : "重设密码：" + account);
            Label(account == null ? "账号 3-9 位数字，密码 4-64 位" : "密码 4-64 位", at.X, at.Y - 4, 488, 24, 14, Ink.Mute);
            float y = at.Y + 34;
            if (account == null) { Input("a1", "账号", at.X, y, 488); y += 72; }
            Input("a2", account == null ? "密码" : "新密码", at.X, y, 488, password: true); y += 72;
            Input("a3", "确认密码", at.X, y, 488, password: true); y += 66;
            if (error.Length > 0) Label(error, at.X, y, 488, 24, 14, Ink.Red);
            Actions(at.X + 488, y + 38, (account == null ? "注册" : "保存", Submit), ("取消", CloseDialog));
        }
        async void Submit()
        {
            if (_busy) return;
            string name = account ?? Value("a1").Trim(), pass = Value("a2");
            error = (account == null ? LoginApi.Check(name, pass) : pass.Length is < 4 or > 64 ? "密码须为 4-64 位" : null) ?? (pass != Value("a3") ? "两次输入的密码不一致" : "");
            if (error.Length > 0) { ShowDialogBody(Body); return; }
            _busy = true;
            try
            {
                if (account == null) await _core.Register(name, pass); else _core.Accounts.SetPassword(account, pass);
                if (S.DefaultAccount.Length == 0) S.SetDefault(name);
                S.Remember(name, pass); S.Save();
                _core.Emit(account == null ? "已注册账号 " + name : "已重设密码 " + name, LogKind.Ok);
                _picked = name; LoadAccounts(); CloseDialog(); ForgetInput("a1", "a2", "a3");
                _picked = name;
                UseAccount(name);
            }
            catch (Exception ex) { error = ex.Message; ShowDialogBody(Body); }
            finally { _busy = false; }
        }
        ShowDialogBody(Body); FocusInput(account == null ? "a1" : "a2");
    }

    // ───────── 设置 ─────────
    float _setY;
    float SetRow(string title, string text, bool placeholder = false)
    {
        float y = _setY;
        Label(title, PageX + 36, y + 18, 600, 28, 17, placeholder ? Ink.Dim : Ink.Text, bold: true);
        Label(text, PageX + 36, y + 46, 700, 24, 14, placeholder ? Ink.Dim : Ink.Mute);
        Rule(PageX + 36, y + 88, PageW - 72);
        _setY += 89;
        return y + 22;
    }

    void SettingsPage()
    {
        PageFrame("设置", null, null);
        float right = PageX + PageW - 36;
        _setY = CardY + 12;
        ButtonLeft("更改", right, SetRow("游戏位置", string.IsNullOrEmpty(S.ClientFolder) ? "未设置，启动局域网或公网服务器时检测" : S.ClientFolder), 44, PickClient);
        ButtonLeft("更换", right, SetRow("背景图", "控制台和登录器的背景"), 44, () => Go(Page.Background));
        SetRow("开服数据", "单机、局域网和公网均使用服务端自带的数据，与游戏位置无关");
        ButtonLeft("敬请期待", right, SetRow("真 16:9 宽屏", "扩展游戏画面视野", placeholder: true), 44, null);
        if (_core.Expanded && !File.Exists(_core.P.Database))
            ButtonLeft("选择", right, SetRow("迁移旧存档", "自动查找同级旧版，也可选择原安装目录"), 44, async () =>
            {
                using var picker = new FolderBrowserDialog { Description = "选择旧版三合一根目录（包含 DNF115控制台.exe）", UseDescriptionForTitle = true };
                if (picker.ShowDialog(this) != DialogResult.OK) return;
                string folder = picker.SelectedPath;
                if (await Work(() => Task.Run(() => LegacyImport.Copy(_core.P, folder))))
                {
                    if (!await Work(() => Task.Run(() => ServerUpdate.Apply(_core.P)))) return;
                    RefreshSingle();
                    Go(Page.Settings);
                    Tell("旧存档已复制", "原目录保留，旧存档已通过检查。");
                }
            });
        else ButtonLeft("备份", right, SetRow("备份存档", "服务器运行时也可以备份"), 44, async () =>
        {
            string folder = "";
            if (await Work(() => Task.Run(() => folder = _core.Backup()))) Tell("备份完成", folder, "打开文件夹", () => OpenFolder(folder));
        });
        Link("更多设置", PageX + 36, _setY + 26, () => Go(Page.More));
        var x = _feed == null ? right : UpdateButton(right, _setY + 16);
        Label("版本 " + AppInfo.DisplayVersion(ZipUpdate.CurrentText), x - 200, _setY + 26, 180, 24, 14, Ink.Mute, align: ContentAlignment.MiddleRight);
    }

    void MorePage()
    {
        PageFrame("更多设置", "返回", () => Go(Page.Settings));
        float right = PageX + PageW - 36;
        _setY = CardY + 12;
        ButtonLeft("管理插件", right, SetRow("双开与插件", "在插件页管理城镇假人、同账号编队、内辅助和双开"), 44, () => Go(Page.Plugins));
        if (_feed == null) SetRow("自动更新", "此版本未配置更新源", placeholder: true);
        else
        {
            float updateY = SetRow("自动更新", _updateNote);
            float updateX = UpdateButton(right, updateY);
            Check("启动时检查", updateX - 132, updateY + 10, S.CheckUpdatesOnStart, () =>
            {
                S.CheckUpdatesOnStart = !S.CheckUpdatesOnStart;
                S.Save();
                Rebuild();
            });
        }
        if (_core.Expanded)
        {
            float gmY = SetRow("本机增强 GM", "重启服务端后生效，浏览器访问 http://127.0.0.1:7002/");
            Check("", right - 18, gmY + 10, S.LocalEnhancedGm, () =>
            {
                S.LocalEnhancedGm = !S.LocalEnhancedGm;
                S.Save();
                Rebuild();
            });
        }
        ButtonLeft("查看", right, SetRow("运行日志", "控制台、服务器和启动游戏的记录"), 44, LogDialog);
        float y = SetRow("打开文件夹", "");
        float x = ButtonLeft("程序", right, y, 44, () => OpenFolder(_core.P.Root)) - 12;
        x = ButtonLeft("日志", x, y, 44, () => OpenFolder(_core.P.LogDir)) - 12;
        ButtonLeft("存档", x, y, 44, () => OpenFolder(_core.P.DataDir));
    }

    // ───────── 换底图 ─────────
    void BackgroundPage()
    {
        PageFrame("背景图", "返回", () => Go(Page.Settings));
        float x = PageX + 36, y = CardY + 28;
        Tab("控制台", false, x); Tab("玩家登录器", true, x + 48 + 26);
        Button("自选图片", x, y + 58, 144, 44, PickPicture);
        float foot = CardY + CardH - 28 - 44;
        Button("恢复默认", x, foot, 100, 44, () => UsePicture(""));
        Label(_loginTab ? "选好后需重新制作登录器" : "点击即可更换", x + 120, foot, 600, 44, 14, Ink.Mute);
        void Tab(string text, bool login, float left)
        {
            float tw = Measure(text, 16, true) + 2;
            Add(R(left, y, tw, 36), (p, hover) =>
            {
                p.Text(text, R(left, y, tw + 6, 30), 16, _loginTab == login || hover ? Ink.Text : Ink.Mute, _loginTab == login);
                if (_loginTab == login) p.Fill(R(left, y + 32, tw, 3), Ink.Gold);
            }, () => { _loginTab = login; Rebuild(); });
        }
    }

    void UsePicture(string key)
    {
        if (_loginTab) S.LoginBackground = key; else S.Background = key;
        S.Save(); Rebuild();
    }

    void PickPicture()
    {
        using var d = new OpenFileDialog { Title = "选择图片", Filter = "图片|*.jpg;*.jpeg;*.png;*.bmp" };
        if (d.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            // 缩到 1920 宽再存，登录器发出去也不会太大
            using var from = Open(d.FileName);
            float k = Math.Min(1, 1920f / from.Width);
            using var to = new Bitmap(Math.Max(1, (int)(from.Width * k)), Math.Max(1, (int)(from.Height * k)), System.Drawing.Imaging.PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(to)) { g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic; g.DrawImage(from, 0, 0, to.Width, to.Height); }
            to.Save(_loginTab ? _core.P.CustomLoginBackground : _core.P.CustomBackground, System.Drawing.Imaging.ImageFormat.Jpeg);
            UsePicture("custom");
        }
        catch (Exception e) { Tell("图片打不开", "请换一张 jpg 或 png 图片。\n" + e.Message); }
    }

    // ───────────────────────── 弹窗 ─────────────────────────
    protected override void OnEscape()
    {
        if (DialogOpen && _escape) CloseDialog();
    }
    bool _escape = true;

    void Actions(float right, float y, (string Text, Action Click) main, params (string Text, Action Click)[] rest)
    {
        float x = ButtonLeft(main.Text, right, y, 50, main.Click, Look.Main, 17, 28);
        foreach (var (text, click) in rest) x = ButtonLeft(text, x - 12, y, 50, click, size: 17, pad: 28);
    }

    /// <summary>一段话的弹窗，高度跟着字数走。</summary>
    void Message(string title, string text, (string Text, Action Click) main, params (string Text, Action Click)[] rest) => ShowDialogBody(() =>
    {
        int lines = WrapText(text, 488, 16).Count;
        var at = DialogFrame(560, 184 + lines * 28, title);
        Para(text, at.X, at.Y, 488, 16, 28);
        Actions(at.X + 488, at.Y + lines * 28 + 20, main, rest);
    });

    Task<bool> Ask(string title, string text, string yes)
    {
        var done = new TaskCompletionSource<bool>();
        _escape = false;
        void End(bool r) { _escape = true; CloseDialog(); done.TrySetResult(r); }
        Message(title, text, (yes, () => End(true)), ("取消", () => End(false)));
        return done.Task;
    }

    void Tell(string title, string text) => Message(title, text, ("确定", CloseDialog));
    void Tell(string title, string text, string button, Action click) => Message(title, text, (button, click), ("关闭", CloseDialog));
    void TellTrouble(string title, Exception e)
    {
        _core.Emit(title + "：" + (e is Trouble ? e.Message : e.ToString()), LogKind.Error);
        Tell(e is Trouble t ? t.Sub : title, e.Message);
    }

    void LogDialog()
    {
        const float w = 960, h = 600; const int visible = 15;
        _logTop = -1;
        void Body()
        {
            var lines = _core.Log.ToArray();
            var at = DialogFrame(w, h, "运行日志");
            var box = R(at.X, at.Y, w - 72, 412);
            int last = Math.Max(0, lines.Length - visible), top = _logTop < 0 ? last : Math.Min(_logTop, last);
            var node = Add(box, (p, _) =>
            {
                p.Fill(box, Ink.Field, 4);
                for (int i = 0; i < visible && top + i < lines.Length; i++)
                {
                    var (time, text, kind) = lines[top + i]; float y = box.Y + 11 + i * 26;
                    p.Text(time.ToString("HH:mm:ss"), R(box.X + 18, y, 76, 26), 14, Ink.Dim, false, font: "Consolas");
                    p.Text(text.Replace("\r", "").Replace('\n', ' '), R(box.X + 100, y, box.Width - 118, 26), 14,
                        kind switch { LogKind.Error => Ink.Red, LogKind.Warn => Ink.Gold, LogKind.Ok => Ink.Green, LogKind.Muted or LogKind.Server => Ink.Mute, _ => Ink.Text }, kind == LogKind.Error);
                }
                if (lines.Length > visible) { float bar = Math.Max(24, box.Height * visible / lines.Length); p.Fill(R(box.Right - 6, box.Y + (box.Height - bar) * top / last, 4, bar), Color.FromArgb(0x60, 255, 255, 255), 2); }
            });
            node.Wheel = d => { int next = Math.Max(0, Math.Min(top + d * 3, last)); _logTop = next == last ? -1 : next; ShowDialogBody(Body); };
            Actions(at.X + w - 72, at.Y + 432, ("导出诊断包", ExportDiagnostics), ("复制", () => Copy(string.Join("\r\n", _core.Log.Select(l => $"{l.Time:HH:mm:ss} {l.Text}")))), ("关闭", CloseDialog));
        }
        ShowDialogBody(Body);
    }

    // ───────── 诊断包 ─────────
    async void ExportDiagnostics()
    {
        string path = Path.Combine(_core.P.Root, $"DOF115台改诊断包_{DateTime.Now:yyyyMMdd_HHmm}.zip");
        var accounts = Safe(_core.Accounts.List).Select(a => a.Account).ToList();
        var secrets = accounts.Append(Value("password")).Append(S.Password).Where(s => s.Length >= 3).ToList();
        var st = _status;
        var info = new Dictionary<string, string>
        {
            ["编译号"] = Program.Build, ["服务器"] = st.Ready ? "开着" : st.ServerPid != null ? "没响应" : "没开", ["开服方式"] = st.Running is { } r ? r.Mode.ToString() : "没有记录",
            ["游戏"] = st.Game ? "开着" : "没开", ["客户端目录"] = GameRun.Client, ["最后一次出错"] = _trouble is { } t ? $"{t.What.Sub}：{t.What.Text}" : "没有",
            ["游戏数据缓存"] = _core.P.HasPvfCache ? "有" : "没有", ["账号数"] = accounts.Count.ToString(),
        };
        string log = string.Join("\r\n", _core.Log.Select(l => $"{l.Time:HH:mm:ss.fff} [{l.Kind}] {l.Text}"));
        if (!await Work(() => Task.Run(() =>
        {
            var files = Tail.Read([_core.P.ServerOut], 4 << 20);
            files.AddRange(Tail.Read([CrashLog.FilePath(_core.P.ConsoleDir)]));
            DiagnosticsPack.Create(path, "DOF 115 台改控制台", AppInfo.DisplayVersion(ZipUpdate.CurrentText), log, info, files, secrets);
        }))) return;
        Reveal(path);
        ShowDialogBody(() =>
        {
            var at = DialogFrame(560, 306, "诊断包已导出");
            Label("反馈问题时请附上这个文件：", at.X, at.Y - 4, 488, 28, 16);
            var box = R(at.X, at.Y + 36, 488, 58);
            Add(box, (p, _) => { p.Fill(box, Ink.Field, 4); p.Stroke(box, Ink.Edge, 4); p.Text(Path.GetFileName(path), R(box.X + 18, box.Y, 452, 58), 16, Ink.Text, false); });
            Label("不含密码和存档，IP 和路径已隐藏。", at.X, at.Y + 106, 488, 24, 14, Ink.Mute);
            Actions(at.X + 488, at.Y + 150, ("打开文件夹", () => Reveal(path)), ("关闭", CloseDialog));
        });
    }

    // ───────────────────────── 定时、关闭 ─────────────────────────
    void Tick()
    {
        if (_job != null)
        {
            double target = Target().Percent;
            // 平时追着真实进度走；一个阶段很久时慢慢往前挪一点，让人知道没死
            if (_shown < target) _shown = Math.Min(target, _shown + Math.Max(0.4, (target - _shown) / 6));
            else if (_shown < Math.Min(99, target + 8)) _shown += 0.02;
            TickProgress();
        }
        if (++_ticks % 3 == 0)
        {
            bool slow = _core.Slow;
            _core.PumpLog();
            if (_job != null && slow != _core.Slow && !DialogOpen) Rebuild();
        }
        if (_ticks % 10 == 0) _ = Poll();
    }

    async Task Poll()
    {
        if (_polling || IsDisposed) return;
        _polling = true;
        try
        {
            var next = await Task.Run(_core.Snap);
            if (IsDisposed || next == _status) return;
            // 服务器自己没了（不是在这里点的停止）要说出来
            bool died = _status.Ready && next.ServerPid == null && _job == null && !_busy;
            _status = next;
            if (died) _core.Emit("服务器已停止。", LogKind.Warn);
            Rebuild();
        }
        catch (Exception e) { _core.Emit("读取状态失败：" + e.Message, LogKind.Muted); }
        finally { _polling = false; }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_closing && e.CloseReason == CloseReason.UserClosing && (_job != null || _status.ServerPid != null || _busy))
        {
            e.Cancel = true;
            if (!DialogOpen && !_busy) Message("关闭控制台", _job != null ? "服务器正在启动，关闭后会中断。" : _core.Game is { } g && DateTime.Now - g.Opened < TimeSpan.FromMinutes(3) ? "游戏刚启动，请等进入城镇后再关。是否同时停止服务器？" : "是否同时停止服务器？",
                ("停止并关闭", StopAndClose), ("仅关闭控制台", () => { _closing = true; Close(); }), ("取消", CloseDialog));
        }
        else _tick.Stop();
        base.OnFormClosing(e);
    }

    async void StopAndClose()
    {
        CloseDialog();
        if (_job is { } job) { job.Cancelling = true; job.Stop.Cancel(); while (_job != null) await Task.Delay(100); }
        bool stopped = false;
        if (await Work(async () => stopped = await _core.StopServer()) && stopped) { _closing = true; Close(); }
    }

    static void Reveal(string file) => Process.Start("explorer.exe", $"/select,\"{file}\"");
    static void OpenFolder(string path) { Directory.CreateDirectory(path); Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
    void Copy(string text) { try { Clipboard.SetText(text); } catch (Exception e) { TellTrouble("复制失败", e); } }

}
