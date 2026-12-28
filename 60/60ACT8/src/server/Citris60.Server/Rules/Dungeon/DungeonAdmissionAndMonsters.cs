using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace Citris60.Server;

/// <summary>
/// 地下城脚本字段读取内部辅助工具（对应 quest_progress.h 中的字段切分与整数提取逻辑）。
/// </summary>
internal static class DungeonScriptParser
{
    public static Dictionary<string, List<List<string>>> ReadQuestFields(string source)
    {
        var fields = new Dictionary<string, List<List<string>>>(StringComparer.Ordinal);
        List<string>? values = null;
        foreach (string token in PvfScriptHelpers.ItemScriptTokens(source))
        {
            if (token.Length > 0 && token[0] == '[')
            {
                if (token.Length > 1 && token[1] == '/')
                {
                    values = null;
                }
                else
                {
                    if (!fields.TryGetValue(token, out var groups))
                    {
                        groups = [];
                        fields[token] = groups;
                    }
                    values = [];
                    groups.Add(values);
                }
            }
            else if (values is not null)
            {
                values.Add(token);
            }
        }
        return fields;
    }

    public static bool QuestInteger(string text, out int value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text))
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

    public static List<string> QuestValues(IReadOnlyDictionary<string, List<List<string>>> fields, string tag)
    {
        return fields.TryGetValue(tag, out var groups) && groups.Count == 1
            ? groups[0]
            : [];
    }

    public static bool QuestNumbers(IReadOnlyDictionary<string, List<List<string>>> fields, string tag, out List<int> output)
    {
        output = [];
        if (!fields.TryGetValue(tag, out var groups))
            return true;
        if (groups.Count != 1)
            return false;
        foreach (string token in groups[0])
        {
            if (!QuestInteger(token, out int number))
            {
                output.Clear();
                return false;
            }
            output.Add(number);
        }
        return true;
    }
}

/// <summary>
/// 特殊地下城（死亡之塔地图序列 / 深渊派对封印门与门票消耗）准入配置（对应 dungeon_entry.h）。
/// </summary>
public sealed class SpecialDungeonEntry
{
    public List<ushort> TowerMaps { get; set; } = [];
    public ushort SealMap { get; set; }
    public byte SealX { get; set; }
    public byte SealY { get; set; }
    public List<EntryItemCost> Costs { get; set; } = [];

    public SpecialDungeonEntry Clone()
    {
        return new SpecialDungeonEntry
        {
            TowerMaps = [.. TowerMaps],
            SealMap = SealMap,
            SealX = SealX,
            SealY = SealY,
            Costs = [.. Costs],
        };
    }
}

/// <summary>
/// 地下城入场要求与特殊属性配置（对应 dungeon_entry.h）。
/// </summary>
public sealed class DungeonEntryRequirement
{
    public bool VillageRevenge { get; set; }
    public byte RevengeMinParty { get; set; }
    public byte RevengeMaxParty { get; set; }
    public byte DimensionGroup { get; set; }
    public byte DailyEntryLimit { get; set; }
    public uint Item { get; set; }
    public uint Count { get; set; }
    public uint EventItem { get; set; }
    public uint EventCount { get; set; }
    public bool EventConsume { get; set; } = true;
    public byte MinimumLevel { get; set; }
    public byte NecessaryParty { get; set; }
    public int CoinLimit { get; set; } = -1;
    public int HellCoinLimit { get; set; } = -1;
    public int CharacterCoinLimit { get; set; } = -1;
    public bool Consume { get; set; }
    public bool IsTower { get; set; }
    public bool IsAltar { get; set; }
    public bool TowerCube { get; set; }
    public bool TowerConsumablesOnly { get; set; }
    public bool UsesFatigue { get; set; } = true;
    public bool UsesCof { get; set; } = true;
    public bool WeaknessExempt { get; set; }

    public DungeonEntryRequirement Clone() => (DungeonEntryRequirement)MemberwiseClone();
}

