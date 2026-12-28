using System.Diagnostics;
using System.Runtime.Serialization;

namespace Dnf100;

[DataContract] internal sealed class SavedLogin
{
    [DataMember] public string Account { get; set; } = "";
    [DataMember] public string Password { get; set; } = "";
}

/// <summary>存在登录器旁边的 dnflogin.local.json。字段名沿用老版本，更新后账号和密码不用重填。</summary>
[DataContract] internal sealed class LoginSettings
{
    [DataMember] public long MadeAt { get; set; }
    [DataMember] public string Server { get; set; } = "";
    [DataMember] public int HttpPort { get; set; } = 7000;
    [DataMember] public int PasswordPort { get; set; } = 7002;
    [DataMember] public string ServerName { get; set; } = "";
    [DataMember] public string Subtitle { get; set; } = "";
    [DataMember] public string[]? Notices { get; set; }
    [DataMember] public bool LooseUpdate { get; set; }
    [DataMember] public string Account { get; set; } = "";
    [DataMember] public string ClientDir { get; set; } = "";
    /// <summary>玩家自己选过游戏文件夹，不再用登录器旁边的那个。</summary>
    [DataMember] public bool ClientPicked { get; set; }
    /// <summary>玩家自己关掉了宽屏。没关过就跟着服主的插件名单走。</summary>
    [DataMember] public bool WideOff { get; set; }
    [DataMember] public string[]? Plugins { get; set; }
    /// <summary>玩家自己在「游戏设置」里关掉的插件。</summary>
    [DataMember] public string[]? PluginsOff { get; set; }
    [IgnoreDataMember] public string[] AvailablePlugins => Plugins ?? Dnf100.Plugins.LoginDefault;
    [IgnoreDataMember] public string[] PluginsOn => AvailablePlugins.Where(k => !(PluginsOff ?? Array.Empty<string>()).Contains(k) && (k != Dnf100.Plugins.Wide || !WideOff)).ToArray();
    [IgnoreDataMember] public bool Widescreen => PluginsOn.Contains(Dnf100.Plugins.Wide);
    [DataMember] public bool SwitchToWideOnce { get; set; }
    [DataMember] public string? ScreenBefore { get; set; }
    [DataMember] public bool RememberPassword { get; set; }
    [DataMember] public string SavedPassword { get; set; } = "";
    /// <summary>登录成功过的账号，密码加密保存。Account / SavedPassword 是最近用的那个。</summary>
    [DataMember] public List<SavedLogin>? Logins { get; set; }
    [DataMember] public long BootstrapIssued { get; set; }
    [DataMember] public string? Realm { get; set; }

    // 个人设置不落盘服务器地址、公告和背景。换服时不把上一个服记住的密码送到新地址。
    public static string RealmId(string server, int port)
    {
        using var sha = System.Security.Cryptography.SHA256.Create();
        return Convert.ToBase64String(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(server.ToLowerInvariant() + ":" + port)));
    }
    public LoginSettings ForSave() => string.IsNullOrEmpty(Realm) ? this : new LoginSettings
    {
        Realm = Realm, Account = Account, SavedPassword = SavedPassword, RememberPassword = RememberPassword, Logins = Logins,
        BootstrapIssued = BootstrapIssued, ClientDir = ClientDir, ClientPicked = ClientPicked, WideOff = WideOff, PluginsOff = PluginsOff,
        SwitchToWideOnce = SwitchToWideOnce, ScreenBefore = ScreenBefore
    };

    /// <summary>能直接登录的账号，最近用的排最前。</summary>
    public (string Account, string Password)[] Saved() => !RememberPassword ? Array.Empty<(string, string)>()
        : new[] { new SavedLogin { Account = Account, Password = SavedPassword } }.Concat(Logins ?? new List<SavedLogin>())
            .Where(l => l.Account.Length > 0).GroupBy(l => l.Account)
            .Select(g => (g.Key, Secret.Reveal(g.First().Password, plain: false))).Where(l => l.Item2.Length > 0).ToArray();

    /// <summary>登录成功后调用：记下账号，并设为最近使用。</summary>
    public void Remember(string account, string password)
    {
        var list = Logins ?? new List<SavedLogin>();
        if (RememberPassword && SavedPassword.Length > 0 && Account != account && list.All(l => l.Account != Account))
            list.Add(new SavedLogin { Account = Account, Password = SavedPassword });
        list.RemoveAll(l => l.Account == account);
        Account = account; SavedPassword = RememberPassword ? Secret.Protect(password) : "";
        if (SavedPassword.Length > 0) list.Insert(0, new SavedLogin { Account = account, Password = SavedPassword });
        Logins = RememberPassword && list.Count > 0 ? list : null;
    }

    /// <summary>换服务器时用：上一个服的账号密码不带过去。</summary>
    public void ForgetLogin() { Account = ""; ForgetPasswords(); RememberPassword = false; }

    public void ForgetPasswords() { SavedPassword = ""; Logins = null; }

    public static LoginSettings Load(string path)
    {
        LoginSettings? s = null;
        try { if (File.Exists(path)) s = Json.Read<LoginSettings>(File.ReadAllBytes(path)); } catch { }
        s ??= new LoginSettings();
        if (s.HttpPort is < 1 or > 65535) s.HttpPort = 7000;
        if (s.PasswordPort is < 1 or > 65535) s.PasswordPort = 7002;
        // DataContract 反序列化不跑默认值，缺的字段会是 null
        s.Server ??= ""; s.ServerName ??= ""; s.Subtitle ??= ""; s.Account ??= ""; s.ClientDir ??= ""; s.SavedPassword ??= "";
        return s;
    }
}

