using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace Dnf115;

internal enum LogKind { Info, Ok, Warn, Error, Server, Muted }

/// <summary>服务器给谁用。</summary>
internal enum Mode { Single, Lan, Public }

/// <summary>控制台启动服务端时记下的方式（服务端进程自己看不出来）。</summary>
internal sealed record ServerMode(int Pid, Mode Mode = Mode.Single, string Address = "");

/// <summary>界面每秒看一次的状态。</summary>
internal sealed record Status(int? ServerPid, bool Ready, bool Starting, bool Game, string? GmUrl, ServerMode? Running, int GameCount = 0, bool EnhancedGm = false);

/// <summary>要告诉用户的麻烦：一句标题、一段话；Fix 不为空时给一个按钮自动处理。</summary>
internal sealed class Trouble(string sub, string message, string? button = null, Func<Task<bool>>? fix = null) : Exception(message)
{
    public string Sub => sub;
    public string Text => Message;
    public string? Button => button;
    public Func<Task<bool>>? Fix => fix;
}

/// <summary>开服、进游戏、日志、GM、备份。出错都抛 <see cref="Trouble"/>，由界面显示成一张卡片。</summary>
internal sealed partial class Core(AppPaths paths, Settings settings)
{
    public const int ChannelPort = 7001, LoginPort = 7000, RelayPort = 7278;
    public const string PortsText = "TCP 7000、7001、7278、10011-11274\r\nUDP 7300-7363";
    const string Name = "DNF115CN.Server";

    public AppPaths P { get; } = paths;
    public Settings S { get; } = settings;
    public bool Expanded { get; } = LegacyImport.ExpandedRoot(paths.Root);
    public AccountStore Accounts => new(CheckedDatabase());

    string CheckedDatabase()
    {
        // 账号页和备份在停服时也能使用，不允许它们访问和开服配置不同的档。
        if (File.Exists(P.ServerConfig) || File.Exists(P.HostExe)) ReadServerConfig();
        return P.Database;
    }
    /// <summary>弹窗问用户，界面实现：标题、内容、确定按钮的字。</summary>
    public Func<string, string, string, Task<bool>> Ask { get; set; } = null!;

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
            p == null ? null : Listening(p.Id, owners) ? $"http://{Local}:{LoginPort}/gm" : null, p == null ? null : Running(p.Id), games.Length,
            p != null && owners.GetValueOrDefault(7002) == p.Id);
    }
#if DEBUG
    /// <summary>开发时和别的服务器并排测试：只监听、只检查这个回环地址。配合 DNF115_TEST_DATA 使用独立存档。</summary>
    static readonly string? TestAddress = Environment.GetEnvironmentVariable("DNF115_TEST_ADDRESS");
#else
    const string? TestAddress = null;