/// <summary>
/// 地下城准入、塔层推进与深渊门配置解析规则（对应 dungeon_entry.h）。
/// </summary>
public static class DungeonEntryRules
{
    public static bool AdvanceTowerStage(ref byte current, byte request, bool cleared)
    {
        if (current > 2 || (request != 1 && request != 2) || (request == 2 && !cleared))
            return false;
        current = Math.Max(current, request);
        return true;
    }

    public static bool ReadTowerMaps(string script, out List<ushort> maps)
    {
        maps = [];
        var fields = DungeonScriptParser.ReadQuestFields(script);
        var dungeonType = DungeonScriptParser.QuestValues(fields, "[dungeon type]");
        if (dungeonType.Count != 1 || dungeonType[0] != "`tower of death`" ||
            !DungeonScriptParser.QuestNumbers(fields, "[death tower map indexes]", out var values) ||
            values.Count == 0 || values[0] <= 0 || values[0] > ushort.MaxValue ||
            values.Count != 1 + values[0] * 2)
        {
            return false;
        }

        var parsed = new ushort[values[0]];
        for (int i = 1; i < values.Count; i += 2)
        {
            if (values[i] <= 0 || values[i] > values[0] ||
                values[i + 1] <= 0 || values[i + 1] > ushort.MaxValue ||
                parsed[values[i] - 1] != 0)
            {
                return false;
            }
            parsed[values[i] - 1] = (ushort)values[i + 1];
        }

        maps = [.. parsed];
        return true;
    }

    public static bool ReadHellEntry(
        string dungeon,
        string worldmap,
        ushort dungeonId,
        IReadOnlyCollection<ushort> completed,
        out SpecialDungeonEntry result,
        bool ticket = true,
        bool bypassQuest = false)
    {
        result = new SpecialDungeonEntry();
        var d = DungeonScriptParser.ReadQuestFields(dungeon);
        var w = DungeonScriptParser.ReadQuestFields(worldmap);

        // 部分原版地下城重复声明完全相同的封印房配置；允许完全一致的重复项，拒绝冲突或畸形声明。
        bool SealNumbers(string tag, out List<int> output)
        {
            output = [];
            if (!d.TryGetValue(tag, out var groups))
                return true;
            if (groups.Count > 1)
            {
                var first = groups[0];
                for (int idx = 1; idx < groups.Count; idx++)
                {
                    if (!groups[idx].SequenceEqual(first, StringComparer.Ordinal))
                        return false;
                }
                var collapsed = new Dictionary<string, List<List<string>>>(StringComparer.Ordinal)
                {
                    [tag] = [first],
                };
                return DungeonScriptParser.QuestNumbers(collapsed, tag, out output);
            }
            return DungeonScriptParser.QuestNumbers(d, tag, out output);
        }

        if (!DungeonScriptParser.QuestNumbers(d, "[hell dungeon]", out var flag) || flag.Count != 1 || flag[0] != 1 ||
            !DungeonScriptParser.QuestNumbers(w, "[hell dungeon]", out var enabled) || enabled.Count != 1 || enabled[0] != 1 ||
            !SealNumbers("[seal door map index]", out var map) || map.Count != 1 || map[0] <= 0 || map[0] > ushort.MaxValue ||
            !SealNumbers("[seal door pos]", out var pos) || pos.Count != 2 ||
            pos[0] < 0 || pos[0] > byte.MaxValue || pos[1] < 0 || pos[1] > byte.MaxValue ||
            !DungeonScriptParser.QuestNumbers(w, "[dungeon]", out var members) || (members.Count % 2) != 0)
        {
            return false;
        }

        List<int> quests = [];
        List<int> costs = [];
        if (ticket &&
            (!DungeonScriptParser.QuestNumbers(w, "[hell quest]", out quests) ||
             !DungeonScriptParser.QuestNumbers(w, "[item condition]", out costs) ||
             costs.Count == 0 || (costs.Count % 2) != 0))
        {
            return false;
        }

        bool isMember = false;
        for (int i = 0; i < members.Count; i += 2)
        {
            if (members[i] == dungeonId)
            {
                isMember = true;
                break;
            }
        }
        if (!isMember)
            return false;

        foreach (int quest in quests)
        {
            if (quest <= 0 || quest > ushort.MaxValue ||
                (!bypassQuest && !completed.Contains((ushort)quest)))
            {
                return false;
            }
        }

        var parsed = new SpecialDungeonEntry
        {
            SealMap = (ushort)map[0],
            SealX = (byte)pos[0],
            SealY = (byte)pos[1],
        };

        for (int i = 0; i < costs.Count; i += 2)
        {
            if (costs[i] <= 0 || costs[i + 1] <= 0)
                return false;
            parsed.Costs.Add(new EntryItemCost
            {
                Item = (uint)costs[i],
                Count = (uint)costs[i + 1],
                Consume = true,
            });
        }

        result = parsed;
        return true;
    }

