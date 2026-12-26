using System.Diagnostics;
using System.Text;

namespace Dnf100;

/// <summary>用本程序自己的隐藏子进程（--launcher）启动游戏，并把过程翻译成进度。</summary>
internal sealed class GameRun
{
    readonly TaskCompletionSource<bool> _window = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task<int> Exit { get; }
    /// <summary>0 到 100，只算启动游戏这一段。</summary>
    public double Percent { get; private set; } = 5;
    public string Step { get; private set; } = "正在检查游戏文件";
    /// <summary>启动器说的最后一个错误原文，给诊断用。</summary>
    public string LastError { get; private set; } = "";
    Process? _process;

    public int WindowPid { get; private set; }
    readonly bool _additional;
    readonly HashSet<int> _started = new();
    volatile bool _cancelled;

    public GameRun(string client, string? ticket, int? channelPort, Action<string> log, bool additional = false, bool widescreen = false, bool filterTpHelper = true, IEnumerable<string>? plugins = null)
    {
        _additional = additional;
        var args = new List<string> { "--launcher", client };
        // 以 dotnet xxx.dll 运行时程序路径是 dotnet.exe，要把入口 dll 带上。
        if (Path.GetFileNameWithoutExtension(UpdateFeed.ExecutablePath).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            args.Insert(0, Path.GetFullPath(Environment.GetCommandLineArgs()[0]));
        if (additional) args.Add("--multi");
        if (widescreen) args.Add("--enhance");
        if (plugins != null)
        {
            string only = string.Join(",", plugins.Where(p => p != Plugins.Wide));
            args.Add("--plugins"); args.Add(only.Length > 0 ? only : "none");
        }
        if (!filterTpHelper) args.Add("--no-tp-helper-filter");
        if (ticket != null) { args.Add("--ticket"); args.Add(ticket); }
        if (channelPort is { } port) { args.Add("--channel-port"); args.Add(port.ToString()); }
        Exit = Task.Run(async () =>
        {
            try
            {
                using var p = new Process
                {
                    StartInfo = new ProcessStartInfo(UpdateFeed.ExecutablePath, UpdateFeed.Arguments(args.ToArray()))
                    {
                        WorkingDirectory = AppContext.BaseDirectory, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                        StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
                    },
                };
                p.OutputDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) { log("启动器: " + Strip(e.Data!)); Read(e.Data!); } };
                p.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) { log("启动器错误: " + e.Data); LastError = e.Data!; } };
                if (_cancelled) return -1;
                p.Start(); p.BeginOutputReadLine(); p.BeginErrorReadLine();
                _process = p;
                if (_cancelled) try { p.Kill(); } catch { }
                await Task.Run(p.WaitForExit).ConfigureAwait(false);
                _process = null;
                log("启动器退出码 " + p.ExitCode);
                return p.ExitCode;
            }
            catch (Exception e) { LastError = e.Message; log("启动器没能运行: " + e.Message); return -1; }
            finally { _window.TrySetResult(false); }
        });
    }

    /// <summary>等到游戏窗口出来。启动器先退出时看它是不是成功。</summary>
    public async Task<bool> WaitWindow() => await _window.Task.ConfigureAwait(false) || await Exit.ConfigureAwait(false) == 0;

    /// <summary>取消：停掉还没干完的启动器，再结束这次拉起的游戏。</summary>
    public void Cancel()
    {
        _cancelled = true;
        try { _process?.Kill(); } catch { }
        try { Exit.Wait(3000); } catch { }
        if (!_additional) { KillGame(); return; }
        // 不能用“目录里所有进程”取消第二次启动，尤其是首个窗口还在城镇时。
        foreach (var p in Mine())
            using (p) lock (_started) if (_started.Contains(p.Id)) try { p.Kill(); } catch { }
    }

    /// <summary>本程序管的游戏文件夹。只认从这里打开的 DNF.exe，电脑上别的版本的 DNF 不碰。</summary>
    public static string Client { get; set; } = "";

    static List<Process> Mine()
    {
        var mine = new List<Process>();
        string exe = Client.Length > 0 ? Path.GetFullPath(Path.Combine(Client, "DNF.exe")) : "";
        foreach (var p in Process.GetProcessesByName("DNF"))
            if (exe.Length > 0 && MiniLauncherHost.IsImage(p.Id, exe)) mine.Add(p); else p.Dispose();
        return mine;
    }

    public static void KillGame()
    {
        foreach (var p in Mine())
            using (p) try { p.Kill(); p.WaitForExit(5000); } catch { }
    }

    public static int[] Pids()
    {
        var list = Mine();
        var ids = list.Select(p => p.Id).ToArray();
        foreach (var p in list) p.Dispose();
        return ids;
    }
    public static bool Running() => Pids().Length != 0;

    void Read(string line)
    {
        void At(double percent, string step) { if (percent > Percent) { Percent = percent; Step = step; } }
        string message = Strip(line);
        const string started = "Started DNF bootstrap PID ", child = "New DNF process PID ", window = "Game window detected: PID ";
        if (message.StartsWith(started) || message.StartsWith(child) || message.StartsWith(window))
        {
            int offset = message.StartsWith(window) ? window.Length : message.StartsWith(child) ? child.Length : started.Length;
            if (int.TryParse(message.Substring(offset).Split(' ')[0], out int pid))
            {
                lock (_started) _started.Add(pid);
                if (message.StartsWith(window)) WindowPid = pid;
            }
        }
        if (line.Contains("ERROR")) LastError = Strip(line);
        if (line.Contains("正在生成")) At(15, "首次启动，正在建立资源索引");
        else if (line.Contains("TCLS patch installed")) At(60, "正在等待游戏窗口");
        else if (line.Contains("Loopback channel selection enabled")) At(70, "正在等待游戏窗口");
        else if (line.Contains("Started DNF") || line.Contains("Launch")) At(30, "正在启动游戏");
        else if (line.Contains("Game window detected")) { At(100, "游戏已启动"); _window.TrySetResult(true); }
    }

    static string Strip(string line) => line.Length > 13 && line[2] == ':' && line[5] == ':' && line[8] == '.' && line[12] == ' ' ? line.Substring(13) : line;

    /// <summary>把启动器的错误原文说成人话。</summary>
    public string Explain()
    {
        string e = LastError;
        if (e.Contains("mismatch") || e.Contains("pinned")) return "客户端版本不符，需要 100 级版本（37.9.13）。";
        if (e.Contains("administrator")) return "请以管理员身份运行。";
        if (e.Contains("already") && e.Contains("DNF")) return "游戏已在运行，请先关闭。";
        if (_additional) return "新窗口未能连接游戏服。请查看启动日志，原窗口不会被关闭。";
        var all = Process.GetProcessesByName("DNF");
        foreach (var p in all) p.Dispose();
        if (all.Length > 0) return "检测到其他版本的 DNF 正在运行，请关闭后重试。";
        return "游戏未能启动，请导出诊断包反馈。";
    }

    /// <summary>在文件夹里找 DNF.exe：本层，或往下 3 层。</summary>
    public static string? FindClient(string? folder, int depth = 3)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return null;
        if (File.Exists(Path.Combine(folder!, "DNF.exe"))) return folder;
        if (depth <= 0) return null;
        try { foreach (var d in Directory.GetDirectories(folder!)) if (FindClient(d, depth - 1) is { } hit) return hit; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return null;
    }
}

/// <summary>两个程序共用的隐藏命令行入口。</summary>
internal static class Boot
{
    public static int? Handle(string[] args, string logDirectory)
    {
        if (args.Length > 0 && args[0] == "--npk-index") return NpkIndexCache.RunCommand(args);
        MiniLauncherHost.LogDirectory = logDirectory;
        if (args.Length >= 2 && args[0] == "--launcher") return MiniLauncherHost.Run(new[] { "--client", args[1] }.Concat(args.Skip(2)).ToArray());
        // 启动器留下的隐藏后台进程：等游戏加载 ACE-PBC 后打补丁，游戏退出时还原文件。
        if (args.Length == 2 && args[0] == "--ace-watch" && int.TryParse(args[1], out int pid)) return MiniLauncherHost.WatchAce(pid);
        return null;
    }
}
