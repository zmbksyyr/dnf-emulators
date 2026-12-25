using System.Diagnostics;

namespace Dnf115;

/// <summary>程序自己的版本、路径和命令行拼接。</summary>
internal static class AppInfo
{
    public static string CurrentText { get; } = (typeof(AppInfo).Assembly.GetName().Version ?? new Version(0, 0, 0)).ToString(3);
    public static string ExecutablePath => Process.GetCurrentProcess().MainModule?.FileName ?? throw new InvalidOperationException("找不到程序自己的路径。");

    public static bool TryDelete(string path)
    {
        try { File.Delete(path); return !File.Exists(path); } catch { return false; }
    }

    /// <summary>按 Windows 规则给命令行参数加引号（net48 没有 ArgumentList）。</summary>
    public static string Arguments(params string[] args) => string.Join(" ", args.Select(arg =>
    {
        if (arg.Length > 0 && arg.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return arg;
        var text = new System.Text.StringBuilder("\"");
        int slashes = 0;
        foreach (char c in arg)
        {
            if (c == '\\') { slashes++; continue; }
            text.Append('\\', c == '"' ? slashes * 2 + 1 : slashes).Append(c);
            slashes = 0;
        }
        return text.Append('\\', slashes * 2).Append('"').ToString();
    }));
}