/// <summary>更新服务器上的公开文字（dnf100-login/ui.json），只影响显示。</summary>
[DataContract] internal sealed class RemoteText
{
    [DataMember(Name = "gameName")] public string? Game { get; set; }
    [DataMember(Name = "zoneName")] public string? Zone { get; set; }
    [DataMember(Name = "subtitle")] public string? Subtitle { get; set; }
    [DataMember(Name = "notices")] public string[]? Notices { get; set; }
}

/// <summary>
/// 玩家登录器：账号密码换令牌，本机开频道转发，再启动游戏。
/// 回选角、切频道要靠本窗口转发，所以玩的时候不能关。
/// </summary>
internal sealed class LoginWindow : Stage
{
    readonly string _home, _settingsPath;
    readonly LoginSettings _s;
    readonly List<string> _log = new();
    readonly System.Windows.Forms.Timer _tick = new() { Interval = 100 };
    enum Page { Login, Starting, Updating }
    Page _page;
    string _error = "", _note = "", _configError = "";
    bool _busy, _checking, _updateBlocked, _closing;
    double _shown, _target; string _step = "";
    long _got, _size; string _newVersion = "";
    /// <summary>一个游戏窗口：账号、它自己的频道转发、启动过程。窗口关掉后才能停转发。</summary>
    sealed class Session(string account, ChannelGateway gateway, GameRun run)
    {
        public readonly string Account = account; public readonly ChannelGateway Gateway = gateway; public readonly GameRun Run = run;
    }
    readonly List<Session> _games = new();
    Session? _opening;
    string? _ticket;
    int _exit = int.MinValue, _slow;

