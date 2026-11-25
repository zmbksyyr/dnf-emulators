// S100Launcher: starts the S100-patched DNF client and connects it to FreshRoot.
// Reference: client38-launcher/Program.cs (Client38 --launch mode).
// Differences from Client38 (deliberate, because the target binary is different):
//   - No SHA256 gate: Client38 --plain-experimental only accepts the original S4
//     client's hash (27414D0F...); the S100 client (E1C4D283...) is rejected by design.
//   - No in-memory patches: Client38's TCLS Patch / Guard / LatePatch sites are
//     S4-client RVAs and expected bytes; they do not match the S100-patched binary
//     (Patch() returns false -> "No matching callsites", exit 2 -> client never starts).
//     The S100 client is already patched for the S100 (plaintext+CRC) protocol by
//     ClientPatch, so no patching is needed or valid here.
//   - Same start arguments and environment as Client38 --launch, so the client
//     connects to the channel server at 127.0.0.1:7001 exactly as before.
// Usage: S100Launcher.exe [client directory]
//   Default client directory: D:\BaiduNetdiskDownload\DNF100\100CN最后一个版本\DNF_SEASON4_OB_V34.1.6.0
using System.Diagnostics;
using System.Runtime.InteropServices;

class Program
{
    static string? LogPath;
    static void Log(string s)
    {
        Console.WriteLine(s);
        try { if (LogPath != null) File.AppendAllText(LogPath, DateTime.Now.ToString("HH:mm:ss") + " " + s + Environment.NewLine); } catch { }
    }
    static void LogErr(string s)
    {
        Console.Error.WriteLine(s);
        try { if (LogPath != null) File.AppendAllText(LogPath, DateTime.Now.ToString("HH:mm:ss") + " ERR " + s + Environment.NewLine); } catch { }
    }

    [DllImport("ntdll")]
    static extern int NtQueryInformationProcess(IntPtr h, int kind, IntPtr[] data, int size, out int length);

    static int Parent(Process p)
    {
        var data = new IntPtr[6];
        return NtQueryInformationProcess(p.Handle, 0, data, IntPtr.Size * 6, out _) == 0 ? data[5].ToInt32() : -1;
    }

    static int Main(string[] args)
    {
        try
        {
            string dir = args.Length >= 1
                ? Path.GetFullPath(args[0])
                : @"D:\BaiduNetdiskDownload\DNF100\100CN最后一个版本\DNF_SEASON4_OB_V34.1.6.0";
            LogPath = Path.Combine(dir, "S100Launcher.log");
            try { File.AppendAllText(LogPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " S100Launcher start" + Environment.NewLine); } catch { }
            string exe = Path.Combine(dir, "DNF.exe");
            if (!File.Exists(exe))
            {
                LogErr($"Client not found: {exe}");
                return 1;
            }

            // Refuse to run alongside an already-running client from the same path.
            foreach (var p in Process.GetProcessesByName("DNF"))
            {
                using (p)
                {
                    if (string.Equals(p.MainModule?.FileName, exe, StringComparison.OrdinalIgnoreCase))
                        throw new Exception("Client already running; leave it untouched. Close it before testing.");
                }
            }

            // The S100 client refuses to start unless DNF100_SERVER_ROOT is set to
            // an absolute path (its plugin fails startup with
            // "DNF100_SERVER_ROOT must be absolute", exit 0x7E).
            // It MUST be passed via the child's environment block (si.Environment)
            // with UseShellExecute=false: a non-elevated launcher that sets it in
            // its own process loses it when DNF.exe elevates via UAC (the elevated
            // child gets a fresh environment). Hence this launcher itself runs
            // elevated (requireAdministrator manifest) so CreateProcess passes the
            // block through.
            // The client ALSO checks that its own directory is the sibling of the
            // server root named DNF_SEASON4_OB_V34.1.6.0 ("Client root mismatch"
            // if it is not). So the server root is the FreshRoot directory that
            // sits next to this client folder, computed RELATIVE to the client
            // dir (not hardcoded) so the whole package can be moved / sent to
            // other people and still work.
            string? parent = Path.GetDirectoryName(dir);
            string serverRoot = parent is null
                ? @"D:\BaiduNetdiskDownload\DNF100\100CN最后一个版本\FreshRoot"
                : Path.Combine(parent, "FreshRoot");
            // Same launch arguments as Client38 --launch, so the client is told
            // the channel server is 127.0.0.1:7001.
            var si = new ProcessStartInfo(exe, "99?127.0.0.1?7001?0?de509f65e9ccaae621cb7278fc2b8e6c?01?1?0?0?0?0?1?9n2b1c8r3w7y?0?0?19847")
            {
                WorkingDirectory = dir,
                UseShellExecute = false
            };
            si.Environment["DNF100_SERVER_ROOT"] = serverRoot;
            si.Environment["DNF100_CLIENT_ROOT"] = dir;
            si.Environment["DNF100_PACKAGE1"] = dir;
            si.Environment["DNF100_CHANNEL_HOST"] = "127.0.0.1";
            si.Environment["DNF100_CHANNEL_PORT"] = "7001";
            si.Environment["DNF100_LOCAL_ACCOUNT"] = "local";
            si.Environment["AMIOKWSDOLN16HCHF9YWS530KM5D78QA"] = "06B07E94";

            using var root = Process.Start(si)!;
            Log($"ROOT_PID={root.Id}");

            // The S4 client spawns a child DNF.exe (the game); the unpacked S100
            // client may run directly as the root process. Accept either: any DNF
            // process that is the root or a descendant of it, from the same exe.
            var owned = new Dictionary<int, Process> { { root.Id, root } };
            var timer = Stopwatch.StartNew();
            long nextScan = 0;
            while (timer.ElapsedMilliseconds < 30000)
            {
                if (timer.ElapsedMilliseconds >= nextScan)
                {
                    foreach (var child in Process.GetProcessesByName("DNF"))
                    {
                        if (owned.ContainsKey(child.Id)) { child.Dispose(); continue; }
                        try
                        {
                            if (owned.ContainsKey(Parent(child)) && string.Equals(child.MainModule?.FileName, exe, StringComparison.OrdinalIgnoreCase))
                            {
                                owned.Add(child.Id, child);
                                Log($"OWNED_CHILD_PID={child.Id}");
                            }
                            else child.Dispose();
                        }
                        catch { child.Dispose(); }
                    }
                    nextScan = timer.ElapsedMilliseconds + 20;
                }

                foreach (var item in owned.Values)
                {
                    if (item.HasExited) continue;
                    // Found a live client process. No patching: the S100 client is
                    // already patched for the protocol. Watch it briefly, then report.
                    Log("Monitoring client process for 15 seconds");
                    var watch = Stopwatch.StartNew();
                    while (!item.HasExited && watch.ElapsedMilliseconds < 15000)
                        Thread.Sleep(100);
                    if (item.HasExited)
                    {
                        Log($"CLIENT_EXIT={item.ExitCode:X8}");
                        return 3;
                    }
                    Log($"CLIENT_ALIVE PID={item.Id} TITLE={item.MainWindowTitle}");
                    return 0;
                }
                Thread.Sleep(1);
            }
            LogErr("No client process found; the client did not start.");
            return 2;
        }
        catch (Exception e)
        {
            LogErr(e.Message);
            return 1;
        }
    }
}
