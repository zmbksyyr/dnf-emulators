using System.Text;

namespace Dnf100;

/// <summary>
/// 进入游戏前把 37.9.13 客户端的窗口设为 16:9 的 1067×600，并打开成品增强模块已有的
/// ClientEnhancement\true_widescreen.txt 开关。模块本身仍由共享启动器加载；这里只做本机配置。
/// 游戏运行时不要改 DNF.cfg（游戏退出时会写回旧设置）。
/// </summary>
internal static class TrueWidescreen
{
    private static readonly (string Key, string Value)[] Common =
    [
        ("CONFIG_COMMON_SCREEN_MODE", "13"),
        ("CONFIG_ORG_SCREEN_MODE", "13"),
        ("CONFIG_COMMON_RESIZE_WIDTH", "1067"),
        ("CONFIG_COMMON_RESIZE_HEIGHT", "600"),
    ];

    internal static string DnfConfigPath =>
        Path.Combine(Environment.GetEnvironmentVariable("USERPROFILE") ?? "",
            "AppData", "LocalLow", "DNF", "DNF.cfg");

    internal static string FlagPath(string client) =>
        Path.Combine(client, "ClientEnhancement", "true_widescreen.txt");

    internal static void Enable(string client)
    {
        string config = DnfConfigPath;
        byte[] bytes = File.ReadAllBytes(config);
        // DNF.cfg 混有非 UTF-8 的旧角色段；Latin1 的每个字符与字节一一对应，只改 ASCII 键。
        string text = Encoding.Latin1.GetString(bytes);
        string newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        List<string> lines = [.. text.Split(["\r\n", "\n"], StringSplitOptions.None)];
        int start = lines.FindIndex(line => line.Trim() == "[DNF COMMON]");
        if (start < 0) throw new InvalidDataException("DNF.cfg 里没有 [DNF COMMON] 段。");
        int end = start + 1;
        while (end < lines.Count && !lines[end].StartsWith('[')) end++;

        foreach ((string key, string value) in Common)
        {
            int at = -1;
            for (int i = start + 1; i < end; i++)
                if (lines[i].StartsWith(key + "=", StringComparison.Ordinal)) { at = i; break; }
            if (at >= 0) lines[at] = key + "=" + value;
            else lines.Insert(end++, key + "=" + value);
        }

        string directory = Path.GetDirectoryName(config)!;
        string temporary = Path.Combine(directory, "DNF.cfg.s9wide." + Guid.NewGuid().ToString("N"));
        try
        {
            File.WriteAllBytes(temporary, Encoding.Latin1.GetBytes(string.Join(newline, lines)));
            File.Move(temporary, config, true);
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); } catch { }
        }

        string flag = FlagPath(client);
        Directory.CreateDirectory(Path.GetDirectoryName(flag)!);
        File.WriteAllText(flag, "1\r\n", Encoding.ASCII);
    }
}