    public static bool ReadDungeonEntryRequirement(string script, out DungeonEntryRequirement result)
    {
        result = new DungeonEntryRequirement();
        if (string.IsNullOrEmpty(script))
            return false;

        var fields = DungeonScriptParser.ReadQuestFields(script);
        if (!DungeonScriptParser.QuestNumbers(fields, "[required item]", out var values))
            return false;

        var parsed = new DungeonEntryRequirement();

        if (!DungeonScriptParser.QuestNumbers(fields, "[necessary party]", out var party) ||
            party.Count > 1 ||
            (party.Count == 1 && (party[0] < 0 || party[0] > 4)))
        {
            return false;
        }
        if (party.Count == 1)
            parsed.NecessaryParty = (byte)party[0];

        if (!DungeonScriptParser.QuestNumbers(fields, "[village attack revenge dungeon]", out var revenge))
            return false;
        if (revenge.Count > 0)
        {
            if (revenge.Count != 4 || revenge[0] != 1 || revenge[1] != 3 || revenge[2] < 0 ||
                revenge[3] < 1 || revenge[3] > 4 || revenge[2] > revenge[3])
            {
                return false;
            }
            parsed.VillageRevenge = true;
            parsed.RevengeMinParty = (byte)revenge[2];
            parsed.RevengeMaxParty = (byte)revenge[3];
        }

        if (!DungeonScriptParser.QuestNumbers(fields, "[dimension dungeon]", out var dimension))
            return false;
        if (dimension.Count > 0)
        {
            if (dimension.Count != 2 || dimension[0] < 0 || dimension[0] > sbyte.MaxValue ||
                dimension[1] < 0 || dimension[1] > sbyte.MaxValue ||
                (dimension[0] != 0 && dimension[1] == 0))
            {
                return false;
            }
            parsed.DimensionGroup = (byte)dimension[0];
            parsed.DailyEntryLimit = (byte)dimension[1];
        }

        ReadOnlySpan<string> coinTags = ["[coin limit]", "[hell coin limit]", "[character coin limit]"];
        foreach (string tag in coinTags)
        {
            if (!DungeonScriptParser.QuestNumbers(fields, tag, out var limit) ||
                limit.Any(static v => v < -1))
            {
                return false;
            }
            if (limit.Count > 0)
            {
                int last = limit[^1];
                if (tag == "[coin limit]") parsed.CoinLimit = last;
                else if (tag == "[hell coin limit]") parsed.HellCoinLimit = last;
                else parsed.CharacterCoinLimit = last;
            }
        }

        if (!DungeonScriptParser.QuestNumbers(fields, "[minimum required level]", out var minimum) ||
            minimum.Count > 1 ||
            (minimum.Count == 1 && (minimum[0] < 0 || minimum[0] > byte.MaxValue)))
        {
            return false;
        }
        if (minimum.Count == 1)
            parsed.MinimumLevel = (byte)minimum[0];

        var dungeonType = DungeonScriptParser.QuestValues(fields, "[dungeon type]");
        parsed.IsTower = dungeonType.Count == 1 && dungeonType[0] == "`tower of death`";

        ReadOnlySpan<string> towerTags = ["[tower fp cubepiece]", "[tower limit of stackable item]"];
        foreach (string tag in towerTags)
        {
            if (!DungeonScriptParser.QuestNumbers(fields, tag, out var flag) ||
                flag.Count > 1 ||
                (flag.Count == 1 && flag[0] != 0 && flag[0] != 1))
            {
                return false;
            }
            bool enabled = parsed.IsTower && flag.Count == 1 && flag[0] == 1;
            if (tag == "[tower fp cubepiece]") parsed.TowerCube = enabled;
            else parsed.TowerConsumablesOnly = enabled;
        }

        if (!DungeonScriptParser.QuestNumbers(fields, "[blood dungeon]", out var blood) ||
            blood.Count > 1 ||
            (blood.Count == 1 && blood[0] != 0 && blood[0] != 1 && blood[0] != 2))
        {
            return false;
        }
        parsed.IsAltar = blood.Count == 1 && blood[0] == 1;
        parsed.UsesFatigue = !parsed.IsTower && !parsed.IsAltar;
        parsed.WeaknessExempt = !parsed.UsesFatigue || parsed.DimensionGroup != 0;

        ReadOnlySpan<string> exemptTags = ["[ancient dungeon]", "[event dungeon]"];
        foreach (string tag in exemptTags)
        {
            if (!DungeonScriptParser.QuestNumbers(fields, tag, out var flag) || flag.Count > 1)
                return false;
            parsed.WeaknessExempt = parsed.WeaknessExempt || (flag.Count == 1 && flag[0] != 0);
            if (tag == "[event dungeon]" && flag.Count == 1 && flag[0] != 0)
                parsed.UsesFatigue = false;
        }

        if (!DungeonScriptParser.QuestNumbers(fields, "[event dungeon]", out var eventFlag) ||
            !DungeonScriptParser.QuestNumbers(fields, "[event dungeon cof]", out var eventCof) ||
            eventCof.Count > 1 ||
            (eventCof.Count == 1 && eventCof[0] != 0 && eventCof[0] != 1))
        {
            return false;
        }
        if (eventFlag.Count > 0 && eventFlag[0] != 0 && eventCof.Count == 1)
            parsed.UsesCof = eventCof[0] != 0;

        if (values.Count > 0)
        {
            if (values.Count != 3 || values[0] <= 0 || values[1] <= 0 || (values[2] != 0 && values[2] != 1))
                return false;
            parsed.Item = (uint)values[0];
            parsed.Count = (uint)values[1];
            parsed.Consume = values[2] != 0;
        }

        if (!DungeonScriptParser.QuestNumbers(fields, "[event required item]", out var eventTicket))
            return false;
        if (eventTicket.Count > 0)
        {
            if (parsed.Item == 0 || eventTicket.Count != 3 ||
                eventTicket[0] <= 0 || eventTicket[1] <= 0 ||
                (eventTicket[2] != 0 && eventTicket[2] != 1))
            {
                return false;
            }
            parsed.EventItem = (uint)eventTicket[0];
            parsed.EventCount = (uint)eventTicket[1];
            parsed.EventConsume = eventTicket[2] != 0;
        }

        result = parsed;
        return true;
    }
}

