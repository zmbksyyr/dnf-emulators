using System.Diagnostics;

namespace Dnf115;

/// <summary>公开版通过常规进程启动客户端，不携带任何账号或密钥。</summary>
internal sealed class GameRun
{
    const int WindowSeconds = 240;
    /// <summary>0 = 窗口已出现，其余是失败。</summary>
    public Task<int> Exit { get; }
    public double Percent { get; private set; } = 5;
    public string Step { get; private set; } = "正在检查游戏文件";
    public string LastError { get; private set; } = "";
    public int WindowPid { get; private set; }
    public DateTime Opened { get; } = DateTime.Now;
    volatile bool _cancelled;
    static readonly System.Collections.Concurrent.ConcurrentDictionary<int, Process> Started = new();

    public GameRun(string client, Action<string> log) => Exit = Task.Run(() => Run(client, log));

    int Run(string client, Action<string> log)
    {
        Process? game = null;
        try
        {
            if (Problem(client) is { } bad) { LastError = bad; return 2; }
            if (_cancelled) return -1;
            Percent = 20; Step = "正在启动游戏";
            var start = new ProcessStartInfo(Path.Combine(client, "DNF.exe"))
            {
                WorkingDirectory = client,
                UseShellExecute = false
            };
            game = Process.Start(start) ?? throw new InvalidOperationException("无法打开游戏。");
            Step = "正在等待游戏窗口";
            var clock = Stopwatch.StartNew();
            while (clock.Elapsed.TotalSeconds < WindowSeconds)
            {
                if (_cancelled) { Kill(game); return -1; }
                if (game.HasExited) { LastError = "游戏已退出，请检查客户端。"; return 3; }
                game.Refresh();
                if (game.MainWindowHandle != IntPtr.Zero)
                {
                    WindowPid = game.Id;
                    Started[WindowPid] = game;
                    Percent = 100;
                    Step = "客户端已打开";
                    return 0;
                }
                Percent = Math.Min(95, 30 + clock.Elapsed.TotalSeconds * 1.5);
                Thread.Sleep(250);
            }
            Kill(game);
            LastError = $"等了 {WindowSeconds / 60} 分钟，游戏窗口还没出现，已关闭这次启动。";
            return 4;
        }
        catch (Exception e) { LastError = e.Message; log("启动失败：" + e); return 1; }
        finally { if (WindowPid == 0) game?.Dispose(); }
    }

    static void Kill(Process p) { try { p.Kill(); p.WaitForExit(5000); } catch { } }

    /// <summary>取消：只结束这次拉起的窗口，不碰已经在玩的。</summary>
    public void Cancel()
    {
        _cancelled = true;
        try { Exit.Wait(8000); } catch { }
    }

    public string Explain() => LastError.Length > 0 ? LastError : "游戏未能启动，请导出诊断包反馈。";

    /// <summary>本程序管的游戏文件夹。只认从这里打开的 DNF.exe，电脑上别的版本的 DNF 不碰。</summary>
    public static string Client { get; set; } = "";

    public static int[] Pids()
    {
        foreach (var item in Started)
        {
            try { if (item.Value.HasExited && Started.TryRemove(item.Key, out var closed)) closed.Dispose(); }
            catch (InvalidOperationException) { } // 另一个状态刷新已回收该进程。
        }
        return Started.Keys.ToArray();
    }

    public static bool Running() => Pids().Length != 0;

    public static void KillGame()
    {
        foreach (var game in Started.Values) Kill(game);
    }

#if PLAYER_LAUNCHER
    // 玩家把登录器和 DNF.exe 放在一起即可。登录前和启动前使用相同的检查。
    public static string? Problem(string? folder) =>
        !string.IsNullOrEmpty(folder) && File.Exists(Path.Combine(folder!, "DNF.exe"))
            ? null : "未找到 DNF.exe。请将登录器和 DNF.exe 放在同一文件夹。";
#else
    /// <summary>控制台本机进游戏时仍需找到完整的 115 客户端。</summary>
    public static string? Problem(string? folder)
    {
        string exe = Path.Combine(folder ?? "", "DNF.exe");
        if (string.IsNullOrEmpty(folder) || !File.Exists(exe)) return "所选文件夹里没有 DNF.exe，请重新选择。";
        if (!Is115(exe)) return "这不是 DOF 115 台改客户端，请重新选择。";
        return File.Exists(Path.Combine(folder!, "Script.pvf")) && File.Exists(Path.Combine(folder!, "sk.dat")) ? null : "客户端不完整，缺少 Script.pvf 或 sk.dat。";
    }

    /// <summary>115 级客户端的文件版本是 56.x（100 级是 37.x），避免认错。</summary>
    static bool Is115(string exe) { try { return FileVersionInfo.GetVersionInfo(exe).FileMajorPart == 56; } catch { return false; } }

    /// <summary>在文件夹里找 115 级客户端：本层，或往下几层。</summary>
    public static string? FindClient(string? folder, int depth = 3)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return null;
        // 联机包的 Server/ClientData 也含三份源文件，但不是可运行的完整游戏。
        if (Directory.Exists(Path.Combine(folder!, "ImagePacks2")) && Problem(folder) == null) return folder;
        if (depth <= 0) return null;
        try { foreach (var d in Directory.GetDirectories(folder!)) if (FindClient(d, depth - 1) is { } hit) return hit; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return null;
    }
#endif
}