    public LoginWindow(string home, bool updated) : base("DNF100 登录器")
    {
        _home = home;
        _settingsPath = Path.Combine(home, "dnflogin.local.json");
        _s = LoginSettings.Load(_settingsPath);
        string picture = Path.Combine(home, "dnflogin.bg.jpg");
        LoginPack? pack = null;
        try { pack = LoginPack.Load(UpdateFeed.ExecutablePath); }
        catch (InvalidDataException e) { _configError = e.Message; }
        if (pack == null && !string.IsNullOrEmpty(_s.Realm) && _configError.Length == 0)
            _configError = $"缺少 {LoginPack.ConfigFile}，请和登录器放在同一个文件夹。";
        if (_configError.Length > 0) _s = new LoginSettings();
        // 旁置配置每次都以当前文件为准，不依赖生成时间。旧版附加包继续沿用原有的更新顺序。
        if (pack != null && (pack.External || pack.MadeAt > _s.MadeAt))
        {
            string prior = _s.Realm ?? LoginSettings.RealmId(_s.Server, _s.HttpPort);
            string current = LoginSettings.RealmId(pack.Server ?? "", pack.HttpPort);
            if (prior != current) _s.ForgetLogin();
            _s.Realm = pack.External ? current : null;
            _s.MadeAt = pack.MadeAt; _s.Server = pack.Server ?? ""; _s.HttpPort = pack.HttpPort; _s.ServerName = pack.Name ?? "";
            _s.Subtitle = pack.Subtitle ?? ""; _s.Notices = pack.Notices; _s.LooseUpdate = !pack.StrictUpdate; _s.Plugins = pack.Plugins;
            if (!pack.External)
                try { if (pack.Background != null) File.WriteAllBytes(picture, pack.Background); else File.Delete(picture); } catch { }
        }
        if (_s.ServerName.Length == 0) _s.ServerName = "DNF100";
        if (_s.Subtitle.Length == 0) _s.Subtitle = "100 级版本";
        if (GameRun.FindClient(_s.ClientDir, 0) == null) _s.ClientPicked = false;
        for (var (d, i) = (new DirectoryInfo(home), 0); d != null && i < 2 && !_s.ClientPicked; d = d.Parent, i++)
            if (File.Exists(Path.Combine(d.FullName, "DNF.exe"))) { _s.ClientDir = d.FullName; break; }
        GameRun.Client = _s.ClientDir;
        Save();
        Text = _s.ServerName + " 登录器";
        SetBackground("bg", () => pack is { External: true, Background: { } image } ? Image.FromStream(new MemoryStream(image))
            : pack?.External != true && _configError.Length == 0 && File.Exists(picture) ? Image.FromStream(new MemoryStream(File.ReadAllBytes(picture)))
            : Image.FromStream(typeof(LoginWindow).Assembly.GetManifestResourceStream("bg.jpg")!));
        _note = updated ? $"已更新到 {UpdateFeed.CurrentText}" : "游戏过程中请勿关闭登录器";
        _updateBlocked = UpdateFeed.Configured;
        _tick.Tick += (_, _) => Tick();
        Shown += async (_, _) => { Say($"登录器 {UpdateFeed.CurrentText} 打开"); FocusInput(_s.Account.Length == 0 ? "account" : "password"); await CheckUpdate(); };
        Rebuild();
        _tick.Start();
    }

    void Save() { if (_configError.Length > 0) return; try { File.WriteAllBytes(_settingsPath, Json.Write(_s.ForSave())); } catch (Exception e) { Say("保存设置失败：" + e.Message); } }
    void Say(string text) { lock (_log) { _log.Add(DateTime.Now.ToString("HH:mm:ss.fff ") + text); if (_log.Count > 5000) _log.RemoveRange(0, 1000); } }

    protected override void Compose()
    {
        Label("DNF100", 36, 18, 300, 30, 18, bold: true);
        if (_page == Page.Login && !_busy && !_checking) Link("游戏设置", W - 310, 19, GameSettings, right: true);
        if (_page == Page.Login && !_busy && !_updateBlocked && _s.Server.Length > 0)
            Link("兑换 CDK", W - 220, 19, OpenCdk, right: true, color: Ink.Gold);
        else Label("兑换 CDK", W - 340, 18, 120, 24, 14, Ink.Dim, align: ContentAlignment.MiddleRight);
        Link("导出诊断包", W - 194, 19, ExportDiagnostics);
        WindowButtons();

        Panel(R(636, CardY, CardW, CardH));
        Label("公告", 668, CardY + 40, 300, 34, 20, bold: true);
        float y = CardY + 92;
        foreach (var line in _s.Notices ?? new string[0])
        {
            if (y > CardY + CardH - 60) break;
            y += Para(line, 668, y, InW, 15, 28, Ink.Text) + 6;
        }

        switch (_page)
        {
            case Page.Starting:
                Card("正在进入游戏", _s.ServerName);
                Progress(() => (_shown, _step), "游戏窗口稍后自动弹出，请勿关闭登录器。");
                CardMain("取消", Cancel, Look.Plain);
                break;
            case Page.Updating:
                Card("正在更新到 " + _newVersion, "完成后自动重启");
                Progress(() => (_size > 0 ? 100.0 * _got / _size : 0, _size > 0 ? $"{_got >> 20} MB / {_size >> 20} MB" : "正在连接"), "");
                CardMain("进入游戏", null);
                break;
            default:
                Card(_s.ServerName, _s.Subtitle);
                if (_s.Server.Length == 0)
                {
                    Para(_configError.Length > 0 ? _configError : $"请把服主提供的 {LoginPack.ConfigFile} 和登录器放在同一个文件夹。", InX, CardY + 146, InW, 16, 28, Ink.Text);
                    CardMain("设置服务器", CanSetServer && !_checking ? GameSettings : null);
                    break;
                }
                var saved = _s.Saved();
                Input("account", "账号", InX, CardY + 146, InW, initial: _s.Account, tail: saved.Length > 1 ? 40 : 0);
                if (saved.Length > 1)
                    DropArrow(InX, CardY + 146, InW, () => DropDown(InX, CardY + 206, InW, saved.Select(l => (l.Account, l.Account == Value("account"), (Action)(() =>
                    {
                        _error = ""; SetValue("account", l.Account); SetValue("password", l.Password); Rebuild();
                    })))));
                Input("password", "密码", InX, CardY + 218, InW, password: true, initial: _s.RememberPassword ? Secret.Reveal(_s.SavedPassword, plain: false) : "");
                Check("记住密码", InX, CardY + 290, _s.RememberPassword, () => { _s.RememberPassword = !_s.RememberPassword; if (!_s.RememberPassword) _s.ForgetPasswords(); Save(); Rebuild(); });
                float w = Link("注册账号", InX + InW, CardY + 291, () => AccountDialog(true), right: true);
                Link("改密码", InX + InW - w - 16, CardY + 291, () => AccountDialog(false), right: true);
                if (_error.Length > 0) Para(_error, InX, CardY + 336, InW, color: Ink.Red);
                CardMain(_checking && _updateBlocked ? "正在检查更新" : _busy ? "正在登录" : "进入游戏", _busy || _checking && _updateBlocked ? null : PlayGame);
                Label(_note, InX - 16, CardY + 478, InW + 32, 24, 14, Ink.Mute, align: ContentAlignment.MiddleCenter);
                break;
        }
    }

