using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed record SeasonLevelReward(uint Level, uint BitMask, uint Item, uint Count);

public sealed record SeasonPenaltyBand(uint MinFame, uint MaxFame, uint Ratio);

public sealed record SeasonPenaltyRule(uint Number, uint DefaultRatio, SeasonPenaltyBand[] Bands);

public sealed record SeasonPenaltyRange(uint MinLevel, uint MaxLevel, IReadOnlyDictionary<uint, SeasonPenaltyRule> Rules);

public sealed record SeasonDungeonCategory(
    string Type,
    IReadOnlyDictionary<uint, uint> DefaultExperience,
    uint[] Dungeons,
    uint PenaltyRule,
    bool CsOnly,
    uint ScalarExperience)
{
    public uint ExperienceFor(byte difficulty)
    {
        return DefaultExperience.TryGetValue(difficulty, out uint value) ? value : ScalarExperience;
    }
}

/// <summary>
/// CN115 1.1.0 迷雾誓约/赛季等级 PVF 配置:
/// contents/system/seasonlevel/main.cos。字段结构按 1.1.0 客户端帧 2798/2852 与 2405/2416 业务需要解析。
/// </summary>
public sealed class PvfSeasonLevelCatalog
{
    private readonly List<(uint Level, uint AccumulatedExperience, uint AddFame)> chart;
    private readonly Dictionary<uint, SeasonDungeonCategory> byDungeon;
    private readonly Dictionary<uint, SeasonDungeonCategory> byRaidArea;
    private readonly Dictionary<uint, SeasonDungeonCategory> csByDungeon;
    private readonly Dictionary<uint, SeasonDungeonCategory> csByRaidArea;
    private readonly Dictionary<string, uint> slots;

    public uint SeasonId { get; }
    public uint MinimumCharacterLevel { get; }
    public uint MaximumOathAcquisitions { get; }
    public uint[] OathEquipment { get; }
    public SeasonLevelReward[] LevelRewards { get; }
    public SeasonPenaltyRange[] PenaltyRanges { get; }
    public IReadOnlyDictionary<string, uint> CategorySlots => slots;
    public IReadOnlyDictionary<uint, SeasonDungeonCategory> Dungeons => byDungeon;
    public IReadOnlyDictionary<uint, SeasonDungeonCategory> RaidAreas => byRaidArea;
    public int MaximumLevel => chart.Count == 0 ? 0 : checked((int)chart[^1].Level);
    public uint MaximumExperience => chart.Count == 0 ? 0u : chart[^1].AccumulatedExperience;

    public PvfSeasonLevelCatalog(PvfContentSource source)
        : this(source.Read("contents/system/seasonlevel/main.cos"))
    {
    }

    public PvfSeasonLevelCatalog(IEnumerable<PvfToken> tokens)
    {
        PvfToken[] t = tokens.ToArray();
        SeasonId = checked((uint)ScalarInteger(t, "season id"));
        MinimumCharacterLevel = checked((uint)ScalarInteger(t, "require minimum level"));
        MaximumOathAcquisitions = checked((uint)ScalarInteger(t, "max oath acquisition count"));
        OathEquipment = BlockIntegers(t, "oath equipment list").Select(v => checked((uint)v)).ToArray();
        if (SeasonId == 0 || MinimumCharacterLevel == 0 || OathEquipment.Length == 0)
            throw new InvalidDataException("Invalid CN season identity or limits");

        chart = new List<(uint, uint, uint)>();
        ParseChart(t, chart);
        if (chart.Count == 0)
            throw new InvalidDataException("CN season experience chart is empty");
        for (int i = 0; i < chart.Count; i++)
        {
            if (chart[i].Level != i + 1 || (i > 0 && chart[i].AccumulatedExperience <= chart[i - 1].AccumulatedExperience))
                throw new InvalidDataException("Incomplete or unordered CN season experience table");
        }

        LevelRewards = ParseLevelRewards(t);
        if (LevelRewards.Length == 0)
            throw new InvalidDataException("Invalid CN season level reward");
        if (MaximumOathAcquisitions > chart.Count)
            throw new InvalidDataException("CN season acquisition and level tables disagree");

        PenaltyRanges = ParsePenaltyRanges(t);
        slots = ParseSlots(t);
        (byDungeon, byRaidArea, csByDungeon, csByRaidArea) = ParseDungeonCategories(t, slots);
    }

    public uint Level(uint experience)
    {
        foreach ((uint level, uint acc, _) in chart)
            if (experience <= acc) return level;
        return chart[^1].Level;
    }

