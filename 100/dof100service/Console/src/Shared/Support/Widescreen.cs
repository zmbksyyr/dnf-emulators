using System.Security.Cryptography;
using System.Text;

namespace Dnf100;

/// <summary>
/// 真 16:9 宽屏的开关。画面由成品服的增强模块 DNF100CN.ClientEnhancement.dll 处理（启动器加载），它只在 16:9 分辨率下生效；
/// 这里负责把模块放进客户端、进游戏前改好 DNF.cfg。游戏退出时会写回 DNF.cfg，所以只能在游戏没运行时改。
/// </summary>
internal static class Widescreen
{
    public const string Dll = "DNF100CN.ClientEnhancement.dll", Folder = "ClientEnhancement";
    public const string Sha256 = "484F14925504A86DB0AC1D64A9D97DB06A274DBE0FA8BB02CC1E718C3DE7686B";
    const string Mode = "CONFIG_COMMON_SCREEN_MODE", OrgMode = "CONFIG_ORG_SCREEN_MODE", Width = "CONFIG_COMMON_RESIZE_WIDTH", Height = "CONFIG_COMMON_RESIZE_HEIGHT";
    static readonly string[] Keys = { Mode, OrgMode, Width, Height };
    static readonly string[] Wide = { "13", "13", "1067", "600" };

    public static bool Installed(string client) => client.Length > 0 && File.Exists(Path.Combine(client, Folder, Dll));

    /// <summary>客户端里没有增强模块时，从旁边的文件夹（例如解压好的成品服）复制一份。找不到返回 false。</summary>
    public static bool Install(string client)
    {
        if (Installed(client)) return true;
        var parent = Directory.GetParent(Path.GetFullPath(client).TrimEnd('\\', '/'));
        if (parent == null) return false;
        IEnumerable<string> near;
        try { near = Directory.GetDirectories(parent.FullName); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        foreach (string source in near.Select(d => Path.Combine(d, Folder)))
        {
            if (!File.Exists(Path.Combine(source, Dll)) || Hash(Path.Combine(source, Dll)) != Sha256) continue;
            string target = Path.Combine(client, Folder), shaders = Path.Combine(source, "Shaders");
            Directory.CreateDirectory(Path.Combine(target, "Shaders"));
            if (Directory.Exists(shaders))
                foreach (string file in Directory.GetFiles(shaders, "*.fxo")) File.Copy(file, Path.Combine(target, "Shaders", Path.GetFileName(file)), true);
            File.Copy(Path.Combine(source, Dll), Path.Combine(target, Dll), true);
            return true;
        }
        return false;
    }

    static string Hash(string path)
    {
        using var sha = SHA256.Create();
        using var file = File.OpenRead(path);
        return BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "");
    }

    static string DefaultConfig => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "LocalLow", "DNF", "DNF.cfg");

    /// <summary>
    /// 普通登录保留游戏内保存的分辨率。只有手动开启插件时才切一次 16:9。
    /// 返回值是关闭插件时可还原的设置，玩家另选分辨率后清空。
    /// </summary>
    public static string Apply(string client, bool on, string saved, string? config = null, bool switchToWide = false)
    {
        if (on)
        {
            string flag = Path.Combine(client, Folder, "true_widescreen.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(flag)!);
            File.WriteAllText(flag, "1\r\n", Encoding.ASCII);
        }
        if (saved.Length == 0 && !(on && switchToWide)) return "";
        config ??= DefaultConfig;
        if (!File.Exists(config)) throw new IOException("还没有游戏设置，请先进一次游戏。");
        // DNF.cfg 混有非 UTF-8 的旧内容。Latin-1 每个字符对应一个字节，原样读写不会弄坏别的行。
        var latin = Encoding.GetEncoding(28591);
        var lines = latin.GetString(File.ReadAllBytes(config)).Split('\n').ToList();
        int start = lines.FindIndex(l => l.Trim() == "[DNF COMMON]");
        if (start < 0) throw new IOException("游戏设置文件不完整，请先进一次游戏。");
        int end = lines.FindIndex(start + 1, l => l.StartsWith("[", StringComparison.Ordinal));
        if (end < 0) end = lines.Count;
        int At(string key) => lines.FindIndex(start, end - start, l => l.StartsWith(key + "=", StringComparison.Ordinal));
        string Read(string key) => At(key) is >= 0 and var i ? lines[i].Substring(key.Length + 1).Trim() : "";

        string[] now = Keys.Select(Read).ToArray(), next;
        if (on)
        {
            if (now.SequenceEqual(Wide)) return saved;
            if (!switchToWide) return "";
            // 手动开启前已是 16:9 的，保留玩家的窗口尺寸。
            if (int.TryParse(now[2], out int w) && int.TryParse(now[3], out int h) && h > 0 && Math.Abs(w * 9 - h * 16) <= 16) return "";
            saved = string.Join(",", now);
            next = Wide;
        }
        else
        {
            next = saved.Split(',');
            saved = "";
            // 关掉以后玩家可能已经在游戏里另选了分辨率，只还原我们写进去的那一套
            if (next.Length != Keys.Length || !now.SequenceEqual(Wide)) return "";
        }
        string eol = lines[start].EndsWith("\r", StringComparison.Ordinal) ? "\r" : "";
        for (int k = 0; k < Keys.Length; k++)
        {
            int i = At(Keys[k]);
            string line = Keys[k] + "=" + next[k] + eol;
            if (next[k].Length == 0) { if (i >= 0) { lines.RemoveAt(i); end--; } }
            else if (i >= 0) lines[i] = line;
            else { lines.Insert(start + 1, line); end++; }
        }
        string temp = config + ".wide.tmp";
        try
        {
            File.WriteAllBytes(temp, latin.GetBytes(string.Join("\n", lines)));
            File.Replace(temp, config, null);
        }
        finally { UpdateFeed.TryDelete(temp); }
        return saved;
    }
}