/// <summary>
/// 地下城难度解锁与权限数据包规则（对应 dungeon_permission.h）。
/// </summary>
public static class DungeonPermissionRules
{
    /// <summary>
    /// 根据已通关难度与评级索引计算新解锁的地下城难度。评级索引：B=0, A=1, S=2, SS=3, SSS=4。
    /// </summary>
    public static byte UnlockedDungeonDifficulty(byte clearedDifficulty, int rankBonusIndex)
    {
        if (rankBonusIndex < -1 || rankBonusIndex > 4) return 0;
        if (clearedDifficulty == 0) return 1;
        if (clearedDifficulty == 1 && rankBonusIndex >= 0) return 2;
        if (clearedDifficulty == 2 && rankBonusIndex >= 2) return 3;
        return 0;
    }

    public static byte HighestDungeonDifficulty(
        IEnumerable<(ushort DungeonId, byte Difficulty)> permissions,
        ushort dungeonId)
    {
        byte difficulty = 0;
        foreach (var entry in permissions)
        {
            if (entry.DungeonId == dungeonId && entry.Difficulty > difficulty)
                difficulty = entry.Difficulty;
        }
        return difficulty;
    }

    public static byte[] BuildDungeonPermissions(IReadOnlyCollection<(ushort DungeonId, byte Difficulty)> permissions)
    {
        var output = new ByteBuffer(2 + permissions.Count * 3);
        output.U16((ushort)permissions.Count);
        foreach (var entry in permissions)
        {
            output.U16(entry.DungeonId);
            output.U8(entry.Difficulty);
        }
        return output.Raw();
    }
}

