using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace Dnf100;

internal enum LogKind { Info, Ok, Warn, Error, Server, Muted }

/// <summary>服务器给谁用。</summary>
internal enum Mode { Single, Lan, Public }

/// <summary>控制台启动服务端时记下的方式（服务端进程自己看不出来）。Pid 和 AccountMode 是老格式就有的，部署脚本也会写。</summary>
internal sealed record ServerMode(int Pid, bool AccountMode, Mode Mode = Mode.Single, string Address = "");

/// <summary>界面每秒看一次的状态。</summary>
internal sealed record Status(int? ServerPid, bool Ready, bool Starting, bool Game, string? GmUrl, ServerMode? Running, int GameCount = 0);

/// <summary>要告诉用户的麻烦：一句标题、一段话；Fix 不为空时给一个按钮自动处理。</summary>
internal sealed class Trouble(string sub, string message, string? button = null, Func<Task<bool>>? fix = null) : Exception(message)
{
    public string Sub => sub;
    public string Text => Message;
    public string? Button => button;
    public Func<Task<bool>>? Fix => fix;
}

/// <summary>开服、进游戏、日志、GM、备份。出错都抛 <see cref="Trouble"/>，由界面显示成一张卡片。</summary>
internal sealed class Core(AppPaths paths, Settings settings)
{
    public const int ChannelPort = 7001, GamePort = 10019, LoginPort = 7000;
    public const string PortsText = "TCP 7000、7001、10001-10501\r\nUDP 12311-12312、30000-30499";
    const string Name = "Serve100.Host";

    public AppPaths P { get; } = paths;
    public Settings S { get; } = settings;
    public AccountStore Accounts => new(P.AccountsDb);
    /// <summary>弹窗问用户，界面实现：标题、内容、确定按钮的字。</summary>
    public Func<string, string, string, Task<bool>> Ask { get; set; } = null!;
    /// <summary>让用户选一个 Script.pvf，界面实现；取消返回 null。</summary>
    public Func<string?> PickPvf { get; set; } = null!;

    // ───────────────────────── 日志 ─────────────────────────
    public ConcurrentQueue<(DateTime Time, string Text, LogKind Kind)> Log { get; } = new();
    public void Emit(string text, LogKind kind = LogKind.Info)
    {
        Log.Enqueue((DateTime.Now, text, kind));
        while (Log.Count > 5000) Log.TryDequeue(out _);
    }

    // ───────────────────────── 状态 ─────────────────────────
    int _starting;
    public Status Snap()
    {
        using var p = ServerProcess();
        var owners = ListenerOwners();
        var games = GameRun.Pids();
        foreach (int pid in _accounts.Keys)
            if (!games.Contains(pid)) _accounts.TryRemove(pid, out _);
        return new Status(p?.Id, p != null && Listening(p.Id, owners), Volatile.Read(ref _starting) == 1, games.Length != 0,
            p == null ? null : LiveGmUrl(p, owners), p == null ? null : Running(p.Id), games.Length);
    }
#if DEBUG
    /// <summary>开发时和正式服务器并排测试：只监听、只检查这个地址，不碰 127.0.0.1 上的端口。</summary>
    static readonly string? TestAddress = Environment.GetEnvironmentVariable("DNF100_TEST_ADDRESS");
#else
    const string? TestAddress = null;
#endif
    static bool Listening(int pid, Dictionary<int, int> owners) => owners.GetValueOrDefault(ChannelPort) == pid && owners.GetValueOrDefault(GamePort) == pid;

    ServerMode? Running(int pid)
    {
        try { return JsonSerializer.Deserialize<ServerMode>(File.ReadAllText(P.ServerModePath)) is { } m && m.Pid == pid ? m : null; }
        catch (Exception e) when (e is IOException or JsonException) { return null; }
    }

    /// <summary>只认本成品 Server 目录下的服务端，别处的不碰。</summary>
    public Process? ServerProcess()
    {
        foreach (var p in Process.GetProcessesByName(Name))
        {
            try { if (string.Equals(p.MainModule?.FileName, P.HostExe, StringComparison.OrdinalIgnoreCase)) return p; } catch { }
            p.Dispose();
        }
        return null;
    }

