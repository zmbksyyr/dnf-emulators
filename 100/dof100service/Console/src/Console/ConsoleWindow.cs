using System.Diagnostics;

namespace Dnf100;

/// <summary>
/// 控制台窗口。左边选页，右边一张卡片一个黄按钮：单机、局域网、公网、账号角色、网页 GM、设置。
/// 服务器给谁用由所在的页决定；出错时卡片变红，能自动处理的给一个「修好再开」。
/// </summary>
internal sealed partial class ConsoleWindow : Stage
{
    enum Page { First, Single, Lan, Public, Accounts, Gm, Cdk, Plugins, Settings, More, Background }
    /// <summary>正在做的一件长事：开服或进游戏。</summary>
    sealed class Job(Page page, bool play) { public readonly Page Page = page; public readonly bool Play = play; public readonly CancellationTokenSource Stop = new(); public bool Cancelling; }

    readonly Core _core;
    readonly System.Windows.Forms.Timer _tick = new() { Interval = 100 };
    Page _page;
    Status _status = new(null, false, false, false, null, null);
    Job? _job;
    (Page Page, string Title, Trouble What, Action Retry)? _trouble;
    string _client = "", _found = "", _publicIp = "", _note = "";
    bool _searching, _polling, _busy, _closing;
    double _shown; int _ticks;
    UpdateInfo? _update;
    string _picked = "", _account;
    int _accountTop, _roleTop, _logTop = -1;
    bool _loginTab;
    List<AccountStore.Row> _accounts = [];
    List<CharacterStore.Character> _roles = [];
    readonly Dictionary<string, Image> _thumbs = [];

    static readonly (string Key, string Name)[] Pictures =
        [("jianhun", "剑魂"), ("axiuluo", "阿修罗"), ("liulang", "流浪武士"), ("kuangzhan", "狂战士"), ("xuefa", "血法师"), ("andian", "暗殿骑士"), ("juezhan", "决战者"), ("shengqi", "圣骑士（女）"), ("wunv", "巫女")];

    Settings S => _core.S;

    long? _alsoUid;
    public ConsoleWindow(Core core, bool updated, bool playDefault = false, long? alsoUid = null) : base("DNF100 控制台")
    {
        _core = core;
        _alsoUid = alsoUid;
        _core.Ask = Ask;
        _core.PickPvf = PickPvf;
        _account = S.DefaultAccount.Length > 0 ? S.DefaultAccount : Safe(_core.Accounts.List).FirstOrDefault()?.Account ?? "";
        _profileSelected = _account.Length > 0;
        _client = GameRun.Client = _core.ClientDir() ?? "";
        _page = Page.Single;
        if (updated) _note = "已更新到 " + UpdateFeed.CurrentText;
        _tick.Tick += (_, _) => Tick();
        Shown += (_, _) =>
        {
            if (!ShowInTaskbar) return; // --shots 不启动服务或修改用户设置
            _core.Emit($"控制台 {UpdateFeed.CurrentText}（{Program.Build}）打开");
            Task.Run(() => { new ConsoleUpdate(_core.P.Root).Settle(); UpdateFeed.CleanupStale(UpdateFeed.ExecutablePath); });
            CheckUpgrade(playDefault);
            _ = CheckUpdate();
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
            case Page.First: FirstPage(); break;
            case Page.Single or Page.Lan or Page.Public when _job is { } job && job.Page == _page: JobPage(job); break;
            case Page.Single or Page.Lan or Page.Public when _trouble is { } t && t.Page == _page: TroublePage(t); break;
            case Page.Single: SinglePage(); break;
            case Page.Lan or Page.Public: ServerPage(_page == Page.Lan ? Mode.Lan : Mode.Public); break;
            case Page.Accounts: AccountsPage(); break;
            case Page.Gm: GmPage(); break;
            case Page.Cdk: CdkPage(); break;
            case Page.Plugins: PluginsPage(); break;
            case Page.Settings: SettingsPage(); break;
            case Page.More: MorePage(); break;
            case Page.Background: BackgroundPage(); break;
        }
        Side();
        WindowButtons();
    }

    void PickBackground()
    {
        string key = S.Background.Length > 0 ? S.Background : _page switch { Page.First or Page.Single => "jianhun", Page.Lan => "axiuluo", Page.Gm => "wunv", _ => "liulang" };
        if (key == "custom" && !File.Exists(_core.P.CustomBackground) || key != "custom" && Pictures.All(p => p.Key != key)) key = "jianhun";
        SetBackground(key == "custom" ? (key, File.GetLastWriteTimeUtc(_core.P.CustomBackground)) : (key, default(DateTime)), () => key == "custom" ? Open(_core.P.CustomBackground) : Built("bg." + key));
    }
    static Image Open(string path) => Image.FromStream(new MemoryStream(File.ReadAllBytes(path)));
    static Image Built(string name) => Image.FromStream(typeof(ConsoleWindow).Assembly.GetManifestResourceStream(name)!);

