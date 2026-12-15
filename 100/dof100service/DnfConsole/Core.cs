using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DnfConsole;

internal enum LogKind { Info, Ok, Warn, Error, Server, Muted }

/// <summary>快照：给界面显示用。</summary>
internal sealed record Snapshot(
    int? ServerPid, bool ChannelListening, bool GameListening,
    string? ChannelOwner, string? GameOwner, int DnfCount, string? ClientDir, DateTime? BuildTime, string? GmUrl);

/// <summary>
/// 只管我们自己的 S9A1 服务端（dotnet Serve100.Host.dll）。
/// 绝不碰成品服 DNF100CN.Server.exe：停止只针对命令行里有 Serve100.Host.dll 的 dotnet 进程。
/// </summary>
internal sealed class Core
{
    public const int ChannelPort = 7001, GamePort = 10019;
    public Settings S { get; }
    public string Repo { get; }
    /// <summary>所有要显示的日志先进队列，由界面定时器批量取出。
    /// 不能每行 BeginInvoke：服务端启动时每秒上千行，会把界面线程淹没（旧版启动服务端时界面卡死的原因）。</summary>
    public ConcurrentQueue<(string Text, LogKind Kind)> Pending { get; } = new();

    public Core(Settings s, string repo) { S = s; Repo = repo; }

    public string HostDll => Path.Combine(S.ServerRoot, "artifacts", "bin", "Serve100.Host", "release", "Serve100.Host.dll");
    public string ServerOut => Path.Combine(S.ServerRoot, "runtime", "logs", "console-server.out");
    public string LogDir => Path.Combine(S.ServerRoot, "runtime", "logs");

    void Emit(string s, LogKind k) => Pending.Enqueue((s, k));

    // ───────────────────────── 状态 ─────────────────────────
    public Snapshot Snap()
    {
        var p = ServerProcess();
        var owners = ListenerOwners();
        string? Owner(int port) => owners.TryGetValue(port, out var pid) ? ProcessName(pid) : null;
        return new Snapshot(p?.Id, owners.ContainsKey(ChannelPort), owners.ContainsKey(GamePort),
            Owner(ChannelPort), Owner(GamePort), Process.GetProcessesByName("DNF").Length, ClientDir(),
            File.Exists(HostDll) ? File.GetLastWriteTime(HostDll) : null, LiveGmUrl(p, owners));
    }

    /// <summary>网页 GM 的网址：gm-web.json 里的端口必须正被我方服务器进程监听，
    /// 否则是上次异常退出留下的旧文件，不显示。</summary>
    string? LiveGmUrl(Process? server, Dictionary<int, int> owners)
    {
        if (server is null) return null;
        var url = GmWebUrl();
        if (url is null || !Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;
        return owners.TryGetValue(uri.Port, out var pid) && pid == server.Id ? url : null;
    }

    static string? ProcessName(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return p.ProcessName + ".exe"; } catch { return null; }
    }

    // ───────────────────────── 服务器 ─────────────────────────
    readonly Dictionary<int, string> _cmdCache = new();

    /// <summary>正在运行的我方服务端：dotnet 进程，命令行里有 Serve100.Host.dll。</summary>
    public Process? ServerProcess()
    {
        var dotnets = Process.GetProcessesByName("dotnet");
        if (dotnets.Any(d => !_cmdCache.ContainsKey(d.Id))) RefreshCommandLines();
        return dotnets.FirstOrDefault(d => _cmdCache.TryGetValue(d.Id, out var c) && c.Contains("Serve100.Host.dll", StringComparison.OrdinalIgnoreCase));
    }

    void RefreshCommandLines()
    {
        var psi = new ProcessStartInfo("powershell.exe",
            "-NoProfile -Command \"[Console]::OutputEncoding=[Text.Encoding]::UTF8; Get-CimInstance Win32_Process -Filter \\\"Name='dotnet.exe'\\\" | ForEach-Object { \\\"$($_.ProcessId)`t$($_.CommandLine)\\\" }\"")
        { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8 };
        using var p = Process.Start(psi)!;
        var text = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        _cmdCache.Clear();
        foreach (var line in text.Split('\n'))
        {
            var tab = line.IndexOf('\t');
            if (tab > 0 && int.TryParse(line[..tab], out var id)) _cmdCache[id] = line[(tab + 1)..].Trim();
        }
    }

    // 日志跟踪：一直从 console-server.out 读新行，过滤后发给界面
    long _logOffset = -1;
    int _hiddenWarnings;
    volatile bool _readySeen;