    public uint ExperienceForLevel(uint level)
    {
        if (chart.Count == 0 || level <= 1) return 0u;
        uint clamped = Math.Min(level, chart[^1].Level);
        int previousIndex = checked((int)clamped - 2);
        return Math.Min(chart[^1].AccumulatedExperience, checked(chart[previousIndex].AccumulatedExperience + 1u));
    }

    /// <summary>
    /// 1.1.0 0x1414670：由经验等级换取的太初誓约获取次数，达到最高级前 MaximumOathAcquisitions 级开始计数，封顶为 max oath acquisition count。
    /// </summary>
    public uint AcquisitionCount(uint experience)
    {
        uint level = Level(experience);
        uint start = chart[^1].Level > MaximumOathAcquisitions ? chart[^1].Level - MaximumOathAcquisitions : 0;
        if (level <= start) return 0;
        return Math.Min(MaximumOathAcquisitions, level - start);
    }

    public SeasonLevelReward? FindReward(uint stage)
    {
        foreach (SeasonLevelReward reward in LevelRewards)
            if (reward.Level == stage) return reward;
        return null;
    }

    public SeasonDungeonCategory? FindDungeon(uint dungeon)
    {
        return byDungeon.TryGetValue(dungeon, out SeasonDungeonCategory? category) ? category : null;
    }

    public SeasonDungeonCategory? FindRaidArea(uint raidArea)
    {
        return byRaidArea.TryGetValue(raidArea, out SeasonDungeonCategory? category) ? category : null;
    }

    /// <summary>
    /// 解析 [season level system exp]（etc action 394）引用的经验源条目。
    /// 优先查 cs only 虚拟条目表（与正式副本索引物理隔离），找不到时再回退正式表。
    /// </summary>
    public SeasonDungeonCategory? FindExpItemCategory(uint sourceId, bool isRaidArea)
    {
        if (isRaidArea)
        {
            if (csByRaidArea.TryGetValue(sourceId, out SeasonDungeonCategory? cs)) return cs;
            return byRaidArea.TryGetValue(sourceId, out SeasonDungeonCategory? normal) ? normal : null;
        }
        if (csByDungeon.TryGetValue(sourceId, out SeasonDungeonCategory? csDungeon)) return csDungeon;
        return byDungeon.TryGetValue(sourceId, out SeasonDungeonCategory? normalDungeon) ? normalDungeon : null;
    }

    public uint CategorySourceType(string type)
    {
        // 1.1.0 0x1412dc0 与 account_season_week CHECK(source_type BETWEEN 1 AND 6)：
        // 2798 每周经验行的 source_type 为 1..6 分类枚举，而非 [dungeon category exp slot index] 的 1..5 槽位号。
        return type.Trim().ToLowerInvariant() switch
        {
            "normal dungeon" => 1u,
            "higher dungeon" => 2u,
            "legion" => 3u,
            "raid" => 4u,
            "oath" => 5u,
            "etc" => 6u,
            _ => 0u
        };
    }

    public uint PenaltyRatio(uint characterLevel, uint fame, uint ruleSet)
    {
        if (ruleSet == 0) return 100u;
        SeasonPenaltyRange? range = PenaltyRanges.FirstOrDefault(r => characterLevel >= r.MinLevel && characterLevel <= r.MaxLevel);
        if (range == null || !range.Rules.TryGetValue(ruleSet, out SeasonPenaltyRule? rule)) return 100u;
        foreach (SeasonPenaltyBand band in rule.Bands)
            if (fame >= band.MinFame && fame <= band.MaxFame) return band.Ratio;
        return rule.DefaultRatio;
    }

    private static uint ScalarInteger(PvfToken[] t, string label)
    {
        int i = Array.FindIndex(t, token => token.Label == label);
        if (i < 0 || i + 1 >= t.Length || !t[i + 1].IsInteger)
            throw new InvalidDataException("Invalid CN season scalar " + label);
        return checked((uint)t[i + 1].Bits);
    }

    private static int[] BlockIntegers(PvfToken[] t, string label)
    {
        int i = Array.FindIndex(t, token => token.Label == label);
        if (i < 0) throw new InvalidDataException("Unclosed CN season block " + label);
        var result = new List<int>();
        while (++i < t.Length && t[i].Label != "/" + label)
            if (t[i].IsInteger) result.Add(t[i].Bits);
        if (i >= t.Length) throw new InvalidDataException("Unclosed CN season block " + label);
        return result.ToArray();
    }