    /// <summary>网页 GM 网址：gm-web.json 里的端口必须正被我方服务端监听，否则是上次异常退出留下的旧文件。</summary>
    string? LiveGmUrl(Process server, Dictionary<int, int> owners)
    {
        try
        {
            if (!File.Exists(P.GmWebJson)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(P.GmWebJson));
            var url = doc.RootElement.TryGetProperty("url", out var u) ? u.GetString() : null;
            if (url is null || !Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;
            return owners.TryGetValue(uri.Port, out var pid) && pid == server.Id ? url : null;
        }
        catch { return null; }
    }

    // ───────────────────────── 游戏文件夹 ─────────────────────────
    public string? ClientDir() => GameRun.FindClient(S.ClientFolder);

    /// <summary>自动找游戏：先看控制台附近，再看每个硬盘的前两层。</summary>
    public string? SearchClient()
    {
        for (var (d, i) = (new DirectoryInfo(P.Root), 0); d != null && i < 4; d = d.Parent, i++)
            if (Look(d.FullName, 1) is { } hit) return hit;
        foreach (var drive in DriveInfo.GetDrives())
            if (drive.DriveType == DriveType.Fixed && drive.IsReady && Look(drive.RootDirectory.FullName, 2) is { } hit) return hit;
        return null;
        // 100 级客户端才有 ImagePacks2 和 Script.pvf，免得认成别的版本
        static string? Look(string folder, int depth)
        {
            if (File.Exists(Path.Combine(folder, "DNF.exe")) && File.Exists(Path.Combine(folder, "Script.pvf")) && Directory.Exists(Path.Combine(folder, "ImagePacks2"))) return folder;
            if (depth == 0) return null;
            try { foreach (var d in Directory.EnumerateDirectories(folder)) if (Look(d, depth - 1) is { } hit) return hit; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return null;
        }
    }

    // ───────────────────────── IP ─────────────────────────
    /// <summary>能连到别的电脑的网卡地址，带默认网关的排前面。</summary>
    public static List<string> LocalAddresses() => NetworkInterface.GetAllNetworkInterfaces()
        .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
        .Select(n => n.GetIPProperties())
        .OrderByDescending(p => p.GatewayAddresses.Any(g => IsServerAddress(g.Address.ToString())))
        .SelectMany(p => p.UnicastAddresses).Select(a => a.Address.ToString())
        .Where(a => IsServerAddress(a) && !a.StartsWith("169.254.") && !a.StartsWith("127.") && !IsProxy(a)).Distinct().ToList();

    /// <summary>198.18.0.0/15 是代理软件虚拟网卡用的假地址，别人连不到。</summary>
    static bool IsProxy(string ip) => ip.StartsWith("198.18.") || ip.StartsWith("198.19.");
    public static bool ProxyOn() => NetworkInterface.GetAllNetworkInterfaces()
        .Any(n => n.OperationalStatus == OperationalStatus.Up && n.GetIPProperties().UnicastAddresses.Any(a => IsProxy(a.Address.ToString())));

    static bool IsPrivate(string ip)
    {
        var b = IPAddress.Parse(ip).GetAddressBytes();
        return b[0] == 10 || b[0] == 172 && b[1] is >= 16 and < 32 || b[0] == 192 && b[1] == 168 || b[0] == 100 && b[1] is >= 64 and < 128;
    }

    public string LanAddress() => LocalAddresses() is var all && all.Contains(S.LanAddress) ? S.LanAddress : all.FirstOrDefault(IsPrivate) ?? all.FirstOrDefault() ?? "";

    string? _public;
    /// <summary>公网 IP：自己填过的优先；网卡上就是公网 IP（云服务器）直接用；否则问一下查 IP 的网站。</summary>
    public async Task<string> PublicAddress()
    {
        if (IsServerAddress(S.PublicAddress)) return S.PublicAddress;
        if (_public != null) return _public;
        if (LocalAddresses().FirstOrDefault(a => !IsPrivate(a)) is { } own) return _public = own;
        foreach (var url in new[] { "http://ip.3322.net", "https://api.ipify.org" })
            try
            {
                string ip = Encoding.ASCII.GetString(await UpdateFeed.Get(url, 256)).Trim();
                if (IsServerAddress(ip) && !IsProxy(ip) && !IsPrivate(ip)) return _public = ip;
            }
            catch (Exception e) { Emit("获取公网 IP 失败：" + e.Message, LogKind.Muted); }
        return "";
    }

    public static bool IsServerAddress(string? text) => System.Net.IPAddress.TryParse(text, out var ip)
        && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && text!.Split('.').Length == 4 && !ip.Equals(System.Net.IPAddress.Any);
    public static string[] AllowedList(string text) => text.Split([',', '，', ';', ' ', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    /// <summary>单个 IPv4，或 192.168.1.0/24 这样的网段。</summary>
    public static bool IsAllowedRule(string rule)
    {
        var parts = rule.Split('/');
        return parts.Length <= 2 && IsServerAddress(parts[0]) && (parts.Length == 1 || int.TryParse(parts[1], out int bits) && bits is >= 0 and <= 32);
    }

    // ───────────────────────── 开服 ─────────────────────────
    /// <summary>服务端启动到哪一步了，0 到 100。</summary>
    public double Percent { get; private set; }
    public string Step { get; private set; } = "";
    /// <summary>这次要重新整理游戏数据，会慢。</summary>
    public bool Slow { get; private set; }
    volatile bool _readySeen, _cacheWarm, _nearReady, _ticketAccepted;

    // 每个阶段结束时大概走完多少（按实际启动日志里的累计耗时定）
    static readonly (string Phase, double Percent, string Step)[] Phases =
    [
        ("ServiceConstruction", 20, "正在打开存档"), ("LocalEntryStorage", 22, "正在加载地图和副本"), ("CharactersTownsQuestsArcade", 26, "正在加载地图和副本"),
        ("WisdomEquipment", 28, "正在加载地图和副本"), ("DungeonDefinitions", 41, "正在加载装备和道具"), ("DungeonDrops", 58, "正在加载装备和道具"),
        ("ChallengeCardRewards", 62, "正在加载装备和道具"), ("Commerce", 64, "正在加载商城和邮件"), ("GiftBoxesAndContracts", 72, "正在加载商城和邮件"),
        ("GiftDependencies", 80, "正在加载商城和邮件"), ("SpecialRewards", 83, "正在加载商城和邮件"), ("ItemPricesAndLottery", 92, "正在加载商城和邮件"),
        ("QualityAndMail", 95, "马上就好"), ("CacheFlush", 98, "马上就好"),
    ];

    /// <summary>early：服务端收下提前票据、并且很快就能好时调用一次，用来提前打开游戏。</summary>
    public async Task StartServer(Mode mode, CancellationToken cancel, string? preissued = null, Action? early = null)
    {
        if (Interlocked.Exchange(ref _starting, 1) == 1) throw new Trouble("服务器正在启动", "请稍候。");
        try { await StartServerCore(mode, cancel, preissued, early); }
        finally { Volatile.Write(ref _starting, 0); }
    }

    async Task StartServerCore(Mode mode, CancellationToken cancel, string? preissued, Action? early)
    {
        Percent = 3; Step = "正在准备"; Slow = !File.Exists(P.PreparedCache);
        if (!File.Exists(P.HostExe)) throw new Trouble("缺少服务器文件", "控制台目录下没有 Server 文件夹，请重新解压。");
        using (var left = ServerProcess()) if (left != null) throw Leftover(left.Id);
        var owners = ListenerOwners();
        foreach (int port in new[] { ChannelPort, GamePort, LoginPort })
            if (owners.TryGetValue(port, out int pid)) throw Occupied(port, pid);
        string? gmUrl = Environment.GetEnvironmentVariable("SERVE100_GM_WEB_URL"); // 开发测试时另外指定的地址
        if (gmUrl == null)
        {
            if (owners.ContainsKey(S.GmPort)) throw new Trouble("网页 GM 端口被占用", $"{S.GmPort} 端口正被其他程序使用。请在「网页 GM」页换一个端口。", "重试");
            gmUrl = $"http://127.0.0.1:{S.GmPort}";
        }
        await EnsurePvf(cancel);

        string address = mode switch { Mode.Lan => LanAddress(), Mode.Public => await PublicAddress(), _ => TestAddress ?? "127.0.0.1" };
        if (!IsServerAddress(address)) throw new Trouble("获取 IP 失败", mode == Mode.Lan ? "请检查网络连接。" : "请手动填写公网 IP 后再启动。");
        bool open = mode != Mode.Single;
        // 单机只绑本机；联机监听全部网卡，账号要先注册，登录时不会自动建号。
        var env = new Dictionary<string, string>
        {
            ["Server__RemoteAccess"] = open ? "true" : "false", ["Server__Address"] = open ? "0.0.0.0" : "127.0.0.1", ["Server__AdvertisedAddress"] = address,
            ["Server__HttpPort"] = LoginPort.ToString(), ["Server__AutoRegister"] = "false",
        };
        if (open)
        {
            env["Server__MaximumConnections"] = "64"; // 每个玩家占频道、游戏、队伍中继三条连接，默认 16 条只够五个人
            var allowed = AllowedList(S.AllowedAddresses);
            if (allowed.Length > 0) allowed = [.. allowed, address]; // 服主自己的游戏也从这个 IP 连进来
            for (int i = 0; i < allowed.Length; i++) env[$"Server__AllowedRemoteAddresses__{i}"] = allowed[i];
        }
        if (TestAddress != null) env["Server__Address"] = TestAddress;
        if (ClientDir() is { } client) env["Gameplay__ClientDirectory"] = client;
        cancel.ThrowIfCancellationRequested();

        GmAccess.Ensure(P);
        Directory.CreateDirectory(P.LogDir);
        File.AppendAllText(P.ServerOut, $"\r\n===== 控制台启动 {DateTime.Now:yyyy-MM-dd HH:mm:ss} =====\r\n");
        _logOffset = new FileInfo(P.ServerOut).Length;
        _readySeen = _cacheWarm = _nearReady = _ticketAccepted = false; _hiddenWarnings = 0;
        // cmd 自己把输出重定向到文件：关掉控制台后服务端继续跑。
        var psi = new ProcessStartInfo("cmd.exe", $"/c \"\"{P.HostExe}\" --root \"{P.ServerRoot}\" --gm-web >> \"{P.ServerOut}\" 2>&1\"")
        { WorkingDirectory = P.ServerRoot, UseShellExecute = false, CreateNoWindow = true };
        foreach (var (k, v) in env) psi.Environment["SERVE100_NEXT_" + k] = v;
        psi.Environment["SERVE100_GM_WEB_URL"] = gmUrl;
        if (preissued != null) psi.Environment["SERVE100_PREISSUED_LOGIN"] = preissued;
        using (Process.Start(psi)) { }
        Emit($"启动服务器（{mode switch { Mode.Lan => "局域网 " + address, Mode.Public => "公网 " + address, _ => "单机" }}）");
        Percent = 5; Step = "正在打开存档";

        var clock = Stopwatch.StartNew();
        bool written = false;
        TimeSpan? warmAt = null;
        while (clock.Elapsed < TimeSpan.FromMinutes(6))
        {
            await Task.Delay(300, CancellationToken.None);
            using var p = ServerProcess();
            if (cancel.IsCancellationRequested) { await KillServer(); cancel.ThrowIfCancellationRequested(); }
            if (p != null && !written)
            {
                Directory.CreateDirectory(P.ConsoleDir);
                File.WriteAllText(P.ServerModePath, JsonSerializer.Serialize(new ServerMode(p.Id, true, mode, address)));
                written = true;
            }
            if (p == null && clock.Elapsed > TimeSpan.FromSeconds(10))
                throw new Trouble("服务器意外退出", "请查看日志，或导出诊断包反馈。", "重试");
            // 客户端从打开到第一次连服约 17 秒，数据缓存齐全时服务端只要十来秒，两边一起加载。
            // 旧版服务端不认提前票据，不会有这条回应，照旧等它就绪再登录。
            if (_cacheWarm) warmAt ??= clock.Elapsed;
            if (early != null && p != null && _ticketAccepted && warmAt is { } at && (at <= TimeSpan.FromSeconds(12) || _nearReady)) { early(); early = null; }
            if (p != null && _readySeen && Listening(p.Id, ListenerOwners()))
            {
                Percent = 100; Step = "启动完成";
                Emit($"服务器启动完成，用时 {clock.Elapsed.TotalSeconds:0} 秒。", LogKind.Ok);
                return;
            }
        }
        await KillServer();
        throw new Trouble("启动超时", "服务器 6 分钟内没有启动完成，已停止。请导出诊断包反馈。", "重试");
    }

    Trouble Leftover(int pid) => new("上次的服务器仍在运行", "需要先关闭它才能重新启动，存档不受影响。", "关闭并重新启动", async () =>
    {
        Emit($"关闭残留的服务器（PID {pid}）");
        await KillServer();
        return true;
    });

    /// <summary>端口被占：另一个 DNF100 服务器可以正常停掉；别的程序只说名字，不替用户关。</summary>
    Trouble Occupied(int port, int pid)
    {
        string name = "", file = "";
        try { using var p = Process.GetProcessById(pid); name = p.ProcessName; file = p.MainModule?.FileName ?? ""; } catch { }
        Emit($"{port} 端口被占用：{name}（PID {pid}）", LogKind.Error);
        if (name == Name && Path.GetDirectoryName(Path.GetDirectoryName(file)) is { } root)
            return new("已有其他服务器在运行", $"位置：{root}\n关闭后在线玩家会掉线，存档会自动保存。", "关闭并启动", async () =>
            {
                await Run(file, $"--request-stop --root \"{root}\"", root);
                for (int i = 0; i < 80; i++) { if (!ListenerOwners().TryGetValue(port, out int now) || now != pid) return true; await Task.Delay(500); }
                throw new Trouble("无法关闭该服务器", "请在它的控制台里停止后重试。", "重试");
            });
        return new("端口被占用", $"「{(name.Length > 0 ? name : "PID " + pid)}」占用了 {port} 端口。请关闭后重试。", "重试");
    }

    string? _pvfSource;
    /// <summary>开服只要 Script.pvf，不要客户端。没有就从客户端复制，也没有客户端时让用户选这一个文件。</summary>
    async Task EnsurePvf(CancellationToken cancel)
    {
        if (File.Exists(P.Pvf)) return;
        string source = _pvfSource ?? Path.Combine(ClientDir() ?? "", "Script.pvf");
        if (!File.Exists(source)) throw new Trouble("缺少 Script.pvf", "开服只需要 100 级客户端里的这一个文件，不需要整个客户端。选好后会复制到服务器目录。", "选择 Script.pvf",
            () => Task.FromResult((_pvfSource = PickPvf()) != null));
        Step = "正在复制游戏数据"; Slow = true;
        Directory.CreateDirectory(Path.GetDirectoryName(P.Pvf)!);
        await Task.Run(() => File.Copy(source, P.Pvf + ".tmp", true), cancel);
        File.Move(P.Pvf + ".tmp", P.Pvf, true);
    }

    /// <summary>正常停：先存档再退出。30 秒没停就问要不要强制。</summary>
    public async Task<bool> StopServer()
    {
        using var p = ServerProcess();
        if (p == null) return true;
        Emit("正在保存存档并停止服务器");
        await Run(P.HostExe, $"--request-stop --root \"{P.ServerRoot}\"", P.ServerRoot);
        if (await Task.Run(() => p.WaitForExit(30_000))) { Emit("服务器已停止。", LogKind.Ok); return true; }
        if (!await Ask("服务器停止超时", "强制停止可能会丢失最近的进度。", "强制停止")) return false;
        try { p.Kill(true); p.WaitForExit(5000); } catch (Exception e) { throw new Trouble("停止失败", e.Message); }
        Emit("服务器已强制停止。", LogKind.Warn);
        return true;
    }

    /// <summary>停掉没启动完或没响应的服务端：先请它自己退，10 秒不退再结束。</summary>
    async Task KillServer()
    {
        using var p = ServerProcess();
        if (p == null) return;
        await Run(P.HostExe, $"--request-stop --root \"{P.ServerRoot}\"", P.ServerRoot);
        if (!await Task.Run(() => p.WaitForExit(10_000))) try { p.Kill(true); p.WaitForExit(5000); } catch { }
        Emit("已停止。");
    }

    // ───────────────────────── 进游戏 ─────────────────────────
    public GameRun? Game { get; private set; }
    readonly ConcurrentDictionary<int, string> _accounts = new();
    public string[] ActiveAccounts => _accounts.Values.ToArray();

    /// <summary>单机页、账号页和实际启动共用同一条规则。只追加到本控制台管理的单机游戏。</summary>
    public string? LaunchBlock(Status status, string account)
    {
        if (!status.Game) return null;
        if (!S.MultiOpen) return "多开已关闭，请先退出游戏或在「插件」中开启「允许多开」。";
        if (_accounts.Values.Contains(account, StringComparer.OrdinalIgnoreCase))
            return "该账号已在游戏中，请选择另一个账号。";
        if (status is not { Ready: true, Running: { Mode: Mode.Single, AccountMode: true } } ||
            status.GameCount != _accounts.Count)
            return "多开需要先通过本控制台登录同一台单机服。";
        return null;
    }

    /// <summary>新的一次启动前把进度清零。</summary>
    public void Reset() { Game = null; Percent = 0; Step = "正在准备"; Slow = false; }

    /// <summary>列表选中的本机单机存档可由控制台认证（password 为 null）；手输及联机走原密码登录。</summary>
    public async Task Play(string account, string? password, CancellationToken cancel)
    {
        if (account == AccountStore.LocalAccount || (password == null ? !Accounts.List().Any(a => a.Account == account) : !Accounts.Verify(account, password)))
            throw new Trouble("账号或密码错误", "请重新输入注册账号和密码。");
        string client = ClientDir() ?? throw new Trouble("未设置游戏位置", "请在「设置」里选择游戏文件夹。");
        var now = await Task.Run(Snap);
        if (LaunchBlock(now, account) is { } reason) throw new Trouble("无法再开窗口", reason);
        if (now.ServerPid != null && !now.Ready) throw Leftover(now.ServerPid.Value);
        if (now.Ready && now.Running?.AccountMode != true)
        {
            if (!await Ask("升级为账号登录", "需要重启旧版服务器，在线玩家会掉线。", "重启并进入") || !await StopServer())
                throw new OperationCanceledException();
            now = now with { Ready = false };
        }
        if (!now.Game)
        {
            await Task.Run(() => Plugins.Release(client, S.PluginsOn, text => Emit(text)));
            if (S.Widescreen && !Widescreen.Installed(client)) await Task.Run(() => { try { Widescreen.Install(client); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } });
            ApplyWidescreen(client);
        }
        GameRun Open(string ticket) => Game = new GameRun(client, ticket, null, Muted, now.Game, S.Widescreen && Widescreen.Installed(client), S.FilterTpHelper, S.PluginsOn);
        if (!now.Ready)
        {
            // 账号都有 UID、没有旧存档要转换时，才能在服务端就绪前打开游戏。
            string? early = NeedsUpgrade() || Accounts.List().Any(a => a.Uid == null) ? null
                : Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
            try { await StartServer(Mode.Single, cancel, early == null ? null : account + " " + early, early == null ? null : () => Open(early)); }
            catch { await CancelGame(); throw; }
        }
        if (Game == null) await SyncAccounts(cancel);
        Percent = 100; Step = "正在登录";
        cancel.ThrowIfCancellationRequested();
        var run = Game ?? Open(await Ticket(account, password));
        cancel.ThrowIfCancellationRequested();
        if (await run.Exit.WaitAsync(cancel) != 0 || run.WindowPid == 0 || !GameRun.Pids().Contains(run.WindowPid))
            throw new Trouble("游戏启动失败", run.Explain(), "重试");
        _accounts[run.WindowPid] = account;
        Emit("游戏已连接。", LogKind.Ok);
    }

    /// <summary>宽屏改不了不拦着进游戏，按原来的画面进。</summary>
    void ApplyWidescreen(string client)
    {
        try
        {
            bool on = S.Widescreen && Widescreen.Installed(client);
            string saved = Widescreen.Apply(client, on, S.ScreenBefore, switchToWide: S.SwitchToWideOnce);
            if (saved != S.ScreenBefore || S.SwitchToWideOnce)
            {
                S.ScreenBefore = saved;
                S.SwitchToWideOnce = false;
                S.Save();
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Emit("宽屏设置没有生效：" + e.Message, LogKind.Warn); }
    }

    async Task<string> Ticket(string account, string? password)
    {
        string? ticket;
        if (password == null)
        {
            var current = await Task.Run(Snap);
            if (current.Running is not { Mode: Mode.Single, AccountMode: true })
                throw new Trouble("登录失败", "联机模式需要输入账号密码。");
            var result = await GmAccess.Request(P, current, "/api/transfer/play-profile", new { account });
            ticket = result.GetProperty("ticket").GetString();
        }
        else
        {
            var reply = await LoginApi.Login(TestAddress ?? "127.0.0.1", LoginPort, account, password);
            if (!reply.Ok) throw new Trouble("登录失败", reply.Message ?? "请重试。", "重试");
            ticket = reply.Ticket;
        }
        if (string.IsNullOrEmpty(ticket)) throw new Trouble("登录失败", "未收到登录凭证。", "重试");
        return ticket;
    }

    public bool NeedsUpgrade() => S.PendingUpgrade.Length > 0 || Accounts.LegacySave() != null ||
        (!File.Exists(P.CharactersDb) && File.Exists(Path.Combine(P.DataDir, "next-local.db")));

    public async Task Upgrade(CancellationToken cancel)
    {
        var status = await Task.Run(Snap);
        if (status.Game || status.Running is { Mode: not Mode.Single })
            throw new Trouble("旧存档等待转换", "请退出游戏并停止联机服，再重新尝试。", "重试");
        if (status.ServerPid != null && status.Running?.AccountMode != true)
        {
            if (!await StopServer()) throw new OperationCanceledException();
            status = await Task.Run(Snap);
        }
        if (status.ServerPid == null) await StartServer(Mode.Single, cancel);
        await SyncAccounts(cancel);
    }

    // 先绑定旧档，再为空注册账号分配 UID。不能用排序、名称或“唯一注册账号”推测角色归属。
    public async Task SyncAccounts(CancellationToken cancel)
    {
        var users = Accounts.List();
        var old = Accounts.LegacySave();
        if (old == null && S.PendingUpgrade.Length == 0 && users.All(a => a.Uid.HasValue)) return;
        var status = await Task.Run(Snap);
        for (int i = 0; i < 40 && status.GmUrl == null && status.Ready; i++)
        {
            await Task.Delay(250, cancel);
            status = await Task.Run(Snap);
        }
        cancel.ThrowIfCancellationRequested();
        if (old is { } legacy)
        {
            if (status.Game || status.Running is not { Mode: Mode.Single, AccountMode: true } || status.GmUrl == null)
                throw new Trouble("旧存档等待转换", "请在没有游戏运行时用单机账号服完成转换。", "重试");
            Step = "正在转换旧版账号";
            if (S.PendingUpgrade.Length == 0)
            {
                string name = $"player{legacy.Uid}";
                while (users.Any(a => a.Account == name)) name = "player" + Guid.NewGuid().ToString("N")[..8];
                string password = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(18));
                S.PendingUpgrade = name;
                S.RememberPassword = true;
                S.Remember(name, password);
                if (S.PasswordFor(name) != password) throw new InvalidOperationException("无法安全保存初始密码，未修改存档。");
                S.SaveChecked();
            }
            string target = S.PendingUpgrade, pass = S.PasswordFor(target);
            if (!users.Any(a => a.Account == target) && Accounts.Register(target, pass) is { } error)
                throw new InvalidOperationException(error);
            if (pass.Length == 0 || !Accounts.Verify(target, pass))
                throw new InvalidOperationException("升级账号与之前的记录不符，未关联其他账号。");
            var roles = new CharacterStore(P.CharactersDb);
            var ids = roles.List().Where(c => c.Account == AccountStore.LocalAccount).Select(c => c.Id).Order().ToArray();
            if (ids.Length != legacy.Count) throw new InvalidOperationException("旧档角色列表有变动，未转换。");
            await AccountAdmin.BindLegacy(P, status, target, legacy.Uid);
            if (!Accounts.List().Any(a => a.Account == target && a.Uid == legacy.Uid) ||
                !ids.SequenceEqual(roles.List().Where(c => c.Account == target).Select(c => c.Id).Order()))
                throw new InvalidOperationException("迁移后 UID 或角色数量不一致，请检查存档后再登录。");
            Emit($"原账号已转换，UID {legacy.Uid}，保留 {legacy.Count} 个角色。", LogKind.Ok);
        }
        if (S.PendingUpgrade.Length > 0)
        {
            if (!Accounts.List().Any(a => a.Account == S.PendingUpgrade && a.Uid.HasValue))
                throw new InvalidOperationException("转换尚未完成，请重试。");
            if (S.DefaultAccount.Length == 0) S.SetDefault(S.PendingUpgrade);
            S.PendingUpgrade = "";
            S.SaveChecked();
        }
        if (users.Any(a => !a.Uid.HasValue) && status.GmUrl != null) await AccountAdmin.Provision(P, status);
    }

    void Muted(string text) => Emit(text, text.Contains("ERROR") || text.Contains("错误") ? LogKind.Error : LogKind.Muted);

    /// <summary>取消进游戏：停掉启动器和刚打开的游戏。</summary>
    public async Task CancelGame() { var run = Game; Game = null; if (run != null) await Task.Run(run.Cancel); }

    // ───────────────────────── GM、备份、索引、防火墙 ─────────────────────────
    /// <summary>改网页 GM 端口：避开游戏自己要用的端口。</summary>
    public void SetGmPort(string text)
    {
        if (!int.TryParse(text.Trim(), out int port) || port is < 1024 or > 65535) throw new InvalidOperationException("端口请填 1024–65535 之间的数字。");
        if (port is LoginPort or ChannelPort or (>= 10001 and <= 10501)) throw new InvalidOperationException("这个端口游戏要用，请换一个。");
        S.GmPort = port;
        S.SaveChecked();
    }

    public static void OpenGm(string address)
    {
        if (!Uri.TryCreate(address.Trim(), UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https") || url.UserInfo.Length != 0 || string.IsNullOrWhiteSpace(url.Host))
            throw new InvalidOperationException("请输入有效的网页地址。");
        Process.Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true });
    }

    /// <summary>复制一份存档。服务器开着也能备份：数据库用 SQLite 自己的备份接口，保证是完整的一份。</summary>
    public string Backup()
    {
        string target = Path.Combine(P.BackupDir, DateTime.Now.ToString("yyyyMMdd_HHmmss"));
        Directory.CreateDirectory(target);
        foreach (string file in Directory.Exists(P.DataDir) ? Directory.GetFiles(P.DataDir) : [])
        {
            string name = Path.GetFileName(file), to = Path.Combine(target, name);
            if (name.EndsWith("-wal") || name.EndsWith("-shm") || name.EndsWith(".lock") || name.Contains(".corrupt-") || name.Contains(".bak-")) continue;
            if (Path.GetExtension(name) is ".db" or ".sqlite3")
            {
                using var from = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Mode = SqliteOpenMode.ReadOnly, Pooling = false, DefaultTimeout = 10 }.ToString());
                using var copy = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = to, Pooling = false }.ToString());
                from.Open(); copy.Open(); from.BackupDatabase(copy);
            }
            else File.Copy(file, to, true);
        }
        Emit("存档已备份到 " + target, LogKind.Ok);
        return target;
    }