    void Tick()
    {
        if (_opening is { } opening && _page == Page.Starting) { _target = 40 + opening.Run.Percent * 0.6; _step = opening.Run.Step; }
        if (_page is Page.Starting or Page.Updating)
        {
            if (_shown < _target) _shown = Math.Min(_target, _shown + Math.Max(0.4, (_target - _shown) / 6));
            else if (_shown < 97) _shown += 0.03;
            TickProgress();
        }
        if (++_slow % 10 != 0) return;
        if (_games.Count > 0)
        {
            var alive = GameRun.Pids();
            var closed = _games.Where(g => g != _opening && !alive.Contains(g.Run.WindowPid)).ToList();
            foreach (var g in closed) { Say("游戏已经关闭：" + g.Account); Drop(g); }
            if (closed.Count > 0)
            {
                if (_games.Count == 0 && _page == Page.Login) { _error = ""; _note = "游戏已关闭"; _ = CheckUpdate(); }
                Rebuild();
            }
        }
        // 更新没查成时每 15 秒再试
        if (_slow % 150 == 0 && _updateBlocked && !_busy && _page == Page.Login && !DialogOpen) _ = CheckUpdate();
    }

    void OpenCdk() => ShowCdkDialog(_s.Server, _s.HttpPort, _s.Saved(), _page == Page.Login && Value("account").Length > 0 ? Value("account").Trim().ToLowerInvariant() : _s.Account,
        (account, password) => { if (_page == Page.Login) { _s.Remember(account, password); Save(); } });

    void Go(Page page) { _page = page; Rebuild(); }
    void Fail(string text) { Say("出错：" + text); _error = text; Go(Page.Login); }