/// <summary>
/// 远古图与深渊派对门票免票/扣票策略（对应 dungeon_ticket_policy.h）。
/// </summary>
public sealed class DungeonTicketPolicy
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern uint GetPrivateProfileIntW(
        string lpAppName, string lpKeyName, int nDefault, string lpFileName);

    public bool Ancient { get; set; } = true;
    public bool Hell { get; set; } = true;
    public bool RequirePartySize { get; set; }

    public static DungeonTicketPolicy Load(string databasePath, string? dataDir = null)
    {
        string parent = Path.GetDirectoryName(Path.GetFullPath(databasePath)) ?? string.Empty;
        string file = Path.Combine(parent, "dungeon_tickets.ini");
        if (!File.Exists(file) && !string.IsNullOrWhiteSpace(dataDir))
        {
            string fallback = Path.Combine(Path.GetFullPath(dataDir), "dungeon_tickets.ini");
            if (File.Exists(fallback))
                file = fallback;
        }
        return new DungeonTicketPolicy
        {
            Ancient = GetPrivateProfileIntW("DungeonTickets", "Ancient", 1, file) != 0,
            Hell = GetPrivateProfileIntW("DungeonTickets", "Hell", 1, file) != 0,
            RequirePartySize = GetPrivateProfileIntW("DungeonTickets", "RequirePartySize", 0, file) != 0,
        };
    }

    public List<EntryItemCost> Costs(
        string script,
        DungeonEntryRequirement requirement,
        IReadOnlyList<EntryItemCost> hellCosts)
    {
        var costs = Hell ? new List<EntryItemCost>(hellCosts) : [];
        bool isAncient = DungeonScriptParser.QuestNumbers(DungeonScriptParser.ReadQuestFields(script), "[ancient dungeon]", out var ancient) &&
                         ancient.Count == 1 && ancient[0] != 0;
        if (requirement.Item != 0 && (!isAncient || Ancient))
        {
            costs.Add(new EntryItemCost
            {
                Item = requirement.Item,
                Count = requirement.Count,
                Consume = requirement.Consume,
                PreferredItem = requirement.EventItem,
                PreferredCount = requirement.EventCount,
                PreferredConsume = requirement.EventConsume,
            });
        }
        return costs;
    }
}

/// <summary>
/// 地下城特殊通关目标条件（对应 dungeon_clear_condition.h）。
/// </summary>
public sealed class DungeonClearTarget
{
    public string Event { get; set; } = string.Empty;
    public uint Id { get; set; }
    public uint Required { get; set; }
}

/// <summary>
/// 地下城通关条件解析、饱和计数器推进与被动建筑检测（对应 dungeon_clear_condition.h）。
/// </summary>
public static class DungeonClearConditionRules
{
    public static List<DungeonClearTarget> ReadDungeonClearTargets(string script)
    {
        var tokens = PvfScriptHelpers.ItemScriptTokens(script);
        var targets = new List<DungeonClearTarget>();
        bool inside = false;
        for (int i = 0; i < tokens.Count; i++)
        {
            if (tokens[i] == "[clear condition]")
            {
                if (inside) return [];
                inside = true;
                continue;
            }
            if (tokens[i] == "[/clear condition]")
            {
                if (!inside) return [];
                inside = false;
                continue;
            }
            if (!inside)
                continue;

            if (tokens[i].Length == 0 || tokens[i][0] != '[' || i + 2 >= tokens.Count ||
                !DungeonScriptParser.QuestInteger(tokens[i + 1], out int id) ||
                !DungeonScriptParser.QuestInteger(tokens[i + 2], out int count) ||
                id < 0 || count <= 0)
            {
                return [];
            }

            targets.Add(new DungeonClearTarget
            {
                Event = tokens[i],
                Id = (uint)id,
                Required = (uint)count,
            });
            i += 2;
        }
        return inside ? [] : targets;
    }