    public Task<int> RebuildIndex(string client) => Run(UpdateFeed.ExecutablePath, UpdateFeed.Arguments("--npk-index", "rebuild", client), P.Root);

    const string FirewallRule = "DNF100 服务器";
    /// <summary>在 Windows 防火墙里只放行服务端这一个程序。</summary>
    public async Task<bool> AllowFirewall()
    {
        await Run("netsh.exe", $"advfirewall firewall delete rule name=\"{FirewallRule}\"", P.Root);
        return await Run("netsh.exe", $"advfirewall firewall add rule name=\"{FirewallRule}\" dir=in action=allow program=\"{P.HostExe}\" enable=yes profile=any", P.Root) == 0;
    }

    /// <summary>生成通用登录器和独立的服务器配置文件，返回 exe 路径。</summary>
    public string MakeLogin(Mode mode, string address, byte[]? background)
    {
        if (!File.Exists(P.LoginTemplate)) throw new Trouble("缺少登录器模板", "请重新解压控制台。");
        string folder = Path.Combine(P.LoginOutput, mode == Mode.Lan ? "局域网" : "公网");
        Directory.CreateDirectory(folder);
        string target = Path.Combine(folder, "DNF100登录器.exe");
        new LoginPack
        {
            MadeAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds(), Server = address, HttpPort = LoginPort, Name = S.ServerName, Subtitle = S.Subtitle,
            Notices = S.Notices, StrictUpdate = mode == Mode.Public, Background = background, Plugins = S.LoginPluginsOn,
        }.Build(P.LoginTemplate, target);
        Emit("登录器已生成：" + target, LogKind.Ok);
        return target;
    }

