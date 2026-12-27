using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

internal static partial class MiniLauncherHost
{
    private const string DefaultClientDirectory = "";
    private const string DnfExpectedSha256 = "F8AAF5D94DEA0D2AFB33CDD48530683EDB156585042D2B1FC83393584432BE60";
    private const string DnfBaseExpectedSha256 = "925794A3AD50535C022FE7EF5789E5B1031EB83A960781260AAE90785F9957C0";
    private const string TenProxyExpectedSha256 = "8E6C978EE255996FCBBE235EDFD502DEB5BAF3D5210A3130AEF98BA3D66E0FA3";

    // The finished client's own launch ticket (read from the running DNF process).
    private const string DefaultTicket = "1fde6505ab691d443a5a4fc7bd9b275a";
    // 外网登录：频道入口仍是本机回环（登录器开的 7001 转发口），会话串换成 HTTP 登录发的令牌。
    private static string _channelHost = "127.0.0.2";
    private static int _channelPort = 7001;
    private static string _ticket = DefaultTicket;
    private static bool _remote;
    private static string TicketArguments =>
        $"99?{_channelHost}?{_channelPort}?0?{_ticket}?01?1?0?0?0?0?1?9n2b1c8r3w7y?0?0?19847";
    private const string EnvironmentName = "AMIOKWSDOLN16HCHF9YWS530KM5D78QA";
    private const string EnvironmentValue = "06B07E94";
    private const int GamePort = 10019;
    private const int NativeConnectionTimeoutSeconds = 120;

    // One 16 KiB executable block, matching the finished ClientHost layout.
    private const int BlockSize = 0x4000;
    private const int SetterRva = 0x12C3D0; // std::wstring-like field setter used by the finished TCLS stubs.
    private const int StartupTimeoutSeconds = 240;
    private const int PageExecuteReadWrite = 0x40;
    private const int PageExecuteRead = 0x20;
    private const uint MemCommitReserve = 0x3000;
    private const uint MemRelease = 0x8000;

    private sealed record Site(int Rva, int StubOffset, string Pre8Hex, string Post8Hex);

    private static readonly Site[] Sites =
    [
        new(0x2FB6E15, 0x000, "08488D5530488BCF", "440FB6F04C8D45B8"),
        new(0x2FB6E2A, 0x200, "BA02000000488BCF", "4422F0488D559048"),
        new(0x2FB6E39, 0x400, "F0488D5590488BCF", "4422F0488D542468"),
        new(0x2FB6E49, 0x600, "488D542468488BCF", "4422F0488B9EF800"),
        new(0x2FB6FD5, 0x800, "488D542440488BCF", "4422F0488B8EF800"),
    ];

    private static readonly byte[] SetterProbe = FromHex(
        "48895C240848896C2410488974241848897C2420");

    // The finished ClientHost also turns the loopback-channel rejection branch into NOPs.
    private const int LoopbackRva = 0x364736F;
    private static readonly byte[] LoopbackOriginal = FromHex("0F85EB010000");
    private static readonly byte[] LoopbackPatched = FromHex("909090909090");
    private static readonly byte[] LoopbackPre = FromHex("4C8965E8BA10000000E8D771CC0284DB");
    private static readonly byte[] LoopbackPost = FromHex("488B06488BCEFF50");

    // ───────── TP 助手过滤（从旧 ClientTools 启动器移植） ─────────
    // 在 DNF 进程的 kernelbase!CreateProcessW 入口装 20 字节 indirect jump，转到下面这段过滤代码：
    // 参数是 TPHelper.exe / TP3Helper.exe / TPHelper.Installer.exe 时返回失败（Win32 2），
    // 其余请求原样转回被覆盖的 20 字节序言 + CreateProcessW+@20 继续。只改本进程内存，
    // 不删客户端 TP 文件、不杀已经由别的程序启动的 TP 助手。Windows 11 24H2 的序言固定如下。
    private static readonly byte[] ProcessPrologue = FromHex("4C8BDC4883EC68498363F000488B8424B8000000");
    private const string HelperHookHex =
        "5356574889CEE83200000085C075144889D6E82600000085C075085F5E5BE9F6000000FF054101000041BA680000006541" +
        "C702020000005F5E5B31C0C34885F60F84D000000031FF81FF008000000F83C200000066833E000F84B800000031DB4C" +
        "8D15D40000000FB7045E83C820450FB61C1A4439D8750DFFC383FB0D72E8B801000000C331DB4C8D15BA0000000FB704" +
        "5E83C820450FB61C1A4439D8750DFFC383FB0C72E8B801000000C385FF741D0FB746FE83F85C741483F82F740F83F822" +
        "740A83F820740583F809753E31DB4C8D157E0000000FB7045E83C820450FB61C1A4439D87524FFC383FB1672E80FB704" +
        "5E85C0740F83F822740A83F820740583F8097506B801000000C34883C602FFC7E932FFFFFF31C0C34C8BDC4883EC6849" +
        "8363F000488B8424B8000000FF2500000000777777777777777774703368656C7065722E657865747068656C7065722E" +
        "657865747068656C7065722E696E7374616C6C65722E65786500000000";

    // ───────── 多开：脱壳 DNF.exe（37.9.13.0，F8AAF5…）的两道单实例闸门 ─────────
    // WinMain 开头：
    //   0x145028D74 call FindWindowW(窗口类 "地下城与勇士", 0)；找到同名窗口就 SetForegroundWindow 后 return 0。
    //   0x144FBF6A7 call CreateMutexW(0, 1, "dbefeuate_ccen_khxfor_lcar_blr")；GetLastError()==183 时返回 0。
    // 只改新进程的内核映像：第一处 74(je) → EB(jmp)，第二处把 jz 整条 6 字节 NOP 掉，
    // 两个分支就都走“没找到旧窗口 / 新建互斥体成功”的路径。原文件、旧游戏进程都不动。
    private const int MultiWindowGateRva = 0x5028D7A;
    private static readonly byte[] MultiWindowGateOriginal = FromHex("4885C07410");
    private static readonly byte[] MultiWindowGatePatched = FromHex("4885C0EB10");
    private const int MultiMutexGateRva = 0x4FBF6B6;
    private static readonly byte[] MultiMutexGateOriginal = FromHex("3DB70000000F84B1000000");
    private static readonly byte[] MultiMutexGatePatched = FromHex("3DB7000000909090909090");

    // TCLS stubs from S9A1 ClientTools/Launcher/Stubs.cs, with the FetchTail length
    // adjusted to 4 characters to match the finished ClientHost's observed code.
    private const string LoginStubHex =
        "5356574883EC204889D34C89C74C89CE4889D948BA222222222222222249C7C00900000048B81111111111111111FFD04889F948BA333333333333333349C7C00400000048B81111111111111111FFD04889F148BA444444444444444449C7C00200000048B81111111111111111FFD0B8010000004883C4205F5E5BC3";
    private const string TextStubHex =
        "4883EC284C89C148BA222222222222222249C7C00100000048B81111111111111111FFD0B8010000004883C428C3";
    private const string CryptoStubHex =
        "4883EC284889D148BA222222222222222249C7C02000000048B81111111111111111FFD0B8010000004883C428C3";
    private const string FetchTailStubHex =
        "4883EC284889D148BA222222222222222249C7C00400000048B81111111111111111FFD0B8010000004883C428C3";
    private const string TailStubHex =
        "4883EC284889D148BA222222222222222249C7C00C00000048B81111111111111111FFD0B8010000004883C428C3";

    private static string _logPath = "";
    /// <summary>日志目录；控制台设为成品里的 Console\，为空时用程序目录。</summary>
    internal static string? LogDirectory { get; set; }
    private static Action<string>? _output;