    public static bool AdvanceDungeonClearTarget(
        IReadOnlyList<DungeonClearTarget> targets,
        List<uint> progress,
        string eventName,
        uint id)
    {
        if (targets.Count == 0)
            return false;

        if (progress.Count != targets.Count)
        {
            progress.Clear();
            for (int i = 0; i < targets.Count; i++)
                progress.Add(0);
        }

        bool advanced = false;
        bool complete = true;
        for (int i = 0; i < targets.Count; i++)
        {
            var target = targets[i];
            if (target.Event == eventName && target.Id == id && progress[i] < target.Required)
            {
                progress[i]++;
                advanced = true;
            }
            if (progress[i] < target.Required)
                complete = false;
        }
        return advanced && complete;
    }

    public static bool MapContainsPassiveObject(string script, ushort id)
    {
        if (!DungeonScriptParser.QuestNumbers(DungeonScriptParser.ReadQuestFields(script), "[passive object]", out var objects) ||
            (objects.Count % 4) != 0)
        {
            return false;
        }
        for (int i = 0; i < objects.Count; i += 4)
        {
            if (objects[i] == id)
                return true;
        }
        return false;
    }
}

/// <summary>
/// 怪物职责分类、绿名怪识别与地下城基础等级解析规则（对应 monster_level.h）。
/// </summary>
public static class MonsterLevelRules
{
    public static bool IsNamedMonster(uint id) =>
        (id >= 50000 && id <= 51000) || (id >= 56000 && id <= 60000);

    public static byte MonsterRole(byte kind) =>
        kind is >= 5 and <= 8 ? (byte)(kind - 5) : kind;

    public static bool ParseDungeonBasisLevel(string text, out int level)
    {
        level = 0;
        if (string.IsNullOrEmpty(text))
            return false;

        bool reading = false;
        bool seen = false;
        bool found = false;
        int parsed = 0;

        using var reader = new StringReader(text);
        string? rawLine;
        while ((rawLine = reader.ReadLine()) is not null)
        {
            string line = rawLine;
            int comment = line.IndexOf("//", StringComparison.Ordinal);
            if (comment >= 0)
                line = line[..comment];

            line = line.TrimStart(' ', '\t', '\r');
            if (line.Length == 0)
                continue;

            if (line[0] == '[')
            {
                if (reading && !found)
                    return false;
                int end = line.IndexOf(']');
                string header = end < 0 ? line : line[..(end + 1)];
                reading = header == "[basis level]";
                if (!reading)
                    continue;
                if (seen)
                    return false;
                seen = true;
                line = end < 0 ? string.Empty : line[(end + 1)..];
            }

            if (!reading)
                continue;

            string trimmed = line.Trim();
            if (trimmed.Length == 0)
                continue;

            if (found ||
                !int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed) ||
                parsed < 1 || parsed > byte.MaxValue)
            {
                return false;
            }
            found = true;
        }

        if (!found)
            return false;

        level = parsed;
        return true;
    }

    public static bool ResolveMapMonsterLevel(int basisLevel, bool relative, int parameter, out ushort level)
    {
        level = 0;
        if (relative && (basisLevel < 1 || basisLevel > byte.MaxValue))
            return false;

        long resolved = (long)parameter + (relative ? basisLevel : 0);
        if (resolved < 1 || resolved > byte.MaxValue)
            return false;

        level = (ushort)resolved;
        return true;
    }
}

