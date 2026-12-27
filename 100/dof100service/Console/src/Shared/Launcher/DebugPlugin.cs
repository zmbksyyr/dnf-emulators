using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

/// <summary>
/// 可选插件（客户端目录 DnfDebug）：DnfAssist.dll 是内辅，DnfDebug.dll 是秒杀等调试功能，DnfIme.dll 修复台湾等输入法打不了字，DnfDuel.dll 缩短决斗同步的攒包间隔。给了名单（--plugins）只加载名单里的，没给就有哪个加载哪个。
/// 加载方式与 QuickTestLoader 相同：只对游戏主窗口线程挂一次 WH_GETMESSAGE 线程钩子，
/// 由游戏自己的消息线程装入 DLL；DLL 在 DllMain 中把自己钉住并启动，随后立即取消钩子。
/// 不创建远程线程，不写游戏内存。
/// </summary>
internal static class DebugPlugin
{
    internal const string FolderName = "DnfDebug";
    private const string HookExport = "DnfDebugGetMsgHook";
    private const int WhGetMessage = 3;

    internal static void TryLoad(int pid, string clientDirectory, string[]? only, Action<string> log)
    {
        foreach (var (key, name, file) in new[] { (Dnf100.Plugins.Ime, "输入法", "DnfIme.dll"), (Dnf100.Plugins.Duel, "决斗", "DnfDuel.dll"), (Dnf100.Plugins.Assist, "内辅", "DnfAssist.dll"), (Dnf100.Plugins.Kill, "秒杀", "DnfDebug.dll") })
        {
            if (only != null && !only.Contains(key)) continue;
            string dll = Path.Combine(clientDirectory, FolderName, file);
            if (!File.Exists(dll)) continue;
            try { Load(pid, dll, name, log); }
            catch (Exception error) { log($"{name}: 加载失败（不影响游戏）：" + error.Message); }
        }
    }

    private static void Load(int pid, string dll, string name, Action<string> log)
    {
        string ready = Path.Combine(Path.GetDirectoryName(dll)!, $"{Path.GetFileNameWithoutExtension(dll).ToLowerInvariant()}.log");
        IntPtr window = IntPtr.Zero;
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromSeconds(15))
        {
            using Process game = Process.GetProcessById(pid);
            game.Refresh();
            window = game.MainWindowHandle;
            if (window != IntPtr.Zero) break;
            Thread.Sleep(200);
        }
        if (window == IntPtr.Zero) { log(name + ": 未找到游戏主窗口，跳过加载。"); return; }
        uint thread = GetWindowThreadProcessId(window, out uint owner);
        if (thread == 0 || owner != (uint)pid) { log(name + ": 游戏主窗口线程无效，跳过加载。"); return; }

        // 本进程装入只为取得钩子过程地址；DllMain 发现宿主不是 DNF.exe 时什么也不做。
        IntPtr module = LoadLibraryW(dll);
        if (module == IntPtr.Zero) throw new InvalidOperationException($"LoadLibrary Win32={Marshal.GetLastWin32Error()}");
        IntPtr hook = IntPtr.Zero;
        try
        {
            IntPtr proc = GetProcAddress(module, HookExport);
            if (proc == IntPtr.Zero) throw new InvalidOperationException("DLL 缺少导出 " + HookExport + "（需要 v13 及以上）");
            hook = SetWindowsHookExW(WhGetMessage, proc, module, thread);
            if (hook == IntPtr.Zero) throw new InvalidOperationException($"SetWindowsHookEx Win32={Marshal.GetLastWin32Error()}");
            clock.Restart();
            while (clock.Elapsed < TimeSpan.FromSeconds(10) && !Ready(ready, pid))
            {
                PostMessageW(window, 0 /* WM_NULL */, IntPtr.Zero, IntPtr.Zero);
                Thread.Sleep(100);
            }
            log(Ready(ready, pid)
                ? $"{name}: 已加载到 PID {pid}（{dll}）" + (name is "输入法" or "决斗" ? "。" : "，点游戏左上角的按钮打开。")
                : name + ": 10 秒内未确认加载，可重启游戏再试。");
        }
        finally
        {
            if (hook != IntPtr.Zero) UnhookWindowsHookEx(hook);
            FreeLibrary(module);
        }
    }

    // 每个插件只有一份日志，多开时各客户端共用；日志里有目标进程完整的 pid= 才算加载成功。
    private static bool Ready(string path, int pid)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            return Regex.IsMatch(reader.ReadToEnd(), $@"\bpid={pid}\b");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookExW(int id, IntPtr proc, IntPtr module, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr window, uint message, IntPtr w, IntPtr l);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern IntPtr LoadLibraryW(string path);
    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, ExactSpelling = true)] private static extern IntPtr GetProcAddress(IntPtr module, string name);
    [DllImport("kernel32.dll")] private static extern bool FreeLibrary(IntPtr module);
}