    public void PumpLog()
    {
        if (!File.Exists(ServerOut)) return;
        if (_logOffset < 0) _logOffset = new FileInfo(ServerOut).Length; // 打开界面时不回放旧日志
        foreach (var line in ReadNew(ServerOut, ref _logOffset))
        {
            var (level, msg) = ParseLogLine(line);
            // 每个网络帧一条 FrameOutcome，只显示协议被拒（会导致断线、客户端退出）和错误级别的。
            if (msg.StartsWith("FrameOutcome"))
            {
                if (msg.Contains(" RejectedProtocol ") || level is "Error" or "Critical") Emit(FrameSummary(line, msg), LogKind.Error);
                continue;
            }
            if (msg.StartsWith("LocalTownResourceReady") || msg.StartsWith("ResourcePinRelaxed")) continue;
            if (msg.StartsWith("FoundationReady"))
            {
                _readySeen = true;
                Emit(msg, LogKind.Ok);
                if (_hiddenWarnings > 0) Emit($"（启动时隐藏了 {_hiddenWarnings} 条 PVF 数据缺口警告，完整内容见 console-server.out）", LogKind.Muted);
                _hiddenWarnings = 0;
            }
            else if (level is "Error" or "Critical" || msg.Contains("Exception")) Emit(msg, LogKind.Error);
            else if (level == "Warning")
            {
                // TownRoutingGap / CommerceMerchantGap 等启动时上千条，不刷屏
                if (msg.Contains("Gap ") || msg.StartsWith("Local") || msg.StartsWith("OptionalFeature")) _hiddenWarnings++;
                else Emit(msg, LogKind.Warn);
            }
            else if (msg.StartsWith("StartupPhase Phase=") || msg.StartsWith("ServerRunStarting")) Emit(msg, LogKind.Muted);
            else if (level == "Information" && !msg.StartsWith("ResourceReady")) Emit(msg, LogKind.Server);
        }
    }

    // 后台操作的防重入：界面不锁按钮，重复点击由这里拦下。
    int _startingServer, _launchingGame;
    public volatile bool Building;

    public async Task<bool> StartServer()
    {
        if (Building) return Fail("正在编译，编译完再启动服务器。");
        if (Interlocked.Exchange(ref _startingServer, 1) == 1) { Emit("服务器正在启动中，进度见日志。", LogKind.Info); return false; }
        try { return await StartServerCore(); } finally { Volatile.Write(ref _startingServer, 0); }
    }