    void Side()
    {
        Add(R(0, 0, 216, H), (p, _) => p.Glass(R(0, 0, 216, H), Color.FromArgb(0xB3, 0x12, 0x16, 0x1D), 0));
        Label("DNF100 控制台", 28, 26, 180, 28, 19, bold: true);
        var (text, color) = _job != null && !_status.Ready || _status.Starting ? ("正在启动", Ink.Gold) : _trouble != null && !_status.Ready ? ("服务器异常", Ink.Bad)
            : _status.Ready ? ("服务器运行中", Ink.Green) : _status.ServerPid != null ? ("服务器无响应", Ink.Gold) : ("服务器未启动", Color.FromArgb(0xAE, 0xB5, 0xC0));
        Add(R(28, 60, 180, 24), (p, _) => { p.Fill(R(28, 68, 8, 8), color, 2); p.Text(text, R(44, 60, 160, 24), 14, Ink.Mute, false); });

        float y = 118;
        Nav("user", "单机", Page.Single, true); Nav("lan", "局域网", Page.Lan, true); Nav("globe", "公网", Page.Public, true);
        y += 20;
        Nav("users", "账号角色", Page.Accounts); Nav("web", "网页 GM", Page.Gm);
        Nav("ticket", "CDK 兑换", Page.Cdk);
        Nav("plug", "插件", Page.Plugins);
        Nav("tune", "设置", Page.Settings);
        y = H - 20 - 92;
        Item("down", "导出诊断包", ExportDiagnostics, false, false);
        Item("again", _update != null ? "有新版本" : "检查更新", () => { if (_update != null) UpdateDialog(); else _ = CheckUpdate(true); }, false, false, _update != null ? "1" : null, _update != null);

        void Nav(string icon, string name, Page page, bool big = false) =>
            Item(icon, name, () => Go(page), _page == page || page == Page.Settings && (_page is Page.More or Page.Background) || page == Page.Single && _page == Page.First, big);
        void Item(string icon, string name, Action? click, bool on, bool big, string? tail = null, bool badge = false)
        {
            float top = y, h = big ? 52 : 46;
            y += h;
            Add(R(0, top, 216, h), (p, hover) =>
            {
                if (on) { p.Fill(R(0, top, 216, h), Color.FromArgb(0x24, 255, 255, 255)); p.Fill(R(0, top, 4, h), Ink.Gold); }
                else if (hover) p.Fill(R(0, top, 216, h), Color.FromArgb(0x14, 255, 255, 255));
                var color = click == null ? Ink.Dim : on || big ? Ink.Text : Color.FromArgb(0xDF, 0xE3, 0xE9);
                p.Icon(icon, 28, top + (h - 19) / 2, 19, color);
                p.Text(name, R(60, top, 120, h), big ? 17 : 15, color, big || on);
                if (badge) { p.Fill(R(170, top + h / 2 - 9, 18, 18), Color.FromArgb(0xE5, 0x43, 0x2F), 4); p.Text(tail!, R(170, top + h / 2 - 9, 18, 18), 12, Ink.Text, true, ContentAlignment.MiddleCenter); }
                else if (tail != null) p.Text(tail, R(140, top, 48, h), 12, color, false, ContentAlignment.MiddleRight);
            }, click);
        }
    }

    void Go(Page page)
    {
        SaveLimit();
        _page = page; _note = "";
        if (page == Page.Accounts) LoadAccounts();
        if (page == Page.Cdk) RefreshCodes();
        if (page == Page.Public && _publicIp.Length == 0) FindPublicIp();
        Rebuild();
    }

    // ───────── 找客户端 ─────────
    Action? _resume;
    /// <summary>开服不需要客户端，账号密码通过后真正要打开游戏时才检查。没有就先去找，选好后接着做 resume。</summary>
    bool HasClient(Action resume)
    {
        _client = GameRun.Client = _core.ClientDir() ?? "";
        if (_client.Length > 0) return true;
        _resume = resume; _found = "";
        Go(Page.First);
        if (!_searching) Search();
        return false;
    }

    void FirstPage()
    {
        if (_searching)
        {
            Card("正在查找游戏", "进入游戏需要 100 级客户端");
            Para("正在扫描硬盘里的 100 级客户端。", InX, CardY + 146, InW);
            CardSecond("手动选择", PickClient);
        }
        else if (_found.Length > 0)
        {
            Card("找到游戏", "进入游戏需要 100 级客户端");
            Label("游戏位置", InX, CardY + 146, InW, 24, 14, Ink.Mute);
            Para(_found, InX, CardY + 174, InW, 18, 32, Ink.Text);
            CardMain("使用这个位置", () => UseClient(_found));
            CardSecond("选择其他位置", PickClient);
        }
        else
        {
            Card("没找到游戏", "进入游戏需要 100 级客户端");
            Para("请选择 DNF.exe 所在的文件夹。", InX, CardY + 146, InW, 16, 28, Ink.Text);
            if (_note.Length > 0) Para(_note, InX, CardY + 256, InW, color: Ink.Red);
            CardMain("选择游戏文件夹", PickClient);
            CardSecond("返回", () => Go(Page.Single));
        }
    }

    async void Search()
    {
        _searching = true; Rebuild();
        _found = await Task.Run(_core.SearchClient) ?? "";
        _searching = false;
        if (_page == Page.First) Rebuild();
    }

    void UseClient(string folder)
    {
        S.ClientFolder = folder; S.Save();
        _client = GameRun.Client = _core.ClientDir() ?? "";
        if (_page != Page.First) { Rebuild(); return; }
        Go(Page.Single);
        _resume!();
    }

    string? PickPvf()
    {
        using var d = new OpenFileDialog { Title = "选择 100 级客户端里的 Script.pvf", Filter = "Script.pvf|Script.pvf" };
        return d.ShowDialog(this) == DialogResult.OK ? d.FileName : null;
    }

    void PickClient()
    {
        using var d = new FolderBrowserDialog { Description = "选择游戏文件夹（DNF.exe 所在的文件夹）", UseDescriptionForTitle = true, InitialDirectory = _client };
        if (d.ShowDialog(this) != DialogResult.OK) return;
        if (GameRun.FindClient(d.SelectedPath) != null) { UseClient(d.SelectedPath); return; }
        if (_page == Page.First) { _note = "所选文件夹里没有 DNF.exe，请重新选择。"; Rebuild(); }
        else Tell("没找到游戏", "所选文件夹里没有 DNF.exe，请重新选择。");
    }

    // ───────── 单机 ─────────
    string _loginError = "";
    bool _selecting, _profileSelected;
    bool SingleProfile => _profileSelected && (_status.ServerPid == null || _status.Running?.Mode == Mode.Single);
    void CheckUpgrade(bool playDefault)
    {
        try
        {
            if (!_core.NeedsUpgrade()) { if (playDefault) Play(); return; }
            Start(Page.Single, false, _core.Upgrade, () => CheckUpgrade(playDefault), () =>
            {
                UseAccount(S.DefaultAccount);
                _note = "旧存档已转换，可右键账号修改密码";
                Rebuild();
                if (playDefault) Play();
            });
        }
        catch (Exception ex) { TellTrouble("无法检查旧版存档", ex); }
    }