/// <summary>
/// 精英怪（Champion）词缀特性 ID 映射与脚本解析规则（对应 champion_features.h）。
/// </summary>
public static class ChampionFeatureRules
{
    private static readonly (string Name, uint Value)[] FeatureDefinitions =
    [
        ("[Immune-Magic]", 130816u),
        ("[Immune-Physic]", 65281u),
        ("[Enhance-Physicaldefense]", 196354u),
        ("[Enhance-Magicaldefense]", 196355u),
        ("[Immune-Fire]", 196612u),
        ("[Immune-Water]", 196613u),
        ("[Immune-Light]", 196614u),
        ("[Immune-Dark]", 196615u),
        ("[Immune-ActiveStatus]", 262152u),
        ("[Enchant-Fire]", 261641u),
        ("[Enchant-Water]", 261642u),
        ("[Enchant-Light]", 261643u),
        ("[Enchant-Dark]", 261644u),
        ("[Speedup-Move]", 131085u),
        ("[Speedup-Attack]", 196622u),
        ("[Speedup-Hitrecovery]", 196623u),
        ("[Speedup-Wakeup]", 131088u),
        ("[Speedup-Hpregen]", 262161u),
        ("[Etc-Neverfly]", 65554u),
        ("[Etc-Reserrection]", 131091u),
        ("[onAttack-stun]", 195860u),
        ("[onAttack-bleeding]", 195861u),
        ("[onAttack-confuse]", 195862u),
        ("[onAttack-slow]", 195863u),
        ("[onAttack-lightning]", 195864u),
        ("[onAttack-poison]", 195865u),
        ("[onAttack-blind]", 195866u),
        ("[high-activestatus]", 196635u),
    ];

    public static bool TryLookupFeatureId(string featureName, out uint featureId)
    {
        foreach (var (name, value) in FeatureDefinitions)
        {
            if (name == featureName)
            {
                featureId = value;
                return true;
            }
        }
        featureId = 0;
        return false;
    }

    public static bool ReadChampionFeatures(IReadOnlyList<string> tokens, ref int index, out List<uint> result)
    {
        result = [];
        if (index < 0 || index >= tokens.Count ||
            !int.TryParse(tokens[index], NumberStyles.Integer, CultureInfo.InvariantCulture, out int count) ||
            count < 0 || count > 255 ||
            index + 1 + count > tokens.Count)
        {
            return false;
        }

        index++;
        var parsed = new List<uint>(count);
        for (int i = 0; i < count; i++)
        {
            string raw = tokens[index++];
            if (raw.Length < 2 || raw[0] != '`' || raw[^1] != '`')
                return false;
            string name = raw[1..^1];
            if (TryLookupFeatureId(name, out uint value))
                parsed.Add(value);
        }

        result = parsed;
        return true;
    }

    public static bool ReadChampionFeatures(TextReader input, out List<uint> result)
    {
        result = [];
        if (!ReadIntToken(input, out int count) || count < 0 || count > 255)
            return false;

        var parsed = new List<uint>(count);
        for (int i = 0; i < count; i++)
        {
            if (!ReadBacktickQuoted(input, out string name))
                return false;
            if (TryLookupFeatureId(name, out uint value))
                parsed.Add(value);
        }

        result = parsed;
        return true;
    }

    private static void SkipWhitespace(TextReader reader)
    {
        while (true)
        {
            int peek = reader.Peek();
            if (peek < 0 || !char.IsWhiteSpace((char)peek))
                break;
            reader.Read();
        }
    }

    private static bool ReadIntToken(TextReader reader, out int value)
    {
        value = 0;
        SkipWhitespace(reader);
        var sb = new StringBuilder();
        int first = reader.Peek();
        if (first is '+' or '-')
            sb.Append((char)reader.Read());
        while (true)
        {
            int ch = reader.Peek();
            if (ch is < '0' or > '9')
                break;
            sb.Append((char)reader.Read());
        }
        return sb.Length > 0 && int.TryParse(sb.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    private static bool ReadBacktickQuoted(TextReader reader, out string value)
    {
        value = string.Empty;
        SkipWhitespace(reader);
        if (reader.Peek() != '`')
            return false;
        reader.Read();

        var sb = new StringBuilder();
        while (true)
        {
            int ch = reader.Read();
            if (ch < 0)
                return false;
            if (ch == '\\')
            {
                int escaped = reader.Read();
                if (escaped < 0)
                    return false;
                sb.Append((char)escaped);
                continue;
            }
            if (ch == '`')
            {
                value = sb.ToString();
                return true;
            }
            sb.Append((char)ch);
        }
    }
}