    async Task<bool> StartServerCore()
    {
        if (ServerProcess() is { } running) { Emit($"服务器已经在运行 (PID {running.Id})。", LogKind.Info); return true; }
        var owners = ListenerOwners();
        foreach (var port in new[] { ChannelPort, GamePort })
            if (owners.TryGetValue(port, out var pid))
                return Fail($"端口 {port} 被 {ProcessName(pid) ?? "PID " + pid} 占用（多半是成品服），先关掉它再启动我们的服务器。");
        if (!File.Exists(HostDll))
        {
            Emit("服务端还没编译，先编译……", LogKind.Warn);
            if (!await Build()) return false;
        }

        Directory.CreateDirectory(LogDir);
        File.AppendAllText(ServerOut, $"\r\n===== 界面启动 {DateTime.Now:yyyy-MM-dd HH:mm:ss} =====\r\n");
        _logOffset = new FileInfo(ServerOut).Length;
        _readySeen = false; _hiddenWarnings = 0;

        // cmd 重定向到文件：关掉界面后服务器继续跑。UseShellExecute=true 不继承本进程句柄。
        Process.Start(new ProcessStartInfo("cmd.exe",
            $"/c \"dotnet \"{HostDll}\" --root \"{S.ServerRoot}\" --gm-web >> \"{ServerOut}\" 2>&1\"")
        { WorkingDirectory = S.ServerRoot, UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden });
        Emit("启动服务器……", LogKind.Info);

        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < TimeSpan.FromMinutes(3))
        {
            await Task.Delay(500);
            if (sw.Elapsed > TimeSpan.FromSeconds(8) && ServerProcess() == null) return Fail("服务器进程退出了，看上面的日志。");
            var o = ListenerOwners();
            if (_readySeen && o.ContainsKey(ChannelPort) && o.ContainsKey(GamePort))
                return Ok($"服务器就绪（{sw.Elapsed.TotalSeconds:0} 秒）");
        }
        return Fail("等服务器就绪超时。");
    }

    public async Task<bool> StopServer(Func<string, bool> confirm)
    {
        var p = ServerProcess();
        if (p == null) { Emit("我们的服务器没在运行（成品服不归这里管）。", LogKind.Info); return true; }
        Emit($"请求停止服务器 (PID {p.Id})……", LogKind.Info);
        await RunAsync("dotnet", $"\"{HostDll}\" --request-stop --root \"{S.ServerRoot}\"", S.ServerRoot, echo: false);
        if (await Task.Run(() => p.WaitForExit(30_000))) return Ok("服务器已停止。");
        if (!confirm("服务器 30 秒还没停下，强制结束吗？")) return Fail("服务器没停。");
        try { p.Kill(true); p.WaitForExit(5000); } catch (Exception e) { return Fail("强制结束失败：" + e.Message); }
        return Ok("已强制结束。");
    }

    public string? GmWebUrl()
    {
        try
        {
            var path = Path.Combine(S.ServerRoot, "runtime", "gm-web.json");
            if (!File.Exists(path)) return null;
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            return document.RootElement.TryGetProperty("url", out var url) ? url.GetString() : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public async Task<bool> Build(Func<string, bool>? confirm = null)
    {
        Building = true;
        try { return await BuildCore(confirm); } finally { Building = false; }
    }

    async Task<bool> BuildCore(Func<string, bool>? confirm)
    {
        if (ServerProcess() != null)
        {
            Emit("编译前要先停服（dll 被占用）。", LogKind.Warn);
            if (!await StopServer(confirm ?? (_ => false))) return false;
        }
        Emit("编译服务端（Release），大约 1~3 分钟……", LogKind.Info);
        var script = Path.Combine(S.ServerRoot, "BUILD.ps1");
        int code = await RunAsync("powershell.exe", $"-NoProfile -ExecutionPolicy Bypass -File \"{script}\" -Root \"{S.ServerRoot}\"", S.ServerRoot, echo: true);
        return code == 0 ? Ok("编译成功。") : Fail($"编译失败 (exit {code})。");
    }

    // ───────────────────────── 游戏 ─────────────────────────
    public string? ClientDir()
    {
        if (string.IsNullOrWhiteSpace(S.ClientDir) || !Directory.Exists(S.ClientDir)) return null;
        if (File.Exists(Path.Combine(S.ClientDir, "DNF.exe"))) return S.ClientDir;
        return Directory.EnumerateFiles(S.ClientDir, "DNF.exe", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2 })
            .Select(Path.GetDirectoryName).FirstOrDefault();
    }

    public async Task<bool> StartGame()
    {
        if (Building) return Fail("正在编译，编译完再启动游戏。");
        if (Interlocked.Exchange(ref _launchingGame, 1) == 1) { Emit("游戏正在启动中，进度见日志。", LogKind.Info); return false; }
        try { return await StartGameCore(); } finally { Volatile.Write(ref _launchingGame, 0); }
    }

    async Task<bool> StartGameCore()
    {
        var client = ClientDir();
        if (client == null) return Fail($"找不到 DNF.exe：{S.ClientDir}（在下面“路径设置”里改客户端目录）");
        if (ServerProcess() == null) return Fail("我们的服务器没在运行，先点“启动服务器”。");
        if (!ListenerOwners().ContainsKey(ChannelPort)) return Fail($"服务器还没监听 {ChannelPort}，等它就绪再启动游戏。");

        long size = new FileInfo(Path.Combine(client, "DNF.exe")).Length;
        if (size != 98_052_624) Emit($"DNF.exe 大小 {size:N0}，不是 37.9.13.0（98,052,624），可能进不去。", LogKind.Warn);

        int running = Process.GetProcessesByName("DNF").Length;
        if (running > 0) return Fail($"已有 {running} 个 DNF.exe 在运行，请先关闭旧客户端再启动游戏。");

        Emit("启动游戏（内置 TCLS / 回环频道 / native-notify 补丁）……", LogKind.Info);
        var assembly = typeof(Program).Assembly.Location;
        var launcherDir = Path.GetDirectoryName(assembly) ?? Repo;
        var start = new ProcessStartInfo("dotnet", $"\"{assembly}\" --launcher \"{client}\"")
        {
            WorkingDirectory = launcherDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        using var launcher = new Process { StartInfo = start };
        launcher.OutputDataReceived += (_, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.Data)) EmitLauncherLine(e.Data);
        };
        launcher.ErrorDataReceived += (_, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.Data)) Emit("启动器错误：" + e.Data.Trim(), LogKind.Error);
        };
        try
        {
            launcher.Start();
            launcher.BeginOutputReadLine();
            launcher.BeginErrorReadLine();
        }
        catch (Exception error)
        {
            return Fail("启动精简启动器失败：" + error.Message);
        }

        await launcher.WaitForExitAsync();
        if (launcher.ExitCode == 0)
            return Ok("游戏已启动，TCLS / 回环频道 / native-notify 补丁安装完成。");

        var logPath = Path.Combine(launcherDir, "minilauncher.log");
        return Fail($"精简启动器失败 (exit {launcher.ExitCode})，详见 {logPath}");
    }

    void EmitLauncherLine(string line)
    {
        // 启动器每行自带 HH:mm:ss.fff；控制台会再加自己的时间戳，这里把启动器时间戳去掉。
        string text = line.Length > 13 && line[2] == ':' && line[5] == ':' && line[8] == '.' && line[12] == ' '
            ? line[13..]
            : line;
        LogKind kind =
            text.Contains("ERROR", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("FAILED", StringComparison.OrdinalIgnoreCase)
                ? LogKind.Error
                : text.Contains("SUCCESS", StringComparison.OrdinalIgnoreCase) ||
                  text.Contains("Native-notify applied", StringComparison.OrdinalIgnoreCase) ||
                  text.Contains("TCLS patch installed", StringComparison.OrdinalIgnoreCase) ||
                  text.Contains("Loopback channel selection enabled", StringComparison.OrdinalIgnoreCase)
                    ? LogKind.Ok
                    : text.Contains("WARNING", StringComparison.OrdinalIgnoreCase) ||
                      text.StartsWith("Waiting", StringComparison.OrdinalIgnoreCase) ||
                      text.StartsWith("Still waiting", StringComparison.OrdinalIgnoreCase) ||
                      text.StartsWith("Native-notify:", StringComparison.OrdinalIgnoreCase)
                        ? LogKind.Muted
                        : LogKind.Info;
        Emit("启动器: " + text, kind);
    }

    // ───────────────────────── 工具 ─────────────────────────
    async Task<int> RunAsync(string file, string args, string cwd, bool echo)
    {
        var enc = Encoding.GetEncoding(936); // dotnet/powershell 中文输出是 GBK
        var psi = new ProcessStartInfo(file, args)
        {
            WorkingDirectory = cwd, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = enc, StandardErrorEncoding = enc,
        };
        using var p = new Process { StartInfo = psi };
        p.OutputDataReceived += (_, e) => { if (echo && !string.IsNullOrWhiteSpace(e.Data)) Emit(e.Data.Trim(), e.Data.Contains("error", StringComparison.OrdinalIgnoreCase) ? LogKind.Error : LogKind.Muted); };
        p.ErrorDataReceived += (_, e) => { if (echo && !string.IsNullOrWhiteSpace(e.Data)) Emit(e.Data.Trim(), LogKind.Error); };
        p.Start();
        p.BeginOutputReadLine(); p.BeginErrorReadLine();
        await p.WaitForExitAsync();
        return p.ExitCode;
    }

    static IEnumerable<string> ReadNew(string path, ref long offset)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (fs.Length < offset) offset = 0; // 文件被截断
        if (fs.Length == offset) return [];
        fs.Seek(offset, SeekOrigin.Begin);
        var buf = new byte[Math.Min(fs.Length - offset, 8 << 20)];
        int n = fs.Read(buf, 0, buf.Length);
        int lastNl = Array.LastIndexOf(buf, (byte)'\n', n - 1);
        if (lastNl < 0) return [];
        offset += lastNl + 1;
        return Encoding.UTF8.GetString(buf, 0, lastNl + 1).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r'));
    }

    /// <summary>FrameOutcome 摘要：方向/op/结果/原因，不带巨大的 Scopes。</summary>
    static string FrameSummary(string line, string msg)
    {
        try
        {
            var st = JsonNode.Parse(line)?["State"];
            if (st != null)
                return $"协议被拒 {st["Class"]}/{st["Opcode"]} {st["Outcome"]}：{st["Detail"]}（这类错误会断线，客户端随之退出）";
        }
        catch { }
        return msg.Length > 300 ? msg[..300] : msg;
    }

    /// <summary>服务端 stdout 一行一个 JSON（LogLevel/Message）；非 JSON 行原样返回。</summary>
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

    bool Ok(string s) { Emit("✔ " + s, LogKind.Ok); return true; }
    bool Fail(string s) { Emit("✘ " + s, LogKind.Error); return false; }

    // ── 端口 → 监听进程（GetExtendedTcpTable，IPv4 LISTEN）──
    [DllImport("iphlpapi.dll", SetLastError = true)]
    static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool order, int af, int tableClass, uint reserved);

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
                var row = buf + 4 + i * 24; // MIB_TCPROW_OWNER_PID: state, localAddr, localPort, remoteAddr, remotePort, pid
                int port = IPAddress.NetworkToHostOrder((short)Marshal.ReadInt16(row + 8)) & 0xFFFF;
                int pid = Marshal.ReadInt32(row + 20);
                result.TryAdd(port, pid); // 所有监听端口：频道/游戏端口之外，网页 GM 的随机端口也要查
            }
        }
        finally { Marshal.FreeHGlobal(buf); }
        return result;
    }
}
