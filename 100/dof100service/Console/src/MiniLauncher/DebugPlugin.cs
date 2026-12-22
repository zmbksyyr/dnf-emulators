using System.Diagnostics;
using System.Runtime.InteropServices;

/// <summary>
/// 可选的本地调试插件（客户端目录 DnfDebug\DnfDebug.dll）。文件存在才加载，不存在直接跳过。
/// 加载方式与 QuickTestLoader 相同：只对游戏主窗口线程挂一次 WH_GETMESSAGE 线程钩子，
/// 由游戏自己的消息线程装入 DLL；DLL 在 DllMain 中把自己钉住并启动，随后立即取消钩子。
/// 不创建远程线程，不写游戏内存。
/// </summary>
internal static class DebugPlugin
{
    internal const string FolderName = "DnfDebug";
    internal const string DllName = "DnfDebug.dll";
    private const string HookExport = "DnfDebugGetMsgHook";
    private const int WhGetMessage = 3;

    internal static void TryLoad(int pid, string clientDirectory, Action<string> log)
    {
        string dll = Path.Combine(clientDirectory, FolderName, DllName);
        if (!File.Exists(dll)) return;
        try { Load(pid, dll, log); }
        catch (Exception error) { log("DnfDebug: 加载失败（不影响游戏）：" + error.Message); }
    }

    private static void Load(int pid, string dll, Action<string> log)
    {
        string ready = Path.Combine(Path.GetDirectoryName(dll)!, $"dnfdebug-{pid}.log");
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
        if (window == IntPtr.Zero) { log("DnfDebug: 未找到游戏主窗口，跳过加载。"); return; }
        uint thread = GetWindowThreadProcessId(window, out uint owner);
        if (thread == 0 || owner != (uint)pid) { log("DnfDebug: 游戏主窗口线程无效，跳过加载。"); return; }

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
            while (clock.Elapsed < TimeSpan.FromSeconds(10) && !File.Exists(ready))
            {
                PostMessageW(window, 0 /* WM_NULL */, IntPtr.Zero, IntPtr.Zero);
                Thread.Sleep(100);
            }
            log(File.Exists(ready)
                ? $"DnfDebug: 调试插件已加载到 PID {pid}（{dll}），按 End 打开内辅面板，所有功能默认关闭。"
                : "DnfDebug: 10 秒内未确认加载，可重启游戏再试。");
        }
        finally
        {
            if (hook != IntPtr.Zero) UnhookWindowsHookEx(hook);
            FreeLibrary(module);
        }
    }

    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookExW(int id, IntPtr proc, IntPtr module, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr window, uint message, IntPtr w, IntPtr l);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern IntPtr LoadLibraryW(string path);
    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, ExactSpelling = true)] private static extern IntPtr GetProcAddress(IntPtr module, string name);
    [DllImport("kernel32.dll")] private static extern bool FreeLibrary(IntPtr module);
}
