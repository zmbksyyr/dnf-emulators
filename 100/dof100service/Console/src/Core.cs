using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Text.Json.Nodes;

namespace DnfConsole;

internal enum LogKind { Info, Ok, Warn, Error, Server, Muted }

/// <summary>界面每秒刷新一次用的状态。</summary>
internal sealed record Status(int? ServerPid, bool Ready, bool Starting, int DnfCount, string? GmUrl, string? ClientDir, bool? RunningAccountMode);

/// <summary>控制台启动服务端时记下的方式（服务端进程自己看不出是不是开了账号登录）。</summary>
internal sealed record ServerMode(int Pid, bool AccountMode);

/// <summary>Core 需要问用户的地方（确认框、选客户端文件夹），由主窗口实现。</summary>
internal interface IPrompt
{
    bool Confirm(string text);
    /// <summary>弹出选文件夹对话框，取消返回 null。</summary>
    string? PickFolder(string title);
}

/// <summary>
/// 服务端（Server\Serve100.Host.exe）启停、日志，进游戏，打开网页 GM。
/// 每一步都先检查前提，缺什么问什么（客户端文件夹、服务端没开等），不让用户自己记顺序。
/// </summary>
internal sealed class Core(AppPaths paths, Settings settings)
{
    public const int ChannelPort = 7001, GamePort = 10019, LoginPort = 7000;
    /// <summary>精简启动器校验的固定客户端 DNF.exe 大小（WeGame 37.9.13.0）。</summary>
    const long PinnedDnfSize = 98_052_624;

    public AppPaths P { get; } = paths;
    public Settings S { get; } = settings;
    public IPrompt Ui { get; set; } = null!;
    public ConcurrentQueue<(string Text, LogKind Kind)> Pending { get; } = new();
    public AccountStore Accounts => new(P.AccountsDb);

    public void Emit(string s, LogKind k) => Pending.Enqueue((s, k));
    bool Ok(string s) { Emit(s, LogKind.Ok); return true; }
    bool Fail(string s) { Emit(s, LogKind.Error); return false; }

    // ───────────────────────── 状态 ─────────────────────────
    public Status Snap()
    {
        var p = ServerProcess();
        var owners = ListenerOwners();
        bool ready = p != null && owners.TryGetValue(ChannelPort, out var a) && a == p.Id && owners.TryGetValue(GamePort, out var b) && b == p.Id;
        return new Status(p?.Id, ready, Volatile.Read(ref _startingServer) == 1, Process.GetProcessesByName("DNF").Length,
            p == null ? null : LiveGmUrl(p, owners), ClientDir(), p == null ? null : RunningMode(p.Id));
    }

    bool? RunningMode(int pid)
    {
        try
        {
            if (!File.Exists(P.ServerModePath)) return null;
            var m = JsonSerializer.Deserialize<ServerMode>(File.ReadAllText(P.ServerModePath));
            return m != null && m.Pid == pid ? m.AccountMode : null;
        }
        catch { return null; }
    }

