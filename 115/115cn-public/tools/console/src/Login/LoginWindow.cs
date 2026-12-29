using System.Diagnostics;
using System.Runtime.Serialization;

namespace Dnf115;

[DataContract] internal sealed class SavedLogin
{
    [DataMember] public string Account { get; set; } = "";
    [DataMember] public string Password { get; set; } = "";
}

/// <summary>存在登录器旁边的 dnf115login.local.json。只有玩家自己的设置，不含服务器地址和密钥。</summary>
[DataContract] internal sealed class LoginSettings
{
    [DataMember] public string Account { get; set; } = "";
    [DataMember] public bool RememberPassword { get; set; }
    [DataMember] public string SavedPassword { get; set; } = "";
    /// <summary>登录成功过的账号，密码加密保存。Account / SavedPassword 是最近用的那个。</summary>
    [DataMember] public List<SavedLogin>? Logins { get; set; }
    [DataMember] public string? Realm { get; set; }
    // 旧登录器允许另开账号。缺字段的旧配置仍保持原行为，不误当成显式关闭。
    [DataMember(EmitDefaultValue = false)] public bool? MultiOpen { get; set; }
    public bool AllowSecond => MultiOpen != false;
    // 仅供旧版回读，不触发安装。
    [DataMember(EmitDefaultValue = false)] public bool? InstallAssist { get; set; }

    public string? LaunchBlock(string account, bool running, IEnumerable<string> active)
    {
        if (active.Contains(account)) return "该账号已在游戏中，请换一个账号。";
        return running && !AllowSecond ? "双开已关闭，请退出游戏或勾选「允许双开」。" : null;
    }

    // 换服时不把上一个服记住的密码送到新地址。
    public static string RealmId(string server, int port)
    {
        using var sha = System.Security.Cryptography.SHA256.Create();
        return Convert.ToBase64String(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(server.ToLowerInvariant() + ":" + port)));
    }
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
        // DataContract 反序列化不跑默认值，缺的字段会是 null
        s.Account ??= ""; s.SavedPassword ??= "";
        return s;
    }
}

/// <summary>玩家登录器：核对账号密码，再启动游戏。客户端直接连服务器，不经过本窗口。</summary>
internal sealed class LoginWindow : Stage
{
    readonly string _home, _settingsPath;
    readonly LoginSettings _s;
    readonly List<string> _log = new();
    readonly System.Windows.Forms.Timer _tick = new() { Interval = 100 };
    enum Page { Login, Starting, Playing }
    Page _page;
    string _error = "", _note = "";
    readonly LoginPack? _pack;
    readonly string _packError = "";
    bool _busy, _closing;
    double _shown, _target; string _step = "";
    sealed class Session(string account, GameRun run) { public readonly string Account = account; public readonly GameRun Run = run; }
    readonly List<Session> _games = new();
    Session? _opening;
    int _slow;

    public LoginWindow(string home, LoginPack? test = null) : base("DOF 115 台改登录器")
    {
        _home = home;
        _settingsPath = Path.Combine(home, "dnf115login.local.json");
        _s = LoginSettings.Load(_settingsPath);
        try { _pack = test ?? LoginPack.Load(AppInfo.ExecutablePath); }
        catch (InvalidDataException e) { _packError = e.Message; }
        if (_pack != null)
        {
            string realm = LoginSettings.RealmId(_pack.Server, _pack.HttpPort);
            if (_s.Realm != null && _s.Realm != realm) _s.ForgetLogin();
            _s.Realm = realm;
        }
        Text = Title + " 登录器";
        SetBackground("bg", () => _pack?.Background is { } image ? Image.FromStream(new MemoryStream(image))
            : DefaultBackground());
        _tick.Tick += (_, _) => Tick();
        Shown += (_, _) => { Say($"登录器 {AppInfo.DisplayVersion(AppInfo.CurrentText)} 打开"); FocusInput(_s.Account.Length == 0 ? "account" : "password"); };
        Rebuild();
        _tick.Start();
    }

    string Title => _pack is { Name.Length: > 0 } ? _pack.Name : "DOF 115 台改";

    void Save() { if (_pack == null) return; try { File.WriteAllBytes(_settingsPath, Json.Write(_s)); } catch (Exception e) { Say("保存设置失败：" + e.Message); } }
    void Say(string text) { lock (_log) { _log.Add(DateTime.Now.ToString("HH:mm:ss.fff ") + text); if (_log.Count > 5000) _log.RemoveRange(0, 1000); } }

