using System.Diagnostics;

namespace Dnf100;

/// <summary>
/// 控制台窗口。左边选页，右边一张卡片一个黄按钮：单机、局域网、公网、账号角色、网页 GM、设置。
/// 服务器给谁用由所在的页决定；出错时卡片变红，能自动处理的给一个「修好再开」。
/// </summary>
internal sealed class ConsoleWindow : Stage
{
    enum Page { First, Single, Lan, Public, Accounts, Gm, Settings, More, Background }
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

    public ConsoleWindow(Core core, bool updated) : base("DNF100 控制台")
    {
        _core = core;
        _core.Ask = Ask;
        _account = string.IsNullOrWhiteSpace(S.DefaultAccount) ? AccountStore.LocalAccount : S.DefaultAccount;
        _client = GameRun.Client = _core.ClientDir() ?? "";
        _page = _client.Length > 0 ? Page.Single : Page.First;
        if (updated) _note = "已经更新到 " + UpdateFeed.CurrentText;
        _tick.Tick += (_, _) => Tick();
        Shown += (_, _) =>
        {
            _core.Emit($"控制台 {UpdateFeed.CurrentText}（{Program.Build}）打开");
            Task.Run(() => { new ConsoleUpdate(_core.P.Root).Settle(); UpdateFeed.CleanupStale(UpdateFeed.ExecutablePath); });
            if (_page == Page.First) Search();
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
        var (text, color) = _job != null || _status.Starting ? ("正在启动", Ink.Gold) : _trouble != null && !_status.Ready ? ("服务器出错了", Ink.Bad)
            : _status.Ready ? ("服务器开着", Ink.Green) : _status.ServerPid != null ? ("服务器没响应", Ink.Gold) : ("服务器没开", Color.FromArgb(0xAE, 0xB5, 0xC0));
        Add(R(28, 60, 180, 24), (p, _) => { p.Fill(R(28, 68, 8, 8), color, 2); p.Text(text, R(44, 60, 160, 24), 14, Ink.Mute, false); });

        float y = 118;
        Nav("user", "单机", Page.Single, true); Nav("lan", "局域网", Page.Lan, true); Nav("globe", "公网", Page.Public, true);
        y += 20;
        Nav("users", "账号角色", Page.Accounts); Nav("web", "网页 GM", Page.Gm);
        Item("ticket", "CDK 兑换", null, false, false, "预留");
        Nav("tune", "设置", Page.Settings);
        y = H - 20 - 92;
        Item("down", "导出诊断包", ExportDiagnostics, false, false);
        Item("again", _update != null ? "有新版本" : "检查更新", () => { if (_update != null) UpdateDialog(); else _ = CheckUpdate(true); }, false, false, _update != null ? "1" : null, _update != null);

        void Nav(string icon, string name, Page page, bool big = false) =>
            Item(icon, name, () => Go(page), _page == page || page == Page.Settings && (_page is Page.More or Page.Background), big);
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
        if (_client.Length == 0 && page is (Page.Single or Page.Lan or Page.Public)) page = Page.First;
        SaveLimit();
        _page = page; _note = "";
        if (page == Page.Accounts) LoadAccounts();
        if (page == Page.Public && _publicIp.Length == 0) FindPublicIp();
        Rebuild();
    }

    // ───────── 第一次打开 ─────────
    void FirstPage()
    {
        if (_searching)
        {
            Card("正在找你的游戏", "只找这一次，以后都记得");
            Para("在这台电脑的硬盘里找 100 级客户端，几秒钟就好。", InX, CardY + 146, InW);
            CardSecond("不等了，我自己选", PickClient);
        }
        else if (_found.Length > 0)
        {
            Card("找到你的游戏了", "只问这一次，以后都记得");
            Label("游戏在这里", InX, CardY + 146, InW, 24, 14, Ink.Mute);
            Para(_found, InX, CardY + 174, InW, 18, 32, Ink.Text);
            CardMain("就用这个", () => UseClient(_found));
            CardSecond("不是这个，我自己选", PickClient);
        }
        else
        {
            Card("没找到游戏", "告诉我它在哪，以后都记得");
            Para("点下面的按钮，选游戏文件夹。就是里面有 DNF.exe 的那个。", InX, CardY + 146, InW, 16, 28, Ink.Text);
            if (_note.Length > 0) Para(_note, InX, CardY + 256, InW, color: Ink.Red);
            CardMain("选游戏文件夹", PickClient);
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
        Go(_page == Page.First ? Page.Single : _page);
    }

    void PickClient()
    {
        using var d = new FolderBrowserDialog { Description = "选游戏文件夹（里面有 DNF.exe）", UseDescriptionForTitle = true, InitialDirectory = _client };
        if (d.ShowDialog(this) != DialogResult.OK) return;
        if (GameRun.FindClient(d.SelectedPath) != null) { UseClient(d.SelectedPath); return; }
        if (_page == Page.First) { _note = "刚才那个文件夹里没有 DNF.exe，再选一次。"; Rebuild(); }
        else Tell("这里没有游戏", "刚才那个文件夹里没有 DNF.exe，再选一次。");
    }

    // ───────── 单机 ─────────
    bool Local => _account == AccountStore.LocalAccount;
    string AccountName => Local ? "本机 local" : _account;

    void SinglePage()
    {
        if (_status.Game)
        {
            Card("正在游戏里", "存档会自动保存");
            Label("当前账号", InX, CardY + 146, InW, 24, 14, Ink.Mute);
            Label(AccountName, InX, CardY + 170, InW, 44, 28, bold: true);
            CardMain("关闭游戏", async () => { await Work(() => Task.Run(GameRun.KillGame)); }, Look.Plain);
            if (_status.ServerPid != null) CardSecond("停止服务器", StopServer);
            return;
        }
        Card("单机", _note.Length > 0 ? _note : _status.Ready ? "服务器开着，点一下就进" : "服务器不用管，会自动开");
        float y = CardY + 146;
        Add(R(InX, y, InW, 58), (p, hover) =>
        {
            p.Fill(R(InX, y, InW, 58), Ink.Field, 4); p.Stroke(R(InX, y, InW, 58), hover ? Ink.Gold : Ink.Edge, 4);
            p.Text("账号", R(InX + 18, y, 50, 58), 15, Ink.Mute, false);
            p.Text(AccountName, R(InX + 64, y, InW - 110, 58), 17, Ink.Text, false);
            float cx = InX + InW - 24, cy = y + 28;
            p.Lines(Ink.Text, 2, new PointF(cx - 6, cy - 2), new PointF(cx, cy + 4), new PointF(cx + 6, cy - 2));
        }, () =>
        {
            var names = new[] { AccountStore.LocalAccount }.Concat(Safe(_core.Accounts.List).Select(a => a.Account)).ToList();
            DropDown(InX, y + 60, InW, names.Take(12).Select(a => (a == AccountStore.LocalAccount ? "本机 local（不用密码）" : a, a == _account, (Action)(() => UseAccount(a)))));
        });
        if (Local) Input("nopass", "密码", InX, y + 72, InW, enabled: false, hint: "本机账号不用密码");
        else Input("password", "密码", InX, y + 72, InW, password: true, initial: S.RememberPassword ? S.Password : "");
        if (!Local) Check("记住密码", InX, y + 144, S.RememberPassword, () => { S.RememberPassword = !S.RememberPassword; if (!S.RememberPassword) S.Password = ""; S.Save(); Rebuild(); });
        Link("注册新账号", InX + InW, y + 145, () => AccountDialog(null), right: true);
        CardMain("进入游戏", Play);
        if (_status.ServerPid != null) CardSecond("停止服务器", StopServer);
    }

    void UseAccount(string account)
    {
        if (account != _account)
        {
            _account = S.DefaultAccount = account; S.Password = ""; S.Save();
            SetValue("password", "");
        }
        Rebuild();
        if (!Local) FocusInput("password");
    }

    void Play()
    {
        if (_job != null) return;
        string password = Local ? "" : Value("password");
        if (!Local)
        {
            if (password.Length == 0) { _note = "先填密码"; Rebuild(); FocusInput("password"); return; }
            S.Password = S.RememberPassword ? password : "";
        }
        S.DefaultAccount = _account; S.Save();
        Start(Page.Single, true, stop => _core.Play(_account, password, stop), Play);
    }

    // ───────── 局域网、公网 ─────────
    void ServerPage(Mode mode)
    {
        bool lan = mode == Mode.Lan, mine = _status.Ready && _status.Running?.Mode == mode;
        string who = lan ? "朋友" : "玩家", ip = mine && _status.Running!.Address.Length > 0 ? _status.Running.Address : lan ? _core.LanAddress() : _publicIp;
        Card(mine ? "服务器开着" : lan ? "局域网" : "公网", mine ? who + "用登录器就能进来" : lan ? "和朋友连同一个路由器，一起玩" : "谁都能连进来玩");
        Label("你的 IP，已自动识别", InX, CardY + 146, 160, 24, 14, Ink.Mute);
        if (!lan) Link("复制要放行的端口", InX + InW, CardY + 147, () => { Copy(Core.PortsText); Tell("复制好了", "把这些端口贴到云后台的安全组，或者路由器的端口转发里：\n" + Core.PortsText.Replace("\r\n", "\n")); }, right: true);
        else if (!mine && Core.LocalAddresses().Count > 1) Link("不对？换一个", InX + InW, CardY + 147, () =>
            DropDown(InX, CardY + 176, InW, Core.LocalAddresses().Take(10).Select(a => (a, a == ip, (Action)(() => { S.LanAddress = a; S.Save(); Rebuild(); })))), right: true);
        Label(ip.Length > 0 ? ip : lan ? "没连上网" : "正在查", InX, CardY + 170, InW, 44, 28, bold: true);
        Rule(InX, CardY + 232, InW);
        if (mine)
        {
            Label($"给{who}一个登录器", InX, CardY + 248, 220, 28, 17, bold: true);
            Link("改字和公告", InX + InW, CardY + 250, TextDialog, right: true);
            Para(_note.Length > 0 ? _note : $"点下面的按钮，会自动打开文件夹。把里面的文件发给{who}，放进游戏文件夹就能玩。", InX, CardY + 280, InW);
            CardMain("制作登录器", () => MakeLogin(mode, ip));
            CardSecond("停止服务器", StopServer);
            return;
        }
        float h = Para(_status.Ready ? "服务器现在开着，是别的方式。点启动会换过来，先存好档再重开。"
            : lan ? "开服以后，这里会教你把登录器发给朋友。" : "先把端口贴到云后台或路由器里放行，再点启动。", InX, CardY + 248, InW);
        if (!lan) Link("IP 不对？自己填", InX, CardY + 256 + h, IpDialog);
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
                if (!await Ask("要重开一次服务器", (_status.Running is { Mode: not Mode.Single } ? "正在玩的人会掉线。" : "单机里正在玩的话会掉线。") + "\n会先存档。", "重开")) throw new OperationCanceledException();
                if (!await _core.StopServer()) throw new OperationCanceledException();
            }
            if (!await _core.AllowFirewall()) _core.Emit("Windows 防火墙没放行成功，别人连不进来时检查一下防火墙。", LogKind.Warn);
            await _core.StartServer(mode, true, stop);
        }, () => StartServer(mode), () =>
        {
            if (S.AutoLaunchGame && !Local && !GameRun.Running())
                Start(Page.Single, true, stop => _core.Play(_account, S.Password, stop), Play);
        });
    }

    async void FindPublicIp()
    {
        _publicIp = await _core.PublicAddress();
        if (_publicIp.Length == 0) _publicIp = "没查到";
        if (_page == Page.Public) Rebuild();
    }

    void IpDialog()
    {
        string error = "";
        ForgetInput("ip");
        void Body()
        {
            var at = DialogFrame(560, 300, "自己填 IP");
            Para("填别人连你用的公网 IP。清空就恢复自动识别。", at.X, at.Y - 4, 488);
            Input("ip", "公网 IP", at.X, at.Y + 36, 488, initial: S.PublicAddress, hint: "例如 203.0.113.25");
            if (error.Length > 0) Label(error, at.X, at.Y + 104, 488, 24, 14, Ink.Red);
            Actions(at.X + 488, at.Y + 146, ("保存", () =>
            {
                string ip = Value("ip").Trim();
                if (ip.Length > 0 && !Core.IsServerAddress(ip)) { error = "这不是一个 IP，像 203.0.113.25 这样填。"; ShowDialogBody(Body); return; }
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
            _note = "做好了，在弹出来的文件夹里：DNF100登录器.exe。发过去，放进游戏文件夹就能玩。";
        }
        catch (Exception e) { TellTrouble("登录器没做成", e); }
        Rebuild();
        static byte[] Bytes(string name) { using var s = typeof(ConsoleWindow).Assembly.GetManifestResourceStream(name)!; using var m = new MemoryStream(); s.CopyTo(m); return m.ToArray(); }
    }

    void TextDialog()
    {
        ForgetInput("t1", "t2", "t3");
        void Body()
        {
            var at = DialogFrame(560, 480, "改字和公告");
            Label("改完点「保存」，再重新制作登录器。", at.X, at.Y - 4, 488, 24, 14, Ink.Mute);
            Label("服务器名", at.X, at.Y + 38, 96, 58, 15); Input("t1", "", at.X + 100, at.Y + 38, 388, initial: S.ServerName);
            Label("小标题", at.X, at.Y + 110, 96, 58, 15); Input("t2", "", at.X + 100, at.Y + 110, 388, initial: S.Subtitle);
            Label("公告", at.X, at.Y + 182, 96, 58, 15); Input("t3", "", at.X + 100, at.Y + 182, 388, 112, initial: string.Join("\r\n", S.Notices), lines: true, size: 16);
            Actions(at.X + 488, at.Y + 322, ("保存", () =>
            {
                if (Value("t1").Trim() is { Length: > 0 } name) S.ServerName = name;
                S.Subtitle = Value("t2").Trim();
                S.Notices = Value("t3").Replace("\r", "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToArray();
                S.Save(); _note = "改好了，点下面的按钮重新做一个登录器，再发出去。"; CloseDialog();
            }), ("取消", CloseDialog));
        }
        ShowDialogBody(Body); FocusInput("t1");
    }

    // ───────── 进度和出错 ─────────
    void JobPage(Job job)
    {
        bool slow = _core.Slow;
        Card(job.Play ? "正在进入游戏" : "正在启动服务器", slow ? "这次会久一点" : job.Play ? "会自动按顺序打开" : job.Page == Page.Lan ? "好了朋友就能连进来" : "好了玩家就能连进来");
        Progress(() => (_shown, Target().Step), slow ? "第一次开，或者刚更新完，要两三分钟，别关。以后就快了。" : job.Play ? "游戏窗口出来前，不用再点。" : "平时十几秒，不用管它。");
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
            var what = e as Trouble ?? new Trouble("出了点意外", e.Message + "\n点左下角「导出诊断包」，把文件发给我们。", "再试一次");
            _core.Emit($"{what.Sub}：{what.Text}", LogKind.Error);
            if (e is not Trouble) _core.Emit(e.ToString(), LogKind.Error);
            _trouble = (page, play ? "没进去" : "没开起来", what, retry);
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
        else CardMain("知道了", () => { _trouble = null; Rebuild(); });
        CardSecond("看日志", LogDialog);
    }

    async void StopServer()
    {
        if (_status.Game && !await Ask("游戏还开着", "停了服务器，游戏会掉线。会先存档。", "停止服务器")) return;
        if (!_status.Game && _status.Running is { Mode: not Mode.Single } && !await Ask("停止服务器？", "正在玩的人会掉线。会先存档。", "停止服务器")) return;
        await Work(_core.StopServer);
    }

    /// <summary>做一件短事：期间不让重复点，出错弹窗说明。</summary>
    async Task<bool> Work(Func<Task> work)
    {
        if (_busy) return false;
        _busy = true; UseWaitCursor = true;
        try { await work(); return true; }
        catch (Exception e) { TellTrouble("没弄成", e); return false; }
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
        _accounts = Safe(_core.Accounts.List);
        _roles = Safe(new CharacterStore(_core.P.CharactersDb).List);
        if (_picked != AccountStore.LocalAccount && _accounts.All(a => a.Account != _picked)) _picked = _account;
        _accountTop = _roleTop = 0;
    }
    List<T> Safe<T>(Func<List<T>> read)
    {
        try { return read(); } catch (Exception e) { _core.Emit("读存档：" + e.Message, LogKind.Warn); return []; }
    }

    void AccountsPage()
    {
        PageFrame("账号角色", "注册账号", () => AccountDialog(null), Look.Main);
        float x = PageX + 36, y = CardY + 28;
        var names = new[] { AccountStore.LocalAccount }.Concat(_accounts.Select(a => a.Account)).ToList();
        Table(x, y, [("账号", 18), ("", 190)], 360, names.Select(a => new[] { a == AccountStore.LocalAccount ? "本机 local" : a, _roles.Count(r => r.Account == a) + " 个角色" }).ToList(),
            names.IndexOf(_picked), _accountTop, t => { _accountTop = t; Rebuild(); }, i => { _picked = names[i]; _roleTop = 0; Rebuild(); });
        var roles = _roles.Where(r => r.Account == _picked).ToList();
        string shown = _picked == AccountStore.LocalAccount ? "本机 local" : _picked;
        Table(x + 404, y, [(shown + " 的角色", 18), ("职业", 300), ("等级", 540)], PageW - 72 - 404, roles.Select(r => new[] { r.Name, CharacterStore.JobName(r.Job), r.Level.ToString() }).ToList(),
            -1, _roleTop, t => { _roleTop = t; Rebuild(); }, null);
        if (roles.Count == 0) Label("还没有角色。用这个账号进游戏，建一个就有了。", x + 404 + 18, y + 42, 500, 54, 15, Ink.Mute);

        y = CardY + CardH - 28 - 44;
        bool local = _picked == AccountStore.LocalAccount;
        float left = x;
        Foot("用它登录", () => { if (_picked != _account) UseAccount(_picked); Go(Page.Single); });
        Foot("改密码", local ? null : () => AccountDialog(_picked));
        Foot("删除账号", local ? null : DeleteAccount, Look.Red);
        Label(local ? "本机账号不用密码，只能在这台电脑上玩" : "删除只去掉登录账号，角色存档还在", left + 8, y, 420, 44, 14, Ink.Mute);
        void Foot(string text, Action? click, Look look = Look.Plain)
        {
            float w = (float)Math.Ceiling(Measure(text, 15, true)) + 40;
            Button(text, left, y, w, 44, click, look); left += w + 12;
        }
    }

    void Table(float x, float y, (string Name, float At)[] columns, float w, List<string[]> rows, int on, int top, Action<int> scroll, Action<int>? pick)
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
            }, pick == null ? null : () => pick(index));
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

    /// <summary>注册（account 为空）或给 account 改密码。</summary>
    void AccountDialog(string? account)
    {
        string error = "";
        ForgetInput("a1", "a2", "a3");
        void Body()
        {
            var at = DialogFrame(560, account == null ? 440 : 368, account == null ? "注册账号" : "改密码：" + account);
            Label(account == null ? "账号用小写字母和数字，2 到 16 位。密码 4 到 64 位。" : "密码 4 到 64 位。改完马上生效。", at.X, at.Y - 4, 488, 24, 14, Ink.Mute);
            float y = at.Y + 34;
            if (account == null) { Input("a1", "账号", at.X, y, 488); y += 72; }
            Input("a2", account == null ? "密码" : "新密码", at.X, y, 488, password: true); y += 72;
            Input("a3", "再输一次", at.X, y, 488, password: true); y += 66;
            if (error.Length > 0) Label(error, at.X, y, 488, 24, 14, Ink.Red);
            Actions(at.X + 488, y + 38, (account == null ? "注册" : "保存", Submit), ("取消", CloseDialog));
        }
        void Submit()
        {
            string name = account ?? Value("a1").Trim().ToLowerInvariant(), pass = Value("a2");
            error = LoginApi.Check(name, pass) ?? (pass != Value("a3") ? "两次密码不一样。" : "");
            if (error.Length == 0)
                try { error = (account == null ? _core.Accounts.Register(name, pass) : _core.Accounts.SetPassword(name, pass)) ?? ""; }
                catch (Exception e) { error = "没存上：" + e.Message; }
            if (error.Length > 0) { ShowDialogBody(Body); return; }
            _core.Emit(account == null ? "注册了账号 " + name : "改了密码 " + name, LogKind.Ok);
            CloseDialog();
            LoadAccounts(); _picked = name;
            if (_page == Page.Single || account == _account)
            {
                UseAccount(name);
                SetValue("password", pass); S.Password = S.RememberPassword ? pass : ""; S.Save();
            }
            Rebuild();
        }
        ShowDialogBody(Body); FocusInput(account == null ? "a1" : "a2");
    }

    async void DeleteAccount()
    {
        string name = _picked;
        if (!await Ask($"删除账号 {name}？", "只去掉这个登录账号，角色存档还在。以后注册同名账号就能接着玩。", "删除账号")) return;
        await Work(() => { _core.Accounts.Delete(name); return Task.CompletedTask; });
        _core.Emit("删除了账号 " + name, LogKind.Ok);
        if (_account == name) { _account = S.DefaultAccount = AccountStore.LocalAccount; S.Password = ""; S.Save(); }
        LoadAccounts(); Rebuild();
    }

    // ───────── 网页 GM ─────────
    void GmPage()
    {
        Card("网页 GM", "只有这台电脑能打开");
        Para("发物品、寄邮件、改角色、管理全服。", InX, CardY + 146, InW, 16, 28, Ink.Text);
        bool full = File.Exists(_core.P.GmStudio);
        if (full)
        {
            Rule(InX, CardY + 192, InW);
            Label("GM 完整版", InX, CardY + 208, InW, 28, 17, bold: true);
            Para("编辑独立的存档副本，停服后再写回本服。", InX, CardY + 240, InW);
            CardSecond("打开完整版", () => { try { Process.Start(new ProcessStartInfo(_core.P.GmStudio) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(_core.P.GmStudio) }); } catch (Exception e) { TellTrouble("没打开", e); } });
        }
        if (!_status.Ready) Para("服务器开着才能用。先到「单机」「局域网」或「公网」里启动。", InX, CardY + 340, InW, color: Ink.Gold);
        CardMain("打开网页 GM", _status.Ready ? async () => await Work(_core.OpenGm) : null);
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
        ButtonLeft("换一个", right, SetRow("游戏位置", _client.Length > 0 ? _client : "还没选"), 44, PickClient);
        ButtonLeft("换底图", right, SetRow("底图", "控制台和玩家登录器都能换"), 44, () => Go(Page.Background));
        Check("", right - 18, SetRow("开服后自动进游戏", Local ? "局域网、公网开好后自动进。要先在单机页选一个注册过的账号" : $"局域网、公网开好后，自动用 {_account} 进游戏") + 10, S.AutoLaunchGame, () => { S.AutoLaunchGame = !S.AutoLaunchGame; S.Save(); Rebuild(); });
        ButtonLeft("备份存档", right, SetRow("存档", "复制一份存起来，服务器开着也能备份"), 44, async () =>
        {
            string folder = "";
            if (await Work(() => Task.Run(() => folder = _core.Backup()))) Tell("存档备份好了", "在这里：\n" + folder, "打开文件夹", () => OpenFolder(folder));
        });
        Link("更多设置", PageX + 36, _setY + 26, () => Go(Page.More));
        Label("版本 " + UpdateFeed.CurrentText, right - 300, _setY + 26, 300, 24, 14, Ink.Mute, align: ContentAlignment.MiddleRight);
    }

    void MorePage()
    {
        PageFrame("更多设置", "返回", () => Go(Page.Settings));
        float right = PageX + PageW - 36;
        _setY = CardY + 12;
        Input("limit", "", right - 320, SetRow("只允许指定的人连", _limitError.Length > 0 ? _limitError : "填 IP 或网段，用逗号隔开；留空就是谁都能连。重新开服后生效") - 1, 320, 46, initial: S.AllowedAddresses, size: 15, hint: "不限制");
        ButtonLeft("重建索引", right, SetRow("游戏打开慢", "换过图片包或音效包后点一次"), 44, _client.Length == 0 ? null : async () =>
        {
            if (GameRun.Running()) { Tell("先关掉游戏", "游戏开着时不能重建索引。"); return; }
            int code = -1;
            if (await Work(async () => code = await _core.RebuildIndex(_client))) Tell(code == 0 ? "索引重建好了" : "没重建成功", code == 0 ? "下次进游戏就生效。" : "看一下运行日志，或者导出诊断包发给我们。");
        });
        ButtonLeft("查看", right, SetRow("运行日志", "出问题时才需要看"), 44, LogDialog);
        float y = SetRow("打开文件夹", "存档、日志、程序");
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
        catch (Exception e) { SetValue("limit", S.AllowedAddresses); Tell("这个没存", e.Message); }
    }

    // ───────── 换底图 ─────────
    void BackgroundPage()
    {
        PageFrame("换底图", "返回", () => Go(Page.Settings));
        float x = PageX + 36, y = CardY + 28;
        Tab("控制台", false, x); Tab("玩家登录器", true, x + 48 + 26);
        string on = _loginTab ? S.LoginBackground.Length > 0 ? S.LoginBackground : "kuangzhan" : S.Background;
        const float gap = 22; float w = (PageW - 72 - gap * 4) / 5, h = w * 9 / 16;
        for (int i = 0; i <= Pictures.Length; i++)
        {
            float left = x + i % 5 * (w + gap), top = y + 58 + i / 5 * (h + 48);
            bool custom = i == Pictures.Length;
            string key = custom ? "custom" : Pictures[i].Key, name = custom ? "用我的图片" : Pictures[i].Name;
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
        Label(_loginTab ? "点一下选好，再重新制作登录器才会带上" : "点一下马上换。默认是单机、局域网、公网各用一张", x + 120, foot, 600, 44, 14, Ink.Mute);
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
        using var d = new OpenFileDialog { Title = "选一张图片", Filter = "图片|*.jpg;*.jpeg;*.png;*.bmp" };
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
        catch (Exception e) { Tell("这张图打不开", "换一张 jpg 或 png 试试。\n" + e.Message); }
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

    void Tell(string title, string text) => Message(title, text, ("知道了", CloseDialog));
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
            var at = DialogFrame(560, 306, "诊断包做好了");
            Label("把弹出来的这个文件发给我们就行：", at.X, at.Y - 4, 488, 28, 16);
            var box = R(at.X, at.Y + 36, 488, 58);
            Add(box, (p, _) => { p.Fill(box, Ink.Field, 4); p.Stroke(box, Ink.Edge, 4); p.Text(Path.GetFileName(path), R(box.X + 18, box.Y, 452, 58), 16, Ink.Text, false); });
            Label("没有密码和存档，IP 和文件夹路径也打了码。", at.X, at.Y + 106, 488, 24, 14, Ink.Mute);
            Actions(at.X + 488, at.Y + 150, ("再打开文件夹", () => Reveal(path)), ("关闭", CloseDialog));
        });
    }

    // ───────── 更新 ─────────
    async Task CheckUpdate(bool asked = false)
    {
        if (!UpdateFeed.Configured) { if (asked) Tell("还没设更新地址", $"现在是 {UpdateFeed.CurrentText}。这一版没有填更新服务器，所以查不了更新。"); return; }
        try
        {
            var info = await UpdateFeed.Fetch(UpdateFeed.ConsoleProduct, S.BootstrapIssued);
            if (info.Issued > S.BootstrapIssued) { S.BootstrapIssued = info.Issued; S.Save(); }
            _update = UpdateFeed.IsNewer(info) ? info : null;
            if (asked) { if (_update != null) UpdateDialog(); else Tell("已经是最新版", "现在是 " + UpdateFeed.CurrentText + "。"); }
            else if (!DialogOpen) Rebuild();
        }
        catch (Exception e)
        {
            _core.Emit("查更新：" + e.Message, LogKind.Muted);
            if (asked) Tell("查不到更新", "检查一下网络，过一会儿再试。不影响玩。");
        }
    }

    void UpdateDialog()
    {
        if (_update is not { } info || _busy) return;
        if (_job != null) { Tell("等一下再更新", "服务器或游戏正在启动，等它好了再更新。"); return; }
        string notes = string.Join("\n", info.Notes.Replace("\r", "").Split('\n').Where(l => l.Trim().Length > 0).Take(8).Select(l => "·  " + l.Trim()));
        Message("有新版本 " + info.Version, (notes.Length > 0 ? notes + "\n" : "") + "点一下全自动：下载、停服、备份存档、更新、重新打开。正在玩的人会掉线。装不上会退回现在的版本。", ("现在更新", RunUpdate), ("以后再说", CloseDialog));
    }

    async void RunUpdate()
    {
        var info = _update!;
        long got = 0, size = info.Size; string step = "正在下载，下好会自动停服、备份、换上新版本。"; bool downloading = true;
        _busy = true; _escape = false;
        void Body()
        {
            var at = DialogFrame(560, 260, "正在更新，不用管它");
            Para(step, at.X, at.Y, 488, 16, 28);
            var bar = R(at.X, at.Y + 72, 488, 10);
            Add(bar, (p, _) => { p.Fill(bar, Color.FromArgb(0x2E, 255, 255, 255), 2); p.Fill(R(bar.X, bar.Y, Math.Max(4, size > 0 ? bar.Width * got / size : 0), 10), Ink.Gold, 2); });
            Label(downloading ? $"{got >> 20} MB / {size >> 20} MB" : "别关这个窗口", at.X, at.Y + 98, 488, 24, 14, Ink.Mute);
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
            step = "下载好了，正在停服和备份存档。"; ShowDialogBody(Body);
            if (GameRun.Running()) await Task.Run(GameRun.KillGame);
            if (!await _core.StopServer()) throw new Trouble("先不更新", "服务器没停下来，已经取消更新。");
            _escape = false;
            await Task.Run(_core.Backup);
            step = "存档备份好了，正在换上新版本。"; ShowDialogBody(Body);
            await Task.Run(update.Apply);
            try { update.Restart(); } catch { update.RollBack(); throw; }
            _closing = true; Close();
        }
        catch (Exception e)
        {
            paint.Stop();
            _core.Emit("更新失败：" + e, LogKind.Error);
            Tell(e is Trouble t ? t.Sub : "这次没更新成功", (e is Trouble ? e.Message : "已经退回现在的版本，存档没动。过一会儿再试。\n" + e.Message));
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
            if (died) _core.Emit("服务器停了。", LogKind.Warn);
            Rebuild();
        }
        catch (Exception e) { _core.Emit("读状态：" + e.Message, LogKind.Muted); }
        finally { _polling = false; }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        SaveLimit();
        if (!_closing && e.CloseReason == CloseReason.UserClosing && (_job != null || _status.ServerPid != null || _busy))
        {
            e.Cancel = true;
            if (!DialogOpen && !_busy) Message("服务器还开着", _job != null ? "正在启动，关掉会停下来。" : "只关控制台的话，服务器会继续开着，下次打开控制台还能管它。",
                ("停服再关", StopAndClose), ("只关控制台", () => { _closing = true; Close(); }), ("取消", CloseDialog));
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
    void Copy(string text) { try { Clipboard.SetText(text); } catch (Exception e) { TellTrouble("没复制上", e); } }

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
        _account = "player1"; Shot("01account"); _account = "local";
        _job = new Job(Page.Single, true); _shown = 72; Shot("02job"); _job = null;
        _status = new(1, true, false, true, null, new(1, false)); Shot("03play");
        _status = new(null, false, false, false, null, null); _page = Page.Lan; Shot("04lan");
        _status = new(1, true, false, false, null, new(1, true, Mode.Lan, "192.168.1.20")); Shot("05lanrun");
        TextDialog(); Shot("05text"); CloseDialog();
        _status = new(null, false, false, false, null, null); _publicIp = "203.0.113.25"; _page = Page.Public; Shot("06pub");
        _trouble = (Page.Public, "没开起来", new Trouble("上次的服务器没关干净", "点下面的黄色按钮，会自动关掉它，再开一次。\n存档没有受影响。", "修好再开"), () => { }); Shot("07err");
        LogDialog(); Shot("07log"); CloseDialog(); _trouble = null;
        _page = Page.Accounts; LoadAccounts(); Shot("08acc"); AccountDialog(null); Shot("08reg"); CloseDialog();
        _page = Page.Gm; Shot("09gm"); _page = Page.Settings; Shot("10set"); _page = Page.More; Shot("11more"); _page = Page.Background; Shot("12bg");
        _update = new UpdateInfo { Version = "4.1.0", Notes = "修好希洛克团本结算\n网页 GM 可以批量寄邮件" }; _page = Page.Single; UpdateDialog(); Shot("13upd"); CloseDialog();
        _closing = true;
    }
#endif
}