    void SinglePage()
    {
        bool playing = _status.Game;
        var active = _core.ActiveAccounts;
        string sub = playing ? active.Length > 0 ? "运行中 · " + string.Join("、", active) : "已有游戏运行" :
            _note.Length > 0 ? _note : _status.Ready ? "服务器运行中" : "登录时自动启动服务器";
        Card("单机", sub);
        GmLink();
        float y = CardY + 130;
        var box = Input("account", "账号", InX, y, InW, initial: _account, tail: 40);
        if (box.Tag == null)
        {
            box.Tag = this;
            box.TextChanged += (_, _) =>
            {
                if (_selecting) return;
                _profileSelected = false;
                _account = box.Text.Trim().ToLowerInvariant();
                _loginError = "";
                SetValue("password", S.PasswordFor(_account));
                Rebuild();
            };
        }
        DropArrow(InX, y, InW, () =>
        {
            var accounts = Safe(_core.Accounts.List);
            if (accounts.Count == 0) { AccountDialog(null); return; }
            DropDown(InX, y + 60, InW, accounts.OrderByDescending(a => a.Account == S.DefaultAccount)
                .Select(a => (a.Account + (a.Account == S.DefaultAccount ? "  · 默认" : "") + (active.Contains(a.Account) ? "  · 运行中" : ""),
                    a.Account == _account, (Action)(() => UseAccount(a.Account)))));
        });
        Input("password", "密码", InX, y + 72, InW, password: true, initial: S.PasswordFor(_account),
            hint: SingleProfile ? "本机控制台自动登录" : "");
        Check("记住密码", InX, y + 150, S.RememberPassword, () =>
        {
            S.RememberPassword = !S.RememberPassword;
            if (!S.RememberPassword) S.ClearPasswords();
            S.Save(); Rebuild();
        });
        Favorite(InX + 130, y + 162, _account);
        Label(_account.Length > 0 && S.DefaultAccount == _account ? "默认" : "设默认", InX + 149, y + 150, 60, 24, 14, Ink.Mute);
        Link("注册账号", InX + InW, y + 150, () => AccountDialog(null), right: true);
        string? block = _core.LaunchBlock(_status, _account);
        string hint = block ?? (playing ? "多开已开启，可用其他账号进入游戏。" : "");
        if (_loginError.Length > 0) Para(_loginError, InX, y + 198, InW, color: Ink.Red);
        else if (hint.Length > 0) Para(hint, InX, y + 198, InW, color: Ink.Mute);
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

    /// <summary>只开（或重启）单机服务器，不进游戏。用来开网页 GM。</summary>
    void OnlyServer() => Start(Page.Single, false, async stop =>
    {
        if (_status.ServerPid != null && !await _core.StopServer()) throw new OperationCanceledException();
        stop.ThrowIfCancellationRequested();
        await _core.StartServer(Mode.Single, stop);
        await _core.SyncAccounts(stop);
    }, OnlyServer);

    void SetDefault(string account)
    {
        if (!Safe(_core.Accounts.List).Any(a => a.Account == account)) { Tell("请先选择账号", "请从列表选择已注册的账号。"); return; }
        S.SetDefault(account);
        if (_account == account && Value("password") is { Length: > 0 } pass && _core.Accounts.Verify(account, pass))
            S.Remember(account, pass);
        S.Save(); Rebuild();
    }

    void UseAccount(string account)
    {
        _account = account; _loginError = "";
        _profileSelected = account.Length != 0;
        _selecting = true;
        try { SetValue("account", account); SetValue("password", S.PasswordFor(account)); }
        finally { _selecting = false; }
        Rebuild();
    }

    void LaunchPicked(string account)
    {
        if (_busy || _job != null || account.Length == 0) return;
        _picked = account;
        _trouble = null;
        Go(Page.Single);
        // 输入框跨页面复用。即使点的是当前行，也重新填入该账号自己的登录信息。
        UseAccount(account);
        if (!SingleProfile) { Play(); return; }
        if (HasClient(() => LaunchPicked(account))) Start(Page.Single, true, stop => _core.Play(account, null, stop), () => LaunchPicked(account));
    }

    void Play()
    {
        if (_job != null || _busy) return;
        string account = _account, password = Value("password");
        bool profile = SingleProfile && password.Length == 0;
        _loginError = account.Length == 0 ? "请选择或输入账号" : _core.LaunchBlock(_status, account) ?? "";
        if (_loginError.Length == 0 && !profile)
            _loginError = password.Length == 0 ? "请输入密码" : !_core.Accounts.Verify(account, password) ? "账号或密码错误" : "";
        if (_loginError.Length > 0) { Rebuild(); FocusInput(account.Length == 0 ? "account" : "password"); return; }
        if (!profile) S.Remember(account, password);
        if (S.DefaultAccount.Length == 0) S.SetDefault(account);
        S.Save();
        if (!HasClient(Play)) return;
        var next = _alsoUid;
        _alsoUid = null;
        Start(Page.Single, true, stop => _core.Play(account, profile ? null : password, stop), Play, () =>
        {
            // 联调重开双窗口：等默认账号已连接，再走账号页同一个启动入口。
            if (next is not { } uid || !S.MultiOpen || _status.Running?.Mode != Mode.Single) return;
            var row = Safe(_core.Accounts.List).FirstOrDefault(a => a.Uid == uid && a.Account != account);
            if (row != null) LaunchPicked(row.Account);
        });
    }

    async void CloseGames()
    {
        if (_busy || _job != null) return;
        if (_status.GameCount > 1 && !await Ask("关闭全部游戏？", "只想关闭一个时，请在对应游戏窗口内退出。", "全部关闭")) return;
        await Work(() => Task.Run(GameRun.KillGame));
    }

    /// <summary>联机开好服后自动进游戏：进度和结果都留在开服那一页。</summary>
    void AutoPlay(Page page)
    {
        string account = S.DefaultAccount, password = S.Password;
        if (!S.AutoLaunchGame || account.Length == 0 || password.Length == 0 || GameRun.Running()) return;
        if (_client.Length == 0) { _note = "未设置游戏位置，没有自动进入游戏。"; Rebuild(); return; }
        Start(page, true, stop => _core.Play(account, password, stop), () => AutoPlay(page));
    }

    // ───────── 局域网、公网 ─────────
    void ServerPage(Mode mode)
    {
        bool lan = mode == Mode.Lan, mine = _status.Ready && _status.Running?.Mode == mode;
        string who = lan ? "朋友" : "玩家", ip = mine && _status.Running!.Address.Length > 0 ? _status.Running.Address : lan ? _core.LanAddress() : _publicIp;
        Card(mine ? "服务器运行中" : lan ? "局域网" : "公网", mine ? lan ? "局域网" : "公网" : lan ? "同一局域网内联机" : "互联网联机");
        GmLink();
        Label("服务器 IP", InX, CardY + 146, 160, 24, 14, Ink.Mute);
        if (!lan) Link("复制端口", InX + InW, CardY + 147, () => { Copy(Core.PortsText); Tell("已复制", "请在云服务器安全组或路由器端口转发中放行：\n" + Core.PortsText.Replace("\r\n", "\n")); }, right: true);
        else if (!mine && Core.LocalAddresses().Count > 1) Link("更换", InX + InW, CardY + 147, () =>
            DropDown(InX, CardY + 176, InW, Core.LocalAddresses().Take(10).Select(a => (a, a == ip, (Action)(() => { S.LanAddress = a; S.Save(); Rebuild(); })))), right: true);
        Label(ip.Length > 0 ? ip : lan ? "未联网" : "正在获取", InX, CardY + 170, InW, 44, 28, bold: true);
        Rule(InX, CardY + 232, InW);
        if (mine)
        {
            Label($"玩家登录器", InX, CardY + 248, 220, 28, 17, bold: true);
            Link("编辑登录器", InX + InW, CardY + 250, TextDialog, right: true);
            Para(_note.Length > 0 ? _note : $"把登录器和加密配置一起发给{who}，放在游戏目录内。", InX, CardY + 280, InW);
            CardMain("制作登录器", () => MakeLogin(mode, ip));
            CardSecond("停止服务器", StopServer);
            return;
        }
        float h = Para(_status.Ready ? "服务器正以其他模式运行，启动后会切换到当前模式。"
            : lan ? "启动后可制作登录器，发给同一局域网的朋友。" : "首次开服，请先在云服务器安全组或路由器里放行端口。", InX, CardY + 248, InW);
        if (!lan && Core.ProxyOn() && S.PublicAddress.Length == 0) h += Para("检测到代理软件，自动识别的 IP 可能不准确，请核对。", InX, CardY + 252 + h, InW, color: Ink.Gold) + 4;
        if (!lan) Link("手动填写 IP", InX, CardY + 256 + h, IpDialog);
        CardMain("启动服务器", () => StartServer(mode));
        if (_status.ServerPid != null) CardSecond("停止服务器", StopServer);
    }

    void StartServer(Mode mode)
    {
        Start(mode == Mode.Lan ? Page.Lan : Page.Public, false, async stop =>
        {
            if (_status.Ready && _core.ServerProcess() is { } running)
            {
                running.Dispose();
                if (!await Ask("需要重启服务器", (_status.Running is { Mode: not Mode.Single } ? "在线玩家会掉线，存档会自动保存。" : "正在运行的游戏会掉线，存档会自动保存。"), "重启")) throw new OperationCanceledException();
                if (!await _core.StopServer()) throw new OperationCanceledException();
            }
            if (!await _core.AllowFirewall()) _core.Emit("Windows 防火墙放行失败，玩家连不上时请检查防火墙设置。", LogKind.Warn);
            await _core.StartServer(mode, stop);
            await _core.SyncAccounts(stop);
        }, () => StartServer(mode), () => AutoPlay(mode == Mode.Lan ? Page.Lan : Page.Public));
    }

    async void FindPublicIp()
    {
        _publicIp = await _core.PublicAddress();
        if (_publicIp.Length == 0) _publicIp = "获取失败";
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
            Input("ip", "公网 IP", at.X, at.Y + 36, 488, initial: S.PublicAddress, hint: "203.0.113.25");
            if (error.Length > 0) Label(error, at.X, at.Y + 104, 488, 24, 14, Ink.Red);
            Actions(at.X + 488, at.Y + 146, ("保存", () =>
            {
                string ip = Value("ip").Trim();
                if (ip.Length > 0 && !Core.IsServerAddress(ip)) { error = "IP 格式不正确"; ShowDialogBody(Body); return; }
                S.PublicAddress = ip; S.Save(); _publicIp = ""; CloseDialog(); FindPublicIp();
            }), ("取消", CloseDialog));
        }
        ShowDialogBody(Body); FocusInput("ip");
    }

