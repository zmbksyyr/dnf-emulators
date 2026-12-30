using System;
using System.IO;

namespace MokeGM;

/// <summary>只记录固定阶段、异常类型和 HRESULT，禁止记录 URL、参数及异常正文。</summary>
internal static class AppLog
{
    private static readonly object Sync = new();
    internal static string Root { get; private set; } = "";
    internal static string BrowserRoot => Path.Combine(Root, "WebView");
    private static string FilePath => Path.Combine(Root, "app.log");

    // 路径相对程序目录解析，直接运行和通过连接脚本运行使用同一个配置。
    internal static void Initialize()
    {
        string install = AppContext.BaseDirectory;
        string setting = Path.Combine(install, "gm-data.path");
        string relative = "MokeGM.Open90";
        var info = new FileInfo(setting);
        if (info.Exists)
        {
            if (info.Length > 1024 || info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException();
            relative = File.ReadAllText(setting).Trim();
        }
        if (relative.Length == 0 || Path.IsPathRooted(relative) || relative.IndexOfAny([':', '\r', '\n', '\0']) >= 0)
            throw new InvalidDataException();
        var directory = new DirectoryInfo(Path.GetFullPath(relative, install));
        if (directory.Parent is null) throw new InvalidDataException();
        for (var part = directory; part != null; part = part.Parent)
            if (part.Exists && part.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new InvalidDataException();
        directory.Create();
        string log = Path.Combine(directory.FullName, "app.log");
        var file = new FileInfo(log);
        if (file.Exists && file.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new InvalidDataException();
        using (File.Open(log, FileMode.Append, FileAccess.Write, FileShare.ReadWrite)) { }
        Root = directory.FullName;
        var browser = new DirectoryInfo(BrowserRoot);
        if (browser.Exists && browser.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new InvalidDataException();
        browser.Create();
        // 仅影响当前 GM 及其子进程，不更改用户或系统环境变量。
        foreach (string name in new[] { "TEMP", "TMP", "TMPDIR" })
            Environment.SetEnvironmentVariable(name, Root, EnvironmentVariableTarget.Process);
        Environment.SetEnvironmentVariable("WEBVIEW2_USER_DATA_FOLDER", BrowserRoot, EnvironmentVariableTarget.Process);
    }

    public static string Failure(string stage, Exception error)
    {
        var cause = error.GetBaseException();
        string detail = $"{stage} / {cause.GetType().Name} / 0x{cause.HResult:X8}";
        Write(detail);
        return detail;
    }

    public static void Write(string message)
    {
        if (Root.Length == 0) return;
        try
        {
            lock (Sync)
            {
                var info = new FileInfo(FilePath);
                if (info.Exists && info.Attributes.HasFlag(FileAttributes.ReparsePoint)) return;
                if (info.Exists && info.Length > 64 * 1024) info.Delete();
                File.AppendAllText(FilePath,
                    $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{Environment.ProcessId}] {message}{Environment.NewLine}");
            }
        }
        catch
        {
            // 日志失败不影响运行中的控制台。
        }
    }
}
