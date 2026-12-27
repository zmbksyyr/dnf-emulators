using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace FreshRoot;

// 剧情/支线任务链数据直接从 Script.pvf 的 .qst 解析，经 PvfModuleCache 按指纹缓存。
public static partial class PastQuests
{
    private sealed class Draft
    {
        public uint Id;
        public int Level, Grow, Awakening;
        public string Job = "";
        public bool Epic;
        public uint Parent;
        public uint[] Children = Array.Empty<uint>();
        public uint[][] Required = Array.Empty<uint[]>();
        public uint[] Collisions = Array.Empty<uint>();
        public int[][] Targets = Array.Empty<int[]>();
        public int[][] NonTargets = Array.Empty<int[]>();
        public int[][] Answers = Array.Empty<int[]>();
    }

    private static Definition[]? BuildFromPvf()
    {
        if (!PvfResources.TryGetList("list/quest.lst", out var list)) return null;
        var drafts = new List<Draft>();
        foreach (var kv in list)
        {
            if (!PvfResources.TryRead(kv.Value, out string text) || string.IsNullOrWhiteSpace(text)) continue;
            var draft = ParseQuest(kv.Key, text);
            if (draft != null) drafts.Add(draft);
        }
        if (drafts.Count == 0) return null;

        // 冲突任务：共享完全相同的前置任务组的史诗任务互斥（如各职业觉醒分支）。
        foreach (var group in drafts.Where(q => q.Epic && q.Required.Length > 0)
                     .GroupBy(q => RequiredKey(q.Required)))
        {
            var ids = group.Select(q => q.Id).OrderBy(x => x).ToArray();
            if (ids.Length <= 1) continue;
            foreach (var q in group)
                q.Collisions = ids.Where(x => x != q.Id).ToArray();
        }
        return drafts.Select(q => new Definition(q.Id, q.Level, q.Job, q.Grow, q.Awakening, q.Epic, q.Parent,
            q.Children, q.Required, q.Collisions, q.Targets, q.NonTargets, q.Answers)).ToArray();
    }

    private static string RequiredKey(uint[][] groups) =>
        string.Join("|", groups.Select(g => string.Join(",", g)));

    private static Draft? ParseQuest(uint id, string text)
    {
        string grade = Section(text, "grade");
        if (grade != "`[epic]`" && grade != "`[sub]`") return null;
        var draft = new Draft { Id = id, Epic = grade == "`[epic]`" };
        draft.Level = FirstInt(Section(text, "level"), -1);
        string jobRaw = Section(text, "job");
        draft.Job = jobRaw.Length == 0 ? "" : jobRaw.Trim('`').Trim('[', ']').Trim();
        draft.Grow = FirstInt(Section(text, "grow type"), -1);
        draft.Awakening = FirstInt(Section(text, "grow number"), -1);
        draft.Parent = (uint)Math.Max(0, FirstInt(Section(text, "main quest"), 0));
        draft.Required = Blocks(text, "pre required quest")
            .Select(b => Numbers(b).Select(v => (uint)v).ToArray())
            .Where(g => g.Length > 0)
            .ToArray();
        draft.Answers = Blocks(text, "pre required quest answer")
            .Select(b => Numbers(b).ToArray())
            .Where(a => a.Length > 0)
            .ToArray();
        draft.Targets = ParseCharacters(Blocks(text, "target character"));
        draft.NonTargets = ParseCharacters(Blocks(text, "non target character"));
        if (Section(text, "type") == "`[quest clear]`")
        {
            string data = Blocks(text, "int data").FirstOrDefault() ?? "";
            draft.Children = Numbers(data).Select(v => (uint)v).ToArray();
        }
        return draft;
    }

    private static int[][] ParseCharacters(string[] blocks)
    {
        if (blocks.Length == 0) return Array.Empty<int[]>();
        string text = string.Join("\n", blocks);
        var list = new List<int[]>();
        foreach (Match m in Regex.Matches(text, @"`\[([^\]]+)\]`\s+(-?\d+)\s+(-?\d+)"))
        {
            string name = m.Groups[1].Value.Trim().ToLowerInvariant();
            int idx = Array.IndexOf(Jobs, name);
            if (idx < 0) continue;
            list.Add(new[] { idx, int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value) });
        }
        return list.ToArray();
    }

    private static string[] Blocks(string text, string tag)
    {
        var ms = Regex.Matches(text,
            "(?im)^\\[" + Regex.Escape(tag) + @"\]\s*\r?\n([\s\S]*?)^\[/" + Regex.Escape(tag) + @"\]\s*$");
        var list = new List<string>(ms.Count);
        foreach (Match m in ms) list.Add(m.Groups[1].Value);
        return list.ToArray();
    }

    private static string Section(string text, string tag)
    {
        var m = Regex.Match(text, "(?im)^\\[" + Regex.Escape(tag) + @"\]\s*\r?\n([^\r\n]*)");
        return m.Success ? m.Groups[1].Value.Trim() : "";
    }

    private static int FirstInt(string s, int fallback)
    {
        var m = Regex.Match(s, @"-?\d+");
        return m.Success && int.TryParse(m.Value, out int v) ? v : fallback;
    }

    private static int[] Numbers(string s)
    {
        if (string.IsNullOrEmpty(s)) return Array.Empty<int>();
        var list = new List<int>();
        foreach (var part in s.Split((char[])null, StringSplitOptions.RemoveEmptyEntries))
            if (int.TryParse(part, out int v)) list.Add(v);
        return list.ToArray();
    }
}
