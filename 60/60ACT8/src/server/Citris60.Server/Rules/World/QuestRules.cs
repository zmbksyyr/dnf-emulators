using System.Globalization;

namespace Citris60.Server;

/// <summary>
/// 任务物品奖励对（对应 C++ quest_progress.h QuestItemReward）。
/// </summary>
public struct QuestItemReward
{
    public uint Id;
    public uint Count;

    public QuestItemReward(uint id = 0, uint count = 0)
    {
        Id = id;
        Count = count;
    }
}

/// <summary>
/// 解析后的任务完整定义（对应 C++ quest_progress.h QuestDefinition）。
/// </summary>
public sealed class QuestDefinition
{
    public bool Repeatable { get; set; }
    /// <summary>s261：任务分类（1=主线[epic]、2=支线[common unique]/无 grade、3=重复[normaly repeat]、4=成就[achievement]、5=每日[daily/special daily]）。</summary>
    public byte Category { get; set; }
    public byte Type { get; set; } = byte.MaxValue;
    public byte RewardType { get; set; }
    public byte RewardValue { get; set; }
    public int SubType { get; set; } = -1;
    public uint InitialProgress { get; set; } = 1;
    public List<int> Targets { get; set; } = [];
    public List<QuestItemReward> Rewards { get; set; } = [];
    public List<QuestItemReward> Choices { get; set; } = [];
    public List<QuestItemReward> AcceptanceItems { get; set; } = [];
    public List<ushort> CollisionQuests { get; set; } = [];
    public List<QuestItemReward> CollisionRewards { get; set; } = [];
    public bool CollisionAny { get; set; }
}

/// <summary>
/// 击杀怪物/敌人触发的任务专属掉落规则（对应 C++ quest_progress.h MonsterQuestReward）。
/// </summary>
public sealed class MonsterQuestReward
{
    public int EnemyType { get; set; } = 1;
    public int Monster { get; set; }
    public int Dungeon { get; set; } = -1;
    public int Difficulty { get; set; } = -1;
    public uint Item { get; set; }
    public uint Trials { get; set; }
    public uint Chance { get; set; }
    public int Limit { get; set; } = -1;
}

/// <summary>
/// 通关副本触发的任务专属掉落规则（对应 C++ quest_progress.h ClearQuestItemReward）。
/// </summary>
public sealed class ClearQuestItemReward
{
    public int Dungeon { get; set; }
    public int Difficulty { get; set; } = -1;
    public int Limit { get; set; } = -1;
    public uint Item { get; set; }
    public uint Trials { get; set; }
    public uint Chance { get; set; }
}

/// <summary>
/// 任务脚本解析、接取可用性判定、目标推进、奖励计算与已完成任务位图构建
/// （对应 C++ quest_progress.h / quest_completion.h）。
/// </summary>
public static class QuestRules
{
    private static readonly string[] QuestTypeTags =
    [
        "`[seeking]`", "`[condition under clear]`", "`[hunt monster]`",
        "`[clear map]`", "`[meet npc]`", "`[pvp rank]`", "`[hunt enemy]`",
    ];

    private static readonly string[] QuestJobTags =
    [
        "`[swordman]`", "`[fighter]`", "`[gunner]`", "`[mage]`",
        "`[priest]`", "`[at gunner]`", "`[thief]`",
    ];

    private static readonly uint[] CompletionGroupBases =
        [0, 512, 1024, 1536, 2048, 2560, 3072, 20480, 3584, 4096];

    /// <summary>
    /// 将任务/配置脚本按标签切分为多段 token 表（对应 quest_progress.h ReadQuestFields）。
    /// </summary>
    public static Dictionary<string, List<List<string>>> ReadQuestFields(string source)
    {
        var fields = new Dictionary<string, List<List<string>>>(StringComparer.Ordinal);
        List<string>? currentValues = null;

        foreach (string token in PvfScriptHelpers.ItemScriptTokens(source))
        {
            if (token.Length > 0 && token[0] == '[')
            {
                if (token.Length > 1 && token[1] == '/')
                {
                    currentValues = null;
                }
                else
                {
                    if (!fields.TryGetValue(token, out List<List<string>>? groups))
                    {
                        groups = [];
                        fields[token] = groups;
                    }
                    currentValues = [];
                    groups.Add(currentValues);
                }
            }
            else
            {
                currentValues?.Add(token);
            }
        }

        return fields;
    }