    // ───────────────────────── 进游戏 ─────────────────────────
    async void PlayGame()
    {
        if (_busy || _page != Page.Login) return;
        if (_updateBlocked) { await CheckUpdate(); if (_updateBlocked) return; }
        string account = Value("account").Trim().ToLowerInvariant(), password = Value("password");
        if (LoginApi.Check(account, password) is { } bad) { Fail(bad); FocusInput(account.Length == 0 ? "account" : "password"); return; }
        if (GameRun.FindClient(_s.ClientDir, 0) == null && !PickClient()) { Fail("请选择游戏文件夹，或把登录器放进游戏文件夹。"); return; }
        if (_games.Any(g => g.Account == account)) { Fail("该账号已在游戏中，请换一个账号。"); return; }
        // 不是从这个登录器打开的游戏没有频道转发，不能一起管
        if (GameRun.Pids().Length != _games.Count) { Fail("游戏已在运行，请先关闭。"); return; }
        bool more = _games.Count > 0;
        _busy = true; _error = ""; _shown = 0; _target = 12; _step = "正在登录"; _opening = null;
        Session? mine = null;
        Go(Page.Starting);
        try
        {
            var reply = await LoginApi.Login(_s.Server, _s.HttpPort, account, password);
            if (_page != Page.Starting) return;
            if (!reply.Ok) { Fail(reply.Message ?? "登录失败，请重试。"); return; }
            _s.Remember(account, password); Save();
            _ticket = reply.Ticket; _target = 36; _step = "登录成功";
            string client = _s.ClientDir; var plugins = _s.PluginsOn;
            if (!more) await Task.Run(() => Plugins.Release(client, plugins, Say));
            if (_page != Page.Starting) return;
            bool wide = _s.Widescreen && Widescreen.Installed(_s.ClientDir);
            if (!more) ApplyWidescreen(wide);
            var gateway = new ChannelGateway(_s.Server, reply.ChannelPort, Say);
            var run = new GameRun(_s.ClientDir, reply.Ticket, gateway.LocalPort, Say, more, wide, plugins: plugins);
            _games.Add(mine = _opening = new Session(account, gateway, run));
            bool opened = await run.WaitWindow();
            if (_opening != mine) return; // 已取消
            if (!opened || run.WindowPid == 0) { Drop(mine); Fail(run.Explain()); return; }
            _opening = null;
            _exit = await run.Exit;
            if (_page != Page.Starting || !_games.Contains(mine)) return;
            _error = _exit != 0 ? "部分补丁未生效，如遇卡顿请重新进入游戏。" : "";
            _note = $"{account} 已进入游戏，请勿关闭登录器";
            Go(Page.Login);
        }
        catch (Exception e) { Say(e.ToString()); if (mine != null) Drop(mine); Fail("进入游戏失败：" + e.Message); }
        finally { _busy = false; if (_page == Page.Login) Rebuild(); }
    }

    async void Cancel()
    {
        var game = _opening; _opening = null;
        if (game != null) _games.Remove(game);
        Go(Page.Login);
        if (game == null) return;
        await Task.Run(game.Run.Cancel);
        game.Gateway.Dispose();
    }

    void Drop(Session game) { _games.Remove(game); if (_opening == game) _opening = null; game.Gateway.Dispose(); }