#endif
    static string Local => TestAddress ?? "127.0.0.1";
    static bool Listening(int pid, Dictionary<int, int> owners) => owners.GetValueOrDefault(ChannelPort) == pid && owners.GetValueOrDefault(LoginPort) == pid;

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

    // ───────────────────────── 游戏文件夹 ─────────────────────────
    // 只有用户选过的位置和随包的完整客户端可以直接用。不要把服务端用的三文件目录当成游戏。
    public string? ClientDir()
    {
        if (!string.IsNullOrWhiteSpace(S.ClientFolder)) return FindFullClient(S.ClientFolder);
        return FindFullClient(Path.Combine(P.Root, "client-full"))
            ?? FindFullClient(Path.GetFullPath(Path.Combine(P.Root, "..", "client-full")))
            ?? FindFullClient(P.Root);
    }

    // 所有模式开服都传 --client-directory，但这里是服务端独立数据，和登录的游戏位置无关。
    internal string ServerDataDir()
    {
        CheckedDatabase();
        string dir = P.ServerClient;
        foreach (string name in new[] { "Script.pvf", "DNF.exe", "sk.dat" })
            if (new FileInfo(Path.Combine(dir, name)) is not { Exists: true, Length: > 0 })
                throw new Trouble("开服数据不完整", $"Server\\ClientData 里的 {name} 缺失或为空。请从完整版压缩包重新解压这个目录，无需安装游戏。", "重试");
        return dir;
    }

    public static string? FindFullClient(string folder, int depth = 0) => GameRun.FindClient(folder, depth);

    /// <summary>自动找游戏：先看控制台附近，再看每个硬盘的前两层。</summary>
    public string? SearchClient()
    {
        for (var (d, i) = (new DirectoryInfo(P.Root), 0); d != null && i < 4; d = d.Parent, i++)
            if (FindFullClient(d.FullName, 1) is { } hit) return hit;
        foreach (var drive in DriveInfo.GetDrives())
            if (drive.DriveType == DriveType.Fixed && drive.IsReady && FindFullClient(drive.RootDirectory.FullName, 2) is { } hit) return hit;
        return null;
    }

    // ───────────────────────── IP ─────────────────────────
    /// <summary>能连到别的电脑的网卡地址，带默认网关的排前面。</summary>
    public static List<string> LocalAddresses() => NetworkInterface.GetAllNetworkInterfaces()
        .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
        .Select(n => n.GetIPProperties())
        .OrderByDescending(p => p.GatewayAddresses.Any(g => IsServerAddress(g.Address.ToString())))
        .SelectMany(p => p.UnicastAddresses).Select(a => a.Address.ToString())
        .Where(a => IsServerAddress(a) && !a.StartsWith("169.254.") && !a.StartsWith("127.") && !IsProxy(a)).Distinct().ToList();

    /// <summary>排除代理软件虚拟网卡使用的保留网段，避免公布不可达地址。</summary>
    static bool IsProxy(string ip) => ip.StartsWith("198.18.") || ip.StartsWith("198.19.");
    public static bool ProxyOn() => NetworkInterface.GetAllNetworkInterfaces()
        .Any(n => n.OperationalStatus == OperationalStatus.Up && n.GetIPProperties().UnicastAddresses.Any(a => IsProxy(a.Address.ToString())));

    static bool IsPrivate(string ip)
    {
        var b = IPAddress.Parse(ip).GetAddressBytes();
        return b[0] == 10 || b[0] == 172 && b[1] is >= 16 and < 32 || b[0] == 192 && b[1] == 168 || b[0] == 100 && b[1] is >= 64 and < 128;
    }

    public string LanAddress() => LocalAddresses() is var all && all.Contains(S.LanAddress) ? S.LanAddress : all.FirstOrDefault(IsPrivate) ?? all.FirstOrDefault() ?? "";

    // 只使用手动设置或本机地址，不调用第三方 IP 查询服务。
    public Task<string> PublicAddress() => Task.FromResult(
        IsServerAddress(S.PublicAddress) ? S.PublicAddress : LocalAddresses().FirstOrDefault(a => !IsPrivate(a)) ?? "");

    public static bool IsServerAddress(string? text) => System.Net.IPAddress.TryParse(text, out var ip)
        && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && text!.Split('.').Length == 4 && !ip.Equals(System.Net.IPAddress.Any);
    // ───────────────────────── 开服 ─────────────────────────
    /// <summary>服务端启动到哪一步了，0 到 100。</summary>
    public double Percent { get; private set; }
    public string Step { get; private set; } = "";
    /// <summary>这次要重新整理游戏数据，会慢。</summary>
    public bool Slow { get; private set; }

    public async Task StartServer(Mode mode, CancellationToken cancel)
    {
        if (Interlocked.Exchange(ref _starting, 1) == 1) throw new Trouble("服务器正在启动", "请稍候。");
        try { await StartServerCore(mode, cancel); }
        finally { Volatile.Write(ref _starting, 0); }
    }

    async Task StartServerCore(Mode mode, CancellationToken cancel)
    {
        Percent = 3; Step = "正在准备"; Slow = !P.HasPvfCache;
        if (!File.Exists(P.HostExe)) throw new Trouble("缺少服务器文件", "控制台旁边没有 Server 文件夹，请重新解压。");
        string client = ServerDataDir();
        using (var left = ServerProcess()) if (left != null) throw Leftover(left.Id);
        var owners = ListenerOwners();
        foreach (int port in new[] { ChannelPort, LoginPort, RelayPort })
            if (owners.TryGetValue(port, out int pid)) throw Occupied(port, pid);

        string address = mode switch { Mode.Lan => LanAddress(), Mode.Public => await PublicAddress(), _ => "" };
        if (mode != Mode.Single && !IsServerAddress(address)) throw new Trouble("获取 IP 失败", mode == Mode.Lan ? "请检查网络连接。" : "请手动填写公网 IP 后再启动。");
        cancel.ThrowIfCancellationRequested();
        if (Expanded && !File.Exists(P.Database))
        {
            Step = "正在检查旧存档";
            if (await Task.Run(() => LegacyImport.TryAuto(P), cancel))
                Emit("已复制旧存档，原目录保留。服务端升级前还会自动备份。", LogKind.Ok);
            cancel.ThrowIfCancellationRequested();
        }
        // 也检查控制台打开后才导入的旧档，先通过检查再启动服务端。
        if (P.TestData == null) await Task.Run(() => ServerUpdate.Apply(P), cancel);
        string config = WriteConfig(mode, address);
        if (mode == Mode.Public && Ports.Extra(P.DerivedServers) is { Length: > 0 } extra &&
            !await Ask("部分频道端口已更换", $"默认端口被这台电脑的系统保留或占用。请在云服务器安全组或路由器端口转发中额外放行：\nTCP {extra}", "继续启动"))
            throw new OperationCanceledException();
        cancel.ThrowIfCancellationRequested();

        Directory.CreateDirectory(P.LogDir);
        File.AppendAllText(P.ServerOut, $"===== 控制台启动 {DateTime.Now:yyyy-MM-dd HH:mm:ss} =====\r\n");
        _logOffset = new FileInfo(P.ServerOut).Length;
        ServerHost.Start(P, config, client);
        Emit($"启动服务器（{mode switch { Mode.Lan => "局域网 " + address, Mode.Public => "公网 " + address, _ => "单机" }}）");
        Percent = 5; Step = Slow ? "正在整理游戏数据" : "正在加载游戏数据";

        var clock = Stopwatch.StartNew();
        bool seen = false;
        while (clock.Elapsed < TimeSpan.FromMinutes(10))
        {
            await Task.Delay(300, CancellationToken.None);
            using var p = ServerProcess();
            if (cancel.IsCancellationRequested) { await KillServer(); cancel.ThrowIfCancellationRequested(); }
            if (p != null && !seen)
            {
                Directory.CreateDirectory(P.ConsoleDir);
                File.WriteAllText(P.ServerModePath, JsonSerializer.Serialize(new ServerMode(p.Id, mode, address)));
                seen = true;
            }
            if (p == null && (seen || clock.Elapsed > TimeSpan.FromSeconds(15)))
                throw new Trouble("服务器意外退出", LastServerError(), "重试");
            // 服务端没有分阶段的进度，按平时约二十秒估算；是否就绪只看端口
            Percent = Math.Max(Percent, Math.Min(94, 5 + clock.Elapsed.TotalSeconds * (Slow ? 0.6 : 4)));
            if (p != null && Listening(p.Id, ListenerOwners()))
            {
                Percent = 100; Step = "启动完成";
                Emit($"服务器启动完成，用时 {clock.Elapsed.TotalSeconds:0} 秒。", LogKind.Ok);
                return;
            }
        }
        await KillServer();
        throw new Trouble("启动超时", "服务器 10 分钟内没有启动完成，已停止。请导出诊断包反馈。", "重试");
    }

    JsonObject ReadServerConfig()
    {
        var options = new JsonNodeOptions { PropertyNameCaseInsensitive = true };
        var json = JsonNode.Parse(File.ReadAllText(P.ServerConfig), options,
            new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })!.AsObject();
        // 服务端相对 config 目录解释路径；调试临时档在检查发行目录之后单独派生。
        try
        {
            string dir = (string?)json["dataDirectory"] ?? "../data";
            string file = (string?)json["databaseFile"] ?? Path.GetFileName(P.Database);
            string actual = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir, Path.GetDirectoryName(P.ServerConfig)!));
            if (actual.Equals(Path.GetFullPath(Path.Combine(P.ServerRoot, "data")), StringComparison.OrdinalIgnoreCase)
                && file.Equals(Path.GetFileName(P.Database), StringComparison.OrdinalIgnoreCase))
            {
                json["dataDirectory"] ??= dir;
                json["databaseFile"] ??= file;
                return json;
            }
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or NotSupportedException or PathTooLongException) { }
        throw new Trouble("存档位置不一致", @"控制台只管理 Server\data\dnf115cn.db。请先备份原档，核对 server.json 中的 dataDirectory 和 databaseFile；未自动迁移或改档。");
    }

    /// <summary>从 server.json 派生这次用的配置，原文件不动。</summary>
    string WriteConfig(Mode mode, string address)
    {
        var json = ReadServerConfig();
        using var defaults = typeof(Core).Assembly.GetManifestResourceStream("selfrepair.defaults")
            ?? throw new Trouble("控制台版本不匹配", "缺少自修版默认配置，请使用配套的完整控制台。");
        var template = JsonNode.Parse(defaults)!.AsObject();
        CompleteSelfRepairGame((json["game"] ??= new JsonObject()).AsObject(), template);
        bool open = mode != Mode.Single;
        string bind = open ? "0.0.0.0" : Local, game = open ? "0.0.0.0" : TestAddress ?? "127.0.0.2", advertise = open ? address : game;
        json["bindAddress"] = bind; json["gameBindAddress"] = game; json["advertiseAddress"] = advertise;
        json["httpPort"] = LoginPort; json["channelPort"] = ChannelPort;
        json["gmPublicAccess"] = false; // GM 接口没有鉴权，只留给本机
        if (Expanded)
        {
            json["localEnhancedGm"] = S.LocalEnhancedGm;
        }
        if (json["login"] is not JsonObject login) json["login"] = login = new JsonObject();
        login["autoRegister"] = false; // 输错账号时不要悄悄建一个新号
        var bootstrap = json["game"]!["bootstrap"]!;
        string host = open ? address : bind;
        // 单机时头像和中继同用 HTTP 地址，频道仍公布独立的游戏地址。
        bootstrap["relayAddress"] = host;
        bootstrap["relayPort"] = RelayPort;
        bootstrap["avatarEndpoint"] = $"http://{host}:{LoginPort}/";
        PlanPorts(json, IPAddress.Parse(bind), IPAddress.Parse(game));
        if (P.TestData != null) { json["dataDirectory"] = P.TestData; json["pvfCacheDirectory"] = P.PvfCache; }
        string path = P.DerivedConfig;
        File.WriteAllText(path, json.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        return path;
    }

    internal static void CompleteSelfRepairGame(JsonObject game, JsonObject defaults)
    {
        var template = defaults["game"]!.AsObject();
        if (!game.ContainsKey("frameGapMs")) game["frameGapMs"] = template["frameGapMs"]!.DeepClone();
        var bootstrap = (game["bootstrap"] ??= new JsonObject()).AsObject();
        var source = template["bootstrap"]!.AsObject();
        // 只扩充与旧版发行清单完全一致的活动；空列表和运营者手工调整的列表都保留。
        if (bootstrap["activityEventIds"] is JsonArray { Count: > 0 } events
            && defaults["legacyActivityEventIds"] is JsonArray old && old.Any(v => JsonNode.DeepEquals(v, events))
            && source["activityEventIds"] is JsonArray current)
            foreach (var id in current)
                if (!events.Any(v => JsonNode.DeepEquals(v, id))) events.Add(id?.DeepClone());
        Fill(bootstrap, source);
        static void Fill(JsonObject target, JsonObject source)
        {
            foreach (var (key, value) in source)
                if (!target.TryGetPropertyValue(key, out var existing)) target[key] = value?.DeepClone();
                else if (existing is JsonObject nested && value is JsonObject child) Fill(nested, child);
        }
    }

    string LastServerError()
    {
        PumpLog();
        string last = Log.Where(l => l.Kind == LogKind.Error).Select(l => l.Text).LastOrDefault() ?? "";
        return (last.Length > 160 ? last[..160] : last) is { Length: > 0 } text ? text : "请查看日志，或导出诊断包反馈。";
    }

    Trouble Leftover(int pid) => new("上次的服务器仍在运行", "需要先关闭它才能重新启动，存档不受影响。", "关闭并重新启动", async () =>
    {
        Emit($"关闭残留的服务器（PID {pid}）");
        await KillServer();
        return true;
    });

    /// <summary>端口被占：说清楚是谁，不替用户关。</summary>
    Trouble Occupied(int port, int pid)
    {
        string name = "";
        try { using var p = Process.GetProcessById(pid); name = p.ProcessName; } catch { }
        Emit($"{port} 端口被占用：{name}（PID {pid}）", LogKind.Error);
        return name switch
        {
            "Serve100.Host" => new("100 级服务器正在运行", "100 级和 DOF 115 台改用同样的端口，不能同时开。请先停止 100 级服务器。", "重试"),
            Name => new("另一个 115 服务器正在运行", "请先在打开它的程序里停止，再重试。", "重试"),
            _ => new("端口被占用", $"「{(name.Length > 0 ? name : "PID " + pid)}」占用了 {port} 端口。请关闭后重试。", "重试"),
        };
    }

    /// <summary>正常停：服务端自己收尾后退出。30 秒没停就问要不要强制。</summary>
    public async Task<bool> StopServer()
    {
        using var p = ServerProcess();
        if (p == null) return true;
        if (!ServerHost.RequestStop(P.Root))
        {
            if (!await Ask("这个服务器不是控制台开的", "多半是旧的「服务器管理」窗口开的，建议回到那边停止。在这里只能强制停止，可能丢失最近的进度。", "强制停止")) return false;
            return Force(p);
        }
        Emit("正在停止服务器");
        if (await Task.Run(() => p.WaitForExit(30_000))) { Emit("服务器已停止。", LogKind.Ok); return true; }
        return await Ask("服务器停止超时", "强制停止可能会丢失最近的进度。", "强制停止") && Force(p);
    }

    bool Force(Process p)
    {
        try { p.Kill(); p.WaitForExit(5000); }
        catch (Exception e) when (!p.HasExited) { throw new Trouble("停止失败", e.Message); }
        catch { }
        Emit("服务器已强制停止。", LogKind.Warn);
        return true;
    }

    /// <summary>停掉没启动完或没响应的服务端：先请它自己退，10 秒不退再结束。</summary>
    async Task KillServer()
    {
        using var p = ServerProcess();
        if (p == null) return;
        if (!ServerHost.RequestStop(P.Root) || !await Task.Run(() => p.WaitForExit(10_000))) try { p.Kill(); p.WaitForExit(5000); } catch { }
        Emit("已停止。");
    }

    // ───────────────────────── 进游戏 ─────────────────────────
    public GameRun? Game { get; private set; }
    readonly ConcurrentDictionary<int, string> _accounts = new();
    public string[] ActiveAccounts => _accounts.Values.ToArray();

    /// <summary>不能进游戏时返回原因。</summary>
    public string? LaunchBlock(Status status, string account)
    {
        if (!status.Game) return null;
        if (!S.MultiOpen) return "双开已关闭，请先退出游戏，或在「插件」中打开「允许双开」。";
        return _accounts.Values.Contains(account) ? "该账号已在游戏中，请选择另一个账号。" : null;
    }

    /// <summary>新的一次启动前把进度清零。</summary>
    public void Reset() { Game = null; Percent = 0; Step = "正在准备"; Slow = false; }

    async Task<Status> ReadyForGame(string account, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        var now = await Task.Run(Snap);
        if (LaunchBlock(now, account) is { } reason) throw new Trouble("无法再开窗口", reason);
        if (now.ServerPid != null && !now.Ready) throw Leftover(now.ServerPid.Value);
        if (!now.Ready) { await StartServer(Mode.Single, cancel); now = await Task.Run(Snap); }
        cancel.ThrowIfCancellationRequested();
        if (!now.Ready) throw new Trouble("服务器未就绪", "请稍后重试。", "重试");
        return now;
    }

    internal bool CanCreateFirstSingle(Status now) => now is { Ready: true, Running.Mode: Mode.Single, Game: false }
        && now.ServerPid == now.Running.Pid && S.CanCreateSingle && Accounts.IsEmpty();

    /// <summary>只由单机页的首次「进入游戏」触发，不改变单独开服和联机登录流程。</summary>
    public async Task CreateFirstSingle(CancellationToken cancel)
    {
        var now = await ReadyForGame("", cancel);
        if (!CanCreateFirstSingle(now))
            throw new Trouble("未创建默认账号", "请确认正在使用单机模式。已有存档请在「账号角色」选择账号。");
        Step = "正在创建单机账号";
        var (account, password) = S.PrepareSingle();
        cancel.ThrowIfCancellationRequested();
        await Register(account, password);
        S.SetDefault(account);
        S.Save();
    }

    /// <summary>服务器没开就先开单机服；create 为真时账号不存在就先注册。</summary>
    public async Task Play(string account, string password, bool create, CancellationToken cancel)
    {
        string client = ClientDir() ?? throw new Trouble("游戏位置不可用", "请重试，选择完整的 DOF 115 台改游戏文件夹。", "重试");
        var now = await ReadyForGame(account, cancel);
        Percent = 100; Step = "正在登录";
        if (create && Accounts.Verify(account, password) == null) await Register(account, password);
        var reply = await LoginApi.Login(Local, LoginPort, account, password);
        if (!reply.Ok) throw new Trouble("登录失败", reply.Message ?? "请重试。", "重试");
        cancel.ThrowIfCancellationRequested();
        var run = Game = new GameRun(client, Muted);
        if (await run.Exit.WaitAsync(cancel) != 0) throw new Trouble("游戏启动失败", run.Explain(), "重试");
        _accounts[run.WindowPid] = account;
        Emit("游戏已启动。", LogKind.Ok);
    }

    /// <summary>通过服务端注册，规则由服务端把关。</summary>
    public async Task Register(string account, string password)
    {
        var made = await LoginApi.Register(Local, LoginPort, account, password);
        if (!made.Ok) throw new Trouble("注册失败", made.Message ?? "请重试。", "重试");
    }

    void Muted(string text) => Emit(text, text.Contains("ERROR") || text.Contains("失败") ? LogKind.Error : LogKind.Muted);

    /// <summary>取消进游戏：停掉启动器和刚打开的游戏。</summary>
    public async Task CancelGame() { var run = Game; Game = null; if (run != null) await Task.Run(run.Cancel); }

    // ───────────────────────── 备份、防火墙、登录器 ─────────────────────────
    /// <summary>复制一份存档。服务器开着也能备份：数据库用 SQLite 自己的备份接口，保证是完整的一份。</summary>
    public string Backup()
    {
        string file = CheckedDatabase();
        if (!File.Exists(file)) throw new Trouble("还没有存档", "启动过一次服务器后才有存档。");
        string target = Path.Combine(P.BackupDir, DateTime.Now.ToString("yyyyMMdd_HHmmss_fffffff") + "_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(target);
        {
            string to = Path.Combine(target, Path.GetFileName(file));
            using var from = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Mode = SqliteOpenMode.ReadOnly, Pooling = false, DefaultTimeout = 10 }.ToString());
            using var copy = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = to, Pooling = false }.ToString());
            from.Open(); copy.Open(); from.BackupDatabase(copy);
        }
        Emit("存档已备份到 " + target, LogKind.Ok);
        return target;
    }

    const string FirewallRule = "DOF 115 台改服务器";
    /// <summary>在 Windows 防火墙里只放行服务端这一个程序。</summary>
    public async Task<bool> AllowFirewall()
    {
        await Run("netsh.exe", $"advfirewall firewall delete rule name=\"{FirewallRule}\"", P.Root);
        return await Run("netsh.exe", $"advfirewall firewall add rule name=\"{FirewallRule}\" dir=in action=allow program=\"{P.HostExe}\" enable=yes profile=any", P.Root) == 0;
    }

    /// <summary>生成玩家登录器：一个 exe，只打包公开的服务器信息。返回路径。</summary>
    public string MakeLogin(string folder, string address, byte[]? background, bool gm = false)
    {
        if (!File.Exists(P.LoginTemplate)) throw new Trouble("缺少登录器模板", "请重新编译或重新解压控制台。");
        if (!IsServerAddress(address)) throw new Trouble("服务器 IP 不正确", "请先填写正确的 IP。");
        Directory.CreateDirectory(folder);
        string target = Path.Combine(folder, "DNF115登录器.exe");
        new LoginPack { Server = address, HttpPort = LoginPort, Name = S.ServerName, Subtitle = S.Subtitle, Notices = S.Notices, Background = background, Gm = gm }.Build(P.LoginTemplate, target);
        Emit("登录器已生成：" + target, LogKind.Ok);
        return target;
    }

    // ───────────────────────── 服务端日志 ─────────────────────────
    long _logOffset = -1;

    /// <summary>读服务端输出新增的行：[时间] 级别 来源 内容。</summary>
    public void PumpLog()
    {
        if (!File.Exists(P.ServerOut)) return;
        if (_logOffset < 0) _logOffset = new FileInfo(P.ServerOut).Length; // 打开控制台时不回放旧日志
        foreach (var line in ReadNew(P.ServerOut, ref _logOffset))
        {
            var m = Regex.Match(line, @"^\[[\d:.]+\]\s+(\w+)\s+(.*)$");
            string level = m.Success ? m.Groups[1].Value : "", text = m.Success ? m.Groups[2].Value : line;
            if (text.Contains(" 目录 server=")) continue; // 一千多行频道目录
            Emit(Regex.Replace(text, @"\s{2,}", "  "), level.StartsWith("ERR") || line.Contains("Exception") || line.StartsWith("配置错误") ? LogKind.Error : level.StartsWith("WARN") ? LogKind.Warn : LogKind.Server);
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
