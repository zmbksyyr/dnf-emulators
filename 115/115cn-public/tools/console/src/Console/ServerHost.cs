using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Dnf115;

/// <summary>
/// 隐藏的托管进程（--host-server）。服务端用 --launcher-control 启动，标准输入一断就会停，
/// 所以由它拿着标准输入：控制台关掉后服务器继续开，下次打开控制台再用命名事件请它停。
/// </summary>
internal static class ServerHost
{
    public static string EventName(string root) => "DNF115Console.Stop." + Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(root.ToUpperInvariant())));

    public static void Start(AppPaths p, string config, string client)
    {
        using var _ = Process.Start(new ProcessStartInfo(AppInfo.ExecutablePath, Self("--host-server", p.Root, config, client))
        { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = p.ServerRoot });
    }

    /// <summary>开发时用 dotnet xxx.dll 运行，入口 dll 要带上。</summary>
    static string Self(params string[] args)
    {
        bool dotnet = Path.GetFileNameWithoutExtension(AppInfo.ExecutablePath).Equals("dotnet", StringComparison.OrdinalIgnoreCase);
        return AppInfo.Arguments(dotnet ? [Path.Combine(AppContext.BaseDirectory, "DnfConsole.dll"), .. args] : args);
    }

    /// <summary>请托管进程正常停服。返回 false 表示这个服务端不是控制台开的。</summary>
    public static bool RequestStop(string root)
    {
        if (!EventWaitHandle.TryOpenExisting(EventName(root), out var stop)) return false;
        using (stop) return stop.Set();
    }

    public static int Run(string root, string config, string client)
    {
        var p = new AppPaths { Root = root };
        using var stop = new EventWaitHandle(false, EventResetMode.AutoReset, EventName(root), out bool mine);
        if (!mine) return 5; // 已经有一个在托管
        Directory.CreateDirectory(p.LogDir);
        using var log = new StreamWriter(new FileStream(p.ServerOut, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete), new UTF8Encoding(false)) { AutoFlush = true };
        void Write(string? line)
        {
            // 封包明细服务端自己会记；登录令牌不再多留一份
            if (line == null || line.Contains(" PACKET ") || line.Contains("尚无处理器")) return;
            lock (log) log.WriteLine(Regex.Replace(line, "(token=)[0-9a-fA-F]+", "$1<隐藏>"));
        }
        var info = new ProcessStartInfo(p.HostExe, AppInfo.Arguments("--config", config, "--client-directory", client, "--launcher-control"))
        {
            WorkingDirectory = p.ServerRoot, UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        info.Environment["DNF115CN_TUTORIAL_SKIP"] = "1"; // 和旧管理器一致，见 Cn115TutorialSkip
        using var server = new Process { StartInfo = info };
        server.OutputDataReceived += (_, e) => Write(e.Data);
        server.ErrorDataReceived += (_, e) => Write(e.Data);
        server.Start(); server.BeginOutputReadLine(); server.BeginErrorReadLine();
        while (!server.WaitForExit(300))
            if (stop.WaitOne(0))
                try { server.StandardInput.WriteLine("stop"); server.StandardInput.Flush(); } catch (IOException) { }
        server.WaitForExit();
        Write($"[托管] 服务端已退出，退出码 {server.ExitCode}");
        return server.ExitCode;
    }
}