    // ───────────────────────── 服务端日志 ─────────────────────────
    long _logOffset = -1;
    int _hiddenWarnings;

    /// <summary>读服务端输出新增的行，挑出要看的；顺带更新启动进度。</summary>
    public void PumpLog()
    {
        if (!File.Exists(P.ServerOut)) return;
        if (_logOffset < 0) _logOffset = new FileInfo(P.ServerOut).Length; // 打开控制台时不回放旧日志
        foreach (var line in ReadNew(P.ServerOut, ref _logOffset))
        {
            var (level, msg) = ParseLogLine(line);
            if (msg.StartsWith("FrameOutcome"))
            {
                if (msg.Contains(" RejectedProtocol ") || level is "Error" or "Critical") Emit(FrameSummary(line, msg), LogKind.Error);
                continue;
            }
            if (msg.StartsWith("StartupResourceOpen"))
            {
                if (Regex.IsMatch(msg, @"\bPreparedEntries=[1-9]")) _cacheWarm = true;
                else if (msg.Contains("PreparedEntries=0")) { Slow = true; Step = "正在整理游戏数据"; }
            }
            if (msg.StartsWith("StartupPhase Phase="))
            {
                string phase = msg["StartupPhase Phase=".Length..].Split(' ')[0];
                foreach (var x in Phases) if (x.Phase == phase && x.Percent > Percent) { Percent = x.Percent; Step = x.Step; }
                if (phase == "Commerce") _nearReady = true;
                Emit(msg, LogKind.Muted);
            }
            else if (msg == "PreissuedLoginAccepted") _ticketAccepted = true;
            else if (msg.StartsWith("FoundationReady"))
            {
                _readySeen = true;
                Emit(msg, LogKind.Ok);
                if (_hiddenWarnings > 0) Emit($"（启动时略过 {_hiddenWarnings} 条数据缺口提示，完整内容在 console-server.out）", LogKind.Muted);
                _hiddenWarnings = 0;
            }
            else if (level is "Error" or "Critical" || msg.Contains("Exception")) Emit(msg, LogKind.Error);
            else if (level == "Warning")
            {
                if (msg.Contains("Gap ") || msg.StartsWith("Local") || msg.StartsWith("OptionalFeature")) _hiddenWarnings++;
                else Emit(msg, LogKind.Warn);
            }
            else if (msg.StartsWith("ServerRunStarting")) Emit(msg, LogKind.Muted);
            else if (level == "Information" && !msg.StartsWith("ResourceReady") && !msg.StartsWith("LocalTownResourceReady") && !msg.StartsWith("ResourcePinRelaxed"))
                Emit(msg, LogKind.Server);
        }
    }