    /// <summary>只认本成品 Server 目录下的 Serve100.Host.exe，别的服务端（成品服等）不碰。</summary>
    public Process? ServerProcess()
    {
        foreach (var p in Process.GetProcessesByName("Serve100.Host"))
        {
            try
            {
                if (string.Equals(p.MainModule?.FileName, P.HostExe, StringComparison.OrdinalIgnoreCase)) return p;
            }
            catch { }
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

    // ───────────────────────── 客户端文件夹 ─────────────────────────
    /// <summary>在用户选的文件夹里找 DNF.exe（本层或往下 3 层），找到返回 DNF.exe 所在目录。</summary>
    public static string? FindDnf(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return null;
        if (File.Exists(Path.Combine(folder, "DNF.exe"))) return folder;
        try
        {
            return Directory.EnumerateFiles(folder, "DNF.exe", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3, IgnoreInaccessible = true })
                .Select(Path.GetDirectoryName).FirstOrDefault();
        }
        catch { return null; }
    }

    public string? ClientDir() => FindDnf(S.ClientFolder);

    /// <summary>需要客户端时调用：还没设或已失效就弹框让用户选，直到找到 DNF.exe 或用户取消。</summary>
    public string? EnsureClient(string why)
    {
        if (ClientDir() is { } ok) return ok;
        string title = $"{why}需要游戏客户端，请选择客户端所在的文件夹（会自动在里面找 DNF.exe）";
        while (Ui.PickFolder(title) is { } picked)
        {
            if (FindDnf(picked) is { } dir)
            {
                S.ClientFolder = picked; S.Save();
                Emit($"客户端：{dir}", LogKind.Ok);
                return dir;
            }
            title = $"“{picked}”里没找到 DNF.exe，请重新选择客户端文件夹";
        }
        Emit("没有选择客户端文件夹。", LogKind.Warn);
        return null;
    }

    // ───────────────────────── 服务端 ─────────────────────────
    int _startingServer, _launchingGame;

    /// <summary>需要服务端时调用：没开就问是否现在启动。</summary>
    public async Task<bool> EnsureServer(string why)
    {
        var snap = Snap();
        if (snap.Ready) return true;
        if (snap.Starting) { Emit("服务端正在启动，稍等。", LogKind.Info); return false; }
        if (snap.ServerPid != null) { Emit("服务端还在启动中，稍等再试。", LogKind.Info); return false; }
        if (!Ui.Confirm($"服务端还没启动，{why}需要先启动服务端。\n\n现在启动吗？")) return false;
        return await StartServer(allowAutoGame: false);
    }

    public async Task<bool> StartServer(bool allowAutoGame = true)
    {
        if (Interlocked.Exchange(ref _startingServer, 1) == 1) { Emit("服务端正在启动中，进度见日志。", LogKind.Info); return false; }
        bool ok;
        _earlyGame = null;
        try { ok = await StartServerCore(EarlyGameClient(allowAutoGame)); } finally { Volatile.Write(ref _startingServer, 0); }
        if (_earlyGame is { } early)
        {
            _earlyGame = null;
            if (!ok) Emit("游戏已提前拉起，但服务端没有就绪，会连不上：先点“停止游戏进程”，处理好服务端再进。", LogKind.Warn);
            await early;
        }
        else if (ok && allowAutoGame && S.AutoLaunchGame)
        {
            Emit("已勾选“启动后自动进游戏”。", LogKind.Info);
            await LaunchGame();
        }
        return ok;
    }

    // 客户端从拉起到第一次连频道约 15 秒，不必干等服务端就绪；服务端确定很快就好时提前拉起，两边同时加载。
    // 解析缓存是冷的（资源包刚换）或服务端这次明显偏慢时不提前，免得客户端先连、连不上。
    static readonly TimeSpan EarlyGameServerLimit = TimeSpan.FromSeconds(6);
    Task<bool>? _earlyGame;
    volatile bool _serverCacheWarm, _serverNearReady;

    /// <summary>能提前拉起时返回客户端目录：勾选了自动进游戏、本机 local 方式、客户端已设好且没有游戏在跑。</summary>
    string? EarlyGameClient(bool allowAutoGame) =>
        allowAutoGame && S.AutoLaunchGame && !S.AccountMode && !S.OpenServer && !GameRunning() ? ClientDir() : null;

    static bool GameRunning()
    {
        var list = Process.GetProcessesByName("DNF");
        foreach (var p in list) p.Dispose();
        return list.Length > 0;
    }

    async Task<bool> LaunchGameEarly(string client)
    {
        try { return await RunLauncher(client, null, null); }
        catch (Exception e) { return Fail("提前拉起游戏失败：" + e.Message); }
        finally { Volatile.Write(ref _launchingGame, 0); }
    }

    async Task<bool> StartServerCore(string? earlyGameClient)
    {
        if (ServerProcess() is { } running) { Emit($"服务端已经在运行 (PID {running.Id})。", LogKind.Info); return true; }
        if (!File.Exists(P.HostExe)) return Fail($"找不到服务端程序 {P.HostExe}。请在仓库里运行 BUILD.bat 重新生成。");
        if (!EnsurePvf()) return false;
        var owners = ListenerOwners();
        bool open = S.OpenServer, accountMode = S.AccountMode || open;
        if (open && !S.AccountMode)
            return Fail("开服模式要用账号登录：先在“账号”页注册一个账号并设为默认，再启动。");
        if (open && !IsServerAddress(S.PublicAddress))
            return Fail("开服模式还没填服务器 IP：到“公网”页填写局域网或公网 IPv4。");
        foreach (var port in accountMode ? new[] { ChannelPort, GamePort, LoginPort } : new[] { ChannelPort, GamePort })
            if (owners.TryGetValue(port, out var pid))
                return Fail($"端口 {port} 被 {ProcessName(pid) ?? "PID " + pid} 占用（多半是另一个服务端），先关掉它。");

        // 本机模式：只绑回环；开服模式监听全部网卡，账号要先注册，不会在登录时自动建号。默认账号不是 local 时开账号登录（登录端口 7000 也只在本机），进游戏时控制台自动登录换令牌。
        // 客户端目录有就顺带告诉服务端（用来核对 Script.pvf），没有也能开。
        var env = new Dictionary<string, string>
        {
            ["SERVE100_NEXT_Server__RemoteAccess"] = open ? "true" : "false",
            ["SERVE100_NEXT_Server__Address"] = open ? "0.0.0.0" : "127.0.0.1",
            ["SERVE100_NEXT_Server__AdvertisedAddress"] = open ? S.PublicAddress : "127.0.0.1",
            ["SERVE100_NEXT_Server__HttpPort"] = accountMode ? LoginPort.ToString() : "0",
            ["SERVE100_NEXT_Server__AutoRegister"] = "false",
        };
        if (open)
        {
            // 每个玩家要占频道、游戏、队伍中继三条连接，默认的 16 条只够五个人。
            env["SERVE100_NEXT_Server__MaximumConnections"] = "64";
            // 服主自己的游戏也从服务器 IP 连进来，有白名单时要带上它。
            var allowed = AllowedList(S.AllowedAddresses);
            if (allowed.Length > 0) allowed = [.. allowed, S.PublicAddress];
            for (int i = 0; i < allowed.Length; i++) env[$"SERVE100_NEXT_Server__AllowedRemoteAddresses__{i}"] = allowed[i];
        }
        if (ClientDir() is { } client) env["SERVE100_NEXT_Gameplay__ClientDirectory"] = client;

        Directory.CreateDirectory(P.LogDir);
        File.AppendAllText(P.ServerOut, $"\r\n===== 控制台启动 {DateTime.Now:yyyy-MM-dd HH:mm:ss} =====\r\n");
        _logOffset = new FileInfo(P.ServerOut).Length;
        _readySeen = false; _serverCacheWarm = false; _serverNearReady = false; _hiddenWarnings = 0;

        // cmd 自己把输出重定向到文件：关掉控制台后服务端继续跑。
        var psi = new ProcessStartInfo("cmd.exe", $"/c \"\"{P.HostExe}\" --root \"{P.ServerRoot}\" --gm-web >> \"{P.ServerOut}\" 2>&1\"")
        { WorkingDirectory = P.ServerRoot, UseShellExecute = false, CreateNoWindow = true };
        foreach (var (k, v) in env) psi.Environment[k] = v;
        using (Process.Start(psi)) { }
        Emit(open ? $"启动服务端（开服模式，服务器 IP {S.PublicAddress}{(S.AllowedAddresses.Length == 0 ? "，不限制来源" : "，只允许 " + S.AllowedAddresses)}）……"
            : accountMode ? $"启动服务端（账号登录方式，默认账号 {S.DefaultAccount}）……" : "启动服务端……", LogKind.Info);

        var sw = Stopwatch.StartNew();
        bool modeWritten = false;
        TimeSpan? warmAt = null;
        while (sw.Elapsed < TimeSpan.FromMinutes(5))
        {
            await Task.Delay(500);
            var p = ServerProcess();
            if (p != null && !modeWritten)
            {
                Directory.CreateDirectory(P.ConsoleDir);
                File.WriteAllText(P.ServerModePath, JsonSerializer.Serialize(new ServerMode(p.Id, accountMode)));
                modeWritten = true;
            }
            if (sw.Elapsed > TimeSpan.FromSeconds(10) && p == null) return Fail("服务端进程退出了，看上面的日志。");
            if (_serverCacheWarm) warmAt ??= sw.Elapsed;
            if (earlyGameClient != null && p != null && warmAt is { } at && (at <= EarlyGameServerLimit || _serverNearReady)
                && Interlocked.Exchange(ref _launchingGame, 1) == 0)
            {
                Emit("已勾选“启动后自动进游戏”，服务端加载的同时先拉起游戏。", LogKind.Info);
                _earlyGame = LaunchGameEarly(earlyGameClient);
                earlyGameClient = null;
            }
            var o = ListenerOwners();
            if (p != null && _readySeen && o.TryGetValue(ChannelPort, out var a) && a == p.Id && o.ContainsKey(GamePort))
                return Ok($"服务端就绪（{sw.Elapsed.TotalSeconds:0} 秒）。");
        }
        return Fail("等服务端就绪超时（5 分钟），看日志里卡在哪一步。");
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

    /// <summary>服务端要用和客户端一模一样的 Script.pvf；成品里没有时从客户端复制一份。</summary>
    bool EnsurePvf()
    {
        if (File.Exists(P.Pvf)) return true;
        var client = EnsureClient("服务端缺少 Script.pvf，要从客户端复制，");
        if (client == null) return Fail("服务端缺少 Script.pvf，没法启动。");
        var source = Path.Combine(client, "Script.pvf");
        if (!File.Exists(source)) return Fail($"客户端里也没有 Script.pvf：{source}");
        Emit("从客户端复制 Script.pvf 到服务端（约 300MB）……", LogKind.Info);
        Directory.CreateDirectory(Path.GetDirectoryName(P.Pvf)!);
        File.Copy(source, P.Pvf + ".tmp", true);
        File.Move(P.Pvf + ".tmp", P.Pvf, true);
        return Ok("Script.pvf 已复制。");
    }

    public async Task<bool> StopServer()
    {
        var p = ServerProcess();
        if (p == null) { Emit("服务端没在运行。", LogKind.Info); return true; }
        Emit($"请求停止服务端 (PID {p.Id})，会先保存存档……", LogKind.Info);
        await RunAsync(P.HostExe, $"--request-stop --root \"{P.ServerRoot}\"", P.ServerRoot);
        if (await Task.Run(() => p.WaitForExit(30_000))) return Ok("服务端已停止。");
        if (!Ui.Confirm("服务端 30 秒还没停下来，强制结束吗？\n（强制结束可能丢失最后一点存档）")) return Fail("服务端没停。");
        try { p.Kill(true); p.WaitForExit(5000); } catch (Exception e) { return Fail("强制结束失败：" + e.Message); }
        return Ok("已强制结束服务端。");
    }

    public async Task<bool> RestartServer()
    {
        if (ServerProcess() != null && !await StopServer()) return false;
        return await StartServer(allowAutoGame: false);
    }

    // ───────────────────────── 游戏 ─────────────────────────
    public bool StopGame()
    {
        var list = Process.GetProcessesByName("DNF");
        if (list.Length == 0) { Emit("没有正在运行的游戏。", LogKind.Info); return true; }
        if (!Ui.Confirm($"结束 {list.Length} 个游戏进程（DNF.exe）吗？没保存的进度会丢。")) return false;
        int killed = 0;
        foreach (var p in list)
        {
            try { p.Kill(true); p.WaitForExit(5000); killed++; }
            catch (Exception e) { Emit($"结束 PID {p.Id} 失败：{e.Message}", LogKind.Error); }
            finally { p.Dispose(); }
        }
        return Ok($"已结束 {killed} 个游戏进程。");
    }

    /// <summary>进游戏：要客户端、要服务端就绪，缺哪个问哪个。用 local 账号（本机单机）。</summary>
    public async Task<bool> LaunchGame()
    {
        if (Interlocked.Exchange(ref _launchingGame, 1) == 1) { Emit("游戏正在启动中，进度见日志。", LogKind.Info); return false; }
        try
        {
            var client = EnsureClient("进游戏");
            if (client == null) return false;
            if (!await EnsureServer("进游戏")) return false;
            if (!await EnsureServerMode()) return false;
            string? ticket = null;
            if (S.AccountMode && (ticket = await Login("127.0.0.1", S.DefaultAccount, S.DefaultPassword)) == null) return false;
            return await RunLauncher(client, ticket, null);
        }
        finally { Volatile.Write(ref _launchingGame, 0); }
    }

    // 启动器只能把频道入口指向本机 127.0.0.2，远程服务器靠这里转发；玩的时候控制台不能关。
    DnfLogin.ChannelGateway? _gateway;
    public bool Forwarding => _gateway != null && Process.GetProcessesByName("DNF").Length > 0;

    /// <summary>连接别人开的服务器：只要客户端，不用启动本机服务端。</summary>
    public async Task<bool> JoinServer()
    {
        if (!IsServerAddress(S.JoinAddress)) return Fail("先填对方服务器的 IPv4 地址。");
        if (Interlocked.Exchange(ref _launchingGame, 1) == 1) { Emit("游戏正在启动中，进度见日志。", LogKind.Info); return false; }
        try
        {
            var client = EnsureClient("进游戏");
            if (client == null) return false;
            var ticket = await Login(S.JoinAddress, S.JoinAccount, S.JoinPassword);
            if (ticket == null) return false;
            _gateway?.Dispose(); _gateway = null;
            _gateway = new DnfLogin.ChannelGateway(S.JoinAddress, ChannelPort, s => Emit(s, LogKind.Muted));
            if (!await RunLauncher(client, ticket, _gateway.LocalPort)) return false;
            Emit("玩的时候不要关控制台：回选角、切频道要靠它转发。", LogKind.Warn);
            return true;
        }
        finally { Volatile.Write(ref _launchingGame, 0); }
    }

    async Task<bool> RunLauncher(string client, string? ticket, int? channelPort)
    {
        long size = new FileInfo(Path.Combine(client, "DNF.exe")).Length;
        if (size != PinnedDnfSize) Emit($"DNF.exe 大小 {size:N0}，不是 37.9.13.0（{PinnedDnfSize:N0}），可能进不去。", LogKind.Warn);
        int running = Process.GetProcessesByName("DNF").Length;
        if (running > 0) return Fail($"已有 {running} 个游戏在运行，先点“停止游戏进程”。");

        Emit("启动游戏……", LogKind.Info);
        var psi = new ProcessStartInfo(Environment.ProcessPath!)
        {
            WorkingDirectory = P.Root, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        psi.ArgumentList.Add("--launcher"); psi.ArgumentList.Add(client);
        if (ticket != null) { psi.ArgumentList.Add("--ticket"); psi.ArgumentList.Add(ticket); }
        if (channelPort is { } port) { psi.ArgumentList.Add("--channel-port"); psi.ArgumentList.Add(port.ToString()); }
        using var launcher = new Process { StartInfo = psi };
        launcher.OutputDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) EmitLauncherLine(e.Data); };
        launcher.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) Emit("启动器错误：" + e.Data.Trim(), LogKind.Error); };
        try { launcher.Start(); launcher.BeginOutputReadLine(); launcher.BeginErrorReadLine(); }
        catch (Exception error) { return Fail("启动器没能运行：" + error.Message); }
        await launcher.WaitForExitAsync();
        if (launcher.ExitCode == 0) return Ok("游戏已启动。");
        return Fail($"启动器失败 (exit {launcher.ExitCode})，详见 {Path.Combine(P.ConsoleDir, "minilauncher.log")}");
    }

    /// <summary>默认账号要求的服务端方式（local / 账号登录）和正在跑的不一样时，问一下再重启。</summary>
    async Task<bool> EnsureServerMode()
    {
        var p = ServerProcess();
        bool? running = p == null ? null : RunningMode(p.Id);
        if (running == S.AccountMode) return true;
        string want = S.AccountMode ? $"账号登录方式（默认账号 {S.DefaultAccount}）" : "本机 local 方式";
        if (!Ui.Confirm($"默认账号需要服务端以{want}运行，现在的服务端不是。\n\n重启服务端吗？（会先保存存档）")) return false;
        return await RestartServer();
    }

    /// <summary>登录服务端，换进游戏用的令牌。</summary>
    async Task<string?> Login(string host, string account, string password)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            var body = new StringContent(JsonSerializer.Serialize(new { account, password }), Encoding.UTF8, "application/json");
            using var response = await http.PostAsync($"http://{host}:{LoginPort}/api/login", body);
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var root = doc.RootElement;
            if (root.TryGetProperty("ok", out var ok) && ok.GetBoolean() && root.TryGetProperty("ticket", out var t))
            {
                Emit($"已用账号 {account} 登录。", LogKind.Ok);
                return t.GetString();
            }
            Fail($"账号 {account} 登录失败：" + (root.TryGetProperty("message", out var m) ? m.GetString() : $"HTTP {(int)response.StatusCode}") + "。到“账号”页重新设为默认（会重新输密码）。");
        }
        catch (Exception e) { Fail($"连不上 {host} 的登录服务（端口 {LoginPort}）：" + e.Message); }
        return null;
    }

    void EmitLauncherLine(string line)
    {
        string text = line.Length > 13 && line[2] == ':' && line[5] == ':' && line[8] == '.' && line[12] == ' ' ? line[13..] : line;
        LogKind kind =
            text.Contains("ERROR", StringComparison.OrdinalIgnoreCase) || text.Contains("FAILED", StringComparison.OrdinalIgnoreCase) ? LogKind.Error
            : text.Contains("SUCCESS", StringComparison.OrdinalIgnoreCase) || text.Contains("Native-notify applied", StringComparison.OrdinalIgnoreCase)
              || text.Contains("TCLS patch installed", StringComparison.OrdinalIgnoreCase) || text.Contains("Loopback channel selection enabled", StringComparison.OrdinalIgnoreCase) ? LogKind.Ok
            : LogKind.Muted;
        Emit("启动器: " + text, kind);
    }

    // ───────────────────────── GM ─────────────────────────
    /// <summary>网页 GM 由服务端提供；用系统默认浏览器单独打开，不占控制台。</summary>
    public async Task OpenGm()
    {
        if (!await EnsureServer("打开 GM 工具")) return;
        string? url = null;
        for (int i = 0; i < 20 && url == null; i++)
        {
            var p = ServerProcess();
            if (p != null) url = LiveGmUrl(p, ListenerOwners());
            if (url == null) await Task.Delay(500);
        }
        if (url == null) { Fail("网页 GM 没有就绪，看日志里有没有 GmWeb 开头的警告。"); return; }
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); Emit("已在浏览器打开 GM：" + url, LogKind.Ok); }
        catch (Exception e) { Fail("打开浏览器失败：" + e.Message + "，可手动访问 " + url); }
    }

    // ───────────────────────── 日志 ─────────────────────────
    long _logOffset = -1;
    int _hiddenWarnings;
    volatile bool _readySeen;

    /// <summary>读服务端输出文件新增的行，过滤成人能看的日志。</summary>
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
            if (msg.StartsWith("StartupResourceOpen") && Regex.IsMatch(msg, @"\bPreparedEntries=[1-9]")) _serverCacheWarm = true;
            else if (msg.StartsWith("StartupPhase Phase=Commerce ")) _serverNearReady = true;
            if (msg.StartsWith("FoundationReady"))
            {
                _readySeen = true;
                Emit(msg, LogKind.Ok);
                if (_hiddenWarnings > 0) Emit($"（启动时隐藏了 {_hiddenWarnings} 条 PVF 数据缺口警告，完整内容见 Server\\runtime\\logs\\console-server.out）", LogKind.Muted);
                _hiddenWarnings = 0;
            }
            else if (level is "Error" or "Critical" || msg.Contains("Exception")) Emit(msg, LogKind.Error);
            else if (level == "Warning")
            {
                if (msg.Contains("Gap ") || msg.StartsWith("Local") || msg.StartsWith("OptionalFeature")) _hiddenWarnings++;
                else Emit(msg, LogKind.Warn);
            }
            else if (msg.StartsWith("StartupPhase Phase=") || msg.StartsWith("ServerRunStarting")) Emit(msg, LogKind.Muted);
            else if (level == "Information" && !msg.StartsWith("ResourceReady") && !msg.StartsWith("LocalTownResourceReady") && !msg.StartsWith("ResourcePinRelaxed"))
                Emit(msg, LogKind.Server);
        }
    }

    // ───────────────────────── 工具 ─────────────────────────
    static string? ProcessName(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return p.ProcessName + ".exe"; } catch { return null; }
    }

    async Task<int> RunAsync(string file, string args, string cwd)
    {
        var psi = new ProcessStartInfo(file, args) { WorkingDirectory = cwd, UseShellExecute = false, CreateNoWindow = true };
        using var p = Process.Start(psi)!;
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
                result.TryAdd(port, pid);
            }
        }
        finally { Marshal.FreeHGlobal(buf); }
        return result;
    }
}