    /// <summary>
    /// 解析任务脚本整数 token（支持浮点表示并校验 int32 边界，对应 quest_progress.h QuestInteger）。
    /// </summary>
    public static bool QuestInteger(string text, out int value)
    {
        value = 0;
        if (string.IsNullOrEmpty(text))
            return false;

        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) ||
            !double.IsFinite(number) ||
            number < int.MinValue ||
            number > int.MaxValue)
        {
            return false;
        }

        value = (int)number;
        return true;
    }

    /// <summary>
    /// 获取唯一出现一次的标签参数列表（若未出现或出现多次返回空列表，对应 quest_progress.h QuestValues）。
    /// </summary>
    public static List<string> QuestValues(
        IReadOnlyDictionary<string, List<List<string>>> fields,
        string tag)
    {
        if (fields is not null &&
            fields.TryGetValue(tag, out List<List<string>>? groups) &&
            groups.Count == 1)
        {
            return groups[0];
        }
        return [];
    }

    /// <summary>
    /// 获取并解析唯一标签下的整数数组（对应 quest_progress.h QuestNumbers）。
    /// </summary>
    public static bool QuestNumbers(
        IReadOnlyDictionary<string, List<List<string>>> fields,
        string tag,
        out List<int> result)
    {
        result = [];
        if (fields is null || !fields.TryGetValue(tag, out List<List<string>>? groups))
            return true;
        if (groups.Count != 1)
            return false;

        var parsed = new List<int>(groups[0].Count);
        foreach (string token in groups[0])
        {
            if (!QuestInteger(token, out int number))
                return false;
            parsed.Add(number);
        }

        result = parsed;
        return true;
    }

    /// <summary>
    /// 解析怪物/敌人掉落任务道具规则 [monster reward item] / [enemy reward item]（对应 quest_progress.h ReadMonsterQuestRewards）。
    /// </summary>
    public static bool ReadMonsterQuestRewards(
        IReadOnlyDictionary<string, List<List<string>>> fields,
        out List<MonsterQuestReward> result)
    {
        result = [];
        ReadOnlySpan<string> tags = ["[monster reward item]", "[enemy reward item]"];
        foreach (string tag in tags)
        {
            bool typed = tag == "[enemy reward item]";
            int width = typed ? 8 : 7;
            if (!QuestNumbers(fields, tag, out List<int> values) || (values.Count % width) != 0)
                return false;

            for (int i = 0; i < values.Count; i += width)
            {
                var row = new MonsterQuestReward
                {
                    Monster = values[i],
                    EnemyType = typed ? values[i + 1] : 1,
                };
                int offset = i + (typed ? 1 : 0);
                row.Dungeon = values[offset + 1];
                row.Difficulty = values[offset + 2];

                if ((row.EnemyType != 1 && row.EnemyType != 2) ||
                    row.Monster <= 0 ||
                    row.Dungeon < -1 ||
                    row.Difficulty < -1 || row.Difficulty > 3 ||
                    values[offset + 3] <= 0 ||
                    values[offset + 4] < 0 || values[offset + 4] > 999 ||
                    values[offset + 5] < 0 || values[offset + 5] > 100 ||
                    values[offset + 6] < -1)
                {
                    return false;
                }

                row.Item = (uint)values[offset + 3];
                row.Trials = (uint)values[offset + 4];
                row.Chance = (uint)values[offset + 5];
                row.Limit = values[offset + 6];
                result.Add(row);
            }
        }
        return true;
    }

    /// <summary>
    /// 解析通关掉落任务道具规则 [clear reward item]（对应 quest_progress.h ReadClearQuestItemRewards）。
    /// </summary>
    public static bool ReadClearQuestItemRewards(
        IReadOnlyDictionary<string, List<List<string>>> fields,
        out List<ClearQuestItemReward> result)
    {
        result = [];
        if (!QuestNumbers(fields, "[clear reward item]", out List<int> values) || (values.Count % 6) != 0)
            return false;

        for (int i = 0; i < values.Count; i += 6)
        {
            if (values[i] <= 0 || values[i] > ushort.MaxValue ||
                values[i + 1] < -1 || values[i + 1] > 3 ||
                values[i + 2] <= 0 ||
                values[i + 3] < 0 || values[i + 3] > 999 ||
                values[i + 4] < 0 || values[i + 4] > 100 ||
                values[i + 5] < -1)
            {
                return false;
            }

            result.Add(new ClearQuestItemReward
            {
                Dungeon = values[i],
                Difficulty = values[i + 1],
                Item = (uint)values[i + 2],
                Trials = (uint)values[i + 3],
                Chance = (uint)values[i + 4],
                Limit = values[i + 5],
            });
        }
        return true;
    }

    /// <summary>
    /// 按当前副本与难度筛选击杀怪物/敌人触发的任务掉落规则：
    /// - Difficulty == -1（任意难度）始终保留；
    /// - 指定了具体难度时，允许在“该难度及以上”触发，并对同一掉落物优先选取不超过当前难度的最高难度档，
    ///   既保留原版 0/1/2/3 梯度掉率（高难度取高掉率档），又避免仅配固定较低难度（如仅配勇士级）在王者级无法掉落。
    /// </summary>
    public static List<MonsterQuestReward> FilterMonsterQuestRewardsForDifficulty(
        IEnumerable<MonsterQuestReward> rewards,
        byte enemyType,
        uint monster,
        ushort dungeon,
        byte difficulty)
    {
        var matched = new List<MonsterQuestReward>();
        var highestDiffByItem = new Dictionary<uint, int>();

        foreach (MonsterQuestReward row in rewards)
        {
            if (row.EnemyType != enemyType ||
                row.Monster != monster ||
                (row.Dungeon != -1 && row.Dungeon != dungeon))
            {
                continue;
            }

            if (row.Difficulty == -1)
            {
                matched.Add(row);
                continue;
            }

            if (difficulty < row.Difficulty)
                continue;

            matched.Add(row);
            if (!highestDiffByItem.TryGetValue(row.Item, out int best) || row.Difficulty > best)
                highestDiffByItem[row.Item] = row.Difficulty;
        }

        if (highestDiffByItem.Count == 0)
            return matched;

        var filtered = new List<MonsterQuestReward>(matched.Count);
        foreach (MonsterQuestReward row in matched)
        {
            if (row.Difficulty == -1 ||
                (highestDiffByItem.TryGetValue(row.Item, out int best) && row.Difficulty == best))
            {
                filtered.Add(row);
            }
        }
        return filtered;
    }

    /// <summary>
    /// 按当前副本与难度筛选通关触发的任务掉落规则（规则同 FilterMonsterQuestRewardsForDifficulty，允许指定难度及以上掉落并优先取最高匹配档）。
    /// </summary>
    public static List<ClearQuestItemReward> FilterClearQuestItemRewardsForDifficulty(
        IEnumerable<ClearQuestItemReward> rewards,
        ushort dungeon,
        byte difficulty)
    {
        var matched = new List<ClearQuestItemReward>();
        var highestDiffByItem = new Dictionary<uint, int>();

        foreach (ClearQuestItemReward row in rewards)
        {
            if (row.Dungeon != dungeon)
                continue;

            if (row.Difficulty == -1)
            {
                matched.Add(row);
                continue;
            }

            if (difficulty < row.Difficulty)
                continue;

            matched.Add(row);
            if (!highestDiffByItem.TryGetValue(row.Item, out int best) || row.Difficulty > best)
                highestDiffByItem[row.Item] = row.Difficulty;
        }

        if (highestDiffByItem.Count == 0)
            return matched;

        var filtered = new List<ClearQuestItemReward>(matched.Count);
        foreach (ClearQuestItemReward row in matched)
        {
            if (row.Difficulty == -1 ||
                (highestDiffByItem.TryGetValue(row.Item, out int best) && row.Difficulty == best))
            {
                filtered.Add(row);
            }
        }
        return filtered;
    }

    /// <summary>
    /// 判断当前场景是否允许交付任务（城镇或已通关副本，对应 quest_progress.h CanSubmitQuestInScene）。
    /// </summary>
    public static bool CanSubmitQuestInScene(ushort dungeon, bool cleared)
        => dungeon == 0 || cleared;

    /// <summary>
    /// 根据角色已完成互斥任务集合选择常规奖励或冲突替代奖励（对应 quest_progress.h QuestRewardsForCharacter）。
    /// </summary>
    public static IReadOnlyList<QuestItemReward> QuestRewardsForCharacter(
        QuestDefinition definition,
        IReadOnlySet<ushort> completed)
    {
        if (definition.CollisionQuests.Count == 0)
            return definition.Rewards;

        bool matches = definition.CollisionAny
            ? definition.CollisionQuests.Any(completed.Contains)
            : definition.CollisionQuests.All(completed.Contains);

        return matches ? definition.CollisionRewards : definition.Rewards;
    }

    /// <summary>
    /// 解析完整任务定义及目标进度初始位域（对应 quest_progress.h ReadQuestDefinition）。
    /// </summary>
    public static bool ReadQuestDefinition(
        IReadOnlyDictionary<string, List<List<string>>> fields,
        out QuestDefinition result)
    {
        result = new QuestDefinition();
        if (fields is null)
            return false;

        var parsed = new QuestDefinition();
        List<string> grade = QuestValues(fields, "[grade]");
        if (!IsSupportedQuestGrade(grade))
            return false;

        parsed.Repeatable = grade.Count == 1 && grade[0] == "`[normaly repeat]`";
        parsed.Category = grade.Count == 0
            ? (byte)2
            : grade[0] switch
            {
                "`[epic]`" => (byte)1,
                "`[common unique]`" => (byte)2,
                "`[normaly repeat]`" => (byte)3,
                "`[achievement]`" => (byte)4,
                "`[daily]`" or "`[special daily]`" => (byte)5,
                _ => (byte)2,
            };
        if (QuestValues(fields, "[mail enclose item]").Count != 0)
            return false;

        List<string> type = QuestValues(fields, "[type]");
        List<string> reward = fields.ContainsKey("[reward type]")
            ? QuestValues(fields, "[reward type]")
            : ["`[item]`"];

        if (type.Count != 1 || reward.Count != 1)
            return false;

        if (reward[0] == "`[grow type]`") parsed.RewardType = 1;
        else if (reward[0] == "`[expert job]`") parsed.RewardType = 20;
        else if (reward[0] == "`[awakening type]`") parsed.RewardType = 2;
        else if (reward[0] == "`[hell challenge]`") parsed.RewardType = 3;
        else if (reward[0] != "`[item]`") return false;

        for (byte i = 0; i < QuestTypeTags.Length; i++)
        {
            if (type[0] == QuestTypeTags[i])
                parsed.Type = i;
        }

        if (!QuestNumbers(fields, "[sub type]", out List<int> subtype) ||
            subtype.Count > 1 ||
            !QuestNumbers(fields, "[int data]", out List<int> targets))
        {
            return false;
        }
        parsed.Targets = targets;
        if (subtype.Count == 1)
            parsed.SubType = subtype[0];

        bool ReadPairs(string tag, List<QuestItemReward> items)
        {
            if (!QuestNumbers(fields, tag, out List<int> values) || (values.Count % 2) != 0)
                return false;
            for (int i = 0; i < values.Count; i += 2)
            {
                if (values[i] < 0 || values[i + 1] < 0)
                    return false;
                items.Add(new QuestItemReward((uint)values[i], (uint)values[i + 1]));
            }
            return true;
        }

        if (!ReadPairs("[depend give item]", parsed.AcceptanceItems))
            return false;
        foreach (QuestItemReward item in parsed.AcceptanceItems)
        {
            if (item.Id == 0 || item.Count == 0)
                return false;
        }

        if (parsed.RewardType == 0)
        {
            if (!ReadPairs("[reward int data]", parsed.Rewards))
                return false;
        }
        else
        {
            if (!QuestNumbers(fields, "[reward int data]", out List<int> values) || values.Count != 1)
                return false;
            if (parsed.RewardType is 1 or 2 or 20)
            {
                int maxRewardVal = parsed.RewardType == 2 ? 2 : 4;
                if (values[0] < 1 || values[0] > maxRewardVal)
                    return false;
                parsed.RewardValue = (byte)values[0];
            }
            else if (values[0] != 1)
            {
                return false;
            }
        }

        if (!ReadPairs("[reward selection int data]", parsed.Choices) ||
            (parsed.RewardType != 0 && parsed.Choices.Count != 0))
        {
            return false;
        }

        if (fields.TryGetValue("[collision reward int data]", out List<List<string>>? collisionGroups) &&
            !(collisionGroups.Count == 1 && collisionGroups[0].Count == 0))
        {
            if (collisionGroups.Count != 1)
                return false;

            List<string> tokens = collisionGroups[0];
            int i = 0;
            for (; i < tokens.Count; i++)
            {
                if (!QuestInteger(tokens[i], out int id))
                    return false;
                if (id == -1)
                    break;
                if (id <= 0 || id > ushort.MaxValue)
                    return false;
                parsed.CollisionQuests.Add((ushort)id);
            }

            if (i == tokens.Count || ++i == tokens.Count)
                return false;
            if (tokens[i] != "`[and]`" && tokens[i] != "`[or]`")
                return false;

            parsed.CollisionAny = tokens[i++] == "`[or]`";
            if (((tokens.Count - i) % 2) != 0)
                return false;

            for (; i < tokens.Count; i += 2)
            {
                if (!QuestInteger(tokens[i], out int id) ||
                    !QuestInteger(tokens[i + 1], out int count) ||
                    id < 0 || count < 0)
                {
                    return false;
                }
                parsed.CollisionRewards.Add(new QuestItemReward((uint)id, (uint)count));
            }
        }

        if (parsed.Type == 0)
        {
            if (parsed.Targets.Count == 0 || (parsed.Targets.Count % 2) != 0)
                return false;
            for (int i = 0; i < parsed.Targets.Count; i += 2)
            {
                if (parsed.Targets[i] < 0 || parsed.Targets[i + 1] <= 0)
                    return false;
            }
        }
        else if (parsed.Type == 4)
        {
            if (parsed.Targets.Count != 1 || parsed.Targets[0] < 0)
                return false;
        }
        else if (parsed.Type == 5)
        {
            if (parsed.Targets.Count != 1 || parsed.Targets[0] < 0 || parsed.Targets[0] > byte.MaxValue)
                return false;
        }
        else if (parsed.Type == 3)
        {
            if (parsed.Targets.Count == 0 ||
                parsed.Targets[0] <= 0 || parsed.Targets[0] > ushort.MaxValue ||
                (parsed.SubType == 0 ? parsed.Targets.Count < 2 : parsed.Targets.Count != 1))
            {
                return false;
            }
            for (int i = 1; i < parsed.Targets.Count; i++)
            {
                if (parsed.Targets[i] <= 0 || parsed.Targets[i] > ushort.MaxValue)
                    return false;
            }
        }
        else if (parsed.Type == 1 && parsed.SubType is 1 or 2 or 3 or 7)
        {
            if (parsed.Targets.Count != 3 ||
                parsed.Targets[0] < -1 || parsed.Targets[0] == 0 || parsed.Targets[0] > ushort.MaxValue ||
                parsed.Targets[1] < -1 || parsed.Targets[1] > 3 ||
                parsed.Targets[2] < 0)
            {
                return false;
            }
        }
        else if (parsed.Type == 1 && parsed.SubType is 0 or 4)
        {
            int expectedCount = parsed.SubType == 0 ? 3 : 2;
            if (parsed.Targets.Count != expectedCount ||
                parsed.Targets[0] < -1 || parsed.Targets[0] == 0 || parsed.Targets[0] > ushort.MaxValue ||
                parsed.Targets[1] < -1 || parsed.Targets[1] > 3 ||
                (parsed.SubType == 0 && parsed.Targets[2] < 0))
            {
                return false;
            }
        }
        else if (parsed.Type == 1 && parsed.SubType == 5)
        {
            if (parsed.Targets.Count != 3 ||
                parsed.Targets[0] < -1 || parsed.Targets[0] == 0 || parsed.Targets[0] > ushort.MaxValue ||
                parsed.Targets[1] < -1 || parsed.Targets[1] > 3 ||
                parsed.Targets[2] < 1 || parsed.Targets[2] > 4)
            {
                return false;
            }
        }
        else if (parsed.Type == 1 && parsed.SubType == 6)
        {
            if (parsed.Targets.Count < 2 || parsed.Targets.Count > 3 ||
                parsed.Targets[0] < -1 || parsed.Targets[0] == 0 || parsed.Targets[0] > ushort.MaxValue ||
                parsed.Targets[1] < -1 || parsed.Targets[1] > 3)
            {
                return false;
            }
            if (parsed.Targets.Count == 3)
            {
                if (parsed.Targets[2] <= 0 || parsed.Targets[2] > 511)
                    return false;
                parsed.InitialProgress = (uint)parsed.Targets[2];
            }
        }
        else if (parsed.Type is 2 or 6)
        {
            int width = parsed.Type == 2 ? 4 : 5;
            if (parsed.Targets.Count == 0 ||
                (parsed.Targets.Count % width) != 0 ||
                (parsed.Targets.Count / width) > 3)
            {
                return false;
            }
            parsed.InitialProgress = 0;
            for (int i = 0; i < parsed.Targets.Count; i += width)
            {
                int count = parsed.Targets[i + width - 1];
                if (count <= 0 || count > 511)
                    return false;
                parsed.InitialProgress |= (uint)count << (9 * (i / width));
            }
        }
        else
        {
            return false;
        }

        result = parsed;
        return true;
    }

    /// <summary>
    /// 根据击杀怪物或通关事件推进任务剩余进度计数（对应 quest_progress.h AdvanceQuestObjective）。
    /// </summary>
    public static uint AdvanceQuestObjective(
        QuestDefinition quest,
        uint progress,
        ushort dungeon,
        byte difficulty,
        uint monster,
        bool cleared,
        byte participantCount = 1,
        byte enemyType = 1,
        ulong playMilliseconds = 0,
        uint revivals = 0)
    {
        if (quest is null)
            return progress;

        bool matchingClear = quest.Type == 1 && cleared && progress != 0 &&
            (quest.Targets[0] == -1 || quest.Targets[0] == dungeon) &&
            (quest.Targets[1] == -1 || difficulty >= quest.Targets[1]);

        if (matchingClear && quest.SubType == 0 && playMilliseconds / 1000UL <= (uint)quest.Targets[2])
            return 0;
        if (matchingClear && quest.SubType == 4 && revivals == 0)
            return 0;

        // SubType=5 为人数通关条件：Targets[2]==1 表示限定单人通关（保持原判定）；
        // Targets[2]>=2 原为 2/3/4 人组队通关任务，单机/少人环境下已简化为单人即可完成（仍校验地下城与难度）。
        if (quest.Type == 1 && quest.SubType == 5 && cleared && progress != 0 &&
            (quest.Targets[0] == -1 || quest.Targets[0] == dungeon) &&
            (quest.Targets[1] == -1 || difficulty >= quest.Targets[1]) &&
            (quest.Targets[2] == 1 ? participantCount == 1 : participantCount >= 1))
        {
            return 0;
        }

        if (quest.Type == 1 && quest.SubType == 6 && cleared && progress != 0 &&
            (quest.Targets[0] == -1 || quest.Targets[0] == dungeon) &&
            (quest.Targets[1] == -1 || difficulty >= quest.Targets[1]))
        {
            return progress - 1;
        }

        if ((quest.Type != 2 && quest.Type != 6) || cleared || monster == 0 ||
            (quest.Type == 2 && enemyType != 1))
        {
            return progress;
        }

        int width = quest.Type == 2 ? 4 : 5;
        for (int i = 0; i < quest.Targets.Count; i += width)
        {
            if ((quest.Targets[i] != -1 && quest.Targets[i] != dungeon) ||
                (quest.Targets[i + 1] != -1 && difficulty < quest.Targets[i + 1]) ||
                quest.Targets[i + 2] != (long)monster ||
                (quest.Type == 6 && quest.Targets[i + 3] != enemyType))
            {
                continue;
            }

            int shift = 9 * (i / width);
            if (((progress >> shift) & 511u) != 0)
                progress -= 1u << shift;
        }

        return progress;
    }

    /// <summary>
    /// 根据 SET_QUEST_TRIGGER (0x10/0x20/0x40) 推进建筑破坏类任务目标（对应 quest_progress.h AdvanceBuildingQuestTrigger）。
    /// </summary>
    public static uint AdvanceBuildingQuestTrigger(
        QuestDefinition quest,
        uint progress,
        ushort dungeon,
        byte difficulty,
        byte trigger)
    {
        if (quest is null ||
            quest.Type != 6 ||
            dungeon == 0 ||
            trigger == 0 ||
            (trigger & ~0x70) != 0 ||
            (quest.Targets.Count % 5) != 0 ||
            quest.Targets.Count > 15)
        {
            return progress;
        }

        for (int i = 0; i < quest.Targets.Count; i += 5)
        {
            int row = i / 5;
            int shift = row * 9;
            if ((trigger & (0x10u << row)) == 0 ||
                quest.Targets[i + 3] != 3 ||
                (quest.Targets[i] != -1 && quest.Targets[i] != dungeon) ||
                (quest.Targets[i + 1] != -1 && difficulty < quest.Targets[i + 1]))
            {
                continue;
            }

            if (((progress >> shift) & 511u) != 0)
                progress -= 1u << shift;
        }

        return progress;
    }

    /// <summary>
    /// 判定指定任务当前对角色是否可接取（对应 quest_progress.h QuestAvailable）。
    /// </summary>
    public static bool QuestAvailable(
        ushort id,
        IReadOnlyDictionary<string, List<List<string>>> fields,
        CharacterRecord character,
        IReadOnlySet<ushort> completed,
        bool eventEnabled = false)
    {
        if (fields is null || character is null || completed is null)
            return false;

        List<string> grade = QuestValues(fields, "[grade]");
        if (completed.Contains(id) && !(grade.Count == 1 && grade[0] == "`[normaly repeat]`"))
            return false;

        foreach (CharacterQuest active in character.Quests)
        {
            if (active.Id == id)
                return false;
        }

        List<string> level = QuestValues(fields, "[level]");
        List<string> grow = QuestValues(fields, "[grow type]");
        List<string> job = QuestValues(fields, "[job]");

        if (level.Count != 2 ||
            !QuestInteger(level[0], out int minimum) ||
            !QuestInteger(level[1], out int maximum) ||
            character.Level < minimum ||
            character.Level > maximum)
        {
            return false;
        }

        bool MatchesJob(string value)
            => value == "`[all]`" || (character.Job < QuestJobTags.Length && value == QuestJobTags[character.Job]);

        bool hasTargets = fields.ContainsKey("[target character]");
        bool matched = false;
        if (hasTargets)
        {
            List<string> targets = QuestValues(fields, "[target character]");
            if (targets.Count == 0 || (targets.Count % 3) != 0)
                return false;

            for (int i = 0; i < targets.Count; i += 3)
            {
                if (!QuestInteger(targets[i + 1], out int growth) ||
                    !QuestInteger(targets[i + 2], out int awakening))
                {
                    return false;
                }
                if (MatchesJob(targets[i]) &&
                    (growth == -1 || growth == character.GrowType) &&
                    (awakening == -1 || awakening == character.AwakeningType))
                {
                    matched = true;
                }
            }
        }

        // A66 importQuestScript 会把旧式 [job]/[grow type] 元组附加到目标列表中，而非覆盖 [target character]。
        if (!hasTargets || job.Count != 0 || grow.Count != 0)
        {
            int growth = -1;
            if (job.Count > 1 || grow.Count > 1 || (grow.Count == 1 && !QuestInteger(grow[0], out growth)))
                return false;

            string legacyJob = job.Count == 0 ? "`[all]`" : job[0];
            if ((!hasTargets || legacyJob != "`[all]`" || growth != -1) &&
                MatchesJob(legacyJob) &&
                (growth == -1 || growth == character.GrowType))
            {
                matched = true;
            }
        }

        if (!matched)
            return false;

        ReadOnlySpan<string> flagsToCheck = ["[exposed by npc]", "[event]"];
        foreach (string tag in flagsToCheck)
        {
            List<string> value = QuestValues(fields, tag);
            if (value.Count != 0)
            {
                if (value.Count != 1 ||
                    !QuestInteger(value[0], out int flag) ||
                    flag < 0 || flag > 1 ||
                    (!eventEnabled && (tag == "[exposed by npc]" ? flag != 1 : flag != 0)))
                {
                    return false;
                }
            }
        }

        if (fields.TryGetValue("[pre required quest]", out List<List<string>>? preGroups))
        {
            bool any = false;
            foreach (List<string> group in preGroups)
            {
                bool all = true;
                foreach (string value in group)
                {
                    if (!QuestInteger(value, out int prerequisite) ||
                        prerequisite <= 0 || prerequisite >= ushort.MaxValue ||
                        !completed.Contains((ushort)prerequisite))
                    {
                        all = false;
                        break;
                    }
                }
                any = any || all;
            }
            if (!any)
                return false;
        }

        if (fields.TryGetValue("[collision quest]", out List<List<string>>? collisionGroups))
        {
            foreach (List<string> group in collisionGroups)
            {
                foreach (string value in group)
                {
                    if (!QuestInteger(value, out int other) ||
                        other <= 0 || other >= ushort.MaxValue ||
                        completed.Contains((ushort)other))
                    {
                        return false;
                    }
                }
            }
        }

        return true;
    }

    /// <summary>
    /// 解析纯 NPC 对话金币奖励任务（对应 quest_progress.h ReadMeetNpcGoldQuest）。
    /// </summary>
    public static bool ReadMeetNpcGoldQuest(string source, out uint gold)
    {
        gold = 0;
        string text = CharacterGrowthAndSkillRules.LearningText(source);
        if (!text.Contains("`[meet npc]`", StringComparison.Ordinal) ||
            !text.Contains("[reward type] `[item]`", StringComparison.Ordinal))
        {
            return false;
        }

        List<int> target = CharacterGrowthAndSkillRules.LearningNumbers(text, "int data");
        List<int> reward = CharacterGrowthAndSkillRules.LearningNumbers(text, "reward int data");
        List<int> choices = CharacterGrowthAndSkillRules.LearningNumbers(text, "reward selection int data");

        if (target.Count != 1 || target[0] < 0 ||
            reward.Count != 2 || reward[0] != 0 || reward[1] < 0 ||
            choices.Count != 0)
        {
            return false;
        }

        gold = (uint)reward[1];
        return true;
    }

    /// <summary>
    /// 计算任务基础经验与金币奖励（含难度权重与绿名/灰名等级差衰减，对应 quest_progress.h CalculateQuestBasicReward）。
    /// </summary>
    public static bool CalculateQuestBasicReward(
        string source,
        string parameters,
        byte characterLevel,
        out uint experience,
        out uint gold)
    {
        experience = 0;
        gold = 0;

        string text = CharacterGrowthAndSkillRules.LearningText(source);
        string paramText = CharacterGrowthAndSkillRules.LearningText(parameters);
        var fields = ReadQuestFields(text);
        var table = ReadQuestFields(parameters);

        List<int> level = CharacterGrowthAndSkillRules.LearningNumbers(text, "level");
        List<int> multiple = CharacterGrowthAndSkillRules.LearningNumbers(text, "gold multiple");
        List<int> ignore = CharacterGrowthAndSkillRules.LearningNumbers(text, "ignore quest level 4 exp");
        List<int> experienceTable = CharacterGrowthAndSkillRules.LearningNumbers(paramText, "exp reward table");
        List<int> goldTable = CharacterGrowthAndSkillRules.LearningNumbers(paramText, "gold reward table");
        List<int> green = CharacterGrowthAndSkillRules.LearningNumbers(paramText, "green level penalty");
        List<int> grey = CharacterGrowthAndSkillRules.LearningNumbers(paramText, "grey level penalty");

        if (level.Count != 2 || level[0] < 0 ||
            multiple.Count > 1 || (multiple.Count == 1 && multiple[0] < 0) ||
            green.Count != 1 || grey.Count != 1 || green[0] < 0 || grey[0] < 0 ||
            ignore.Count > 1 || (ignore.Count == 1 && ignore[0] != 0 && ignore[0] != 1))
        {
            return false;
        }

        bool useCharacterLevel = ignore.Count == 1 && ignore[0] == 1;
        int rewardLevel = useCharacterLevel ? characterLevel : level[0];
        if (rewardLevel < 0 ||
            rewardLevel >= experienceTable.Count ||
            rewardLevel >= goldTable.Count ||
            experienceTable[rewardLevel] < 0 ||
            goldTable[rewardLevel] < 0)
        {
            return false;
        }

        int weight = 100;
        if (fields.TryGetValue("[difficulty]", out List<List<string>>? difficultyGroups))
        {
            if (difficultyGroups.Count != 1 || difficultyGroups[0].Count != 1 ||
                !table.TryGetValue("[difficulty]", out List<List<string>>? weightGroups) ||
                weightGroups.Count != 1)
            {
                return false;
            }

            List<string> pairs = weightGroups[0];
            if ((pairs.Count % 2) != 0)
                return false;

            string questDifficulty = difficultyGroups[0][0];
            for (int i = 0; i < pairs.Count; i += 2)
            {
                if (pairs[i] == questDifficulty && (!QuestInteger(pairs[i + 1], out weight) || weight < 0))
                    return false;
            }
        }

        int difference = characterLevel - level[0];
        int penalty = useCharacterLevel || difference <= 6 ? 100 : difference <= 11 ? green[0] : grey[0];
        ulong exp = (ulong)experienceTable[rewardLevel] * (ulong)weight / 100UL * (ulong)penalty / 100UL;
        ulong money = (ulong)goldTable[rewardLevel] * (ulong)penalty / 100UL * (ulong)(multiple.Count == 0 ? 100 : multiple[0]) / 100UL;

        if (exp > uint.MaxValue || money > uint.MaxValue)
            return false;

        experience = (uint)exp;
        gold = (uint)money;
        return true;
    }

    /// <summary>
    /// 构建纯金币 NPC 对话任务完成回包（对应 quest_progress.h BuildGoldQuestReward）。
    /// </summary>
    public static byte[] BuildGoldQuestReward(ushort questId, uint gold, uint experience = 0)
    {
        var outBuf = new ByteBuffer(22);
        outBuf.U8(1);
        outBuf.U16(questId);
        outBuf.U8(4);
        outBuf.U32(experience);
        outBuf.U8(0);
        outBuf.U8(1);
        outBuf.U16(0);
        outBuf.U32(0);
        outBuf.U32(gold);
        outBuf.U8(0);
        outBuf.U16(0);
        return outBuf.Raw();
    }

    /// <summary>
    /// 构建通用任务完成回包（含扣除材料、道具/金币奖励或转职/觉醒/副职技能更新，对应 quest_progress.h BuildItemQuestReward）。
    /// </summary>
    public static byte[] BuildItemQuestReward(
        ushort questId,
        byte type,
        uint experience,
        uint gold,
        IReadOnlyList<CharacterItem> grants,
        IReadOnlyList<CharacterItem> consumed,
        byte rewardType = 0,
        byte rewardValue = 0,
        IReadOnlyList<CharacterSkill>? skills = null)
    {
        grants ??= [];
        consumed ??= [];
        skills ??= [];

        int rewardEntryCount = grants.Count + (gold != 0 ? 1 : 0);
        if (rewardEntryCount > byte.MaxValue ||
            consumed.Count > byte.MaxValue ||
            (type != 0 && consumed.Count != 0) ||
            rewardType is not (0 or 1 or 2 or 3 or 20) ||
            (rewardType != 0 && (grants.Count != 0 || gold != 0)))
        {
            return [];
        }

        var outBuf = new ByteBuffer();
        outBuf.U8(1);
        outBuf.U16(questId);
        outBuf.U8(type);
        // DNF.exe @ 0x00416EDA：CMD 36 回包仅在 QuestRewardType == 0 时打开任务奖励弹窗 CNRDQuestRewardWindow (Window 0x37)，
        // 该窗口在 Open(0x00A2255C) / Render(0x00A222D3) 自动依据本地 PVF [quest+0x144]==3 绘制“获得深渊派对挑战资格”横幅，
        // 并在点击确认关闭时触发 0x00A22320 自动续接后续 (2/2) 任务；若线协议直接下发 3 会被 0x00417199 跳过导致无弹窗且不续接。
        // 同时将深渊资格任务回包中的展示经验置 0（真实经验已入库并经 NOTI 37 同步），防止非满级角色在 windowY+0x3e 的 Exp 行与 windowY+0x39 横幅重叠。
        outBuf.U32(rewardType == 3 ? 0u : experience);

        if (type == 0)
        {
            outBuf.U8((byte)consumed.Count);
            foreach (CharacterItem item in consumed)
            {
                outBuf.U8(item.Space);
                outBuf.U16((ushort)item.SlotIndex);
                outBuf.U32(item.ItemCount);
            }
        }

        byte wireRewardType = rewardType == 3 ? (byte)0 : rewardType;
        outBuf.U8(wireRewardType);
        if (wireRewardType is 1 or 2 or 20)
        {
            int maxRewardVal = wireRewardType == 2 ? 2 : 4;
            if (rewardValue == 0 || rewardValue > maxRewardVal)
                return [];

            outBuf.U8(rewardValue);
            for (byte tree = 0; tree < 2; tree++)
            {
                int count = 0;
                foreach (CharacterSkill skill in skills)
                {
                    if (skill.Tree == tree) count++;
                }
                if (count > byte.MaxValue)
                    return [];

                outBuf.U8((byte)count);
                foreach (CharacterSkill skill in skills)
                {
                    if (skill.Tree == tree)
                    {
                        outBuf.U8(skill.Slot);
                        outBuf.U8(skill.SkillId);
                        outBuf.U8(skill.Level);
                    }
                }
            }
            return outBuf.Raw();
        }

        if (wireRewardType != 0)
            return outBuf.Raw();

        outBuf.U8((byte)rewardEntryCount);
        if (gold != 0)
        {
            outBuf.U16(0);
            outBuf.U32(0);
            outBuf.U32(gold);
            outBuf.U8(0);
            outBuf.U16(0);
        }

        foreach (CharacterItem item in grants)
        {
            if (item.Space != 0 ||
                item.SlotIndex > ushort.MaxValue ||
                item.EnhanceType > byte.MaxValue ||
                item.EnhanceValue > ushort.MaxValue)
            {
                return [];
            }

            outBuf.U16((ushort)item.SlotIndex);
            outBuf.U32(item.ItemKey);
            outBuf.U32(item.ItemCount);
            outBuf.U8((byte)item.EnhanceType);
            outBuf.U16((ushort)item.EnhanceValue);
        }

        return outBuf.Raw();
    }

    /// <summary>
    /// 计算已完成任务映射索引所属的 512-bit 分组号与组内位偏移（对应 quest_completion.h QuestCompletionGroup）。
    /// </summary>
    public static int QuestCompletionGroup(uint index, out uint bit)
    {
        bit = 0;
        for (int group = 0; group < CompletionGroupBases.Length; group++)
        {
            uint baseIndex = CompletionGroupBases[group];
            if (index >= baseIndex && index - baseIndex < 512u)
            {
                bit = index - baseIndex;
                return group;
            }
        }
        return -1;
    }

    /// <summary>
    /// 解析 [quest mapping table] 任务 ID 到位图索引的双射表（对应 quest_completion.h ReadQuestCompletionMapping）。
    /// </summary>
    public static bool ReadQuestCompletionMapping(string text, out Dictionary<ushort, ushort> mapping)
    {
        mapping = [];
        List<string> tokens = PvfScriptHelpers.ItemScriptTokens(text);
        if (tokens.Count == 0 || tokens[0] != "[quest mapping table]")
            return false;

        var usedIndices = new HashSet<ushort>();
        for (int i = 1; i < tokens.Count;)
        {
            if (tokens[i] == "[/quest mapping table]")
                return i + 1 == tokens.Count && mapping.Count > 0;

            if (i + 2 >= tokens.Count || tokens[i + 1] != "`->`")
                return false;

            if (!CharacterGrowthAndSkillRules.TryParseUnsigned64(tokens[i], out ulong quest) ||
                quest >= ushort.MaxValue ||
                !CharacterGrowthAndSkillRules.TryParseUnsigned64(tokens[i + 2], out ulong index) ||
                index > ushort.MaxValue ||
                QuestCompletionGroup((uint)index, out _) < 0 ||
                !mapping.TryAdd((ushort)quest, (ushort)index) ||
                !usedIndices.Add((ushort)index))
            {
                return false;
            }

            i += 3;
        }

        return mapping.Count > 0;
    }

    /// <summary>
    /// 根据已完成任务 ID 集合与映射表构建每组 64 字节的完成度位图块（按键升序，对应 quest_completion.h BuildQuestCompletionBlocks）。
    /// </summary>
    public static SortedDictionary<byte, byte[]> BuildQuestCompletionBlocks(
        IEnumerable<ushort> completed,
        IReadOnlyDictionary<ushort, ushort> mapping)
    {
        var blocks = new SortedDictionary<byte, byte[]>();
        if (completed is null || mapping is null)
            return blocks;

        foreach (ushort quest in completed)
        {
            if (!mapping.TryGetValue(quest, out ushort mappedIndex))
                continue;

            int group = QuestCompletionGroup(mappedIndex, out uint bit);
            if (group < 0)
                continue;

            byte groupKey = (byte)group;
            if (!blocks.TryGetValue(groupKey, out byte[]? bitmap))
            {
                bitmap = new byte[64];
                blocks[groupKey] = bitmap;
            }

            bitmap[bit / 8] |= (byte)(1u << (int)(bit % 8));
        }

        return blocks;
    }

    private static bool IsSupportedQuestGrade(List<string> grade)
    {
        if (grade.Count == 0)
            return true;
        if (grade.Count == 1)
        {
            return grade[0] is "`[common unique]`"
                or "`[epic]`"
                or "`[achievement]`"
                or "`[daily]`"
                or "`[normaly repeat]`";
        }
        if (grade.Count == 2 && grade[0] == "`[special daily]`")
        {
            return grade[1] is "`[village attack revenge]`" or "`[schedule]`";
        }
        return false;
    }
}