    void MakeLogin(Mode mode, string ip)
    {
        try
        {
            byte[]? picture = S.LoginBackground == "custom" && File.Exists(_core.P.CustomLoginBackground) ? File.ReadAllBytes(_core.P.CustomLoginBackground)
                : S.LoginBackground is { Length: > 0 } key && key != "kuangzhan" && Pictures.Any(p => p.Key == key) ? Bytes("login." + key) : null;
            string file = _core.MakeLogin(mode, ip, picture);
            Reveal(file);
            _note = "已生成通用 EXE 和加密配置，请将两个文件一起发送。";
        }
        catch (Exception e) { TellTrouble("制作失败", e); }
        Rebuild();
        static byte[] Bytes(string name) { using var s = typeof(ConsoleWindow).Assembly.GetManifestResourceStream(name)!; using var m = new MemoryStream(); s.CopyTo(m); return m.ToArray(); }
    }

    void TextDialog()
    {
        ForgetInput("t1", "t2", "t3");
        void Body()
        {
            var at = DialogFrame(560, 480, "编辑登录器");
            Label("保存后重新制作，只需分发新的加密配置文件。", at.X, at.Y - 4, 488, 24, 14, Ink.Mute);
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
        Progress(() => (_shown, Target().Step), slow ? "首次启动需要整理数据，约两三分钟。" : job.Play ? "游戏窗口稍后自动弹出。" : "大约需要十几秒。");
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
        if (ok) then?.Invoke();
    }

    void TroublePage((Page Page, string Title, Trouble What, Action Retry) t)
    {
        Card(t.Title, t.What.Sub, bad: true);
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
        if (_status.Game && !await Ask("停止服务器？", "正在运行的游戏会掉线，存档会自动保存。", "停止服务器")) return;
        if (!_status.Game && _status.Running is { Mode: not Mode.Single } && !await Ask("停止服务器？", "在线玩家会掉线，存档会自动保存。", "停止服务器")) return;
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
        _accounts = Safe(_core.Accounts.Roster).OrderByDescending(a => a.Registered && a.Account == S.DefaultAccount)
            .ThenBy(a => a.Uid ?? long.MaxValue).ThenBy(a => a.Account).ToList();
        _roles = Safe(new CharacterStore(_core.P.CharactersDb).List);
        if (_accounts.All(a => KeyOf(a) != _picked)) _picked = _accounts.Count == 0 ? "" : KeyOf(_accounts[0]);
        _accountTop = _roleTop = 0;
    }
    List<T> Safe<T>(Func<List<T>> read)
    {
        try { return read(); } catch (Exception e) { _core.Emit("读取存档失败：" + e.Message, LogKind.Warn); return []; }
    }

    static string KeyOf(AccountStore.Row row) => row.Registered ? row.Account : "#" + row.Uid;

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
        var active = _core.ActiveAccounts;
        bool Available(AccountStore.Row a) => a.Registered && _job == null && _core.LaunchBlock(_status, a.Account) == null;
        void Select(int i) { _picked = KeyOf(_accounts[i]); _roleTop = 0; Rebuild(); }
        void Menu(int i, float mx, float my)
        {
            Select(i);
            var row = _accounts[i];
            if (!row.Registered) return;
            string name = row.Account;
            List<(string, bool, Action)> items = [
                ("设为默认", S.DefaultAccount == name, () => { SetDefault(name); LoadAccounts(); Rebuild(); }),
                ("修改账号", false, () => RenameDialog(name)),
                ("修改密码", false, () => AccountDialog(name))];
            if (Available(row)) items.Insert(0, ("进入游戏", false, () => LaunchPicked(name)));
            DropDown(mx, my, 200, items);
        }
        var groups = _roles.ToLookup(r => r.Uid);
        List<CharacterStore.Character> Characters(AccountStore.Row a) => a.Uid.HasValue
            ? groups[a.Uid].ToList() : groups[null].Where(r => r.Account == a.Account).ToList();
        var rows = _accounts.Select((a, i) => new[] { (i+1).ToString(), a.Account, a.Uid?.ToString() ?? "待分配", Characters(a).Count.ToString(), "", "" }).ToList();
        Table(x, y, [("序号", 12), ("账号", 60), ("UID", 221), ("角色", 305), ("默认", 359), ("启动", 439)], 506, rows,
            _accounts.FindIndex(a => KeyOf(a) == _picked), _accountTop, t => { _accountTop = t; Rebuild(); }, Select, Menu,
            (i, at) =>
            {
                var row = _accounts[i];
                if (!row.Registered) { Label("仅存档", x + 405, at, 87, 54, 14, Ink.Mute); return; }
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
        var selected = _accounts.FirstOrDefault(a => KeyOf(a) == _picked);
        List<CharacterStore.Character> roles = selected == null ? [] : Characters(selected);
        Table(x + 534, y, [("序号", 8), ("角色 ID", 55), ("角色名", 136), ("职业", 324), ("等级", 495)], PageW - 48 - 534,
            roles.Select((r, i) => new[] { (i+1).ToString(), r.Id.ToString(), r.Name, CharacterStore.JobName(r.Job), r.Level.ToString() }).ToList(),
            -1, _roleTop, t => { _roleTop = t; Rebuild(); }, null);
        if (roles.Count == 0) Label("暂无角色", x + 542, y + 42, 260, 54, 15, Ink.Mute);
        if (selected == null) { Label("请先注册账号", x + 14, y + 42, 300, 54, 15, Ink.Mute); return; }
        y = CardY + CardH - 28 - 44;
        if (!selected.Registered) { Label("仅有存档映射，不支持登录或修改凭据。", x, y, 660, 44, 15, Ink.Mute); return; }
        float left = x;
        Foot("进入游戏", Available(selected) ? () => LaunchPicked(_picked) : null, Look.Main);
        Foot("修改账号", () => RenameDialog(_picked));
        Foot("修改密码", () => AccountDialog(_picked));
        Foot("删除账号", active.Contains(_picked) ? null : DeleteAccount, Look.Red);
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

    void RenameDialog(string account)
    {
        ForgetInput("rename");
        string error = "";
        void Body()
        {
            var at = DialogFrame(560, 302, "修改账号：" + account);
            Label("保留 UID、角色 ID 和原密码，修改前请退出该账号。", at.X, at.Y, 488, 24, 14, Ink.Mute);
            Input("rename", "新账号", at.X, at.Y + 36, 488, initial: account);
            if (error.Length > 0) Label(error, at.X, at.Y + 104, 488, 24, 14, Ink.Red);
            Actions(at.X + 488, at.Y + 144, ("保存", Submit), ("取消", CloseDialog));
        }
        async void Submit()
        {
            if (_busy) return;
            string target = Value("rename").Trim().ToLowerInvariant();
            _busy = true;
            try
            {
                var status = await Task.Run(_core.Snap);
                if (_core.ActiveAccounts.Contains(account)) throw new InvalidOperationException("请先退出这个账号。");
                await AccountAdmin.Rename(_core.P, status, account, target);
                S.Renamed(account, target); S.Save();
                _picked = target;
                if (_account == account) UseAccount(target);
                LoadAccounts(); CloseDialog();
            }
            catch (Exception ex) { error = ex.Message; ShowDialogBody(Body); }
            finally { _busy = false; }
        }
        ShowDialogBody(Body); FocusInput("rename");
    }

    /// <summary>注册（account 为空）或给 account 改密码。</summary>
    void AccountDialog(string? account)
    {
        string error = "";
        ForgetInput("a1", "a2", "a3");
        void Body()
        {
            var at = DialogFrame(560, account == null ? 440 : 368, account == null ? "注册账号" : "改密码：" + account);
            Label(account == null ? "账号 2-16 位小写字母或数字，密码 4-64 位" : "密码 4-64 位", at.X, at.Y - 4, 488, 24, 14, Ink.Mute);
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
            string name = account ?? Value("a1").Trim().ToLowerInvariant(), pass = Value("a2");
            error = LoginApi.Check(name, pass) ?? (pass != Value("a3") ? "两次输入的密码不一致" : "");
            if (error.Length > 0) { ShowDialogBody(Body); return; }
            _busy = true;
            try
            {
                var status = await Task.Run(_core.Snap);
                if (account == null)
                {
                    if (_core.Accounts.Register(name, pass) is { } problem) throw new InvalidOperationException(problem);
                    if (S.DefaultAccount.Length == 0) S.SetDefault(name);
                }
                else await AccountAdmin.Password(_core.P, status, account, pass);
                S.Remember(name, pass); S.Save();
                _core.Emit(account == null ? "已注册账号 " + name : "已修改密码 " + name, LogKind.Ok);
                if (account == null && status.GmUrl != null && !_core.NeedsUpgrade())
                    try { await AccountAdmin.Provision(_core.P, status); }
                    catch (Exception ex) { _core.Emit("UID 将在下次登录时分配：" + ex.Message, LogKind.Warn); }
                _picked = name; LoadAccounts(); CloseDialog(); ForgetInput("a1", "a2", "a3");
                if (_page == Page.Single || name == _account)
                {
                    UseAccount(name);
                    SetValue("password", pass);
                }
                Rebuild();
            }
            catch (Exception ex) { error = ex.Message; ShowDialogBody(Body); }
            finally { _busy = false; }
        }
        ShowDialogBody(Body); FocusInput(account == null ? "a1" : "a2");
    }

    async void DeleteAccount()
    {
        string name = _picked;
        if (!await Ask($"删除账号 {name}？", "角色不会删除，重新注册同名账号即可恢复。", "删除账号")) return;
        if (!await Work(() => { _core.Accounts.Delete(name); return Task.CompletedTask; })) return;
        _core.Emit("已删除账号 " + name, LogKind.Ok);
        S.Forget(name); S.Save();
        LoadAccounts();
        if (_account == name) UseAccount(_picked);
        Rebuild();
    }

    // ───────── 设置 ─────────
    float _setY;
    float SetRow(string title, string text)
    {
        float y = _setY;
        Label(title, PageX + 36, y + 18, 600, 28, 17, bold: true);
        Label(text, PageX + 36, y + 46, 700, 24, 14, Ink.Mute);
        Rule(PageX + 36, y + 88, PageW - 72);
        _setY += 89;
        return y + 22;
    }

    void SettingsPage()
    {
        PageFrame("设置", null, null);
        float right = PageX + PageW - 36;
        _setY = CardY + 12;
        ButtonLeft("更改", right, SetRow("游戏位置", _client.Length > 0 ? _client : "未设置"), 44, PickClient);
        ButtonLeft("更换", right, SetRow("背景图", "控制台和登录器的背景"), 44, () => Go(Page.Background));
        Check("", right - 18, SetRow("开服后自动进入游戏", S.DefaultAccount.Length == 0 || S.Password.Length == 0 ? "用于局域网和公网，需先在单机页登录过并记住密码" : $"用于局域网和公网，当前账号 {S.DefaultAccount}") + 10, S.AutoLaunchGame, () => { S.AutoLaunchGame = !S.AutoLaunchGame; S.Save(); Rebuild(); });
        ButtonLeft("备份", right, SetRow("备份存档", "服务器运行时也可以备份"), 44, async () =>
        {
            string folder = "";
            if (await Work(() => Task.Run(() => folder = _core.Backup()))) Tell("备份完成", folder, "打开文件夹", () => OpenFolder(folder));
        });
        Link("更多设置", PageX + 36, _setY + 26, () => Go(Page.More));
        Label("版本 " + UpdateFeed.CurrentText, right - 300, _setY + 26, 300, 24, 14, Ink.Mute, align: ContentAlignment.MiddleRight);
    }

    // ───────── 插件 ─────────
    void PluginsPage()
    {
        PageFrame("插件", null, null);
        float left = PageX + 36, right = PageX + PageW - 36, mine = right - 150, login = right - 32;
        float top = CardY + 6;
        Header("客户端插件", "下次启动游戏生效。修改登录器选项后，请重新生成登录器。", "控制台", "登录器");
        foreach (var plugin in Plugins.All)
        {
            float y = Row(plugin.Name, plugin.Text);
            Check("", mine, y, S.PluginsOn.Contains(plugin.Key), () =>
            {
                S.PluginsOff = Flip(S.PluginsOff, plugin.Key);
                if (plugin.Key == Plugins.Wide) S.SwitchToWideOnce = S.Widescreen;
                S.Save(); Rebuild();
            });
            Check("", login, y, S.LoginPluginsOn.Contains(plugin.Key), () => { S.LoginPluginsOff = Flip(S.LoginPluginsOff, plugin.Key); S.Save(); Rebuild(); });
        }

        Header("启动与剧情", "", "范围", "启用");
        string showDigest = Path.Combine(_core.P.RuntimeDir, "show-story-digest.flag");
        bool blocked = !File.Exists(showDigest);
        Check("", login, Row("屏蔽剧情摘要", "下次选角时跳过剧情回顾，保留原有阅读记录和任务进度", "本服"), blocked, async () =>
        {
            await Work(async () =>
            {
                if (blocked)
                {
                    Directory.CreateDirectory(_core.P.RuntimeDir);
                    await File.WriteAllTextAsync(showDigest, "");
                }
                else File.Delete(showDigest);
            });
        });
        Check("", login, Row("允许多开", "单机服可用不同账号同时进入游戏，关闭后不影响已打开的窗口", "本机"), S.MultiOpen, () => { S.MultiOpen = !S.MultiOpen; S.Save(); Rebuild(); });
        Check("", login, Row("屏蔽 TP 助手", "不启动 TPHelper，每个游戏窗口约省 200 MB 内存", "本机"), S.FilterTpHelper, () => { S.FilterTpHelper = !S.FilterTpHelper; S.Save(); Rebuild(); });

        void Header(string title, string note, string first, string second)
        {
            Label(title, left, top + 14, 184, 24, 16, Ink.Gold, bold: true);
            Label(note, left + 190, top + 14, 650, 24, 14, Ink.Mute);
            Label(first, mine - 41, top + 14, 100, 24, 14, Ink.Mute, align: ContentAlignment.MiddleCenter);
            Label(second, login - 41, top + 14, 100, 24, 14, Ink.Mute, align: ContentAlignment.MiddleCenter);
            top += 52;
        }
        float Row(string title, string text, string? scope = null)
        {
            Rule(left, top, right - left);
            float y = top + 15;
            Label(title, left, y, 184, 24, 16, bold: true);
            Label(text, left + 190, y, 650, 24, 14, Ink.Mute);
            if (scope != null) Label(scope, mine - 41, y, 100, 24, 14, Ink.Mute, align: ContentAlignment.MiddleCenter);
            top += 55;
            return y;
        }

        static string[] Flip(string[]? off, string key) => (off ?? []).Contains(key) ? off!.Where(k => k != key).ToArray() : [.. off ?? [], key];
    }

    void MorePage()
    {
        PageFrame("更多设置", "返回", () => Go(Page.Settings));
        float right = PageX + PageW - 36;
        _setY = CardY + 12;
        Input("limit", "", right - 320, SetRow("IP 白名单", _limitError.Length > 0 ? _limitError : "多个 IP 或网段用逗号隔开，留空不限制，重启服务器后生效") - 1, 320, 46, initial: S.AllowedAddresses, size: 15, hint: "不限制");
        ButtonLeft("重建", right, SetRow("重建资源索引", "更换图片包或音效包后使用，可加快游戏启动"), 44, _client.Length == 0 ? null : async () =>
        {
            if (GameRun.Running()) { Tell("请先关闭游戏", "游戏运行时无法重建索引。"); return; }
            int code = -1;
            if (await Work(async () => code = await _core.RebuildIndex(_client))) Tell(code == 0 ? "重建完成" : "重建失败", code == 0 ? "下次启动游戏时生效。" : "请查看运行日志。");
        });
        ButtonLeft("查看", right, SetRow("运行日志", "控制台、服务器和启动器的记录"), 44, LogDialog);
        float y = SetRow("打开文件夹", "");
        float x = ButtonLeft("程序", right, y, 44, () => OpenFolder(_core.P.Root)) - 12;
        x = ButtonLeft("日志", x, y, 44, () => OpenFolder(_core.P.LogDir)) - 12;
        ButtonLeft("存档", x, y, 44, () => OpenFolder(_core.P.DataDir));
    }

    string _limitError = "";
    void SaveLimit()
    {
        if (_page != Page.More) return;
        string text = Value("limit").Trim();
        _limitError = "";
        if (text == S.AllowedAddresses) return;
        try { Core.AllowedList(text); S.AllowedAddresses = text; S.Save(); }
        catch (Exception e) { SetValue("limit", S.AllowedAddresses); Tell("保存失败", e.Message); }
    }

    // ───────── 换底图 ─────────
    void BackgroundPage()
    {
        PageFrame("背景图", "返回", () => Go(Page.Settings));
        float x = PageX + 36, y = CardY + 28;
        Tab("控制台", false, x); Tab("玩家登录器", true, x + 48 + 26);
        string on = _loginTab ? S.LoginBackground.Length > 0 ? S.LoginBackground : "kuangzhan" : S.Background;
        const float gap = 22; float w = (PageW - 72 - gap * 4) / 5, h = w * 9 / 16;
        for (int i = 0; i <= Pictures.Length; i++)
        {
            float left = x + i % 5 * (w + gap), top = y + 58 + i / 5 * (h + 48);
            bool custom = i == Pictures.Length;
            string key = custom ? "custom" : Pictures[i].Key, name = custom ? "自选图片" : Pictures[i].Name;
            Add(R(left - 4, top - 4, w + 8, h + 42), (p, hover) =>
            {
                var box = R(left, top, w, h);
                if (custom) { p.Fill(box, Color.FromArgb(hover ? 0x28 : 0x14, 255, 255, 255), 4); p.Icon("plus", left + w / 2 - 14, top + h / 2 - 14, 28, Ink.Text); }
                else p.Image(Thumb((_loginTab ? "login." : "bg.") + key), box);
                if (key == on) p.Stroke(R(left - 3, top - 3, w + 6, h + 6), Ink.Gold, 4, 3); else p.Stroke(box, hover ? Ink.Text : Ink.Edge, 0);
                p.Text(name, R(left, top + h + 6, w, 28), 14, Ink.Text, false, ContentAlignment.MiddleCenter);
            }, () => { if (custom) PickPicture(); else UsePicture(key); });
        }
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

    Image Thumb(string name)
    {
        if (_thumbs.TryGetValue(name, out var image)) return image;
        using var full = Built(name);
        // 缩略图裁成 16:9
        var small = new Bitmap(400, 225);
        using var g = Graphics.FromImage(small);
        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
        float h = 400f * full.Height / full.Width;
        g.DrawImage(full, 0, Math.Min(0, (225 - h) / 2), 400, Math.Max(h, 225));
        return _thumbs[name] = small;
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
    protected override void OnEscape() { if (DialogOpen && _escape) CloseDialog(); }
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
        string path = Path.Combine(_core.P.Root, $"DNF100诊断包_{DateTime.Now:yyyyMMdd_HHmm}.zip");
        var accounts = Safe(_core.Accounts.List).Select(a => a.Account).ToList();
        var secrets = accounts.Append(Value("password")).Append(S.Password).Append(S.DefaultPassword).Where(s => s.Length >= 3 && s != AccountStore.LocalAccount).ToList();
        var st = _status;
        var info = new Dictionary<string, string>
        {
            ["编译号"] = Program.Build, ["服务器"] = st.Ready ? "开着" : st.ServerPid != null ? "没响应" : "没开", ["开服方式"] = st.Running is { } r ? $"{r.Mode}，账号登录 {r.AccountMode}" : "没有记录",
            ["游戏"] = st.Game ? "开着" : "没开", ["客户端目录"] = _client, ["最后一次出错"] = _trouble is { } t ? $"{t.What.Sub}：{t.What.Text}" : "没有",
            ["游戏数据缓存"] = File.Exists(_core.P.PreparedCache) ? "有" : "没有", ["账号数"] = accounts.Count.ToString(),
        };
        string log = string.Join("\r\n", _core.Log.Select(l => $"{l.Time:HH:mm:ss.fff} [{l.Kind}] {l.Text}"));
        if (!await Work(() => Task.Run(() =>
        {
            string dnf = Path.Combine(_client, "DNF.exe");
            if (_client.Length > 0 && File.Exists(dnf)) info["DNF.exe"] = FileVersionInfo.GetVersionInfo(dnf).FileVersion?.Replace('.', '_') + "，" + new FileInfo(dnf).Length + " 字节";
            var files = Tail.Read([_core.P.ServerOut], 4 << 20);
            files.AddRange(Tail.Read([Path.Combine(_core.P.ConsoleDir, "minilauncher.log"), CrashLog.FilePath(_core.P.ConsoleDir)]));
            DiagnosticsPack.Create(path, "DNF100 控制台", UpdateFeed.CurrentText, log, info, files, secrets);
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

    // ───────── 更新 ─────────
    async Task CheckUpdate(bool asked = false)
    {
        if (!UpdateFeed.Configured) { if (asked) Tell("检查更新", $"当前版本 {UpdateFeed.CurrentText}，未配置更新服务器。"); return; }
        try
        {
            var info = await UpdateFeed.Fetch(UpdateFeed.ConsoleProduct, S.BootstrapIssued);
            if (info.Issued > S.BootstrapIssued) { S.BootstrapIssued = info.Issued; S.Save(); }
            _update = UpdateFeed.IsNewer(info) ? info : null;
            if (asked) { if (_update != null) UpdateDialog(); else Tell("已是最新版本", "当前版本 " + UpdateFeed.CurrentText + "。"); }
            else if (!DialogOpen) Rebuild();
        }
        catch (Exception e)
        {
            _core.Emit("检查更新失败：" + e.Message, LogKind.Muted);
            if (asked) Tell("检查更新失败", "请检查网络后重试。");
        }
    }

    void UpdateDialog()
    {
        if (_update is not { } info || _busy) return;
        if (_job != null) { Tell("暂时不能更新", "请等服务器或游戏启动完成。"); return; }
        string notes = string.Join("\n", info.Notes.Replace("\r", "").Split('\n').Where(l => l.Trim().Length > 0).Take(8).Select(l => "·  " + l.Trim()));
        Message("有新版本 " + info.Version, (notes.Length > 0 ? notes + "\n" : "") + "更新时会停止服务器并备份存档，在线玩家会掉线。", ("立即更新", RunUpdate), ("稍后", CloseDialog));
    }

    async void RunUpdate()
    {
        var info = _update!;
        long got = 0, size = info.Size; string step = "正在下载"; bool downloading = true;
        _busy = true; _escape = false;
        void Body()
        {
            var at = DialogFrame(560, 260, "正在更新");
            Para(step, at.X, at.Y, 488, 16, 28);
            var bar = R(at.X, at.Y + 72, 488, 10);
            Add(bar, (p, _) => { p.Fill(bar, Color.FromArgb(0x2E, 255, 255, 255), 2); p.Fill(R(bar.X, bar.Y, Math.Max(4, size > 0 ? bar.Width * got / size : 0), 10), Ink.Gold, 2); });
            Label(downloading ? $"{got >> 20} MB / {size >> 20} MB" : "请不要关闭控制台", at.X, at.Y + 98, 488, 24, 14, Ink.Mute);
        }
        ShowDialogBody(Body);
        using var paint = new System.Windows.Forms.Timer { Interval = 300 };
        paint.Tick += (_, _) => ShowDialogBody(Body);
        paint.Start();
        var update = new ConsoleUpdate(_core.P.Root);
        try
        {
            _core.Emit("开始更新到 " + info.Version);
            await update.Download(info, (g, s) => { got = g; size = s; }, CancellationToken.None);
            downloading = false; paint.Stop();
            step = "下载完成，正在停止服务器并备份存档"; ShowDialogBody(Body);
            if (GameRun.Running()) await Task.Run(GameRun.KillGame);
            if (!await _core.StopServer()) throw new Trouble("更新已取消", "服务器未能停止。");
            _escape = false;
            await Task.Run(_core.Backup);
            step = "正在安装新版本"; ShowDialogBody(Body);
            await Task.Run(update.Apply);
            try { update.Restart(); } catch { update.RollBack(); throw; }
            _closing = true; Close();
        }
        catch (Exception e)
        {
            paint.Stop();
            _core.Emit("更新失败：" + e, LogKind.Error);
            Tell(e is Trouble t ? t.Sub : "更新失败", (e is Trouble ? e.Message : "已恢复到原版本，存档不受影响。\n" + e.Message));
        }
        finally { _busy = false; _escape = true; }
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
        if (_ticks % 18000 == 0 && !DialogOpen) _ = CheckUpdate();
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
            if (_page == Page.Cdk && !_queryCodes && !DialogOpen) RefreshCodes();
            if (died) _core.Emit("服务器已停止。", LogKind.Warn);
            Rebuild();
        }
        catch (Exception e) { _core.Emit("读取状态失败：" + e.Message, LogKind.Muted); }
        finally { _polling = false; }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        SaveLimit();
        if (!_closing && e.CloseReason == CloseReason.UserClosing && (_job != null || _status.ServerPid != null || _busy))
        {
            e.Cancel = true;
            if (!DialogOpen && !_busy) Message("关闭控制台", _job != null ? "服务器正在启动，关闭后会中断。" : "是否同时停止服务器？",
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

#if DEBUG
    /// <summary>开发时逐页截图：--shots 目录。只读状态，不开服。</summary>
    public void Shots(string folder)
    {
        _tick.Stop(); Directory.CreateDirectory(folder);
        void Shot(string name) { Rebuild(); using var b = new Bitmap(ClientSize.Width, ClientSize.Height); DrawToBitmap(b, new Rectangle(Point.Empty, ClientSize)); b.Save(Path.Combine(folder, name + ".png")); }
        _status = new(null, false, false, false, null, null);
        _found = @"D:\游戏\DNF100"; _page = Page.First; Shot("00first");
        _found = ""; Shot("00none");
        _page = Page.Single; Shot("01single");
        _account = "player1"; Shot("01account"); _account = "";
        _job = new Job(Page.Single, true); _shown = 72; Shot("02job"); _job = null;
        _status = new(1, true, false, true, null, new(1, false)); Shot("03play");
        _status = new(null, false, false, false, null, null); _page = Page.Lan; Shot("04lan");
        _status = new(1, true, false, false, null, new(1, true, Mode.Lan, "192.168.1.20")); Shot("05lanrun");
        TextDialog(); Shot("05text"); CloseDialog();
        _status = new(null, false, false, false, null, null); _publicIp = "203.0.113.25"; _page = Page.Public; Shot("06pub");
        _trouble = (Page.Public, "启动失败", new Trouble("上次的服务器仍在运行", "需要先关闭它才能重新启动，存档不受影响。", "关闭并重新启动"), () => { }); Shot("07err");
        LogDialog(); Shot("07log"); CloseDialog(); _trouble = null;
        _page = Page.Accounts; LoadAccounts(); Shot("08acc"); AccountDialog(null); Shot("08reg"); CloseDialog();
        _page = Page.Gm; Shot("09gm"); _page = Page.Cdk; Shot("09cdk"); _page = Page.Plugins; Shot("09plug"); _page = Page.Settings; Shot("10set"); _page = Page.More; Shot("11more"); _page = Page.Background; Shot("12bg");
        _update = new UpdateInfo { Version = "4.1.0", Notes = "修好希洛克团本结算\n网页 GM 可以批量寄邮件" }; _page = Page.Single; UpdateDialog(); Shot("13upd"); CloseDialog();
        _closing = true;
    }
#endif
}
