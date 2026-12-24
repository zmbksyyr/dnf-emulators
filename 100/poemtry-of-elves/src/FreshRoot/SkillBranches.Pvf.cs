using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace FreshRoot;

// 全职业技能数据直接从 Script.pvf 的 skill/<job>skill.lst 与 .skl 解析，经 PvfModuleCache 缓存。
public static partial class SkillBranches
{
    private const int SkillCacheSchemaVersion = 1;
    private static readonly string[] JobSkillLists =
    {
        "swordmanskill.lst", "fighterskill.lst", "gunnerskill.lst", "mageskill.lst",
        "priestskill.lst", "atgunnerskill.lst", "thiefskill.lst", "atfighterskill.lst",
        "atmageskill.lst", "dsswordmanskill.lst", "creatormageskill.lst", "atswordmanskill.lst",
        "knight.lst", "demoniclancerskill.lst", "atpriestskill.lst", "gunbladerskill.lst"
    };

    public static int Warmup() => Data.Value.Sum(x => x.Value.Count);

    // 读技能脚本 [awakening] 值（2=二觉主动，3=三觉主动），按职业懒加载并缓存。
    private static readonly object AwakeningGate = new();
    private static readonly Dictionary<int, Dictionary<int, int>> AwakeningStages = new();
    public static int AwakeningStage(int job, int skillId)
    {
        if (job < 0 || job >= JobSkillLists.Length || skillId <= 0) return 0;
        lock (AwakeningGate)
        {
            if (!AwakeningStages.TryGetValue(job, out var map))
            {
                map = new Dictionary<int, int>();
                if (PvfResources.TryRead("skill/" + JobSkillLists[job], out string listText) && !string.IsNullOrWhiteSpace(listText))
                    foreach (Match m in Regex.Matches(listText, @"(\d+)\s+`([^`]+)`"))
                        if (int.TryParse(m.Groups[1].Value, out int id))
                        {
                            string path = "skill/" + m.Groups[2].Value.Replace('\\', '/').TrimStart('/');
                            if (!PvfResources.TryRead(path, out string skillText) || string.IsNullOrWhiteSpace(skillText)) continue;
                            var hit = Regex.Match(skillText, @"(?m)^\[awakening\]\s*\r?\n\s*(\d+)");
                            if (hit.Success && int.TryParse(hit.Groups[1].Value, out int stage) && stage > 0) map[id] = stage;
                        }
                AwakeningStages[job] = map;
            }
            return map.TryGetValue(skillId, out int result) ? result : 0;
        }
    }

    private static Dictionary<int, Dictionary<int, Metadata>>? BuildSkillsFromPvf()
    {
        if (!PvfResources.Available) return null;
        var result = new Dictionary<int, Dictionary<int, Metadata>>();
        for (int job = 0; job < JobSkillLists.Length; job++)
        {
            if (!PvfResources.TryRead("skill/" + JobSkillLists[job], out string listText) || string.IsNullOrWhiteSpace(listText))
                continue;
            var skills = new Dictionary<int, Metadata>();
            foreach (Match m in Regex.Matches(listText, @"(\d+)\s+`([^`]+)`"))
            {
                if (!int.TryParse(m.Groups[1].Value, out int id)) continue;
                string path = "skill/" + m.Groups[2].Value.Replace('\\', '/').TrimStart('/');
                if (!PvfResources.TryRead(path, out string text) || string.IsNullOrWhiteSpace(text)) continue;
                var meta = ParseSkill(text);
                if (meta != null) skills[id] = meta;
            }
            result[job] = skills;
        }
        return result.Count > 0 && result.Values.Any(x => x.Count > 0) ? result : null;
    }

    private static Metadata? ParseSkill(string text)
    {
        var sections = FirstSections(text);
        int[] growth = Ints(SectionOf(sections, "growtype maximum level"));
        int[] max = Ints(SectionOf(sections, "maximum level"));
        int[] cost = Ints(SectionOf(sections, "purchase cost"));
        int[] required = Ints(SectionOf(sections, "required level"));
        int[] interval = Ints(SectionOf(sections, "required level range"));
        int[] prereq = Ints(SectionOf(sections, "pre required skill"));
        int[] tp = Ints(SectionOf(sections, "special purchase cost"));
        string type = SectionOf(sections, "type").Trim().ToLowerInvariant();
        bool active = type == "`[active]`" || type == "`[toggle]`";
        return new Metadata(growth, max, cost, required, interval, prereq, active, tp);
    }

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

    private static int[] Ints(string section)
    {
        if (string.IsNullOrEmpty(section)) return Array.Empty<int>();
        var list = new List<int>();
        foreach (Match m in Regex.Matches(section, @"-?\d+"))
            if (int.TryParse(m.Value, out int v)) list.Add(v);
        return list.ToArray();
    }
}