    private static void ParseChart(PvfToken[] t, List<(uint Level, uint Acc, uint Fame)> chart)
    {
        int start = Array.FindIndex(t, token => token.Label == "exp level chart");
        if (start < 0) throw new InvalidDataException("Missing CN season experience chart");
        int i = start;
        while (++i < t.Length)
        {
            string? label = t[i].Label;
            if (label == "/exp level chart") break;
            if (label != "level") continue;
            uint level = NextUInt(t, ref i);
            uint exp = 0, fame = 0;
            while (++i < t.Length && t[i].Label != "/level")
            {
                if (t[i].Label == "acc exp") exp = NextUInt(t, ref i);
                else if (t[i].Label == "add fame value") fame = NextUInt(t, ref i);
            }
            chart.Add((level, exp, fame));
        }
        if (i >= t.Length) throw new InvalidDataException("Unclosed CN season experience chart");
    }

    private static SeasonLevelReward[] ParseLevelRewards(PvfToken[] t)
    {
        int start = Array.FindIndex(t, token => token.Label == "mist oath level reward");
        if (start < 0) throw new InvalidDataException("Missing CN season level rewards");
        var rewards = new List<SeasonLevelReward>();
        int i = start;
        while (++i < t.Length && t[i].Label != "/mist oath level reward")
        {
            if (t[i].Label != "level") continue;
            uint level = NextUInt(t, ref i);
            uint mask = 0, item = 0, count = 0;
            while (++i < t.Length && t[i].Label != "/level")
            {
                if (t[i].Label == "bit mask") mask = NextUInt(t, ref i);
                else if (t[i].Label == "reward")
                {
                    item = NextUInt(t, ref i);
                    count = NextUInt(t, ref i);
                }
            }
            if (level == 0 || mask == 0 || item == 0 || count == 0)
                throw new InvalidDataException("Invalid CN season level reward");
            if (rewards.Any(r => r.Level == level || (r.BitMask & mask) != 0))
                throw new InvalidDataException("Duplicate CN season level reward");
            rewards.Add(new SeasonLevelReward(level, mask, item, count));
        }
        return rewards.ToArray();
    }

    private static SeasonPenaltyRange[] ParsePenaltyRanges(PvfToken[] t)
    {
        int start = Array.FindIndex(t, token => token.Label == "penalty rule set");
        if (start < 0) throw new InvalidDataException("Missing CN season penalty rule set");
        var ranges = new List<SeasonPenaltyRange>();
        int i = start;
        while (++i < t.Length && t[i].Label != "/penalty rule set")
        {
            if (t[i].Label != "level") continue;
            uint min = NextUInt(t, ref i);
            uint max = NextUInt(t, ref i);
            var rules = new Dictionary<uint, SeasonPenaltyRule>();
            while (++i < t.Length && t[i].Label != "/level")
            {
                if (t[i].Label != "rule") continue;
                uint no = 0, defaultRatio = 0;
                var bands = new List<SeasonPenaltyBand>();
                while (++i < t.Length && t[i].Label != "/rule")
                {
                    if (t[i].Label == "no") no = NextUInt(t, ref i);
                    else if (t[i].Label == "default exp ratio") defaultRatio = NextUInt(t, ref i);
                    else if (t[i].Label == "exp ratio")
                    {
                        var values = new List<uint>();
                        while (++i < t.Length && t[i].Label != "/exp ratio")
                            if (t[i].IsInteger) values.Add(checked((uint)t[i].Bits));
                        if (values.Count % 3 != 0) throw new InvalidDataException("Invalid CN season penalty band");
                        for (int j = 0; j < values.Count; j += 3)
                            bands.Add(new SeasonPenaltyBand(values[j], values[j + 1], values[j + 2]));
                        break;
                    }
                }
                if (no == 0) throw new InvalidDataException("Invalid CN season penalty rule");
                rules[no] = new SeasonPenaltyRule(no, defaultRatio, bands.ToArray());
            }
            ranges.Add(new SeasonPenaltyRange(min, max, rules));
        }
        return ranges.ToArray();
    }

    private static Dictionary<string, uint> ParseSlots(PvfToken[] t)
    {
        int start = Array.FindIndex(t, token => token.Label == "dungeon category exp slot index");
        if (start < 0) throw new InvalidDataException("Missing CN season category slots");
        var slots = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
        int i = start;
        while (++i < t.Length && t[i].Label != "/dungeon category exp slot index")
        {
            string? name = t[i].Text?.Trim();
            if (string.IsNullOrEmpty(name) || i + 1 >= t.Length || !t[i + 1].IsInteger) continue;
            slots[name.ToLowerInvariant()] = checked((uint)t[++i].Bits);
        }
        if (slots.Count == 0) throw new InvalidDataException("Invalid CN season category slots");
        return slots;
    }

