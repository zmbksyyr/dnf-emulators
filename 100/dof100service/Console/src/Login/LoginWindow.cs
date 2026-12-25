using System.Diagnostics;
using System.Runtime.Serialization;

namespace Dnf100;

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
    [DataMember] public bool ClientPicked { get; set; }
    [DataMember] public bool RememberPassword { get; set; }
    [DataMember] public bool MultiOpen { get; set; }
    [DataMember] public string SavedPassword { get; set; } = "";
    [DataMember] public long BootstrapIssued { get; set; }

    public bool SetServer(string host, int port)
    {
        if (string.Equals(Server, host, StringComparison.OrdinalIgnoreCase) && HttpPort == port) return false;
        Account = SavedPassword = "";
        RememberPassword = false;
        Server = host;
        HttpPort = port;
        return true;
    }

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
    enum Page { Login, Starting, Playing, Updating }
    Page _page;
    string _error = "", _note = "";
    bool _busy, _checking, _updateBlocked, _closing, _rebuilding;
    double _shown, _target; string _step = "";
    long _got, _size; string _newVersion = "";
    readonly List<ChannelGateway> _gateways = new();
    GameRun? _run;
    string? _ticket;
    int _exit = int.MinValue, _slow;

    public LoginWindow(string home, bool updated) : base("DNF100 登录器")
    {
        _home = home;
        _settingsPath = Path.Combine(home, "dnflogin.local.json");
        _s = LoginSettings.Load(_settingsPath);
        string picture = Path.Combine(home, "dnflogin.bg.jpg");
        // 服主新做的登录器带着服务器地址、名字、公告和底图，比本机记的新就用它；自动更新换来的 exe 不带，沿用本机记的。
        if (LoginPack.Load(UpdateFeed.ExecutablePath) is { } pack && pack.MadeAt > _s.MadeAt)
        {
            _s.SetServer(pack.Server ?? "", pack.HttpPort);
            _s.MadeAt = pack.MadeAt; _s.ServerName = pack.Name ?? "";
            _s.Subtitle = pack.Subtitle ?? ""; _s.Notices = pack.Notices; _s.LooseUpdate = !pack.StrictUpdate;
            try { if (pack.Background != null) File.WriteAllBytes(picture, pack.Background); else File.Delete(picture); } catch { }
        }
        if (_s.ServerName.Length == 0) _s.ServerName = "DNF100";
        if (_s.Subtitle.Length == 0) _s.Subtitle = "100 级版本";
        if (!_s.ClientPicked || GameRun.FindClient(_s.ClientDir, 0) == null)
        {
            _s.ClientPicked = false;
            for (var (d, i) = (new DirectoryInfo(home), 0); d != null && i < 2; d = d.Parent, i++)
                if (File.Exists(Path.Combine(d.FullName, "DNF.exe"))) { _s.ClientDir = d.FullName; break; }
        }
        GameRun.Client = _s.ClientDir;
        Save();
        Text = _s.ServerName + " 登录器";
        SetBackground("bg", () => File.Exists(picture) ? Image.FromStream(new MemoryStream(File.ReadAllBytes(picture)))
            : Image.FromStream(typeof(LoginWindow).Assembly.GetManifestResourceStream("bg.jpg")!));
        _note = updated ? $"已更新到 {UpdateFeed.CurrentText}" : "游戏过程中请勿关闭登录器";
        _updateBlocked = UpdateFeed.Configured;
        _tick.Tick += (_, _) => Tick();
        Shown += async (_, _) => { Say($"登录器 {UpdateFeed.CurrentText} 打开"); FocusInput(_s.Account.Length == 0 ? "account" : "password"); await CheckUpdate(); };
        Rebuild();
        _tick.Start();
    }

    void Save() { try { File.WriteAllBytes(_settingsPath, Json.Write(_s)); } catch (Exception e) { Say("保存设置失败：" + e.Message); } }
    void Say(string text) { lock (_log) { _log.Add(DateTime.Now.ToString("HH:mm:ss.fff ") + text); if (_log.Count > 5000) _log.RemoveRange(0, 1000); } }

    protected override void Compose()
    {
        Label("DNF100", 36, 18, 300, 30, 18, bold: true);
        if (_page == Page.Login && !_checking && !_busy) Link("游戏设置", W - 350, 19, GameSettings, right: true);
        Label("兑换 CDK（预留）", W - 330, 18, 120, 24, 14, Ink.Dim, align: ContentAlignment.MiddleRight);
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
            case Page.Playing:
                Card("游戏运行中", _s.ServerName);
                Label("当前账号", InX, CardY + 146, InW, 24, 14, Ink.Mute);
                Label(_s.Account, InX, CardY + 170, InW, 44, 28, bold: true);
                Rule(InX, CardY + 232, InW);
                Para(_error.Length > 0 ? _error : "请勿关闭登录器，否则切换角色或频道时会断线。", InX, CardY + 250, InW, color: _error.Length > 0 ? Ink.Red : Ink.Mute);
                CardMain(_s.MultiOpen ? "关闭全部游戏" : "关闭游戏", async () => { if (await Ask(_s.MultiOpen ? "关闭全部游戏？" : "关闭游戏？", "游戏将立即关闭。", _s.MultiOpen ? "关闭全部游戏" : "关闭游戏")) await Task.Run(GameRun.KillGame); }, Look.Plain);
                if (_s.MultiOpen) CardSecond("继续多开 · 登录其他账号", () => Go(Page.Login));
                break;
            default:
                Card(_s.ServerName, _s.Subtitle);
                if (_s.Server.Length == 0)
                {
                    Para("请向服主确认服务器地址和登录端口，或使用服主制作的登录器。", InX, CardY + 146, InW, 16, 28, Ink.Text);
                    CardMain("设置服务器", _checking ? null : GameSettings);
                    break;
                }
                Input("account", "账号", InX, CardY + 146, InW, initial: _s.Account);
                Input("password", "密码", InX, CardY + 218, InW, password: true, initial: _s.RememberPassword ? Secret.Reveal(_s.SavedPassword, plain: false) : "");
                Check("记住密码", InX, CardY + 290, _s.RememberPassword, () => { _s.RememberPassword = !_s.RememberPassword; if (!_s.RememberPassword) _s.SavedPassword = ""; Save(); Rebuild(); });
                Check("多开", InX + 98, CardY + 290, _s.MultiOpen, () => { _s.MultiOpen = !_s.MultiOpen; Save(); Rebuild(); });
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
        if (_run != null && _page == Page.Starting) { _target = 40 + _run.Percent * 0.6; _step = _run.Step; }
        if (_page is Page.Starting or Page.Updating)
        {
            if (_shown < _target) _shown = Math.Min(_target, _shown + Math.Max(0.4, (_target - _shown) / 6));
            else if (_shown < 97) _shown += 0.03;
            TickProgress();
        }
        if (++_slow % 10 != 0) return;
        if (_page == Page.Playing && !GameRun.Running())
        {
            Say("游戏已经关闭"); DisposeGateways(); _run = null; _error = ""; Go(Page.Login);
            _ = CheckUpdate();
        }
        // 更新没查成时每 15 秒再试
        if (_slow % 150 == 0 && _updateBlocked && !_busy && _page == Page.Login && !DialogOpen) _ = CheckUpdate();
    }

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
        if (GameRun.Running() && !_s.MultiOpen) { Fail("游戏已在运行。要同时开多个账号，请勾选「多开」再进入。"); return; }
        _busy = true; _error = ""; _shown = 0; _target = 12; _step = "正在登录"; _run = null;
        Go(Page.Starting);
        try
        {
            var reply = await LoginApi.Login(_s.Server, _s.HttpPort, account, password);
            if (_page != Page.Starting) return;
            if (!reply.Ok) { Fail(reply.Message ?? "登录失败，请重试。"); return; }
            _s.Account = account; _s.SavedPassword = _s.RememberPassword ? Secret.Protect(password) : ""; Save();
            _ticket = reply.Ticket; _target = 36; _step = "登录成功";
            var gateway = new ChannelGateway(_s.Server, reply.ChannelPort, Say);
            _gateways.Add(gateway);
            var run = _run = new GameRun(_s.ClientDir, reply.Ticket, gateway.LocalPort, Say, _s.MultiOpen);
            bool opened = await run.WaitWindow();
            if (_page != Page.Starting || _run != run) return;
            if (!opened && (!GameRun.Running() || _s.MultiOpen))
            {
                _gateways.Remove(gateway); gateway.Dispose();
                Fail(run.Explain());
                return;
            }
            Go(Page.Playing);
            _exit = await run.Exit;
            if (_exit != 0 && _page == Page.Playing && _run == run && GameRun.Running())
            { _error = "部分补丁未生效，如遇卡顿请重新进入游戏。"; Rebuild(); }
        }
        catch (Exception e) { Say(e.ToString()); Fail("进入游戏失败：" + e.Message); }
        finally { _busy = false; if (_page == Page.Login) Rebuild(); }
    }

    async void Cancel()
    {
        var run = _run; _run = null;
        Go(Page.Login);
        if (run != null) await Task.Run(run.Cancel);
        DisposeGateways();
    }

    void DisposeGateways() { foreach (var gateway in _gateways) gateway.Dispose(); _gateways.Clear(); }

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

    // 服主制作的登录器沿用内置地址。旧版配置和未打包模板允许手填。
    void GameSettings()
    {
        bool editable = _s.MadeAt == 0;
        string message = "";
        ForgetInput("host", "port");
        void Body()
        {
            var at = DialogFrame(640, 438, "游戏设置");
            float x = at.X, y = at.Y, right = x + 568;
            if (editable)
            {
                Input("host", "服务器", x, y, 392, initial: _s.Server, hint: "IPv4 地址或域名");
                Input("port", "登录端口", x + 404, y, 164, initial: _s.HttpPort.ToString());
                Label("更换服务器或端口后需重新输入账号和密码。", x, y + 64, 568, 24, 14, Ink.Mute);
            }
            else
            {
                Label(_s.ServerName, x, y, 568, 36, 18, bold: true);
                Label("服务器地址由服主设置", x, y + 40, 568, 24, 14, Ink.Mute);
            }
            Rule(x, y + 104, 568);
            Label("游戏文件夹", x, y + 122, 420, 24, 15, bold: true);
            Label(_s.ClientDir.Length > 0 ? _s.ClientDir : "未选择", x, y + 150, 444, 28, 14, Ink.Mute);
            ButtonLeft("更换", right, y + 126, 44, _rebuilding ? null : () =>
            {
                if (GameRun.Running()) message = "请先关闭游戏再更换文件夹。";
                else if (PickClient()) message = "已保存游戏文件夹。";
                Rebuild();
            });
            Label(message.Length > 0 ? message : "更换图片包或音效包后，可以在这里重建索引。", x, y + 204, 568, 32, 15, Ink.Gold);
            Button("重建资源索引", x, y + 268, 156, 50, _rebuilding ? null : RebuildIndex);
            float left = ButtonLeft(editable ? "保存服务器" : "完成", right, y + 268, 50, _rebuilding ? null : Apply, Look.Main, 17, 26);
            if (editable) ButtonLeft("关闭", left - 12, y + 268, 50, _rebuilding ? null : CloseDialog);
        }
        async void RebuildIndex()
        {
            string client = _s.ClientDir;
            if (GameRun.FindClient(client, 0) == null || !Directory.Exists(Path.Combine(client, "ImagePacks2")))
                message = "请先选择包含 DNF.exe 和 ImagePacks2 的游戏文件夹。";
            else if (GameRun.Running()) message = "请先关闭游戏再重建资源索引。";
            else
            {
                _rebuilding = true; message = "正在重建资源索引，请稍候…"; Rebuild();
                try
                {
                    int code = await Task.Run(() => NpkIndexCache.RunCommand(new[] { "--npk-index", "rebuild", client }));
                    message = code == 0 ? "资源索引已重建，下次启动游戏时生效。" : "部分索引未重建，请检查目录、停用标记和已有索引。";
                    Say(message);
                }
                finally { _rebuilding = false; }
            }
            Rebuild();
        }
        void Apply()
        {
            if (editable)
            {
                string host = Value("host").Trim();
                if (Uri.CheckHostName(host) is not (UriHostNameType.IPv4 or UriHostNameType.Dns))
                { message = "请输入有效的 IPv4 地址或域名。"; Rebuild(); FocusInput("host"); return; }
                if (!int.TryParse(Value("port"), out int port) || port is < 1 or > 65535)
                { message = "登录端口应为 1 到 65535 的整数。"; Rebuild(); FocusInput("port"); return; }
                if (_s.SetServer(host, port))
                {
                    Save();
                    ForgetInput("account", "password", "d1", "d2", "d3", "d4");
                    _error = ""; _note = "服务器已更换，请重新登录";
                }
            }
            CloseDialog();
        }
        ShowDialogBody(Body);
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
            Label(register ? "账号 2-16 位小写字母、数字或下划线，密码 4-64 位" : "新密码 4-64 位", at.X, at.Y - 6, 488, 24, 14, Ink.Mute);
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
            _note = register ? "注册成功" : "密码修改成功";
            Rebuild();
        }
        ShowDialogBody(Body);
        FocusInput(account.Length == 0 ? "d1" : register ? "d2" : "d4");
    }

    protected override void OnEscape() { if (DialogOpen && !_rebuilding) CloseDialog(); }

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
        if (!UpdateFeed.Configured || _checking || _busy || _page != Page.Login) return;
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
                Tail.Read(new[] { Path.Combine(_home, "minilauncher.log"), CrashLog.FilePath(_home) }), new[] { Value("password"), _s.SavedPassword, _ticket ?? "", account });
            Process.Start("explorer.exe", $"/select,\"{path}\"");
            _note = "诊断包已导出，请发给服主"; Rebuild();
        }
        catch (Exception e) { Say(e.ToString()); _error = "导出诊断包失败：" + e.Message; Rebuild(); }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (_rebuilding && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; return; }
        if (!_closing && e.CloseReason == CloseReason.UserClosing && _gateways.Count > 0 && GameRun.Running())
        {
            e.Cancel = true;
            if (!DialogOpen) Confirm();
        }
        else { _tick.Stop(); DisposeGateways(); }
        base.OnFormClosing(e);
        async void Confirm() { if (await Ask("游戏正在运行", "关闭登录器后，切换角色或频道时会断线。", "仍要关闭")) { _closing = true; Close(); } }
    }
}