    protected override void Compose()
    {
        Label("DOF 115 台改", 36, 18, 300, 30, 18, bold: true);
        if (_pack != null && _page != Page.Starting)
            Link("CDK 兑换", W - 220, 19, () => CdkDialog.Redeem(this, _pack.Server, _pack.HttpPort, _s.Account), right: true, color: Ink.Gold);
        Link("导出诊断包", W - 194, 19, ExportDiagnostics);
        WindowButtons();

        Panel(R(636, CardY, CardW, CardH));
        Label("公告", 668, CardY + 40, 300, 34, 20, bold: true);
        float y = CardY + 92;
        foreach (var line in _pack?.Notices ?? new string[0])
        {
            if (y > CardY + CardH - 60) break;
            y += Para(line, 668, y, InW, 15, 28, Ink.Text) + 6;
        }

        switch (_page)
        {
            case Page.Starting:
                Card("正在进入游戏", Title);
                Progress(() => (_shown, _step), "游戏窗口稍后自动弹出，请勿关闭登录器。");
                CardMain("取消", Cancel, Look.Plain);
                break;
            case Page.Playing:
                Card("游戏运行中", Title);
                Label("当前账号", InX, CardY + 146, InW, 24, 14, Ink.Mute);
                Label(string.Join("、", _games.Select(g => g.Account)), InX, CardY + 170, InW, 44, _games.Count > 1 ? 18 : 28, bold: true);
                Rule(InX, CardY + 232, InW);
                Para(_error.Length > 0 ? _error : "进入城镇后，可以关闭登录器。", InX, CardY + 250, InW, color: _error.Length > 0 ? Ink.Red : Ink.Mute);
                string close = _games.Count > 1 ? "关闭全部游戏" : "关闭游戏";
                CardMain(close, async () => { if (await Ask(close + "？", _games.Count > 1 ? "只想关闭一个时，请在对应游戏窗口内退出。" : "游戏将立即关闭。", close)) await Task.Run(GameRun.KillGame); }, Look.Plain);
                CardSecond(_s.AllowSecond ? "双开 · 登录其他账号" : "返回登录设置", _busy ? null : OtherAccount);
                break;
            default:
                Card(Title, _games.Count > 0 ? "运行中 · " + string.Join("、", _games.Select(g => g.Account)) : _pack?.Subtitle ?? "DOF 115 台改");
                if (_pack == null)
                {
                    Para(_packError.Length > 0 ? _packError : "这个登录器里没有服务器信息，请向服主索取他制作的登录器。", InX, CardY + 146, InW, 16, 28, Ink.Text);
                    break;
                }
                var saved = _s.Saved().Where(s => !_games.Any(g => g.Account == s.Account)).ToArray();
                bool choose = saved.Length > 1 || saved.Length == 1 && (_games.Count > 0 || saved[0].Account != _s.Account);
                Input("account", "账号", InX, CardY + 146, InW, initial: _s.Account, tail: choose ? 40 : 0);
                if (choose)
                    DropArrow(InX, CardY + 146, InW, () => DropDown(InX, CardY + 206, InW, saved.Select(l => (l.Account, l.Account == Value("account"), (Action)(() =>
                    {
                        _error = ""; SetValue("account", l.Account); SetValue("password", l.Password); Rebuild();
                    })))));
                Input("password", "密码", InX, CardY + 218, InW, password: true, initial: _s.RememberPassword ? Secret.Reveal(_s.SavedPassword, plain: false) : "");
                Check("记住密码", InX, CardY + 290, _s.RememberPassword, () => { _s.RememberPassword = !_s.RememberPassword; if (!_s.RememberPassword) _s.ForgetPasswords(); Save(); Rebuild(); });
                float w = Link("注册账号", InX + InW, CardY + 291, () => AccountDialog(true), right: true);
                Link("改密码", InX + InW - w - 16, CardY + 291, () => AccountDialog(false), right: true);
                Check("允许双开", InX, CardY + 320, _s.AllowSecond, () =>
                {
                    _s.MultiOpen = !_s.AllowSecond; _error = ""; Save(); Rebuild();
                });
                Link("内辅助检测", InX + InW, CardY + 321, () => ShowAssistDetails(_home), right: true);
                if (_error.Length > 0) Para(_error, InX, CardY + 349, InW, 14, 22, Ink.Red);
                CardMain(_busy ? "正在登录" : _games.Count == 0 ? "进入游戏" : "打开新窗口", _busy ? null : PlayGame);
                if (_games.Count > 0) CardSecond("返回", _busy ? null : () => Go(Page.Playing));
                else Label(_note, InX - 16, CardY + 478, InW + 32, 24, 14, Ink.Mute, align: ContentAlignment.MiddleCenter);
                break;
        }
    }