    static async Task<int> Run(string file, string args, string cwd)
    {
        using var p = Process.Start(new ProcessStartInfo(file, args) { WorkingDirectory = cwd, UseShellExecute = false, CreateNoWindow = true })!;
        await p.WaitForExitAsync();
        return p.ExitCode;
    }

    static IEnumerable<string> ReadNew(string path, ref long offset)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (fs.Length < offset) offset = 0;
        if (fs.Length == offset) return [];
        fs.Seek(offset, SeekOrigin.Begin);
        var buf = new byte[Math.Min(fs.Length - offset, 8 << 20)];
        int n = fs.Read(buf, 0, buf.Length);
        int lastNl = Array.LastIndexOf(buf, (byte)'\n', n - 1);
        if (lastNl < 0) return [];
        offset += lastNl + 1;
        return Encoding.UTF8.GetString(buf, 0, lastNl + 1).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r'));
    }

    static string FrameSummary(string line, string msg)
    {
        try
        {
            var st = JsonNode.Parse(line)?["State"];
            if (st != null) return $"帧 {st["Class"]}/{st["Opcode"]} {st["Outcome"]}：{st["Detail"]}";
        }
        catch { }
        return msg.Length > 300 ? msg[..300] : msg;
    }

    static (string Level, string Message) ParseLogLine(string line)
    {
        if (!line.StartsWith('{')) return ("", line);
        try
        {
            var node = JsonNode.Parse(line);
            var msg = node?["Message"]?.GetValue<string>();
            return msg == null ? ("Debug", line) : (node?["LogLevel"]?.GetValue<string>() ?? "", msg);
        }
        catch { return ("", line); }
    }

    [DllImport("iphlpapi.dll", SetLastError = true)]
    static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool order, int af, int tableClass, uint reserved);

    /// <summary>IPv4 监听端口 → 进程 PID。</summary>
    public static Dictionary<int, int> ListenerOwners()
    {
        const int AF_INET = 2, TCP_TABLE_OWNER_PID_LISTENER = 3;
        var result = new Dictionary<int, int>();
        int size = 0;
        GetExtendedTcpTable(IntPtr.Zero, ref size, false, AF_INET, TCP_TABLE_OWNER_PID_LISTENER, 0);
        var buf = Marshal.AllocHGlobal(size);
        try
        {
            if (GetExtendedTcpTable(buf, ref size, false, AF_INET, TCP_TABLE_OWNER_PID_LISTENER, 0) != 0) return result;
            int count = Marshal.ReadInt32(buf);
            for (int i = 0; i < count; i++)
            {
                var row = buf + 4 + i * 24;
                int port = IPAddress.NetworkToHostOrder((short)Marshal.ReadInt16(row + 8)) & 0xFFFF;
                int pid = Marshal.ReadInt32(row + 20);
                if (TestAddress != null && new IPAddress((uint)Marshal.ReadInt32(row + 4)).ToString() != TestAddress) continue;
                result.TryAdd(port, pid);
            }
        }
        finally { Marshal.FreeHGlobal(buf); }
        return result;
    }
}
