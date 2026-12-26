using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace FreshRoot;

internal static class ServerUpdates
{
    private static string Tool(string root) => Path.Combine(root, "tools", "server_update.py");
    private static string Cache(string root) => Path.Combine(root, "runtime", "server-update");

    // Only the normal release in this installation can replace itself.
    private static bool NormalRelease(string root) =>
        string.Equals(typeof(ServerUpdates).Assembly.Location,
            Path.GetFullPath(Path.Combine(root, "src", "FreshRoot", "bin", "Release", "net10.0", "FreshRoot.dll")),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static int Interval(string root, FileLog log)
    {
        if (!File.Exists(Tool(root))) return 0;
        string config = Path.Combine(root, "server-update.json");
        if (!File.Exists(config)) return 15;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(config));
            var options = doc.RootElement;
            if (options.TryGetProperty("enabled", out var on) && !on.GetBoolean()) return 0;
            return options.TryGetProperty("intervalMinutes", out var n) ? Math.Clamp(n.GetInt32(), 1, 1440) : 15;
        }
        catch (Exception e)
        {
            log.Write("server-update invalid server-update.json " + e.GetType().Name);
            return 0;
        }
    }

    // A server launched by the manager may inherit a different PATH from
    // the interactive shell. Retry only if Windows could not start Python.
    // Never retry a tool that did start: apply may have changed files.
    private static Process StartWorker(ProcessStartInfo info, FileLog log)
    {
        try { return Process.Start(info) ?? throw new InvalidOperationException(); }
        catch (Win32Exception e) when (OperatingSystem.IsWindows() && e.NativeErrorCode is 2 or 3 or 1920)
        {
            log.Write($"server-update python.exe unavailable (Win32 {e.NativeErrorCode}), trying py.exe -3");
            info.FileName = "py.exe";
            info.ArgumentList.Insert(0, "-3");
            return Process.Start(info) ?? throw new InvalidOperationException();
        }
    }

    private static async Task<(bool ok, string message)> Invoke(string root, FileLog log, string mode, CancellationToken stop)
    {
        try
        {
            var info = new ProcessStartInfo(OperatingSystem.IsWindows() ? "python.exe" : "python3")
            {
                WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            info.ArgumentList.Add("-I");
            info.ArgumentList.Add(Tool(root));
            info.ArgumentList.Add(mode);
            info.Environment["GIT_TERMINAL_PROMPT"] = "0";
            using var worker = StartWorker(info, log);
            var output = worker.StandardOutput.ReadToEndAsync();
            var errors = worker.StandardError.ReadToEndAsync();
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
            limit.CancelAfter(TimeSpan.FromMinutes(mode == "check" ? 15 : 2));
            try { await worker.WaitForExitAsync(limit.Token); }
            catch (OperationCanceledException)
            {
                if (!worker.HasExited) worker.Kill(entireProcessTree: true);
                throw;
            }
            string message = (await output).Trim();
            await errors; // Git or credential helper diagnostics may include secrets.
            log.Write("server-update " + mode + " exit=" + worker.ExitCode + " " + message);
            return (worker.ExitCode == 0, message);
        }
        catch (Win32Exception e)
        {
            if (!stop.IsCancellationRequested)
                log.Write($"server-update {mode} failed: Win32 {e.NativeErrorCode}, check Python 3.10+ (python.exe or py.exe -3) and working directory");
            return (false, "");
        }
        catch (Exception e)
        {
            if (!stop.IsCancellationRequested) log.Write("server-update " + mode + " failed: " + e.GetType().Name);
            return (false, "");
        }
    }

    internal static async Task<int> Check(string root, FileLog log) =>
        (await Invoke(root, log, "check", CancellationToken.None)).ok ? 0 : 1;

    internal static async Task Monitor(string root, FileLog log, CancellationToken token)
    {
        if (!NormalRelease(root)) return;
        try
        {
            while (!token.IsCancellationRequested && Interval(root, log) is > 0 and var minutes)
            {
                await Invoke(root, log, "check", token);
                await Task.Delay(TimeSpan.FromMinutes(minutes), token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception e) { log.Write("server-update monitor stopped: " + e.GetType().Name); }
    }

    internal static async Task<int?> BeforeStart(string root, FileLog log, string[] args)
    {
        if (!NormalRelease(root)) return null;
        string journal = Path.Combine(Cache(root), "installing.json");
        bool recovery = File.Exists(journal);
        if (!recovery && (!File.Exists(Path.Combine(Cache(root), "pending.json")) || Interval(root, log) == 0))
            return null;
        string pid = Path.Combine(root, "state", "server.pid");
        if (File.Exists(pid) && int.TryParse(File.ReadAllText(pid), out int id))
        {
            try
            {
                using var running = Process.GetProcessById(id);
                if (!running.HasExited && running.ProcessName is "dotnet" or "FreshRoot")
                {
                    log.Write("server-update deferred: instance running");
                    return 1;
                }
            }
            catch (ArgumentException) { }
        }
        var result = await Invoke(root, log, "apply", CancellationToken.None);
        if (File.Exists(journal))
        {
            log.Write("server-update unfinished recovery, refusing mixed binaries");
            return 1;
        }
        if (!result.ok || !recovery && !result.message.StartsWith("INSTALLED ", StringComparison.Ordinal))
            return null;

        // A loaded assembly stays mapped on Windows. The child loads the replaced DLL
        // and owns server.pid. Wait for it so existing one-click launchers still work.
        var info = new ProcessStartInfo("dotnet") { UseShellExecute = false, WorkingDirectory = root };
        info.ArgumentList.Add(typeof(ServerUpdates).Assembly.Location);
        foreach (string arg in args) info.ArgumentList.Add(arg);
        using var child = Process.Start(info) ?? throw new InvalidOperationException("Cannot reload server");
        await child.WaitForExitAsync();
        return child.ExitCode;
    }
}