    void Tick()
    {
        if (_opening is { } opening && _page == Page.Starting) { _target = 40 + opening.Run.Percent * 0.6; _step = opening.Run.Step; }
        if (_page == Page.Starting)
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
                if (_games.Count > 0 || _page != Page.Playing) Rebuild();
                else { _error = ""; Go(Page.Login); }
            }
        }
    }

    void Go(Page page) { _page = page; Rebuild(); }
    void Fail(string text) { Say("出错：" + text); _error = text; Go(Page.Login); }

    void OtherAccount()
    {
        // 不带入正在运行的上一个账号和口令；只让用户主动选择其他已保存账号。
        _error = "";
        Go(Page.Login);
        SetValue("account", "");
        SetValue("password", "");
        FocusInput("account");
    }

    // ───────────────────────── 进游戏 ─────────────────────────
    async void PlayGame()
    {
        if (_busy || _page != Page.Login || _pack is not { } pack) return;
        string account = Value("account").Trim(), password = Value("password");
        if (LoginApi.Check(account, password) is { } bad) { Fail(bad); FocusInput(account.Length == 0 ? "account" : "password"); return; }
        if (GameRun.Problem(_home) is { } error) { Fail(error); return; }
        GameRun.Client = _home;
        if (_s.LaunchBlock(account, _games.Count > 0 || GameRun.Running(), _games.Select(g => g.Account)) is { } reason)
        {
            Fail(reason); return;
        }
        _busy = true; _error = ""; _shown = 0; _target = 12; _step = "正在登录"; _opening = null;
        Session? mine = null;
        Go(Page.Starting);
        try
        {
            var reply = await LoginApi.Login(pack.Server, pack.HttpPort, account, password);
            if (_page != Page.Starting) return;
            if (!reply.Ok) { Fail(reply.Message ?? "登录失败，请重试。"); return; }
            _s.Remember(account, password); Save();
            _target = 36; _step = "登录成功";
            var run = new GameRun(_home, Say);
            _games.Add(mine = _opening = new Session(account, run));
            int code = await run.Exit;
            if (_opening != mine) return; // 已取消
            if (code != 0) { Drop(mine); Fail(run.Explain()); return; }
            _opening = null;
            Go(Page.Playing);
        }
        catch (Exception e) { Say(e.ToString()); if (mine != null) Drop(mine); Fail("进入游戏失败：" + e.Message); }
        finally { _busy = false; if (_page is Page.Login or Page.Playing) Rebuild(); }
    }

    async void Cancel()
    {
        var game = _opening; _opening = null;
        if (game != null) _games.Remove(game);
        Go(Page.Login);
        if (game == null) return;
        await Task.Run(game.Run.Cancel);
    }

    void Drop(Session game) { _games.Remove(game); if (_opening == game) _opening = null; }

    // ───────────────────────── 注册、改密码 ─────────────────────────
    string _dialogError = "";
    void AccountDialog(bool register)
    {
        if (_pack is not { } pack) return;
        _dialogError = "";
        ForgetInput("d1", "d2", "d3", "d4");
        string account = Value("account");
        bool working = false;
        void Body()
        {
            int rows = register ? 3 : 4;
            float h = 236 + rows * 72;
            var at = DialogFrame(560, h, register ? "注册账号" : "改密码");
            Label(register ? "账号 3-9 位数字，密码 4-64 位" : "新密码 4-64 位", at.X, at.Y - 6, 488, 24, 14, Ink.Mute);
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
            string name = Value("d1").Trim(), next = Value("d2");
            _dialogError = LoginApi.Check(name, next) ?? (next != Value("d3") ? "两次输入的密码不一致" : "");
            if (_dialogError.Length > 0) { ShowDialogBody(Body); return; }
            working = true; ShowDialogBody(Body);
            var reply = register ? await LoginApi.Register(pack.Server, pack.HttpPort, name, next)
                : await LoginApi.ChangePassword(pack.Server, pack.HttpPort, name, Value("d4"), next);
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

    protected override void OnEscape() { if (DialogOpen) CloseDialog(); }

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

    // ───────────────────────── 诊断包、关闭 ─────────────────────────
    void ExportDiagnostics()
    {
        try
        {
            string account = _s.Account, masked = account.Length <= 2 ? "**" : account.Substring(0, 1) + "***" + account.Substring(account.Length - 1);
            var info = new Dictionary<string, string>
            {
                ["登录阶段"] = _page.ToString(), ["最后状态"] = _error.Length > 0 ? _error : _note, ["登录服务器"] = _pack == null ? "没有" : _pack.Server + ":" + _pack.HttpPort, ["账号"] = masked,
                ["客户端目录"] = _home, ["客户端进程"] = GameRun.Running() ? "运行中" : "未运行",
            };
            string runtime; lock (_log) runtime = string.Join("\r\n", _log);
            string path = Path.Combine(_home, $"DOF115台改登录器诊断包_{DateTime.Now:yyyyMMdd_HHmm}.zip");
            DiagnosticsPack.Create(path, "DOF 115 台改登录器", AppInfo.DisplayVersion(AppInfo.CurrentText), runtime, info,
                Tail.Read(new[] { CrashLog.FilePath(_home) }), new[] { Value("password"), _s.SavedPassword, account }.Concat(_games.Select(g => g.Account)).ToArray());
            Process.Start("explorer.exe", $"/select,\"{path}\"");
            _note = "诊断包已导出，请发给服主"; Rebuild();
        }
        catch (Exception e) { Say(e.ToString()); _error = "导出诊断包失败：" + e.Message; Rebuild(); }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_closing && e.CloseReason == CloseReason.UserClosing && (_opening != null || _games.Any(g => DateTime.Now - g.Run.Opened < TimeSpan.FromMinutes(3))))
        {
            e.Cancel = true;
            if (!DialogOpen) Confirm();
        }
        else _tick.Stop();
        base.OnFormClosing(e);
        async void Confirm() { if (await Ask("游戏刚启动", "现在关闭登录器，游戏可能打不开。请等进入城镇后再关。", "仍要关闭")) { _closing = true; Close(); } }
    }

}