    private static (Dictionary<uint, SeasonDungeonCategory>, Dictionary<uint, SeasonDungeonCategory>, Dictionary<uint, SeasonDungeonCategory>, Dictionary<uint, SeasonDungeonCategory>) ParseDungeonCategories(PvfToken[] t, Dictionary<string, uint> slots)
    {
        int start = Array.FindIndex(t, token => token.Label == "dungeon categories");
        if (start < 0) throw new InvalidDataException("Missing CN season dungeon categories");
        var byDungeon = new Dictionary<uint, SeasonDungeonCategory>();
        var byRaidArea = new Dictionary<uint, SeasonDungeonCategory>();
        var csByDungeon = new Dictionary<uint, SeasonDungeonCategory>();
        var csByRaidArea = new Dictionary<uint, SeasonDungeonCategory>();
        int i = start;
        while (++i < t.Length && t[i].Label != "/dungeon categories")
        {
            if (t[i].Label != "dungeon category") continue;
            string type = string.Empty;
            var defaultExp = new Dictionary<uint, uint>();
            uint scalarExp = 0;
            var dungeons = new List<uint>();
            var raidAreas = new List<uint>();
            uint penaltyRule = 0;
            bool csOnly = false;
            while (++i < t.Length && t[i].Label != "/dungeon category")
            {
                string? label = t[i].Label;
                switch (label)
                {
                    case "type":
                        if (++i < t.Length) type = (t[i].Text ?? string.Empty).Trim();
                        break;
                    case "default exp":
                    {
                        var values = new List<int>();
                        while (++i < t.Length && t[i].Label != "/default exp")
                            if (t[i].IsInteger) values.Add(t[i].Bits);
                        if (values.Count == 1 && values[0] != -1)
                        {
                            scalarExp = values[0] > 0 ? checked((uint)values[0]) : 0u;
                        }
                        else if (values.Count >= 2 && values[0] == -1 && values.Count % 2 == 1)
                        {
                            for (int j = 1; j + 1 < values.Count; j += 2)
                                defaultExp[checked((uint)values[j])] = values[j + 1] < 0 ? 0u : checked((uint)values[j + 1]);
                        }
                        else
                        {
                            throw new InvalidDataException("Invalid CN season default exp");
                        }
                        break;
                    }
                    case "dungeon index":
                        while (++i < t.Length && t[i].Label != "/dungeon index")
                            if (t[i].IsInteger && t[i].Bits > 0) dungeons.Add(checked((uint)t[i].Bits));
                        break;
                    case "raid area":
                        while (++i < t.Length && t[i].Label != "/raid area")
                            if (t[i].IsInteger && t[i].Bits > 0) raidAreas.Add(checked((uint)t[i].Bits));
                        break;
                    case "enable penalty rule set":
                        if (++i < t.Length && t[i].IsInteger) penaltyRule = checked((uint)t[i].Bits);
                        break;
                    case "cs only":
                        csOnly = true;
                        break;
                }
            }
            string normalizedType = type.ToLowerInvariant();
            if (!slots.ContainsKey(type))
                throw new InvalidDataException("Unknown CN season category " + type);
            var category = new SeasonDungeonCategory(normalizedType, defaultExp, dungeons.ToArray(), penaltyRule, csOnly, scalarExp);
            bool usesRaidArea = normalizedType == "legion" || normalizedType == "raid";
            if (csOnly)
            {
                // CS 虚拟条目不参与正式副本经验映射，单独保留供 [season level system exp]（action 394）道具查询。
                if (usesRaidArea)
                {
                    foreach (uint area in raidAreas) csByRaidArea[area] = category;
                }
                else
                {
                    foreach (uint dungeon in dungeons) csByDungeon[dungeon] = category;
                }
                continue;
            }
            if (usesRaidArea)
            {
                foreach (uint area in raidAreas)
                    if (!byRaidArea.TryAdd(area, category))
                        throw new InvalidDataException("Duplicate CN season source identity " + area);
            }
            else
            {
                foreach (uint dungeon in dungeons)
                    if (!byDungeon.TryAdd(dungeon, category))
                        throw new InvalidDataException("Duplicate CN season source identity " + dungeon);
            }
        }
        return (byDungeon, byRaidArea, csByDungeon, csByRaidArea);
    }

    private static uint NextUInt(PvfToken[] t, ref int i)
    {
        if (++i >= t.Length || !t[i].IsInteger)
            throw new InvalidDataException("Expected CN season unsigned integer");
        return checked((uint)t[i].Bits);
    }
}