    internal static int Run(string[] args, Action<string>? output = null)
    {
        _output = output;
        try { Console.OutputEncoding = new UTF8Encoding(false); } catch { }

        string clientDirectory = DefaultClientDirectory;
        bool skipNativeNotify = false;
        bool allowMulti = false;
        bool filterTpHelper = true;
        bool enhance = false;
        string[]? plugins = null;
        bool clientSet = false;
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "-h":
                case "--help":
                    PrintHelp();
                    return 0;
                case "--client":
                    if (++i >= args.Length)
                    {
                        Console.Error.WriteLine("Missing value for --client.");
                        return 1;
                    }
                    if (clientSet)
                    {
                        Console.Error.WriteLine("Client directory was specified more than once.");
                        return 1;
                    }
                    clientDirectory = args[i];
                    clientSet = true;
                    break;
                case "--skip-native-notify":
                    skipNativeNotify = true;
                    break;
                case "--multi":
                    allowMulti = true;
                    break;
                case "--enhance":
                    enhance = true;
                    break;
                case "--plugins":
                    if (++i >= args.Length) { Console.Error.WriteLine("Missing --plugins value."); return 1; }
                    plugins = args[i].Split(',');
                    break;
                case "--no-tp-helper-filter":
                    filterTpHelper = false;
                    break;
                case "--channel-port":
                    if (++i >= args.Length || !int.TryParse(args[i], out _channelPort) || _channelPort is < 1000 or > 9999)
                    {
                        // TCLS 登录桩写死端口串长度 4（见 LoginStubHex 的 mov r8,4），只能用 4 位端口。
                        Console.Error.WriteLine("Invalid --channel-port (must be 4 digits).");
                        return 1;
                    }
                    break;
                case "--ticket":
                    if (++i >= args.Length || args[i].Length != 32 || !args[i].All(Uri.IsHexDigit))
                    {
                        Console.Error.WriteLine("Invalid --ticket (32 hex characters).");
                        return 1;
                    }
                    _ticket = args[i].ToLowerInvariant();
                    _remote = true;
                    break;
                default:
                    if (args[i].StartsWith("-"))
                    {
                        Console.Error.WriteLine("Unknown option: " + args[i]);
                        return 1;
                    }
                    if (clientSet)
                    {
                        Console.Error.WriteLine("Unexpected argument: " + args[i]);
                        return 1;
                    }
                    clientDirectory = args[i];
                    clientSet = true;
                    break;
            }
        }

        try { clientDirectory = Path.GetFullPath(clientDirectory); }
        catch (Exception error)
        {
            Console.Error.WriteLine("Invalid client directory: " + error.Message);
            return 1;
        }

        _logPath = Path.Combine(LogDirectory ?? AppContext.BaseDirectory, "minilauncher.log");
        try { File.WriteAllText(_logPath, ""); } catch { }
        Log("DNF100 minimal launcher");
        Log("Client directory: " + clientDirectory);

        if (!IsAdministrator())
        {
            Log("ERROR: administrator privileges are required. Run the provided bat file.");
            return 1;
        }

        string dnfPath = Path.Combine(clientDirectory, "DNF.exe");
        if (!File.Exists(dnfPath))
        {
            Log("ERROR: DNF.exe was not found: " + dnfPath);
            return 1;
        }

        if (!VerifyPinnedFiles(clientDirectory))
        {
            Log("ERROR: this launcher only supports the pinned WeGame build.");
            return 1;
        }

        // --multi: leave already-running clients alone and patch only the new process tree.
        var preexisting = new HashSet<int>();
        foreach (Process process in Process.GetProcessesByName("DNF"))
        {
            using (process)
            {
                string? image = GetImagePath(process.Id);
                if (!PathEquals(image, dnfPath)) continue;
                if (!allowMulti)
                {
                    Log($"ERROR: DNF is already running (PID {process.Id}). Close it first, or pass --multi.");
                    return 2;
                }
                preexisting.Add(process.Id);
            }
        }
        if (preexisting.Count > 0)
            Log("Multi-instance: ignoring running DNF PIDs " + string.Join(",", preexisting));

        if (!skipNativeNotify)
            Log("Native-notify: built-in payload will be applied after the game connects to port " + GamePort + ".");
        if (!filterTpHelper)
            Log("TP helper filter is disabled by console setting (ACE/TenProtect itself is unaffected).");

        if (_remote) Log($"Remote login: channel gateway {_channelHost}:{_channelPort}, game ports from the server's advertised address.");
        else CheckServerListener();

        if (preexisting.Count == 0)
        {
            try { NpkIndexCache.Prepare(clientDirectory, Log); }
            catch (Exception error)
            {
                Log("ERROR: 资源索引检查失败。" + error.Message);
                return 1;
            }
        }

        // ACE 启动阶段会校验本地文件；确实要新起游戏时才恢复原版，连接后再写兼容字节，退出后还原。
        SetAcePbcFileState(dnfPath, AcePbcOriginal, "restore");

        var start = new ProcessStartInfo(dnfPath, TicketArguments)
        {
            UseShellExecute = false,
            WorkingDirectory = clientDirectory,
        };
        start.Environment[EnvironmentName] = EnvironmentValue;

        Process? launched;
        try { launched = Process.Start(start); }
        catch (Exception error)
        {
            Log("ERROR: could not start DNF.exe: " + error.Message);
            return 3;
        }
        if (launched is null)
        {
            Log("ERROR: Process.Start returned no process.");
            return 3;
        }

        int launchedPid = launched.Id;
        launched.Dispose();
        Log($"Started DNF bootstrap PID {launchedPid}");

        var targets = new Dictionary<int, TargetState>();
        var clock = Stopwatch.StartNew();
        TimeSpan lastAlive = TimeSpan.Zero;
        TimeSpan lastProgress = TimeSpan.Zero;
        string? windowTitle = null;
        int windowPid = 0;

        while (clock.Elapsed < TimeSpan.FromSeconds(StartupTimeoutSeconds))
        {
            bool sawTarget = false;
            string? currentTitle = null;
            int currentWindowPid = 0;

            foreach (Process process in Process.GetProcessesByName("DNF"))
            {
                using (process)
                {
                    int pid = process.Id;
                    if (preexisting.Contains(pid)) continue;
                    string? image = GetImagePath(pid);
                    if (!PathEquals(image, dnfPath)) continue;

                    sawTarget = true;
                    if (!targets.TryGetValue(pid, out TargetState? state))
                    {
                        if (allowMulti && pid != launchedPid) Log($"New DNF process PID {pid}");
                        state = new TargetState();
                        targets[pid] = state;
                    }

                    if (allowMulti && !state.MultiOpenPatched)
                    {
                        if (TryPatchMultiOpen(pid, dnfPath, state, out string multiReason))
                        {
                            state.MultiError = null;
                            Log($"Multi-instance: client single-instance gates bypassed in PID {pid} (window check skipped, existing mutex allowed)");
                        }
                        else if (state.MultiError != multiReason)
                        {
                            state.MultiError = multiReason;
                            Log($"Waiting for multi-instance gates in PID {pid}: {multiReason}");
                        }
                    }

                    if (!state.TclsPatched)
                    {
                        if (TryPatchTcls(pid, dnfPath, out string reason))
                        {
                            state.TclsPatched = true;
                            state.TclsError = null;
                            Log($"TCLS patch installed in PID {pid}");
                        }
                        else if (state.TclsError != reason)
                        {
                            state.TclsError = reason;
                            Log($"Waiting to patch TCLS in PID {pid}: {reason}");
                        }
                    }

                    if (!state.LoopbackPatched)
                    {
                        if (TryPatchLoopback(pid, dnfPath, out string reason))
                        {
                            state.LoopbackPatched = true;
                            state.LoopbackError = null;
                            Log($"Loopback channel selection enabled in PID {pid}");
                        }
                        else if (state.LoopbackError != reason)
                        {
                            state.LoopbackError = reason;
                            Log($"Waiting to patch loopback channel check in PID {pid}: {reason}");
                        }
                    }

                    if (filterTpHelper && !state.HelperDone)
                    {
                        if (TryInstallHelperFilter(pid, dnfPath, out string helperReason, out bool unsupported))
                        {
                            state.HelperDone = true;
                            state.HelperError = null;
                            Log($"TP helper filter installed in PID {pid} (TPHelper.exe / TP3Helper.exe / TPHelper.Installer.exe blocked)");
                        }
                        else if (state.HelperError != helperReason)
                        {
                            state.HelperError = helperReason;
                            state.HelperDone = unsupported;
                            Log(unsupported ? $"TP helper filter skipped in PID {pid}: {helperReason}"
                                : $"Waiting to install TP helper filter in PID {pid}: {helperReason}");
                        }
                    }

                    if (state.TclsPatched && state.LoopbackPatched)
                    {
                        try { process.Refresh(); } catch { }
                        if (process.MainWindowHandle != IntPtr.Zero)
                        {
                            currentTitle = process.MainWindowTitle;
                            currentWindowPid = pid;
                        }
                    }
                }
            }

            if (currentTitle is not null)
            {
                windowTitle = currentTitle;
                windowPid = currentWindowPid;
                break;
            }

            if (sawTarget) lastAlive = clock.Elapsed;
            else if (clock.Elapsed > TimeSpan.FromSeconds(5) &&
                     clock.Elapsed - lastAlive > TimeSpan.FromSeconds(5))
            {
                Log("All matching DNF processes exited.");
                break;
            }

            if (clock.Elapsed - lastProgress >= TimeSpan.FromSeconds(10))
            {
                lastProgress = clock.Elapsed;
                string waiting = targets.Count == 0
                    ? "no matching process yet"
                    : string.Join("; ", targets.Select(pair =>
                        $"PID {pair.Key}: TCLS={(pair.Value.TclsPatched ? "ok" : pair.Value.TclsError ?? "waiting")}, " +
                        $"loopback={(pair.Value.LoopbackPatched ? "ok" : pair.Value.LoopbackError ?? "waiting")}" +
                        (allowMulti ? $", multi={(pair.Value.MultiOpenPatched ? "ok" : pair.Value.MultiError ?? "waiting")}" : "")));
                Log($"Still waiting after {clock.Elapsed.TotalSeconds:F0}s ({waiting})");
            }

            Thread.Sleep(10);
        }

        if (windowTitle is not null)
        {
            Log($"Game window detected: PID {windowPid} title=\"{windowTitle}\"");
            if (skipNativeNotify)
            {
                Log("SUCCESS: TCLS and loopback patches are installed; native-notify was skipped by --skip-native-notify.");
                Log("The game keeps running. Town/area transitions may not work without the native-notify patch.");
                return 0;
            }
            var candidatePids = new List<int> { windowPid };
            candidatePids.AddRange(targets
                .Where(pair => pair.Key != windowPid && pair.Value.TclsPatched && pair.Value.LoopbackPatched)
                .Select(pair => pair.Key));

            Log($"Waiting for a patched DNF process to connect to game port {GamePort}...");
            if (!_remote) Log("Local server: a connection to a game channel port in 10001-10501 also counts.");
            int connectedPid = WaitForGameConnection(
                candidatePids, GamePort, TimeSpan.FromSeconds(NativeConnectionTimeoutSeconds), _remote);
            if (connectedPid == 0)
            {
                Log($"ERROR: no DNF process connected to game port {GamePort} within {NativeConnectionTimeoutSeconds}s; " +
                    "native-notify was not installed.");
                return 6;
            }

            Log($"Game connection detected from PID {connectedPid}.");
            if (!ApplyNativeNotify(connectedPid, dnfPath, out string kernelError))
            {
                Log("ERROR: native-notify patch failed: " + kernelError);
                return 6;
            }

            SetAcePbcFileState(dnfPath, AcePbcCompatible, "patch");
            StartAceWatcher(connectedPid);
            DebugPlugin.TryLoad(connectedPid, clientDirectory, plugins, Log);
            if (enhance) TryLoadClientEnhancement(connectedPid, clientDirectory);
            Log("SUCCESS: TCLS, loopback and native-notify patches are installed. The game keeps running; this launcher can be closed.");
            return 0;
        }

        if (!targets.Values.Any(state => state.TclsPatched))
        {
            Log("FAILED: no DNF process was patched within the timeout.");
            foreach (var pair in targets)
                Log($"PID {pair.Key}: TCLS={pair.Value.TclsError ?? (pair.Value.TclsPatched ? "ok" : "not installed")}; " +
                    $"loopback={pair.Value.LoopbackError ?? (pair.Value.LoopbackPatched ? "ok" : "not installed")}");
            return 4;
        }

        Log("Patches were installed, but no game window was detected within the timeout.");
        Log("The game process was left running.");
        return 5;
    }

    private static bool TryPatchTcls(int pid, string expectedImagePath, out string message)
    {
        message = "";
        IntPtr handle = OpenProcess(0x1C38, false, pid);
        if (handle == IntPtr.Zero)
        {
            message = "OpenProcess failed (Win32 " + Marshal.GetLastWin32Error() + ")";
            return false;
        }

        try
        {
            if (!PathEquals(GetImagePath(handle), expectedImagePath))
            {
                message = "not the target client image";
                return false;
            }

            long imageBase = GetMainModuleBase(handle, pid);
            if (imageBase == 0)
            {
                message = "main module base address is unavailable";
                return false;
            }

            if (!BytesEqual(handle, imageBase + SetterRva, SetterProbe))
            {
                message = "string-setter signature mismatch";
                return false;
            }

            var originals = new byte[Sites.Length][];
            for (int i = 0; i < Sites.Length; i++)
            {
                Site site = Sites[i];
                if (!BytesEqual(handle, imageBase + site.Rva - 8, FromHex(site.Pre8Hex)))
                {
                    message = $"site 0x{site.Rva:X} pre-context mismatch";
                    return false;
                }
                if (!BytesEqual(handle, imageBase + site.Rva + 5, FromHex(site.Post8Hex)))
                {
                    message = $"site 0x{site.Rva:X} post-context mismatch";
                    return false;
                }
                byte[]? original = ReadBytes(handle, imageBase + site.Rva, 5);
                if (original is null || original[0] != 0xE8)
                {
                    message = $"site 0x{site.Rva:X} is not a call";
                    return false;
                }
                originals[i] = original;
            }

            long block = AllocateBlock(handle, imageBase);
            if (block == 0)
            {
                message = "VirtualAllocEx failed";
                return false;
            }

            bool success = false;
            try
            {
                byte[] payload = BuildPayload(block, imageBase + SetterRva);
                if (!WriteProcessMemory(handle, (IntPtr)block, payload, (UIntPtr)payload.Length, out UIntPtr written) ||
                    written != (UIntPtr)payload.Length)
                    throw new InvalidOperationException("writing the stub block failed (Win32 " + Marshal.GetLastWin32Error() + ")");
                if (!VirtualProtectEx(handle, (IntPtr)block, (UIntPtr)payload.Length, PageExecuteRead, out _))
                    throw new InvalidOperationException("protecting the stub block failed (Win32 " + Marshal.GetLastWin32Error() + ")");

                int suspend = NtSuspendProcess(handle);
                if (suspend != 0)
                    throw new InvalidOperationException("NtSuspendProcess failed (status 0x" + suspend.ToString("X") + ")");

                var calls = new byte[Sites.Length][];
                for (int i = 0; i < Sites.Length; i++)
                    calls[i] = BuildCall(imageBase + Sites[i].Rva, block + Sites[i].StubOffset);

                try
                {
                    for (int i = 0; i < Sites.Length; i++)
                    {
                        if (!BytesEqual(handle, imageBase + Sites[i].Rva, originals[i]))
                            throw new InvalidOperationException($"site 0x{Sites[i].Rva:X} changed while patching");
                    }

                    for (int i = 0; i < Sites.Length; i++)
                        WriteCode(handle, imageBase + Sites[i].Rva, calls[i]);

                    for (int i = 0; i < Sites.Length; i++)
                    {
                        if (!BytesEqual(handle, imageBase + Sites[i].Rva, calls[i]))
                            throw new InvalidOperationException($"site 0x{Sites[i].Rva:X} read-back mismatch");
                    }

                    success = true;
                }
                catch
                {
                    for (int i = 0; i < Sites.Length; i++)
                    {
                        try { WriteCode(handle, imageBase + Sites[i].Rva, originals[i]); } catch { }
                    }
                    throw;
                }
                finally
                {
                    NtResumeProcess(handle);
                }

                message = $"imageBase=0x{imageBase:X} block=0x{block:X}";
                return true;
            }
            finally
            {
                if (!success)
                    VirtualFreeEx(handle, (IntPtr)block, UIntPtr.Zero, MemRelease);
            }
        }
        catch (Exception error)
        {
            message = error.Message;
            return false;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    /// <summary>
    /// --multi 专用：新 DNF 的子进程一解开 .text 就打掉两道单实例闸门。父进程（壳）读不到签名会一直跳过；
    /// 只有字节与脱壳产物 37.9.13.0 完全一致、且尚未执行过闸门时才写。两处各自就绪就各自写。
    /// </summary>
    private static bool TryPatchMultiOpen(int pid, string expectedImagePath, TargetState state, out string message)
    {
        message = "";
        IntPtr handle = OpenProcess(0x1C38, false, pid);
        if (handle == IntPtr.Zero)
        {
            message = "OpenProcess failed (Win32 " + Marshal.GetLastWin32Error() + ")";
            return false;
        }
        try
        {
            if (!PathEquals(GetImagePath(handle), expectedImagePath))
            {
                message = "not the target client image";
                return false;
            }
            long imageBase = GetMainModuleBase(handle, pid);
            if (imageBase != 0x140000000L)
            {
                message = $"unexpected DNF image base 0x{imageBase:X}";
                return false;
            }

            byte[]? window = ReadBytes(handle, imageBase + MultiWindowGateRva, MultiWindowGateOriginal.Length);
            if (window is null) { message = "window gate is not readable yet"; return false; }
            if (!window.SequenceEqual(MultiWindowGatePatched))
            {
                if (!window.SequenceEqual(MultiWindowGateOriginal))
                {
                    message = "window gate is not unpacked yet: " + ToHex(window);
                    return false;
                }
                WriteCode(handle, imageBase + MultiWindowGateRva, MultiWindowGatePatched);
            }

            byte[]? mutex = ReadBytes(handle, imageBase + MultiMutexGateRva, MultiMutexGateOriginal.Length);
            if (mutex is null) { message = "mutex gate is not readable yet"; return false; }
            if (!mutex.SequenceEqual(MultiMutexGatePatched))
            {
                if (!mutex.SequenceEqual(MultiMutexGateOriginal))
                {
                    message = "mutex gate is not unpacked yet: " + ToHex(mutex);
                    return false;
                }
                WriteCode(handle, imageBase + MultiMutexGateRva, MultiMutexGatePatched);
            }

            state.MultiOpenPatched = true;
            return true;
        }
        catch (Exception error)
        {
            message = error.Message;
            return false;
        }
        finally { CloseHandle(handle); }
    }

    private static bool TryPatchLoopback(int pid, string expectedImagePath, out string message)
    {
        message = "";
        IntPtr handle = OpenProcess(0x1C38, false, pid);
        if (handle == IntPtr.Zero)
        {
            message = "OpenProcess failed (Win32 " + Marshal.GetLastWin32Error() + ")";
            return false;
        }

        try
        {
            if (!PathEquals(GetImagePath(handle), expectedImagePath))
            {
                message = "not the target client image";
                return false;
            }

            long imageBase = GetMainModuleBase(handle, pid);
            if (imageBase == 0)
            {
                message = "main module base address is unavailable";
                return false;
            }

            long site = imageBase + LoopbackRva;
            byte[]? current = ReadBytes(handle, site, LoopbackOriginal.Length);
            if (current is null)
            {
                message = "could not read loopback site";
                return false;
            }
            if (BytesEqual(current, LoopbackPatched))
            {
                message = "already patched";
                return true;
            }
            if (!BytesEqual(current, LoopbackOriginal))
            {
                message = "loopback site signature mismatch: " + ToHex(current);
                return false;
            }
            if (!BytesEqual(handle, site - LoopbackPre.Length, LoopbackPre) ||
                !BytesEqual(handle, site + LoopbackOriginal.Length, LoopbackPost))
            {
                message = "loopback site context mismatch";
                return false;
            }

            int suspend = NtSuspendProcess(handle);
            if (suspend != 0)
            {
                message = "NtSuspendProcess failed (status 0x" + suspend.ToString("X") + ")";
                return false;
            }

            try
            {
                try
                {
                    if (!BytesEqual(handle, site, LoopbackOriginal))
                        throw new InvalidOperationException("loopback site changed while patching");
                    WriteCode(handle, site, LoopbackPatched);
                    if (!BytesEqual(handle, site, LoopbackPatched))
                        throw new InvalidOperationException("loopback site read-back mismatch");
                }
                catch
                {
                    try { WriteCode(handle, site, LoopbackOriginal); } catch { }
                    throw;
                }
            }
            finally
            {
                NtResumeProcess(handle);
            }

            message = $"site=0x{LoopbackRva:X}";
            return true;
        }
        catch (Exception error)
        {
            message = error.Message;
            return false;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    /// <summary>移植旧启动器的 TP 助手过滤：只在这个 DNF 进程的 CreateProcessW 上装钩子。</summary>
    private static bool TryInstallHelperFilter(int pid, string expectedImagePath, out string message, out bool unsupported)
    {
        message = "";
        unsupported = false;
        IntPtr local = GetModuleHandle("kernelbase.dll");
        IntPtr localProc = local == IntPtr.Zero ? IntPtr.Zero : GetProcAddress(local, "CreateProcessW");
        if (localProc == IntPtr.Zero) { message = "CreateProcessW is unavailable in this launcher"; return false; }
        long offset = localProc.ToInt64() - local.ToInt64();

        ProcessModule? module = null;
        try
        {
            using var process = Process.GetProcessById(pid);
            module = process.Modules.Cast<ProcessModule>().FirstOrDefault(m =>
                m.ModuleName.Equals("kernelbase.dll", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception error) { message = "module list unavailable: " + error.Message; return false; }
        if (module is null) { message = "kernelbase.dll is not loaded yet"; return false; }
        long at = module.BaseAddress.ToInt64() + offset;

        IntPtr handle = OpenProcess(0x1C38, false, pid);
        if (handle == IntPtr.Zero) { message = "OpenProcess failed (Win32 " + Marshal.GetLastWin32Error() + ")"; return false; }
        try
        {
            if (!PathEquals(GetImagePath(handle), expectedImagePath)) { message = "not the target client image"; return false; }
            byte[]? current = ReadBytes(handle, at, 20);
            if (current is null) { message = "CreateProcessW is unreadable"; return false; }
            // 已经是我们的钩子（FF 25 + 指针）时只认那段代码原文，别的钩子不碰。
            if (current[0] == 0xFF && current[1] == 0x25 && BitConverter.ToInt32(current, 2) == 0)
            {
                long block = BitConverter.ToInt64(current, 6);
                byte[] expected = Bind(FromHex(HelperHookHex), 0x7777777777777777, at + 20);
                byte[]? installed = block == 0 ? null : ReadBytes(handle, block, expected.Length - 4);
                if (installed is not null && installed.Length == expected.Length - 4)
                {
                    bool same = true;
                    for (int i = 0; i < installed.Length; i++) if (installed[i] != expected[i]) { same = false; break; }
                    if (same) return true;
                }
                message = "CreateProcessW is hooked by another program";
                unsupported = true;
                return false;
            }
            if (!BytesEqual(current, ProcessPrologue))
            {
                message = "CreateProcessW prologue mismatch: " + ToHex(current);
                unsupported = true;
                return false;
            }

            int suspend = NtSuspendProcess(handle);
            if (suspend != 0) { message = "NtSuspendProcess failed (status 0x" + suspend.ToString("X") + ")"; return false; }
            long allocated = 0;
            try
            {
                if (!BytesEqual(handle, at, ProcessPrologue)) throw new InvalidOperationException("CreateProcessW changed while patching");
                byte[] hook = Bind(FromHex(HelperHookHex), 0x7777777777777777, at + 20);
                allocated = VirtualAllocEx(handle, IntPtr.Zero, (UIntPtr)hook.Length, MemCommitReserve, PageExecuteReadWrite).ToInt64();
                if (allocated == 0) throw new InvalidOperationException("VirtualAllocEx failed (Win32 " + Marshal.GetLastWin32Error() + ")");
                WriteRemote(handle, allocated, hook);
                // 钩子里的命中计数器要自增（inc dword [rip+...]），这一页必须保持可写；旧启动器也是 0x40。
                if (!VirtualProtectEx(handle, (IntPtr)allocated, (UIntPtr)hook.Length, PageExecuteReadWrite, out _))
                    throw new InvalidOperationException("VirtualProtectEx failed (Win32 " + Marshal.GetLastWin32Error() + ")");
                var jump = new byte[20];
                jump[0] = 0xFF; jump[1] = 0x25;
                BitConverter.GetBytes(allocated).CopyTo(jump, 6);
                for (int i = 14; i < 20; i++) jump[i] = 0x90;
                WriteCode(handle, at, jump);
                if (!BytesEqual(handle, at, jump)) throw new InvalidOperationException("CreateProcessW hook read-back mismatch");
                return true;
            }
            catch (Exception error)
            {
                if (allocated != 0) try { VirtualFreeEx(handle, (IntPtr)allocated, UIntPtr.Zero, MemRelease); } catch { }
                if (BytesEqual(handle, at, ProcessPrologue)) message = error.Message;
                else { try { WriteCode(handle, at, ProcessPrologue); } catch { } message = error.Message + " (original restored)"; }
                return false;
            }
            finally { NtResumeProcess(handle); }
        }
        catch (Exception error) { message = error.Message; return false; }
        finally { CloseHandle(handle); }
    }

    private static long AllocateBlock(IntPtr handle, long imageBase)
    {
        long start = (imageBase + 0x10000000 + 0xFFFF) & ~0xFFFFL;
        long end = imageBase + 0x70000000;
        for (long candidate = start; candidate < end; candidate += 0x10000)
        {
            IntPtr block = VirtualAllocEx(handle, (IntPtr)candidate, (UIntPtr)BlockSize, MemCommitReserve, PageExecuteReadWrite);
            if (block != IntPtr.Zero) return block.ToInt64();
        }

        IntPtr anywhere = VirtualAllocEx(handle, IntPtr.Zero, (UIntPtr)BlockSize, MemCommitReserve, PageExecuteReadWrite);
        if (anywhere == IntPtr.Zero) return 0;
        long address = anywhere.ToInt64();
        foreach (Site site in Sites)
        {
            long from = imageBase + site.Rva;
            if (address - from > int.MaxValue || from - address > int.MaxValue)
            {
                VirtualFreeEx(handle, anywhere, UIntPtr.Zero, MemRelease);
                return 0;
            }
        }
        return address;
    }

    private static byte[] BuildPayload(long block, long setter)
    {
        var payload = new byte[BlockSize];

        PutString(payload, 0x2000, _channelHost);
        PutString(payload, 0x2100, _channelPort.ToString(System.Globalization.CultureInfo.InvariantCulture));
        PutString(payload, 0x2200, "01");
        PutString(payload, 0x2300, "0");
        PutString(payload, 0x2400, _ticket);
        // The buffer holds the full "19847"; the FetchTail stub passes length 4 and uses "1984".
        PutString(payload, 0x2500, "19847");
        PutString(payload, 0x2600, "9n2b1c8r3w7y");

        byte[] login = Bind(FromHex(LoginStubHex), 0x1111111111111111, setter);
        login = Bind(login, 0x2222222222222222, block + 0x2000);
        login = Bind(login, 0x3333333333333333, block + 0x2100);
        login = Bind(login, 0x4444444444444444, block + 0x2200);
        PutCode(payload, 0x000, login);

        byte[] text = Bind(FromHex(TextStubHex), 0x1111111111111111, setter);
        PutCode(payload, 0x200, Bind(text, 0x2222222222222222, block + 0x2300));

        byte[] crypto = Bind(FromHex(CryptoStubHex), 0x1111111111111111, setter);
        PutCode(payload, 0x400, Bind(crypto, 0x2222222222222222, block + 0x2400));

        byte[] fetchTail = Bind(FromHex(FetchTailStubHex), 0x1111111111111111, setter);
        PutCode(payload, 0x600, Bind(fetchTail, 0x2222222222222222, block + 0x2500));

        byte[] tail = Bind(FromHex(TailStubHex), 0x1111111111111111, setter);
        PutCode(payload, 0x800, Bind(tail, 0x2222222222222222, block + 0x2600));

        return payload;
    }

    private static void PutString(byte[] payload, int offset, string value)
    {
        byte[] bytes = Encoding.Unicode.GetBytes(value + "\0");
        if (offset < 0 || offset + bytes.Length > payload.Length)
            throw new InvalidOperationException("string offset out of range");
        Buffer.BlockCopy(bytes, 0, payload, offset, bytes.Length);
    }

    private static void PutCode(byte[] payload, int offset, byte[] code)
    {
        if (offset < 0 || offset + code.Length > payload.Length)
            throw new InvalidOperationException("stub offset out of range");
        Buffer.BlockCopy(code, 0, payload, offset, code.Length);
    }

    private static byte[] Bind(byte[] code, long marker, long value)
    {
        byte[] markerBytes = BitConverter.GetBytes(marker);
        byte[] valueBytes = BitConverter.GetBytes(value);
        for (int i = 0; i + 8 <= code.Length; i++)
        {
            if (SliceEquals(code, i, markerBytes))
            {
                valueBytes.CopyTo(code, i);
                i += 7;
            }
        }
        return code;
    }

    private static byte[] BuildCall(long from, long to)
    {
        long relative = to - (from + 5);
        if (relative < int.MinValue || relative > int.MaxValue)
            throw new InvalidOperationException("relative call is out of range");
        var call = new byte[5];
        call[0] = 0xE8;
        BitConverter.GetBytes((int)relative).CopyTo(call, 1);
        return call;
    }

    // ACE-PBC-Game64.dll+0x190B9 tail-jumps into a state/report callback that enters an
    // uninitialised critical section (PBC+0x122238) and crashes the client about 7-8 minutes
    // after start. Only this 5-byte jump becomes RET.
    // ACE validates its files during startup and rejects a pre-patched DLL; the module can also
    // appear without a loader notification, and a pure memory poll loses the race to the first
    // callback. Keep the file original before start, write the compatible bytes after the game
    // connects (startup validation is over), and restore the original when the watcher exits.
    // The loading notification and module poll remain as in-memory fallbacks.
    private const int AcePbcCallbackRva = 0x190B9; // 102585
    private const int AcePbcFileOffset = 99513; // 0x184B9, .text RVA 0x190B9 raw offset
    private static readonly byte[] AcePbcOriginal = FromHex("E9A2D00300");
    private static readonly byte[] AcePbcCompatible = FromHex("C390909090");
    private const int AcePollMilliseconds = 2;
    private const uint ProcessAllAccess = 0x1FFFFF, PageReadWrite = 4;
    // 回调 shellcode：reason==LDR_DLL_NOTIFICATION_REASON_LOADED，核对 BaseDllName="ace-pbc-game64.dll"
    // 且 SizeOfImage==0x1D8000，记基址到 storage+0、大小到 +8、置 +16=1 后自旋等补丁。成品服逐字节原文。
    private static readonly byte[] AceNotificationCallback = FromHex(
        "83F9010F859B0100004885D20F84920100004D85C00F848901000041837810000F857E0100004C8B52104D85D20F84710100006641833A240F85660100004D8B5A084D85DB0F8459010000410FB70383C82083F8610F8549010000410FB7430283C82083F8630F8538010000410FB7430483C82083F8650F8527010000410FB7430683F82D0F8519010000410FB7430883C82083F8700F8508010000410FB7430A83C82083F8620F85F7000000410FB7430C83C82083F8630F85E6000000410FB7430E83F82D0F85D8000000410FB7431083C82083F8670F85C7000000410FB7431283C82083F8610F85B6000000410FB7431483C82083F86D0F85A5000000410FB7431683C82083F8650F8594000000410FB7431883F8360F8586000000410FB7431A83F834757C410FB7431C83F82E7572410FB7431E83C82083F8647565410FB7432083C82083F86C7558410FB7432283C82083F86C754B4C8B52184D85D27442817A2000801D0075394D891041C7400800801D00B8010000004187401041B900E1F50541837810017518F39041FFC975F2B80100000041B904000000F0450FB14810C3");
    // 注册桩：LdrRegisterDllNotification(0, callback, storage, &cookie)，把 NTSTATUS 写回 storage+20。占位值由 C# 填入。
    private static readonly byte[] AceNotificationRegister = FromHex(
        "4883EC2831C948BA111111111111111149B8222222222222222249B9333333333333333348B84444444444444444FFD049BA55555555555555554189024883C428C3");

    internal static int WatchAce(int pid)
    {
        _logPath = Path.Combine(LogDirectory ?? AppContext.BaseDirectory, "minilauncher.log");
        Log($"ACE-PBC watcher started for PID {pid}.");
        string? imagePath = GetImagePath(pid);
        try
        {
            IntPtr handle = OpenProcess(ProcessAllAccess, false, pid);
            if (handle == IntPtr.Zero)
            {
                Log("ACE-PBC watcher: OpenProcess failed (Win32 " + Marshal.GetLastWin32Error() + "); falling back to tight poll.");
                PatchAcePbcCallback(pid, Timeout.InfiniteTimeSpan);
                return 0;
            }
            try
            {
                long storage = InstallAceNotification(handle, pid);
                if (storage == 0) Log("ACE-PBC loader notification unavailable; polling module list.");
                bool aceDone = false;
                bool invalidParamDone = false;
                while (!(aceDone && invalidParamDone))
                {
                    try { using var p = Process.GetProcessById(pid); if (p.HasExited) { Log("ACE-PBC watcher: game process exited."); break; } }
                    catch (ArgumentException) { Log("ACE-PBC watcher: game process exited."); break; }
                    // 通知只覆盖经 LdrLoadDll 加载的路径；ACE 也可能自行映射模块而不触发通知，
                    // 因此每轮同时枚举模块并在挂起状态下补丁，和成品启动器保持一致。
                    if (!aceDone) aceDone = TryPatchAceFromNotification(handle, pid, storage) || TryPatchAceByPolling(handle, pid, storage, false);
                    if (!invalidParamDone) invalidParamDone = TryPatchInvalidParameterHandler(handle, pid);
                    Thread.Sleep(AcePollMilliseconds);
                }
            }
            finally { CloseHandle(handle); }
            return 0;
        }
        finally { SetAcePbcFileState(imagePath, AcePbcOriginal, "restore"); }
    }

    // DNF.exe+0x38EC7F8 是 MSVC 非法参数处理器的崩溃体（mov dword[0],0，故意空指针写）。原生客户端收到
    // 不完全规整的数据结构时会走到这里自毁进程（命运抉择选卡崩溃即此类）。成品服 component.dll 把这 11 字节
    // 全改成 NOP，于是客户端容错继续。字节只有在 TenProtect 解壳后才出现，故边验边补。逐字节照搬成品做法。
    private const long InvalidParameterHandlerRva = 0x38EC7F8;
    private static readonly byte[] InvalidParameterCrash = FromHex("C704250000000000000000");
    private static bool TryPatchInvalidParameterHandler(IntPtr handle, int pid)
    {
        long baseAddr = GetMainModuleBase(handle, pid);
        if (baseAddr == 0) return false;
        long at = baseAddr + InvalidParameterHandlerRva;
        var cur = ReadBytes(handle, at, InvalidParameterCrash.Length);
        if (cur is null) return false;
        if (cur.All(b => b == 0x90)) return true; // 已补
        if (!cur.SequenceEqual(InvalidParameterCrash)) return false; // 尚未解壳到此，继续等
        if (NtSuspendProcess(handle) != 0) Log("Invalid-parameter patch: NtSuspendProcess failed.");
        try
        {
            var recheck = ReadBytes(handle, at, InvalidParameterCrash.Length);
            if (recheck is null || !recheck.SequenceEqual(InvalidParameterCrash)) return recheck is not null && recheck.All(b => b == 0x90);
            WriteCode(handle, at, Enumerable.Repeat((byte)0x90, InvalidParameterCrash.Length).ToArray());
            Log($"DNF invalid-parameter handler disabled at {at:X} (rva {InvalidParameterHandlerRva:X}).");
            return true;
        }
        catch (Exception ex) { Log("Invalid-parameter patch failed: " + ex.Message); return false; }
        finally { NtResumeProcess(handle); }
    }

    // 向游戏注入回调并注册 ntdll 加载通知。返回 storage 基址；失败返回 0。
    private static long InstallAceNotification(IntPtr handle, int pid)
    {
        try
        {
            long ldr = GetRemoteExport(pid, "ntdll.dll", "LdrRegisterDllNotification");
            if (ldr == 0) { Log("ACE-PBC: LdrRegisterDllNotification unavailable."); return 0; }
            long storage = VirtualAllocEx(handle, IntPtr.Zero, (UIntPtr)4096, MemCommitReserve, PageReadWrite).ToInt64();
            long code = VirtualAllocEx(handle, IntPtr.Zero, (UIntPtr)4096, MemCommitReserve, PageReadWrite).ToInt64();
            if (storage == 0 || code == 0) { Log("ACE-PBC: VirtualAllocEx failed (Win32 " + Marshal.GetLastWin32Error() + ")."); return 0; }
            WriteRemote(handle, code, AceNotificationCallback);
            var reg = (byte[])AceNotificationRegister.Clone();
            BitConverter.GetBytes(code).CopyTo(reg, 8);          // callback 地址
            BitConverter.GetBytes(storage).CopyTo(reg, 18);      // context = storage
            BitConverter.GetBytes(storage + 24).CopyTo(reg, 28); // &cookie
            BitConverter.GetBytes(ldr).CopyTo(reg, 38);          // LdrRegisterDllNotification
            BitConverter.GetBytes(storage + 20).CopyTo(reg, 50); // NTSTATUS 写回处
            WriteRemote(handle, code + 512, reg);
            VirtualProtectEx(handle, (IntPtr)code, (UIntPtr)4096, (uint)PageExecuteRead, out _);
            FlushInstructionCache(handle, (IntPtr)code, (UIntPtr)4096);
            IntPtr thr = CreateRemoteThread(handle, IntPtr.Zero, UIntPtr.Zero, (IntPtr)(code + 512), IntPtr.Zero, 0, out _);
            if (thr == IntPtr.Zero) { Log("ACE-PBC: CreateRemoteThread failed (Win32 " + Marshal.GetLastWin32Error() + ")."); return 0; }
            uint wait = WaitForSingleObject(thr, 10000); CloseHandle(thr);
            if (wait != 0) { Log("ACE-PBC: loader notification registration timed out."); return 0; }
            var status = ReadBytes(handle, storage + 20, 4);
            if (status is null || BitConverter.ToInt32(status, 0) != 0)
            {
                Log("ACE-PBC: LdrRegisterDllNotification NTSTATUS=0x" + BitConverter.ToInt32(status ?? new byte[4], 0).ToString("X8"));
                return 0;
            }
            Log("ACE-PBC loader notification installed; will patch at DLL load.");
            return storage;
        }
        catch (Exception ex) { Log("ACE-PBC notification install failed: " + ex.Message); return 0; }
    }

    // 远端 ntdll 的基址可能与本进程不同，必须用目标进程的模块基址换算导出地址。
    private static long GetRemoteExport(int pid, string moduleName, string exportName)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            ProcessModule? remote = process.Modules.Cast<ProcessModule>().FirstOrDefault(m =>
                m.ModuleName.Equals(moduleName, StringComparison.OrdinalIgnoreCase));
            IntPtr local = GetModuleHandle(moduleName);
            IntPtr localExport = local == IntPtr.Zero ? IntPtr.Zero : GetProcAddress(local, exportName);
            if (remote is null || local == IntPtr.Zero || localExport == IntPtr.Zero) return 0;
            return remote.BaseAddress.ToInt64() + (localExport.ToInt64() - local.ToInt64());
        }
        catch { return 0; }
    }

    // 轮询 storage+16：0=等待 1=回调记下基址在自旋 2=已补 3/4=放弃。返回 true 表示处理完毕，停止轮询。
    private static bool TryPatchAceFromNotification(IntPtr handle, int pid, long storage)
    {
        var flagBytes = ReadBytes(handle, storage + 16, 4);
        if (flagBytes is null) return false;
        int flag = BitConverter.ToInt32(flagBytes, 0);
        if (flag == 2) return true;
        if (flag is 3 or 4) { Log($"ACE-PBC loader notification gave up (flag={flag}); falling back to module polling."); return TryPatchAceByPolling(handle, pid, storage, true); }
        if (flag != 1) return false;
        var baseBytes = ReadBytes(handle, storage, 8);
        if (baseBytes is null) return false;
        long moduleBase = BitConverter.ToInt64(baseBytes, 0);
        if (moduleBase == 0) { WriteRemote(handle, storage + 16, BitConverter.GetBytes(3)); return true; }
        if (NtSuspendProcess(handle) != 0) Log("ACE-PBC: NtSuspendProcess failed.");
        try
        {
            long at = moduleBase + AcePbcCallbackRva;
            var cur = ReadBytes(handle, at, 5);
            if (cur is not null && cur.SequenceEqual(AcePbcCompatible)) { WriteRemote(handle, storage + 16, BitConverter.GetBytes(2)); Log("ACE-PBC callback already patched."); return true; }
            if (cur is null || !cur.SequenceEqual(AcePbcOriginal))
            {
                WriteRemote(handle, storage + 16, BitConverter.GetBytes(3));
                Log("ACE-PBC loader notification signature mismatch: " + ToHex(cur ?? Array.Empty<byte>()));
                return true;
            }
            WriteCode(handle, at, AcePbcCompatible);
            WriteRemote(handle, storage + 16, BitConverter.GetBytes(2));
            Log($"ACE-PBC callback patched at DLL load {at:X} (rva {AcePbcCallbackRva:X}).");
            return true;
        }
        catch (Exception ex)
        {
            try { WriteRemote(handle, storage + 16, BitConverter.GetBytes(3)); } catch { }
            Log("ACE-PBC notification patch failed: " + ex.Message);
            return true;
        }
        finally { NtResumeProcess(handle); }
    }

    private static void WriteRemote(IntPtr handle, long address, byte[] bytes)
    {
        if (!WriteProcessMemory(handle, (IntPtr)address, bytes, (UIntPtr)bytes.Length, out UIntPtr written) || written != (UIntPtr)bytes.Length)
            throw new InvalidOperationException("WriteProcessMemory failed (Win32 " + Marshal.GetLastWin32Error() + ")");
    }

    private static string? _aceMissSignature;
    private static bool _aceEnumerationFailed;
    private static string? _aceFileSignature;

    // 轮询模块表，看到 ACE-PBC 后先挂起整个进程再复验/写入，避免它与首轮回调竞态。
    // 通知仍在处理中（state!=0）时不动手，防止两个补丁者同时挂起和写入。
    private static bool TryPatchAceByPolling(IntPtr handle, int pid, long storage, bool ignorePending)
    {
        if (!ignorePending && storage != 0)
        {
            var state = ReadBytes(handle, storage + 16, 4);
            if (state is not null && BitConverter.ToInt32(state, 0) != 0) return false;
        }
        ProcessModule? module = null;
        try
        {
            using var process = Process.GetProcessById(pid);
            module = process.Modules.Cast<ProcessModule>().FirstOrDefault(m =>
                m.ModuleName.Equals("ACE-PBC-Game64.dll", StringComparison.OrdinalIgnoreCase));
        }
        catch (ArgumentException) { Log("ACE-PBC watcher: game process exited."); return true; }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            if (!_aceEnumerationFailed) { _aceEnumerationFailed = true; Log("ACE-PBC module enumeration unavailable: " + ex.Message); }
            return false;
        }
        if (module is null) return false;
        if (NtSuspendProcess(handle) != 0) Log("ACE-PBC: NtSuspendProcess failed.");
        try
        {
            if (!ignorePending && storage != 0)
            {
                var pending = ReadBytes(handle, storage + 16, 4);
                if (pending is not null && BitConverter.ToInt32(pending, 0) != 0) return false;
            }
            long at = module.BaseAddress.ToInt64() + AcePbcCallbackRva;
            var current = ReadBytes(handle, at, 5);
            if (current?.SequenceEqual(AcePbcCompatible) == true)
            {
                MarkAceDone(handle, storage);
                Log("ACE-PBC callback already patched.");
                return true;
            }
            if (current?.SequenceEqual(AcePbcOriginal) != true)
            {
                string signature = ToHex(current ?? Array.Empty<byte>());
                if (_aceMissSignature != signature) { _aceMissSignature = signature; Log("ACE-PBC patch waiting signature=" + signature); }
                return false;
            }
            WriteCode(handle, at, AcePbcCompatible);
            MarkAceDone(handle, storage);
            Log($"ACE-PBC callback patched in memory at {at:X} (rva {AcePbcCallbackRva:X}).");
            return true;
        }
        catch (Exception ex) { Log("ACE-PBC patch failed: " + ex.Message); return false; }
        finally { NtResumeProcess(handle); }
    }

    private static void MarkAceDone(IntPtr handle, long storage)
    {
        if (storage == 0) return;
        try { WriteRemote(handle, storage + 16, BitConverter.GetBytes(2)); } catch { }
    }

    // ACE 只在进程启动阶段校验磁盘文件；连接游戏后把该跳转写入磁盘，使模块加载时就是兼容字节。
    // 启动前和监视线程退出时都恢复原版，避免下次启动被完整性检查拦下。
    private static void SetAcePbcFileState(string? dnfImagePath, byte[] desired, string action)
    {
        string? clientDirectory = string.IsNullOrEmpty(dnfImagePath) ? null : Path.GetDirectoryName(dnfImagePath);
        string? path = string.IsNullOrEmpty(clientDirectory)
            ? null
            : Path.Combine(clientDirectory, "AntiCheatExpert", "InGame", "x64", "ACE-PBC-GAME64.dll");
        if (path is null || !File.Exists(path)) return;
        int attempts = action == "restore" ? 20 : 1;
        for (int attempt = 0; attempt < attempts; attempt++)
        {
            try
            {
                byte[] data = File.ReadAllBytes(path);
                if (data.Length < AcePbcFileOffset + desired.Length) return;
                if (SliceEquals(data, AcePbcFileOffset, desired)) return;
                bool original = SliceEquals(data, AcePbcFileOffset, AcePbcOriginal);
                bool compatible = SliceEquals(data, AcePbcFileOffset, AcePbcCompatible);
                if (!original && !compatible)
                {
                    string signature = ToHex(data, AcePbcFileOffset, AcePbcOriginal.Length);
                    if (_aceFileSignature != signature) { _aceFileSignature = signature; Log("ACE-PBC file " + action + " skipped: unexpected bytes " + signature); }
                    return;
                }
                FileAttributes attributes = File.GetAttributes(path);
                bool readOnly = (attributes & FileAttributes.ReadOnly) != 0;
                if (readOnly) File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
                try { desired.CopyTo(data, AcePbcFileOffset); File.WriteAllBytes(path, data); }
                finally { if (readOnly) File.SetAttributes(path, attributes); }
                Log($"ACE-PBC file {action} at 0x{AcePbcFileOffset:X}: {ToHex(desired)}");
                return;
            }
            catch (Exception ex) when (attempt + 1 < attempts && (ex is IOException or UnauthorizedAccessException))
            {
                Thread.Sleep(250);
            }
            catch (Exception ex) { Log("ACE-PBC file " + action + " failed: " + ex.Message); return; }
        }
    }

    private static void StartAceWatcher(int pid)
    {
        try
        {
            // 以 dotnet xxx.dll 运行时（外网登录器 DnfLoginCore.dll）ProcessPath 是 dotnet.exe，要把入口 dll 带上，
            // 否则变成 "dotnet --ace-watch" 直接失败，补丁不生效、站街崩溃。
            // 用 ShellExecute 隐藏启动：不继承本进程被重定向的 stdout 管道，否则调用方等启动器退出会一直等到游戏结束。
            string host = ProcessPathCompat;
            string args = $"--ace-watch {pid}";
            if (Path.GetFileNameWithoutExtension(host).Equals("dotnet", StringComparison.OrdinalIgnoreCase)
                && Environment.GetCommandLineArgs()[0] is { Length: > 0 } entry)
                args = $"\"{entry}\" {args}";
            var psi = new ProcessStartInfo(host, args)
            {
                UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden,
                WorkingDirectory = AppContext.BaseDirectory,
            };
            using var watcher = Process.Start(psi);
            Log($"ACE-PBC not loaded yet; background watcher PID {watcher?.Id} will patch it.");
        }
        catch (Exception ex) { Log("ACE-PBC watcher failed to start: " + ex.Message); }
    }

    // 返回 true 表示已处理完（补上、已补过、字节不符或游戏已退出），false 表示在时限内模块还没加载。
    private static bool PatchAcePbcCallback(int pid, TimeSpan wait)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            ProcessModule? module = null;
            try
            {
                using var process = Process.GetProcessById(pid);
                module = process.Modules.Cast<ProcessModule>().FirstOrDefault(m =>
                    m.ModuleName.Equals("ACE-PBC-Game64.dll", StringComparison.OrdinalIgnoreCase));
            }
            catch (ArgumentException) { Log("ACE-PBC patch skipped: game process exited."); return true; }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
            if (module is not null)
            {
                IntPtr handle = OpenProcess(0x1C38, false, pid);
                if (handle == IntPtr.Zero) { Log("ACE-PBC patch failed: OpenProcess (Win32 " + Marshal.GetLastWin32Error() + ")"); return true; }
                try
                {
                    long at = module.BaseAddress.ToInt64() + AcePbcCallbackRva;
                    var current = ReadBytes(handle, at, 5);
                    if (current?.SequenceEqual(AcePbcCompatible) == true) { Log("ACE-PBC callback already patched."); return true; }
                    if (current?.SequenceEqual(AcePbcOriginal) != true)
                    {
                        Log("ACE-PBC patch skipped: unexpected bytes " + ToHex(current ?? Array.Empty<byte>()));
                        return true;
                    }
                    WriteCode(handle, at, AcePbcCompatible);
                    Log($"ACE-PBC callback patched in memory at {at:X} (rva {AcePbcCallbackRva:X}).");
                }
                catch (Exception ex) { Log("ACE-PBC patch failed: " + ex.Message); }
                finally { CloseHandle(handle); }
                return true;
            }
            if (wait != Timeout.InfiniteTimeSpan && clock.Elapsed >= wait) return false;
            Thread.Sleep(AcePollMilliseconds);
        }
    }

    private static void WriteCode(IntPtr handle, long address, byte[] code)
    {
        if (!VirtualProtectEx(handle, (IntPtr)address, (UIntPtr)code.Length, PageExecuteReadWrite, out uint oldProtect))
            throw new InvalidOperationException("VirtualProtectEx failed (Win32 " + Marshal.GetLastWin32Error() + ")");
        try
        {
            if (!WriteProcessMemory(handle, (IntPtr)address, code, (UIntPtr)code.Length, out UIntPtr written) ||
                written != (UIntPtr)code.Length)
                throw new InvalidOperationException("WriteProcessMemory failed (Win32 " + Marshal.GetLastWin32Error() + ")");
            if (!FlushInstructionCache(handle, (IntPtr)address, (UIntPtr)code.Length))
                throw new InvalidOperationException("FlushInstructionCache failed (Win32 " + Marshal.GetLastWin32Error() + ")");
        }
        finally
        {
            VirtualProtectEx(handle, (IntPtr)address, (UIntPtr)code.Length, oldProtect, out _);
        }
    }

    private static byte[]? ReadBytes(IntPtr handle, long address, int size)
    {
        var buffer = new byte[size];
        if (!ReadProcessMemory(handle, (IntPtr)address, buffer, (UIntPtr)size, out UIntPtr read) ||
            read != (UIntPtr)size)
            return null;
        return buffer;
    }

    private static bool BytesEqual(IntPtr handle, long address, byte[] expected)
    {
        byte[]? actual = ReadBytes(handle, address, expected.Length);
        return actual is not null && BytesEqual(actual, expected);
    }

    private static long GetMainModuleBase(IntPtr handle, int pid)
    {
        var modules = new IntPtr[1];
        if (EnumProcessModulesEx(handle, modules, (uint)IntPtr.Size, out _, 0x03) && modules[0] != IntPtr.Zero)
            return modules[0].ToInt64();

        try
        {
            using Process process = Process.GetProcessById(pid);
            return process.MainModule?.BaseAddress.ToInt64() ?? 0;
        }
        catch
        {
            return 0;
        }
    }

    private static string? GetImagePath(int pid)
    {
        IntPtr handle = OpenProcess(0x1000, false, pid);
        if (handle == IntPtr.Zero) return null;
        try { return GetImagePath(handle); }
        finally { CloseHandle(handle); }
    }

    private static string? GetImagePath(IntPtr handle)
    {
        var builder = new StringBuilder(1024);
        uint length = (uint)builder.Capacity;
        return QueryFullProcessImageName(handle, 0, builder, ref length) ? builder.ToString() : null;
    }

    /// <summary>这个进程是不是从 expected 这个 exe 启动的。</summary>
    internal static bool IsImage(int pid, string expected) => PathEquals(GetImagePath(pid), expected);

    private static bool PathEquals(string? path, string expected)
    {
        if (string.IsNullOrEmpty(path)) return false;
        try { path = Path.GetFullPath(path); } catch { }
        return string.Equals(path, expected, StringComparison.OrdinalIgnoreCase);
    }

    private sealed record CachedHash(long Length, long ModifiedUtcTicks, string Sha256);

    // 上次完整校验通过的文件（大小、修改时间、哈希）。三项未变时直接复用结果；
    // 任一变化（比如客户端更新）就重新算，结果不符仍然拒绝启动。放在日志同目录，可随时删。
    private static string VerificationCachePath => Path.Combine(LogDirectory ?? AppContext.BaseDirectory, "verify-cache.json");

    private static Dictionary<string, CachedHash> ReadVerificationCache()
    {
        var result = new Dictionary<string, CachedHash>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (!File.Exists(VerificationCachePath)) return result;
            foreach (string line in File.ReadAllLines(VerificationCachePath))
            {
                string[] parts = line.Split('\t');
                if (parts.Length == 4 && parts[3].Length > 0
                    && long.TryParse(parts[1], out long length) && long.TryParse(parts[2], out long ticks))
                    result[parts[3]] = new CachedHash(length, ticks, parts[0]);
            }
        }
        catch { }
        return result;
    }

    private static void WriteVerificationCache(Dictionary<string, CachedHash> cache)
    {
        var lines = new List<string>();
        foreach (var pair in cache)
            lines.Add(pair.Value.Sha256 + "\t" + pair.Value.Length + "\t" + pair.Value.ModifiedUtcTicks + "\t" + pair.Key);
        string temp = VerificationCachePath + "." + Process.GetCurrentProcess().Id + ".tmp";
        try
        {
            File.WriteAllLines(temp, lines);
            File.Copy(temp, VerificationCachePath, true);
            File.Delete(temp);
        }
        catch { try { File.Delete(temp); } catch { } }
    }

    private static bool VerifyPinnedFiles(string clientDirectory)
    {
        var files = new (string Path, string Expected)[]
        {
            (Path.Combine(clientDirectory, "DNF.exe"), DnfExpectedSha256),
            (Path.Combine(clientDirectory, "DNFBase.dll"), DnfBaseExpectedSha256),
            (Path.Combine(clientDirectory, "TenProxy.dll"), TenProxyExpectedSha256),
        };
        var cache = ReadVerificationCache();
        var results = new (bool Ok, string Actual, bool Cached, bool Missing)[files.Length];
        var fresh = new CachedHash?[files.Length];
        Parallel.For(0, files.Length, i =>
        {
            var (path, expected) = files[i];
            try
            {
                if (!File.Exists(path)) { results[i] = (false, "", false, true); return; }
                var info = new FileInfo(path);
                if (cache.TryGetValue(path, out var entry) && entry.Length == info.Length
                    && entry.ModifiedUtcTicks == info.LastWriteTimeUtc.Ticks
                    && string.Equals(entry.Sha256, expected, StringComparison.OrdinalIgnoreCase))
                {
                    results[i] = (true, entry.Sha256, true, false);
                    return;
                }
                using FileStream stream = File.OpenRead(path);
                string actual = Sha256Hex(stream);
                bool ok = string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);
                results[i] = (ok, actual, false, false);
                if (ok) fresh[i] = new CachedHash(info.Length, info.LastWriteTimeUtc.Ticks, actual);
            }
            catch (Exception error) { results[i] = (false, error.Message, false, false); }
        });
        bool all = true;
        for (int i = 0; i < files.Length; i++)
        {
            var (path, _) = files[i];
            var result = results[i];
            if (result.Missing) { Log("ERROR: missing file: " + path); all = false; }
            else if (!result.Ok) { Log($"ERROR: {Path.GetFileName(path)} SHA256 mismatch: {result.Actual}"); all = false; }
            else
            {
                Log(result.Cached ? $"SHA256 OK: {Path.GetFileName(path)} (cached)" : $"SHA256 OK: {Path.GetFileName(path)}");
                if (fresh[i] is { } entry) cache[path] = entry;
            }
        }
        if (all) WriteVerificationCache(cache);
        return all;
    }

    private static void CheckServerListener()
    {
        try
        {
            var listeners = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners();
            bool found = listeners.Any(endpoint =>
                endpoint.Port == 7001 &&
                (endpoint.Address.Equals(IPAddress.Any) || IPAddress.IsLoopback(endpoint.Address)));
            if (!found) Log("WARNING: nothing is listening on loopback port 7001; start the server first.");
        }
        catch (Exception error)
        {
            Log("WARNING: could not inspect TCP listeners: " + error.Message);
        }
    }

    private static bool IsAdministrator()
    {
        try
        {
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    private static void Log(string message)
    {
        string line = $"{DateTime.Now:HH:mm:ss.fff} {message}";
        if (_output is null) Console.WriteLine(line);
        else _output(line);
        if (_logPath.Length == 0) return;
        try { File.AppendAllText(_logPath, line + Environment.NewLine); } catch { }
    }

    private static void PrintHelp()
    {
        Console.WriteLine("Usage: dotnet MiniLauncher.dll [client-directory] [options]");
        Console.WriteLine("  --client <dir>        WeGame client directory (default: " + DefaultClientDirectory + ")");
        Console.WriteLine("  --skip-native-notify  diagnostic only; town/area transitions will not work");
        Console.WriteLine("  --multi               allow more clients; bypass the new process's single-instance window/mutex gates");
        Console.WriteLine("  --plugins <a,b>       load only these client plugins (assist,kill,ime,duel; \"none\" loads none)");
        Console.WriteLine("  --enhance             load ClientEnhancement from the client directory (true 16:9 widescreen)");
        Console.WriteLine("  --no-tp-helper-filter keep TPHelper/TP3Helper/TPHelper.Installer processes enabled (default: filtered)");
        Console.WriteLine("  -h, --help            show this help");
        Console.WriteLine();
        Console.WriteLine("Native-notify patches are embedded in this launcher; no external kernel DLL is loaded.");
        Console.WriteLine("Blocks SHA256: " + NativeNotifyPayload.BlocksSha256);
    }

    private static int WaitForGameConnection(
        IReadOnlyList<int> candidatePids, int port, TimeSpan timeout, bool anyRemoteConnection = false)
    {
        if (candidatePids.Count == 0) return 0;
        var clock = Stopwatch.StartNew();
        TimeSpan nextLog = TimeSpan.FromSeconds(10);
        while (clock.Elapsed < timeout)
        {
            HashSet<int> connected = GetConnectedPids(port, anyRemoteConnection);
            foreach (int pid in candidatePids)
            {
                if (connected.Contains(pid) && IsProcessAlive(pid)) return pid;
            }

            if (candidatePids.All(pid => !IsProcessAlive(pid)))
            {
                Log("All candidate DNF processes exited before connecting.");
                return 0;
            }

            if (clock.Elapsed >= nextLog)
            {
                nextLog = clock.Elapsed + TimeSpan.FromSeconds(10);
                Log($"Waiting for game connection (PID {string.Join(",", candidatePids)}) to port {port}, " +
                    $"elapsed {clock.Elapsed.TotalSeconds:F0}s");
            }
            Thread.Sleep(100);
        }
        return 0;
    }

    // 直接读内核 TCP 表（与 netstat -ano 同源），不再每 0.5 秒起一次 netstat 进程。
    private const int TcpTableOwnerPidConnections = 4;
    private const int TcpStateEstablished = 5;

    private static HashSet<int> GetConnectedPids(int port, bool anyRemoteConnection = false)
    {
        var result = new HashSet<int>();
        int size = 0;
        GetExtendedTcpTable(IntPtr.Zero, ref size, false, 2 /* AF_INET */, TcpTableOwnerPidConnections, 0);
        if (size <= 0) return result;
        IntPtr buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (GetExtendedTcpTable(buffer, ref size, false, 2, TcpTableOwnerPidConnections, 0) != 0) return result;
            int count = Marshal.ReadInt32(buffer);
            for (int i = 0; i < count; i++)
            {
                IntPtr row = buffer + 4 + i * 24;
                if (Marshal.ReadInt32(row) != TcpStateEstablished) continue;
                var remote = new IPAddress((uint)Marshal.ReadInt32(row + 12));
                int remotePort = (ushort)IPAddress.NetworkToHostOrder((short)Marshal.ReadInt16(row + 16));
                int pid = Marshal.ReadInt32(row + 20);
                // 连别人的服务器时游戏端口由对方下发，不一定是 10019：等 DNF 连上任意一个非回环远端，只连本机频道口不算。
                // 连本机服务端时，账号模式会在选角前就切到某个频道游戏口（10001-10501，例如 10034），不一定还停在 10019。
                // 这才是“已经接入本机游戏服”的信号，用来装 native-notify；不把频道/中继端口算进去。
                if (remotePort == port || anyRemoteConnection && !IsLoopback(remote)
                    || port == GamePort && IsLocalGameChannelEndpoint(remote, remotePort))
                    result.Add(pid);
            }
        }
        catch
        {
        }
        return result;
    }

    private static bool IsLoopback(IPAddress address) =>
        IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any);

    /// <summary>本机服务端的频道游戏口：与 10019 同在 10001-10501 段，由 ServerOptions.ConfigureLocalGameChannels 分配。</summary>
    private static bool IsLocalGameChannelEndpoint(IPAddress address, int port) =>
        IsLoopback(address) && port is >= 10001 and <= 10501;

    private static bool IsProcessAlive(int pid)
    {
        try
        {
            using Process process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch
        {
            return false;
        }
    }

    private sealed class TargetState
    {
        public bool TclsPatched;
        public bool LoopbackPatched;
        public bool MultiOpenPatched;
        public string? TclsError;
        public string? LoopbackError;
        public string? MultiError;
        public bool HelperDone;
        public string? HelperError;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(IntPtr handle, uint flags, StringBuilder name, ref uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadProcessMemory(IntPtr handle, IntPtr address, [Out] byte[] buffer, UIntPtr size, out UIntPtr read);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool WriteProcessMemory(IntPtr handle, IntPtr address, byte[] buffer, UIntPtr size, out UIntPtr written);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr VirtualAllocEx(IntPtr handle, IntPtr address, UIntPtr size, uint allocationType, uint protect);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool VirtualFreeEx(IntPtr handle, IntPtr address, UIntPtr size, uint freeType);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool VirtualProtectEx(IntPtr handle, IntPtr address, UIntPtr size, uint newProtect, out uint oldProtect);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool FlushInstructionCache(IntPtr handle, IntPtr address, UIntPtr size);

    [DllImport("psapi.dll", SetLastError = true)]
    private static extern bool EnumProcessModulesEx(IntPtr handle, [Out] IntPtr[] modules, uint size, out uint needed, uint filter);

    [DllImport("ntdll.dll")]
    private static extern int NtSuspendProcess(IntPtr handle);

    [DllImport("ntdll.dll")]
    private static extern int NtResumeProcess(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Ansi, ExactSpelling = true)]
    private static extern IntPtr GetModuleHandleA(string name);
    private static IntPtr GetModuleHandle(string name) => GetModuleHandleA(name);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Ansi, ExactSpelling = true, BestFitMapping = false)]
    private static extern IntPtr GetProcAddress(IntPtr module, string name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateRemoteThread(IntPtr handle, IntPtr attributes, UIntPtr stackSize, IntPtr start, IntPtr parameter, uint flags, out uint threadId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool order, int addressFamily, int tableClass, uint reserved);
}
