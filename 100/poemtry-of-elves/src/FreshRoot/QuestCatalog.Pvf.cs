using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FreshRoot;

// 任务主目录直接从 Script.pvf 的 list/quest.lst + .qst 解析，并经 PvfModuleCache 按指纹缓存。
public static partial class QuestCatalog
{
    private const int QuestCacheSchemaVersion = 2;

    public static int Warmup() => Quests.Value.Length;

    private static Quest[] LoadMainCatalog()
    {
        var cached = PvfModuleCache.LoadOrBuild<Quest[]>("quest-catalog", QuestCacheSchemaVersion, BuildQuestsFromPvf);
        if (cached != null) return cached;
        // PVF 不可用且库中也没有缓存时回退旧的嵌入快照，避免服务端启动后完全无任务目录。
        var asm = typeof(QuestCatalog).Assembly;
        using var input = asm.GetManifestResourceStream(asm.GetManifestResourceNames().Single(n => n.EndsWith(".quest-catalog.json") || n == "quest-catalog.json"))!;
        return JsonSerializer.Deserialize<Quest[]>(input) ?? Array.Empty<Quest>();
    }

    private static Quest[]? BuildQuestsFromPvf()
    {
        if (!PvfResources.TryGetList("list/quest.lst", out var entries)) return null;
        var list = new List<Quest>(entries.Count);
        foreach (var kv in entries)
        {
            if (!PvfResources.TryRead(kv.Value, out string text) || string.IsNullOrWhiteSpace(text)) continue;
            var quest = ParseQuest(kv.Key, kv.Value, text);
            if (quest != null) list.Add(quest);
        }
        return list.ToArray();
    }

    private static Quest? ParseQuest(uint id, string path, string text)
    {
        var sections = FirstSections(text);
        double[] level = Nums(SectionOf(sections, "level"));
        int min = level.Length > 0 ? (int)level[0] : -1;
        int max = level.Length > 1 ? (int)level[1] : -1;
        string job = ValueOf(sections, "job");
        string grade = ValueOf(sections, "grade");
        uint[] previous = Nums(SectionOf(sections, "pre required quest")).Select(v => (uint)v).ToArray();
        int grow = IntOf(sections, "grow type", -1);
        int stage = IntOf(sections, "grow number", -1);
        int chain = IntOf(sections, "job change quest", 0);
        int[][] targets = TargetCharacters(SectionOf(sections, "target character"));
        int[][] nonTargets = TargetCharacters(SectionOf(sections, "non target character"));
        bool eventTag = IntOf(sections, "event", 0) > 0;
        bool eventPath = IsEventPath(path);
        return new Quest(id, min, max, job, grade, previous, Array.Empty<uint>(), grow, stage, chain, targets, nonTargets, eventPath, eventTag);
    }

    private static bool IsEventPath(string path)
    {
        string norm = "/" + path.Replace('\\', '/').Trim('/').ToLowerInvariant();
        if (norm.Contains("/event/") || norm.StartsWith("/n_quest/event/")) return true;
        int slash = norm.LastIndexOf('/');
        string file = slash >= 0 ? norm[(slash + 1)..] : norm;
        return file.StartsWith("event_") || file.Contains("_event");
    }

    // 与旧快照一致：同一标签多次出现时取第一次（如多组 [pre required quest] 只保留首组）。
    private static Dictionary<string, string> FirstSections(string text)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? current = null;
        var buffer = new StringBuilder();
        bool capturing = false;
        foreach (string rawLine in text.Split('\n'))
        {
            string line = rawLine.TrimEnd('\r');
            string trim = line.Trim();
            if (trim.Length >= 2 && trim[0] == '[' && trim[^1] == ']')
            {
                if (trim[1] == '/')
                {
                    if (capturing && current != null) map.TryAdd(current, buffer.ToString().Trim());
                    capturing = false;
                    current = null;
                    buffer.Clear();
                    continue;
                }
                if (capturing && current != null) map.TryAdd(current, buffer.ToString().Trim());
                string tag = trim.Substring(1, trim.Length - 2).Trim();
                current = tag;
                buffer.Clear();
                capturing = !map.ContainsKey(tag);
                continue;
            }
            if (capturing && current != null) buffer.AppendLine(line);
        }
        if (capturing && current != null) map.TryAdd(current, buffer.ToString().Trim());
        return map;
    }

    private static string SectionOf(Dictionary<string, string> sections, string tag) =>
        sections.TryGetValue(tag, out string? value) ? value : "";

    private static string ValueOf(Dictionary<string, string> sections, string tag) =>
        SectionOf(sections, tag).Trim();

    private static int IntOf(Dictionary<string, string> sections, string tag, int dflt)
    {
        double[] nums = Nums(SectionOf(sections, tag));
        return nums.Length > 0 ? (int)nums[0] : dflt;
    }

    private static double[] Nums(string section)
    {
        if (string.IsNullOrEmpty(section)) return Array.Empty<double>();
        var list = new List<double>();
        foreach (Match m in Regex.Matches(section, @"-?\d+(?:\.\d+)?"))
            if (double.TryParse(m.Value, out double v)) list.Add(v);
        return list.ToArray();
    }

    private static int[][] TargetCharacters(string section)
    {
        if (string.IsNullOrWhiteSpace(section)) return Array.Empty<int[]>();
        var list = new List<int[]>();
        foreach (Match m in Regex.Matches(section, @"`\[([^\]]+)\]`\s+(-?\d+)\s+(-?\d+)"))
        {
            string name = m.Groups[1].Value.Trim().ToLowerInvariant();
            int job = name == "all" ? -1 : Array.IndexOf(Jobs, name);
            if (job == -1 && name != "all") continue;
            list.Add(new[] { job, int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value) });
        }
        return list.ToArray();
    }
}
