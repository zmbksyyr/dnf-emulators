using System.IO.Compression;

namespace Dnf100;

/// <summary>
/// 随控制台和登录器一起发布的客户端插件。编译时由 Tool\Pack-Plugins.ps1 打成一个 zip 嵌进程序，启动游戏前释放到客户端。
/// 关掉的插件不释放也不加载，客户端里已有的文件不删。
/// </summary>
internal static class Plugins
{
    public const string Assist = "assist", Kill = "kill", Wide = "wide", Ime = "ime", Duel = "duel";

    public sealed class Info
    {
        public string Key = "", Name = "", Text = "";
        public string[] Files = Array.Empty<string>();
    }

    public static readonly Info[] All =
    {
        new() { Key = Assist, Name = "内辅和自循环商店", Text = "一键拾取、出售、分解、顺图、按键连发，游戏左上角「内辅」「商店」「回收」", Files = new[] { "DnfDebug/DnfAssist.dll", "DnfDebug/RapidInputHelper.exe" } },
        new() { Key = Kill, Name = "秒杀", Text = "秒杀、清房、无敌、速度、技能无冷却、面板属性，进游戏后点「秒杀」打开", Files = new[] { "DnfDebug/DnfDebug.dll" } },
        new() { Key = Wide, Name = "真 16:9 宽屏", Text = "手动开启时切换到 16:9，重登保留游戏内分辨率", Files = new[] { "ClientEnhancement/" } },
        new() { Key = Ime, Name = "输入法修复", Text = "修复部分输入法打不了字，候选框跟随光标", Files = new[] { "DnfDebug/DnfIme.dll" } },
        new() { Key = Duel, Name = "决斗优化", Text = "缩短决斗场同步的等待时间", Files = new[] { "DnfDebug/DnfDuel.dll" } },
    };

    /// <summary>服主没有指定时登录器带的插件：除了秒杀都带。</summary>
    public static string[] LoginDefault => All.Select(p => p.Key).Where(k => k != Kill).ToArray();

    /// <summary>把开启的插件放进客户端，内容相同的不重写。放不进去的只记日志，不拦着进游戏。</summary>
    public static void Release(string client, ICollection<string> on, Action<string> log)
    {
        using var pack = typeof(Plugins).Assembly.GetManifestResourceStream("plugins.zip");
        if (pack == null) { log("插件：这个版本没有附带插件，只使用客户端里已有的。"); return; }
        using var zip = new ZipArchive(pack, ZipArchiveMode.Read);
        var names = new List<string>();
        foreach (var plugin in All.Where(p => on.Contains(p.Key)))
        {
            var entries = zip.Entries.Where(e => e.Name.Length > 0 && plugin.Files.Any(f => f.EndsWith("/", StringComparison.Ordinal) ? e.FullName.StartsWith(f, StringComparison.Ordinal) : e.FullName == f)).ToArray();
            if (entries.Length == 0) { log($"插件：没有附带「{plugin.Name}」。"); continue; }
            try { foreach (var entry in entries) Write(entry, Path.Combine(client, entry.FullName.Replace('/', '\\'))); names.Add(plugin.Name); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log($"插件：「{plugin.Name}」没能放进客户端：{e.Message}"); }
        }
        if (names.Count > 0) log("插件已放进客户端：" + string.Join("、", names));
    }

    static void Write(ZipArchiveEntry entry, string target)
    {
        using var memory = new MemoryStream();
        using (var from = entry.Open()) from.CopyTo(memory);
        byte[] fresh = memory.ToArray();
        if (File.Exists(target) && new FileInfo(target).Length == fresh.Length && File.ReadAllBytes(target).SequenceEqual(fresh)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllBytes(target, fresh);
    }
}
