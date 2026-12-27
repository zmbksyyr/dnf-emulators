using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace FreshRoot;

// 任务奖励表从 Script.pvf 的 n_quest/questparameter.etc（难度系数/经验表/金币表）与
// list/quest.lst 的 .qst 奖励段生成，物品分类由 equipment.lst 与 stackable.lst 的 .stk 类型推导。
public static partial class QuestRewards
{
    private static Payload? BuildFromPvf()
    {
        if (!PvfResources.TryRead("n_quest/questparameter.etc", out string parameter) || string.IsNullOrWhiteSpace(parameter))
            return null;
        if (!PvfResources.TryGetList("list/quest.lst", out var quests) || quests.Count == 0)
            return null;

        var difficulty = ParseDifficulty(parameter);
        long[] expTable = ParseExpTable(parameter);
        int[] goldTable = ParseGoldTable(parameter);
        if (expTable.Length == 0 || goldTable.Length == 0) return null;

        var entries = new Dictionary<string, QuestEntry>(quests.Count);
        var rewardItems = new HashSet<long>();
        foreach (var kv in quests)
        {
            if (!PvfResources.TryRead(kv.Value, out string text) || string.IsNullOrWhiteSpace(text)) continue;
            string grade = Section(text, "grade");
            if (grade.Length == 0) continue;
            var entry = ParseQuest(kv.Key, text, grade, difficulty, expTable, rewardItems);
            entries[kv.Key.ToString()] = entry;
        }
        if (entries.Count == 0) return null;

        var itemCats = BuildItemCategories(rewardItems);
        return new Payload(expTable, goldTable, entries, itemCats);
    }

    private static QuestEntry ParseQuest(uint id, string text, string grade, Dictionary<string, int> difficulty,
        long[] expTable, HashSet<long> rewardItems)
    {
        var levelMatch = Regex.Match(Section(text, "level"), @"-?\d+");
        int lv = levelMatch.Success && int.TryParse(levelMatch.Value, out int parsedLv) ? parsedLv : 0;
        string diffKey = Section(text, "difficulty").Trim('`');
        int diff = difficulty.TryGetValue(diffKey, out int d) ? d : 0;
        bool giveExp = !AttributeHas(text, "not give exp quest")
            && grade != "`[normaly repeat]`" && grade != "`[wedding]`" && diff != 0;
        uint exp = 0;
        if (giveExp && lv >= 1 && lv <= expTable.Length)
            exp = (uint)Math.Max(0L, expTable[lv - 1] * (1000L + diff) / 1000L);
        int epic = grade == "`[epic]`" ? 1 : 0;
        int ign = Regex.IsMatch(text, @"(?im)^\[ignore quest level 4 exp\]\s*\r?\n\s*1\b") ? 1 : 0;

        string rewardType = Section(text, "reward type").Trim('`');
        string rewardData = BlockRaw(text, "reward int data");
        string selectionData = BlockRaw(text, "reward selection int data");
        bool itemReward = rewardType == "[item]";
        var (gold, fix) = ParseRewardData(rewardData, itemReward);
        var (_, sel) = ParseRewardData(selectionData, itemReward);
        foreach (long[] row in fix) if (row[0] > 0) rewardItems.Add(row[0]);
        foreach (long[] row in sel) if (row[0] > 0) rewardItems.Add(row[0]);
        return new QuestEntry(lv, exp, diff, epic, ign, gold, fix, sel);
    }

    private static (long Gold, long[][] Items) ParseRewardData(string raw, bool itemReward)
    {
        var items = new List<long[]>();
        long gold = -1;
        if (string.IsNullOrWhiteSpace(raw)) return (gold, items.ToArray());
        var tokens = Regex.Matches(raw, @"`\[[^\]]+\]`|-?\d+").Select(m => m.Value).ToArray();
        int i = 0;
        while (i < tokens.Length)
        {
            if (tokens[i].StartsWith("`[")) { i++; continue; }
            if (i + 1 >= tokens.Length) break;
            if (!long.TryParse(tokens[i], out long item)) { i++; continue; }
            if (tokens[i + 1].StartsWith("`["))
            {
                if (i + 4 < tokens.Length
                    && long.TryParse(tokens[i + 2], out long job)
                    && long.TryParse(tokens[i + 3], out long branch)
                    && long.TryParse(tokens[i + 4], out long count))
                {
                    if (itemReward && item != 0) items.Add(new[] { item, count, job, branch });
                    i += 5;
                }
                else i += 2;
                continue;
            }
            if (!long.TryParse(tokens[i + 1], out long value)) { i += 2; continue; }
            i += 2;
            if (item == 0) { gold = value; continue; }
            if (itemReward) items.Add(new[] { item, value, -1L, -1L });
        }
        return (gold, items.ToArray());
    }

    private static Dictionary<string, int> ParseDifficulty(string parameter)
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var block = BlockRaw(parameter, "difficulty");
        foreach (Match m in Regex.Matches(block, @"`([^`]+)`\s+(-?\d+)"))
        {
            if (int.TryParse(m.Groups[2].Value, out int value)) map[m.Groups[1].Value] = value;
        }
        return map;
    }

    private static long[] ParseExpTable(string parameter)
    {
        string line = Section(parameter, "exp reward table");
        var nums = Regex.Matches(line, @"-?\d+").Select(m => long.Parse(m.Value)).ToArray();
        if (nums.Length == 0) return Array.Empty<long>();
        // 每项为 "经验值 -1" 两列，取第一列。
        return nums.Where((_, idx) => idx % 2 == 0).ToArray();
    }

    private static int[] ParseGoldTable(string parameter)
    {
        string line = Section(parameter, "gold reward table");
        return Regex.Matches(line, @"-?\d+").Select(m => int.Parse(m.Value)).ToArray();
    }

    private static Dictionary<string, int> BuildItemCategories(HashSet<long> itemIds)
    {
        var result = new Dictionary<string, int>(itemIds.Count);
        PvfResources.TryGetList("list/equipment.lst", out var equipment);
        PvfResources.TryGetList("list/stackable.lst", out var stackables);
        foreach (long id in itemIds)
        {
            if (id <= 0 || id > uint.MaxValue) continue;
            uint uid = (uint)id;
            if (equipment.TryGetValue(uid, out _))
            {
                result[id.ToString()] = 1;
                continue;
            }
            if (!stackables.TryGetValue(uid, out string path)) continue;
            if (!PvfResources.TryRead(path, out string stk)) continue;
            string type = Section(stk, "stackable type");
            int cat;
            if (type.StartsWith("`[material]`", StringComparison.Ordinal)) cat = 3;
            else if (type.StartsWith("`[material expert job]`", StringComparison.Ordinal)) cat = 5;
            else if (type.StartsWith("`[quest]`", StringComparison.Ordinal)) cat = 4;
            else cat = 2;
            result[id.ToString()] = cat;
        }
        return result;
    }

    private static bool AttributeHas(string text, string needle) =>
        BlockRaw(text, "attribute").Contains(needle, StringComparison.OrdinalIgnoreCase);

    private static string Section(string text, string tag)
    {
        var m = Regex.Match(text, "(?im)^\\[" + Regex.Escape(tag) + @"\]\s*\r?\n([^\r\n]*)");
        return m.Success ? m.Groups[1].Value.Trim() : "";
    }

    private static string BlockRaw(string text, string tag)
    {
        var m = Regex.Match(text,
            "(?im)^\\[" + Regex.Escape(tag) + @"\]\s*\r?\n([\s\S]*?)^\[/" + Regex.Escape(tag) + @"\]\s*$");
        return m.Success ? m.Groups[1].Value.Trim() : "";
    }
}