    void ApplyWidescreen(bool on)
    {
        try
        {
            string before = _s.ScreenBefore ?? "";
            string saved = Widescreen.Apply(_s.ClientDir, on, before, switchToWide: _s.SwitchToWideOnce);
            if (saved != before || _s.SwitchToWideOnce)
            {
                _s.ScreenBefore = saved;
                _s.SwitchToWideOnce = false;
                Save();
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Say("宽屏设置没有生效：" + e.Message); }
    }

    bool PickClient()
    {
        using var d = new FolderBrowserDialog { Description = "选择游戏文件夹（DNF.exe 所在的文件夹）", ShowNewFolderButton = false, SelectedPath = _s.ClientDir };
        while (d.ShowDialog(this) == DialogResult.OK)
        {
            if (GameRun.FindClient(d.SelectedPath) is { } found) { GameRun.Client = _s.ClientDir = found; _s.ClientPicked = true; Save(); return true; }
            d.Description = "所选文件夹里没有 DNF.exe，请重新选择";
        }
        return false;
    }

    // ───────────────────────── 游戏设置 ─────────────────────────
    /// <summary>服主给了配置文件就用配置里的地址；没有配置时才让玩家自己填。</summary>
    bool CanSetServer => _configError.Length == 0 && _s.MadeAt == 0 && string.IsNullOrEmpty(_s.Realm);
    bool _indexing;

    void GameSettings()
    {
        string message = "";
        ForgetInput("host", "port");
        ShowDialogBody(Body);

        void Body()
        {
            bool server = CanSetServer;
            var available = Plugins.All.Where(p => _s.AvailablePlugins.Contains(p.Key)).ToArray();
            float offset = (server ? 80 : 0) + 152 + 62 + 64 * available.Length;
            var at = DialogFrame(640, 82 + offset + 86, "游戏设置");
            float x = at.X, y = at.Y, right = x + 568;
            if (server)
            {
                Input("host", "服务器", x, y, 372, initial: _s.Server, hint: "IP 或域名");
                Input("port", "端口", x + 384, y, 184, initial: _s.HttpPort.ToString());
                y += 80;
            }
            Row("游戏文件夹", _s.ClientDir.Length > 0 ? _s.ClientDir : "未选择");
            ButtonLeft("更改", right, y - 64, 44, _indexing ? null : () =>
            {
                if (GameRun.Running()) message = "请先关闭游戏。";
                else if (PickClient()) message = "";
                Rebuild();
            });
            Row("资源索引", "更换图片包或音效包后重建，可加快游戏启动");
            ButtonLeft(_indexing ? "请稍候" : "重建", right, y - 64, 44, _indexing ? null : Reindex);
            Label("客户端插件", x, y, 440, 26, 16, bold: true);
            Label("勾选后下次进入游戏时生效。", x, y + 26, 568, 22, 14, Ink.Mute);
            Rule(x, y + 54, 568);
            y += 62;
            foreach (var plugin in available)
            {
                float rowY = y;
                Label(plugin.Name, x, rowY, 440, 26, 15, bold: true);
                Label(plugin.Text, x, rowY + 25, 500, 22, 13, Ink.Mute);
                Check("", right - 18, rowY + 6, _s.PluginsOn.Contains(plugin.Key), () => TogglePlugin(plugin.Key));
                Rule(x, rowY + 58, 568);
                y += 64;
            }
            if (available.Length == 0) Label("当前没有可选的插件。", x, y - 4, 440, 26, 15, Ink.Mute);
            if (message.Length > 0) Label(message, x, y + 8, 420, 44, 14, Ink.Gold);
            ButtonLeft("完成", right, y + 8, 50, _indexing ? null : Done, Look.Main, 17, 28);

            void Row(string title, string text)
            {
                Label(title, x, y, 440, 28, 16, bold: true);
                Label(text, x, y + 28, 450, 24, 14, Ink.Mute);
                Rule(x, y + 66, 568);
                y += 76;
            }
        }

        void TogglePlugin(string key)
        {
            if (_indexing) return;
            if (!_s.AvailablePlugins.Contains(key)) { message = "服主没有开放这个插件。"; Rebuild(); return; }
            var off = new List<string>(_s.PluginsOff ?? Array.Empty<string>());
            bool on = _s.PluginsOn.Contains(key);
            if (on)
            {
                if (!off.Contains(key)) off.Add(key);
                if (key == Plugins.Wide) _s.WideOff = true;
            }
            else
            {
                off.Remove(key);
                if (key == Plugins.Wide) _s.WideOff = false;
            }
            _s.PluginsOff = off.Count > 0 ? off.ToArray() : null;
            if (key == Plugins.Wide) _s.SwitchToWideOnce = _s.Widescreen;
            Save(); message = "";
            Rebuild();
        }

        async void Reindex()
        {
            string client = _s.ClientDir;
            if (GameRun.FindClient(client, 0) == null) { message = "请先选择游戏文件夹。"; Rebuild(); return; }
            if (GameRun.Running()) { message = "请先关闭游戏。"; Rebuild(); return; }
            _indexing = true; message = "正在重建资源索引"; Rebuild();
            int code = -1;
            try { code = await Task.Run(() => NpkIndexCache.RunCommand(new[] { "--npk-index", "rebuild", client })); }
            catch (Exception e) { Say("重建索引：" + e.Message); }
            finally { _indexing = false; }
            message = code == 0 ? "重建完成，下次启动游戏时生效。" : "重建失败，请导出诊断包反馈。";
            Rebuild();
        }

        void Done()
        {
            if (CanSetServer && Value("host").Trim() is { Length: > 0 } host)
            {
                if (Uri.CheckHostName(host) is not (UriHostNameType.IPv4 or UriHostNameType.Dns)) { message = "服务器地址不正确。"; Rebuild(); FocusInput("host"); return; }
                if (!int.TryParse(Value("port"), out int port) || port is < 1 or > 65535) { message = "端口应为 1 到 65535。"; Rebuild(); FocusInput("port"); return; }
                if (!string.Equals(host, _s.Server, StringComparison.OrdinalIgnoreCase) || port != _s.HttpPort)
                {
                    if (_games.Count > 0) { message = "请先关闭游戏。"; Rebuild(); return; }
                    if (_s.Server.Length > 0) { _s.ForgetLogin(); ForgetInput("account", "password"); }
                    _s.Server = host; _s.HttpPort = port; _error = ""; Save();
                }
            }
            CloseDialog();
        }
    }

    // ───────────────────────── 注册、改密码 ─────────────────────────
    string _dialogError = "";
    void AccountDialog(bool register)
    {
        _dialogError = "";
        ForgetInput("d1", "d2", "d3", "d4");
        string account = Value("account");
        bool working = false;
        void Body()
        {
            int rows = register ? 3 : 4;
            float h = 236 + rows * 72;
            var at = DialogFrame(560, h, register ? "注册账号" : "改密码");
            Label(register ? "账号 2-16 位小写字母或数字，密码 4-64 位" : "新密码 4-64 位", at.X, at.Y - 6, 488, 24, 14, Ink.Mute);
            float y = at.Y + 32;
            Input("d1", "账号", at.X, y, 488, initial: account);
            if (!register) Input("d4", "原密码", at.X, y += 72, 488, password: true);
            Input("d2", register ? "密码" : "新密码", at.X, y += 72, 488, password: true);
            Input("d3", "确认密码", at.X, y += 72, 488, password: true);
            y += 70;
            if (_dialogError.Length > 0) Label(_dialogError, at.X, y - 6, 488, 24, 14, Ink.Red);
            float x = ButtonLeft(working ? "请稍候" : register ? "注册" : "改密码", at.X + 488, y + 24, 50, working ? null : Submit, Look.Main, 17, 28);
            ButtonLeft("取消", x - 12, y + 24, 50, CloseDialog, size: 17, pad: 28);
        }
        async void Submit()
        {
            string name = Value("d1").Trim().ToLowerInvariant(), next = Value("d2");
            _dialogError = LoginApi.Check(name, next) ?? (next != Value("d3") ? "两次输入的密码不一致" : "");
            if (_dialogError.Length > 0) { ShowDialogBody(Body); return; }
            working = true; ShowDialogBody(Body);
            var reply = register ? await LoginApi.Register(_s.Server, _s.HttpPort, name, next)
                : await LoginApi.ChangePassword(_s.Server, _s.HttpPort, _s.PasswordPort, name, Value("d4"), next);
            working = false;
            Say($"{(register ? "注册" : "改密码")} {(reply.Ok ? "成功" : "失败：" + reply.Message)}");
            if (!reply.Ok) { _dialogError = reply.Message ?? "操作失败，请重试"; ShowDialogBody(Body); return; }
            _error = ""; CloseDialog();
            SetValue("account", name); SetValue("password", next);
            if (_page == Page.Login) { _s.Remember(name, next); Save(); }
            _note = register ? "注册成功" : "密码修改成功";
            Rebuild();
        }
        ShowDialogBody(Body);
        FocusInput(account.Length == 0 ? "d1" : register ? "d2" : "d4");
    }

    protected override void OnEscape() { if (DialogOpen && !_indexing) CloseDialog(); }

    Task<bool> Ask(string title, string text, string yes)
    {
        var done = new TaskCompletionSource<bool>();
        ShowDialogBody(() =>
        {
            var at = DialogFrame(560, 240, title);
            Para(text, at.X, at.Y + 4, 488, 16, 28);
            float x = ButtonLeft(yes, at.X + 488, at.Y + 86, 50, () => { CloseDialog(); done.TrySetResult(true); }, Look.Main, 17, 28);
            ButtonLeft("取消", x - 12, at.Y + 86, 50, () => { CloseDialog(); done.TrySetResult(false); }, size: 17, pad: 28);
        });
        return done.Task;
    }

    // ───────────────────────── 更新 ─────────────────────────
    async Task CheckUpdate()
    {
        if (!UpdateFeed.Configured || _checking || _busy || _page != Page.Login || _configError.Length > 0 || DialogOpen) return;
        _checking = true; if (_updateBlocked) Rebuild();
        try
        {
            // 从旧版登录器更新上来的没有自带文字，沿用更新服务器上的 ui.json
            if (_s.MadeAt == 0) try { UseRemoteText(await UpdateFeed.Get($"{UpdateFeed.BaseUrl}/{UpdateFeed.LoginProduct}/ui.json?t={DateTime.UtcNow.Ticks}", 64 << 10)); } catch (Exception e) { Say("读公告：" + e.Message); }
            var info = await UpdateFeed.Fetch(UpdateFeed.LoginProduct, _s.BootstrapIssued);
            if (info.Issued > _s.BootstrapIssued) { _s.BootstrapIssued = info.Issued; Save(); }
            if (!UpdateFeed.IsRequired(info)) { _updateBlocked = false; _error = ""; _note = $"已是最新版本 {UpdateFeed.CurrentText}"; return; }
            _updateBlocked = true;
            if (GameRun.Running()) { _error = $"有新版本 {info.Version}。关闭游戏后自动更新"; return; }
            _newVersion = info.Version; _got = _size = 0; _page = Page.Updating; Rebuild();
            string exe = UpdateFeed.ExecutablePath, fresh = exe + ".new";
            await UpdateFeed.Download(info, fresh, (got, size) => { _got = got; _size = size; }, CancellationToken.None);
            UpdateFeed.ReplaceExecutable(fresh, exe);
            try { Process.Start(new ProcessStartInfo(exe, "--updated") { UseShellExecute = false, WorkingDirectory = _home }); }
            catch { UpdateFeed.TryDelete(exe); File.Move(exe + ".old", exe); throw; }
            _closing = true; Close();
        }
        catch (Exception e)
        {
            Say("更新：" + e);
            _page = Page.Login;
            // 局域网登录器查不到更新照样能玩
            if (_s.LooseUpdate && _newVersion.Length == 0) _updateBlocked = false;
            else _error = _newVersion.Length > 0 ? "更新失败，稍后自动重试" : "检查更新失败，稍后自动重试";
        }
        finally { _checking = false; if (!IsDisposed && !_closing) Rebuild(); }
    }

    void UseRemoteText(byte[] body)
    {
        if (Json.Read<RemoteText>(body) is not { } t) return;
        string name = t.Zone ?? t.Game ?? "";
        if (name.Length > 0) { _s.ServerName = name; Text = name + " 登录器"; }
        if (!string.IsNullOrEmpty(t.Subtitle)) _s.Subtitle = t.Subtitle!;
        if (t.Notices != null) _s.Notices = t.Notices;
        Save();
    }

    // ───────────────────────── 诊断包、关闭 ─────────────────────────
    void ExportDiagnostics()
    {
        try
        {
            string account = _s.Account, masked = account.Length <= 2 ? "**" : account.Substring(0, 1) + "***" + account.Substring(account.Length - 1);
            var info = new Dictionary<string, string>
            {
                ["登录阶段"] = _page.ToString(), ["最后状态"] = _error.Length > 0 ? _error : _note, ["登录服务器"] = _s.Server + ":" + _s.HttpPort, ["账号"] = masked,
                ["客户端目录"] = _s.ClientDir, ["DNF 进程"] = GameRun.Running() ? "运行中" : "未运行", ["启动器退出码"] = _exit == int.MinValue ? "还没启动过" : _exit.ToString(),
                ["最近更新检查"] = !UpdateFeed.Configured ? "没设更新地址" : _updateBlocked ? "没通过" : "已是最新",
            };
            string dnf = Path.Combine(_s.ClientDir.Length > 0 ? _s.ClientDir : _home, "DNF.exe");
            if (File.Exists(dnf)) info["DNF.exe"] = FileVersionInfo.GetVersionInfo(dnf).FileVersion?.Replace('.', '_') + "，" + new FileInfo(dnf).Length + " 字节";
            string runtime; lock (_log) runtime = string.Join("\r\n", _log);
            string path = Path.Combine(_home, $"DNF100登录器诊断包_{DateTime.Now:yyyyMMdd_HHmm}.zip");
            DiagnosticsPack.Create(path, "DNF100 登录器", UpdateFeed.CurrentText, runtime, info,
                Tail.Read(new[] { Path.Combine(_home, "minilauncher.log"), CrashLog.FilePath(_home) }), new[] { Value("password"), _s.SavedPassword, _ticket ?? "", account }.Concat(_games.Select(g => g.Account)).ToArray());
            Process.Start("explorer.exe", $"/select,\"{path}\"");
            _note = "诊断包已导出，请发给服主"; Rebuild();
        }
        catch (Exception e) { Say(e.ToString()); _error = "导出诊断包失败：" + e.Message; Rebuild(); }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_closing && e.CloseReason == CloseReason.UserClosing && (_indexing || _games.Count > 0 && GameRun.Running()))
        {
            e.Cancel = true;
            if (!DialogOpen && !_indexing) Confirm();
        }
        else { _tick.Stop(); foreach (var g in _games) g.Gateway.Dispose(); }
        base.OnFormClosing(e);
        async void Confirm() { if (await Ask("游戏正在运行", "关闭登录器后，切换角色或频道时会断线。", "仍要关闭")) { _closing = true; Close(); } }
    }
}
