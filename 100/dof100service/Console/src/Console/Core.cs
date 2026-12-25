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
internal sealed record Status(int? ServerPid, bool Ready, bool Starting, bool Game, string? GmUrl, ServerMode? Running);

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
        return new Status(p?.Id, p != null && Listening(p.Id, owners), Volatile.Read(ref _starting) == 1, GameRun.Running(),
            p == null ? null : LiveGmUrl(p, owners), p == null ? null : Running(p.Id));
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
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttp ||
                uri.Host is not ("127.0.0.1" or "localhost") || uri.UserInfo.Length != 0 || uri.PathAndQuery != "/" || uri.Fragment.Length != 0) return null;
            return owners.TryGetValue(uri.Port, out var pid) && pid == server.Id ? uri.AbsoluteUri : null;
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
    volatile bool _readySeen, _cacheWarm, _nearReady;

    // 每个阶段结束时大概走完多少（按实际启动日志里的累计耗时定）
    static readonly (string Phase, double Percent, string Step)[] Phases =
    [
        ("ServiceConstruction", 20, "正在打开存档"), ("LocalEntryStorage", 22, "正在加载地图和副本"), ("CharactersTownsQuestsArcade", 26, "正在加载地图和副本"),
        ("WisdomEquipment", 28, "正在加载地图和副本"), ("DungeonDefinitions", 41, "正在加载装备和道具"), ("DungeonDrops", 58, "正在加载装备和道具"),
        ("ChallengeCardRewards", 62, "正在加载装备和道具"), ("Commerce", 64, "正在加载商城和邮件"), ("GiftBoxesAndContracts", 72, "正在加载商城和邮件"),
        ("GiftDependencies", 80, "正在加载商城和邮件"), ("SpecialRewards", 83, "正在加载商城和邮件"), ("ItemPricesAndLottery", 92, "正在加载商城和邮件"),
        ("QualityAndMail", 95, "马上就好"), ("CacheFlush", 98, "马上就好"),
    ];

    public async Task StartServer(Mode mode, bool accountMode, CancellationToken cancel, Action? canLaunchEarly = null)
    {
        if (Interlocked.Exchange(ref _starting, 1) == 1) throw new Trouble("服务器正在启动", "请稍候。");
        try { await StartServerCore(mode, accountMode || mode != Mode.Single, cancel, canLaunchEarly); }
        finally { Volatile.Write(ref _starting, 0); }
    }

    async Task StartServerCore(Mode mode, bool accountMode, CancellationToken cancel, Action? canLaunchEarly)
    {
        Percent = 3; Step = "正在准备"; Slow = !File.Exists(P.PreparedCache);
        if (!File.Exists(P.HostExe)) throw new Trouble("缺少服务器文件", "控制台目录下没有 Server 文件夹，请重新解压。");
        using (var left = ServerProcess()) if (left != null) throw Leftover(left.Id);
        var owners = ListenerOwners();
        foreach (int port in accountMode ? [ChannelPort, GamePort, LoginPort] : new[] { ChannelPort, GamePort })
            if (owners.TryGetValue(port, out int pid)) throw Occupied(port, pid);
        await EnsurePvf(cancel);

        string address = mode switch { Mode.Lan => LanAddress(), Mode.Public => await PublicAddress(), _ => TestAddress ?? "127.0.0.1" };
        if (!IsServerAddress(address)) throw new Trouble("获取 IP 失败", mode == Mode.Lan ? "请检查网络连接。" : "请手动填写公网 IP 后再启动。");
        bool open = mode != Mode.Single;
        // 单机只绑本机；联机监听全部网卡，账号要先注册，登录时不会自动建号。
        var env = new Dictionary<string, string>
        {
            ["Server__RemoteAccess"] = open ? "true" : "false", ["Server__Address"] = open ? "0.0.0.0" : "127.0.0.1", ["Server__AdvertisedAddress"] = address,
            ["Server__HttpPort"] = accountMode ? LoginPort.ToString() : "0", ["Server__AutoRegister"] = "false",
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

        Directory.CreateDirectory(P.LogDir);
        File.AppendAllText(P.ServerOut, $"\r\n===== 控制台启动 {DateTime.Now:yyyy-MM-dd HH:mm:ss} =====\r\n");
        _logOffset = new FileInfo(P.ServerOut).Length;
        _readySeen = _cacheWarm = _nearReady = false; _hiddenWarnings = 0;
        // cmd 自己把输出重定向到文件：关掉控制台后服务端继续跑。
        var psi = new ProcessStartInfo("cmd.exe", $"/c \"\"{P.HostExe}\" --root \"{P.ServerRoot}\" --gm-web >> \"{P.ServerOut}\" 2>&1\"")
        { WorkingDirectory = P.ServerRoot, UseShellExecute = false, CreateNoWindow = true };
        foreach (var (k, v) in env) psi.Environment["SERVE100_NEXT_" + k] = v;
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
                File.WriteAllText(P.ServerModePath, JsonSerializer.Serialize(new ServerMode(p.Id, accountMode, mode, address)));
                written = true;
            }
            if (p == null && clock.Elapsed > TimeSpan.FromSeconds(10))
                throw new Trouble("服务器意外退出", "请查看日志，或导出诊断包反馈。", "重试");
            // 客户端从打开到第一次连服务器约 15 秒，服务端确定很快就好时先打开游戏，两边一起加载。
            if (_cacheWarm) warmAt ??= clock.Elapsed;
            // 缓存已热：服务端只是把解析缓存读进来，游戏走到“第一次连服”约 31 秒，足够覆盖剩下的启动时间。
            // 原来卡 6 秒，冷盘读数变成 8 秒时就不触发，白白多等 10 多秒。
            if (canLaunchEarly != null && p != null && warmAt is { } at && (at <= TimeSpan.FromSeconds(12) || _nearReady)) { canLaunchEarly(); canLaunchEarly = null; }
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

    /// <summary>服务端要用和客户端一模一样的 Script.pvf；没有就从客户端复制。</summary>
    async Task EnsurePvf(CancellationToken cancel)
    {
        if (File.Exists(P.Pvf)) return;
        string source = Path.Combine(ClientDir() ?? throw new Trouble("未设置游戏位置", "请在「设置」里选择游戏文件夹。"), "Script.pvf");
        if (!File.Exists(source)) throw new Trouble("游戏文件不全", "游戏文件夹里缺少 Script.pvf，请使用完整的 100 级客户端。");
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
    /// <summary>新的一次启动前把进度清零。</summary>
    public void Reset() { Game = null; Percent = 0; Step = "正在准备"; Slow = false; }

    /// <summary>单机页的“进入游戏”：服务器没开就开，方式不对就问一下再换，然后登录、打开游戏，等到游戏窗口出来。</summary>
    public async Task Play(string account, string password, CancellationToken cancel)
    {
        string client = ClientDir() ?? throw new Trouble("未设置游戏位置", "请在「设置」里选择游戏文件夹。");
        if (GameRun.Running() && !S.MultiOpen) throw new Trouble("游戏已在运行", "需要先关闭当前游戏，或到「设置」打开「允许多开」后再进。", "关闭并重新进入", async () => { await Task.Run(GameRun.KillGame); return true; });
        if (S.TrueWidescreen && !GameRun.Running())
        {
            try
            {
                TrueWidescreen.Enable(client);
                Emit("真16:9宽屏：已写入 1067×600 窗口和 true_widescreen 开关，本次进入游戏生效。");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                throw new Trouble("开启宽屏失败", "未能写入 DNF 的 16:9 设置：" + error.Message);
            }
        }
        bool local = account == AccountStore.LocalAccount;
        if (!local && !Accounts.Verify(account, password)) throw new Trouble("账号或密码错误", "请返回单机页重新输入。");

        var now = await Task.Run(Snap);
        if (now.ServerPid != null && !now.Ready) throw Leftover(now.ServerPid.Value);
        if (now.Ready && now.Running?.AccountMode != !local)
        {
            bool open = now.Running is { Mode: not Mode.Single };
            if (!await Ask("需要重启服务器", open ? "local 账号只能在单机模式使用，切换后在线玩家会掉线。" : "切换账号类型需要重启服务器，约十几秒。", "重启并进入")) throw new OperationCanceledException();
            if (!await StopServer()) throw new OperationCanceledException();
            now = now with { Ready = false };
        }
        string? preissued = null;
        if (!now.Ready)
        {
            if (local)
                await StartServer(Mode.Single, false, cancel, () => Game = new GameRun(client, null, null, Muted, S.MultiOpen, S.FilterTpHelper));
            else
            {
                // 账号模式也一样边开服边加载客户端：先把这张 10 分钟有效的票据写进服务端启动目录，
                // 服务端启动时收下；等服务端就绪再走 /api/login 会白白晚一整个服务端启动时间。
                preissued = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
                string ticketPath = Path.Combine(P.RuntimeDir, "login-preissue.txt");
                try
                {
                    Directory.CreateDirectory(P.RuntimeDir);
                    File.WriteAllText(ticketPath, account + "\n" + preissued + "\n");
                    await StartServer(Mode.Single, true, cancel, () => Game = new GameRun(client, preissued, null, Muted, S.MultiOpen, S.FilterTpHelper));
                }
                finally
                {
                    try { if (File.Exists(ticketPath) && File.ReadAllText(ticketPath).Contains(preissued)) File.Delete(ticketPath); } catch { }
                }
            }
        }
        Percent = 100; Step = "正在登录";
        cancel.ThrowIfCancellationRequested();
        if (Game == null)
        {
            string? ticket = null;
            if (!local)
            {
                if (preissued != null) ticket = preissued;
                else
                {
                    var reply = await LoginApi.Login(TestAddress ?? "127.0.0.1", LoginPort, account, password);
                    if (!reply.Ok) throw new Trouble("登录失败", reply.Message ?? "请重试。", "重试");
                    ticket = reply.Ticket;
                }
            }
            cancel.ThrowIfCancellationRequested();
            Game = new GameRun(client, ticket, null, Muted, S.MultiOpen, S.FilterTpHelper);
        }
        var run = Game;
        var window = run.WaitWindow();
        await Task.WhenAny(window, Task.Delay(Timeout.Infinite, cancel));
        cancel.ThrowIfCancellationRequested();
        if (!await window && !GameRun.Running()) throw new Trouble("游戏启动失败", run.Explain(), "重试");
        Emit("游戏已打开。", LogKind.Ok);
    }
    void Muted(string text) => Emit(text, text.Contains("ERROR") || text.Contains("错误") ? LogKind.Error : LogKind.Muted);

    /// <summary>取消进游戏：停掉启动器和刚打开的游戏。</summary>
    public async Task CancelGame() { var run = Game; Game = null; if (run != null) await Task.Run(run.Cancel); }

    // ───────────────────────── GM、备份、索引、防火墙 ─────────────────────────
    public bool CanOpenGmWorkspace(Status state) => state.ServerPid == null && !state.Starting &&
        File.Exists(P.GmWorkspace) && File.Exists(P.CharactersDb);

    void StartGmWorkspace(string mode)
    {
        using var process = Process.Start(new ProcessStartInfo(P.GmWorkspace, mode)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(P.GmWorkspace)!
        });
    }

    public async Task OpenGm()
    {
        var state = await Task.Run(Snap);
        if (CanOpenGmWorkspace(state))
        {
            StartGmWorkspace("--open-workspace");
            return;
        }
        for (int i = 0; i < 20 && state.GmUrl == null; i++)
        {
            await Task.Delay(500);
            state = await Task.Run(Snap);
        }
        if (state.GmUrl is not { } url) throw new Trouble("网页 GM 不可用", "请重启服务器后再试。");
        if (File.Exists(P.GmWorkspace))
        {
            try { StartGmWorkspace("--workspace"); }
            catch (System.ComponentModel.Win32Exception e) { Emit("存档副本暂不可用：" + e.Message, LogKind.Warn); }
        }
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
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

    /// <summary>把服务器地址、名字、公告和底图写进登录器，返回做好的 exe。</summary>
    public string MakeLogin(Mode mode, string address, byte[]? background)
    {
        if (!File.Exists(P.LoginTemplate)) throw new Trouble("缺少登录器模板", "请重新解压控制台。");
        string folder = Path.Combine(P.LoginOutput, mode == Mode.Lan ? "局域网" : "公网");
        Directory.CreateDirectory(folder);
        string target = Path.Combine(folder, "DNF100登录器.exe");
        new LoginPack
        {
            MadeAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds(), Server = address, HttpPort = LoginPort, Name = S.ServerName, Subtitle = S.Subtitle,
            Notices = S.Notices, StrictUpdate = mode == Mode.Public, Background = background,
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
