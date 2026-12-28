namespace Citris60.Server;

/// <summary>
/// NPC 合成设计图配方（对应 item_compound.h CompoundRecipe）。
/// </summary>
public sealed class CompoundRecipe
{
    public uint Gold { get; set; }
    public List<(uint Id, uint Amount)> Materials { get; set; } = [];
    public List<(uint Id, uint Amount)> Products { get; set; } = [];
    public List<(uint Id, uint Amount)> Skills { get; set; } = [];
}

/// <summary>
/// NPC 物品生产合成规则（对应 item_compound.h）。
/// </summary>
public static class ItemCompoundRules
{
    public static bool ReadCompoundRecipe(string text, out CompoundRecipe result)
    {
        result = new CompoundRecipe();
        var tokens = PvfScriptHelpers.ItemScriptTokens(text);
        int typeIndex = tokens.IndexOf("[stackable type]");
        if (typeIndex < 0 ||
            typeIndex + 1 >= tokens.Count ||
            tokens[typeIndex + 1] is not ("`[recipe]`" or "`[etc]`" or "`[waste]`"))
        {
            return false;
        }

        int cursor = tokens.IndexOf("[int data]");
        if (cursor < 0)
            return false;
        cursor++;

        var parsed = new CompoundRecipe();
        List<(uint Id, uint Amount)>[] lists = [parsed.Materials, parsed.Products, parsed.Skills];

        for (int listIdx = 0; listIdx < lists.Length; listIdx++)
        {
            var list = lists[listIdx];
            if (cursor >= tokens.Count || !PvfScriptHelpers.CommerceNumber(tokens[cursor++], out uint count) || count > 100)
                return false;

            for (uint i = 0; i < count; i++)
            {
                if (tokens.Count - cursor < 2 ||
                    !PvfScriptHelpers.CommerceNumber(tokens[cursor++], out uint id) ||
                    !PvfScriptHelpers.CommerceNumber(tokens[cursor++], out uint amount) ||
                    amount == 0)
                {
                    return false;
                }

                if (id == 0)
                {
                    if (listIdx != 0 || amount > (uint)int.MaxValue - parsed.Gold)
                        return false;
                    parsed.Gold += amount;
                }
                else
                {
                    list.Add((id, amount));
                }
            }
        }

        // 模式 1/2 设计图属于附魔/副职业体系，非普通 NPC 生产配方
        if (cursor < tokens.Count && tokens[cursor] == "0")
            cursor++;
        if (cursor >= tokens.Count ||
            tokens[cursor] != "[/int data]" ||
            parsed.Products.Count == 0 ||
            (parsed.Materials.Count == 0 && parsed.Gold == 0))
        {
            return false;
        }

        result = parsed;
        return true;
    }

    public static List<uint> NpcProductionShops(string text)
    {
        var tokens = PvfScriptHelpers.ItemScriptTokens(text);
        var shops = new List<uint>();
        bool role = false;

        for (int i = 0; i < tokens.Count; i++)
        {
            if (tokens[i] == "[role]")
            {
                role = true;
            }
            else if (tokens[i] == "[/role]")
            {
                role = false;
            }
            else if (role && tokens[i] == "`[product item]`" && i + 1 < tokens.Count)
            {
                if (PvfScriptHelpers.CommerceNumber(tokens[++i], out uint shop) && shop != 0)
                    shops.Add(shop);
            }
        }
        return shops;
    }
}

/// <summary>
/// 诺顿标准装备分解规则（对应 item_disjoint.h DisjointRules）。
/// </summary>
public sealed class DisjointRules
{
    public bool Valid { get; set; }
    public uint Cube { get; set; }
    public uint Divisor { get; set; }
    public float[] Factor { get; set; } = new float[6];
    public float[] JackpotDivisor { get; set; } = new float[6];
    public float[] OrdinaryDivisor { get; set; } = new float[6];
    public uint[] Chance { get; set; } = new uint[6];
    public List<uint>[] Additional { get; set; } = [[], [], [], [], [], []];
}

/// <summary>
/// 装备分解与地下城可丢弃规则（对应 item_disjoint.h）。
/// </summary>
public static class ItemDisjointRules
{
    public static DisjointRules ReadDisjointRules(string text)
    {
        var result = new DisjointRules();
        var tokens = PvfScriptHelpers.ItemScriptTokens(text);
        bool hasBase = false;
        bool hasPool = false;
        bool hasExtra = false;

        bool NextInt(ref int idx, out uint val)
        {
            val = 0;
            return idx < tokens.Count && PvfScriptHelpers.CommerceNumber(tokens[idx++], out val);
        }

        bool NextReal(ref int idx, out float val)
        {
            val = 0;
            return idx < tokens.Count && ItemScriptSectionHelpers.StrictNonNegativeFloat(tokens[idx++], out val);
        }

        for (int i = 0; i < tokens.Count;)
        {
            string tag = tokens[i++];
            if (tag == "[cube index]" && i < tokens.Count && tokens[i] == "`[no element]`")
            {
                i++;
                if (!NextInt(ref i, out uint cube) || cube == 0)
                    return new DisjointRules();
                result.Cube = cube;
            }
            else if (tag == "[cube creation const]")
            {
                if (!NextInt(ref i, out uint divisor) || divisor == 0)
                    return new DisjointRules();
                result.Divisor = divisor;
                for (int n = 0; n < result.Factor.Length; n++)
                {
                    if (!NextReal(ref i, out result.Factor[n]))
                        return new DisjointRules();
                }
                hasBase = true;
            }
            else if (tag == "[additional result]")
            {
                for (int n = 0; n < result.Additional.Length; n++)
                {
                    if (!NextInt(ref i, out uint count) || count > 100)
                        return new DisjointRules();
                    for (uint k = 0; k < count; k++)
                    {
                        if (!NextInt(ref i, out uint item) || item == 0)
                            return new DisjointRules();
                        result.Additional[n].Add(item);
                    }
                }
                hasPool = true;
            }
            else if (tag == "[additional result const]")
            {
                for (int n = 0; n < 6; n++)
                {
                    if (!NextReal(ref i, out result.JackpotDivisor[n]))
                        return new DisjointRules();
                    if (result.JackpotDivisor[n] != 0f)
                    {
                        if (!NextReal(ref i, out result.OrdinaryDivisor[n]) ||
                            result.OrdinaryDivisor[n] == 0f ||
                            !NextInt(ref i, out result.Chance[n]) ||
                            result.Chance[n] > 100)
                        {
                            return new DisjointRules();
                        }
                    }
                }
                hasExtra = true;
            }
        }

        result.Valid = result.Cube != 0 && hasBase && hasPool && hasExtra;
        for (int n = 0; n < 6; n++)
        {
            if (result.Additional[n].Count > 0 &&
                (result.JackpotDivisor[n] == 0f || result.OrdinaryDivisor[n] == 0f))
            {
                result.Valid = false;
            }
        }
        return result;
    }

    public static bool CanDisjointItem(ItemCommerce item, bool stackable)
    {
        return !stackable &&
               PvfScriptHelpers.CanDestroyItem(item) &&
               !item.ImpossibleDisjoint &&
               !string.IsNullOrEmpty(item.EquipmentType);
    }

    public static bool CanDropDungeonItem(ItemCommerce item, bool stackable, bool isSealed = false)
    {
        return PvfScriptHelpers.CanTransferItem(item, isSealed) &&
               item.Rarity <= 2 &&
               (stackable || (!string.IsNullOrEmpty(item.EquipmentType) && item.EquipmentType != "`[title name]`"));
    }

    public static bool DisjointBaseCount(ItemCommerce item, uint sellRate, uint divisor, float factor, out uint result)
    {
        result = 0;
        if (!PvfScriptHelpers.TryGetPricingValue(item, out uint pricing) ||
            divisor == 0 || sellRate > 1000 || !float.IsFinite(factor) || factor < 0f)
        {
            return false;
        }

        ulong adjusted = (ulong)pricing * 11 / 10;
        ulong price = adjusted * sellRate / 1000;
        double count = (double)(price * 1000 / divisor) * factor / 1000.0;
        if (!double.IsFinite(count) || count > int.MaxValue)
            return false;

        result = Math.Max(1u, (uint)count);
        return true;
    }

    public static bool RollDisjoint(
        DisjointRules rules,
        ItemCommerce item,
        uint sellRate,
        Random random,
        List<(uint ItemId, uint Count)> result,
        bool alwaysJackpot = false)
    {
        result.Clear();
        if (!rules.Valid || !CanDisjointItem(item, stackable: false) ||
            !PvfScriptHelpers.TryGetPricingValue(item, out _) || sellRate > 1000)
        {
            return false;
        }

        if (!DisjointBaseCount(item, sellRate, rules.Divisor, rules.Factor[item.Rarity], out uint count))
            return false;

        result.Add((rules.Cube, count));
        var pool = rules.Additional[item.Rarity];
        if (pool.Count > 0)
        {
            uint key = pool[random.Next(pool.Count)];
            bool jackpot = alwaysJackpot || (uint)random.Next(10000) < rules.Chance[item.Rarity] * 100;
            float divisor = jackpot ? rules.JackpotDivisor[item.Rarity] : rules.OrdinaryDivisor[item.Rarity];
            double additional = (float)item.Grade / divisor;
            if (!double.IsFinite(additional) || additional > int.MaxValue)
            {
                result.Clear();
                return false;
            }
            result.Add((key, Math.Max(1u, (uint)additional)));
        }
        return true;
    }
}

/// <summary>
/// 装备异界气息净化/扭转材料条目（对应 item_amplify.h AmplifyMaterial）。
/// </summary>
public struct AmplifyMaterial
{
    public uint Type;
    public uint Count;

    public AmplifyMaterial(uint type = 0, uint count = 0)
    {
        Type = type;
        Count = count;
    }
}

/// <summary>
/// 装备增幅赋予异次元属性规则（对应 item_amplify.h AmplifyRules）。
/// </summary>
public sealed class AmplifyRules
{
    public bool Valid { get; set; }
    public uint MinimumGrade { get; set; }
    public float[] RarityWeight { get; set; } = new float[6];
    public uint[] GradeCorrection { get; set; } = new uint[6];
    public Dictionary<uint, uint> BaseValue { get; set; } = [];
    public Dictionary<uint, AmplifyMaterial>[] Materials { get; set; } = [new(), new()];
}

/// <summary>
/// 装备增幅赋予规则解析（对应 item_amplify.h）。
/// </summary>
public static class ItemAmplifyRules
{
    private static readonly string[] RarityNames =
        ["`common`", "`uncommon`", "`rare`", "`unique`", "`epic`", "`chronicle`"];

    public static AmplifyRules ReadAmplifyRules(string text)
    {
        var result = new AmplifyRules();
        var fields = ItemScriptSectionHelpers.ReadQuestFields(text);
        var mapping = ItemScriptSectionHelpers.QuestValues(fields, "[option mapping table]");
        if (mapping.Count == 0 || (mapping.Count % 2) != 0)
            return new AmplifyRules();

        var types = new Dictionary<string, uint>(StringComparer.Ordinal);
        for (int i = 0; i < mapping.Count; i += 2)
        {
            if (!PvfScriptHelpers.CommerceNumber(mapping[i + 1], out uint type) ||
                type > 4 ||
                !types.TryAdd(mapping[i], type))
            {
                return new AmplifyRules();
            }
        }

        var data = ItemScriptSectionHelpers.QuestValues(fields, "[option data]");
        if (data.Count == 0 || (data.Count % 3) != 0)
            return new AmplifyRules();

        for (int i = 0; i < data.Count; i += 3)
        {
            if (!types.TryGetValue(data[i], out uint type) ||
                !PvfScriptHelpers.CommerceNumber(data[i + 1], out _) ||
                !PvfScriptHelpers.CommerceNumber(data[i + 2], out uint value) ||
                value > ushort.MaxValue ||
                !result.BaseValue.TryAdd(type, value))
            {
                return new AmplifyRules();
            }
        }

        var weights = ItemScriptSectionHelpers.QuestValues(fields, "[rarity weight]");
        if (weights.Count != 12)
            return new AmplifyRules();

        Span<bool> seen = stackalloc bool[6];
        for (int i = 0; i < weights.Count; i += 2)
        {
            int r = Array.IndexOf(RarityNames, weights[i]);
            if (r < 0 || seen[r] || !UpgradeRuleParser.UpgradeReal(weights[i + 1], out result.RarityWeight[r]))
                return new AmplifyRules();
            seen[r] = true;
        }

        var correction = ItemScriptSectionHelpers.QuestValues(fields, "[correction grade by rarity]");
        if ((correction.Count % 2) != 0)
            return new AmplifyRules();

        for (int i = 0; i < correction.Count; i += 2)
        {
            int r = Array.IndexOf(RarityNames, correction[i]);
            if (r < 0 || !PvfScriptHelpers.CommerceNumber(correction[i + 1], out result.GradeCorrection[r]))
                return new AmplifyRules();
        }

        var minimum = ItemScriptSectionHelpers.QuestValues(fields, "[equip level const]");
        if (minimum.Count != 1 || !PvfScriptHelpers.CommerceNumber(minimum[0], out uint minGrade))
            return new AmplifyRules();
        result.MinimumGrade = minGrade;

        string[] modeTags = ["[invest option]", "[reinvest option]"];
        for (int mode = 0; mode < 2; mode++)
        {
            var rows = ItemScriptSectionHelpers.QuestValues(fields, modeTags[mode]);
            if (rows.Count == 0 || (rows.Count % 3) != 0)
                return new AmplifyRules();

            for (int i = 0; i < rows.Count; i += 3)
            {
                if (!types.TryGetValue(rows[i], out uint type) ||
                    type == 0 ||
                    !result.BaseValue.ContainsKey(type) ||
                    !PvfScriptHelpers.CommerceNumber(rows[i + 1], out uint key) ||
                    key == 0 ||
                    !PvfScriptHelpers.CommerceNumber(rows[i + 2], out uint count) ||
                    count == 0 ||
                    !result.Materials[mode].TryAdd(key, new AmplifyMaterial(type, count)))
                {
                    return new AmplifyRules();
                }
            }
        }

        result.Valid = true;
        return result;
    }
}

/// <summary>
/// 单级装备强化/增幅参数行（对应 upgrade_rules.h UpgradeStep）。
/// </summary>
public struct UpgradeStep
{
    public uint FailureProbability;
    public uint Penalty;
    public uint Downgrade;
    public uint Material;
    public uint MaterialCount;
}

/// <summary>
/// 装备强化与增幅计算表规则（对应 upgrade_rules.h UpgradeRules，兼容 2009 版 10 列与 Citris 版 15 列）。
/// </summary>
public sealed class UpgradeRules
{
    public List<UpgradeStep> Steps { get; set; } = [];
    public float[] RarityCost { get; set; } = new float[6];
    public float[] TypeCost { get; set; } = new float[10];
    public uint[] Costs { get; set; } = new uint[100];
    public int[] DestroyLevel { get; set; } = [-1, -1, -1, -1, -1, -1];
    public int[] MaximumLevel { get; set; } = [-1, -1, -1, -1, -1, -1];
    public float[] BonusWeight { get; set; } = new float[6];
    public uint[] GradeCorrection { get; set; } = new uint[6];
    public uint BonusItem { get; set; }
    public uint BonusMinimumGrade { get; set; }
    public uint BonusMinimumUpgrade { get; set; }
    public bool Valid { get; set; }
    public int NoticeLevel { get; set; } = -1;

    public bool Quote(uint grade, uint rarity, uint equipmentType, uint currentLevel, out uint gold, out UpgradeStep step)
    {
        gold = 0;
        step = default;
        if (!Valid ||
            grade >= Costs.Length ||
            rarity >= RarityCost.Length ||
            equipmentType < 9 ||
            equipmentType > 18 ||
            currentLevel >= Steps.Count)
        {
            return false;
        }

        double byType = Math.Floor((double)Costs[grade] * TypeCost[equipmentType - 9] + 0.5);
        double byRarity = Math.Floor(byType * RarityCost[rarity] + 0.5);
        if (!double.IsFinite(byType) || !double.IsFinite(byRarity) || byType > int.MaxValue || byRarity > int.MaxValue)
            return false;

        gold = (uint)byRarity;
        step = Steps[(int)currentLevel];
        return true;
    }

    public byte FailureResult(uint rarity, uint level, UpgradeStep step)
    {
        bool destroyed = rarity < 6 && DestroyLevel[rarity] >= 0 && level >= (uint)DestroyLevel[rarity];
        return (byte)(destroyed ? 3u : step.Penalty);
    }

    public uint DestructionBonus(uint grade, uint rarity, uint level)
    {
        if (!Valid ||
            rarity >= 6 ||
            grade < GradeCorrection[rarity] ||
            grade - GradeCorrection[rarity] < BonusMinimumGrade ||
            level <= BonusMinimumUpgrade)
        {
            return 0;
        }

        double difference = level - BonusMinimumUpgrade;
        double count = difference * difference * BonusWeight[rarity];
        return double.IsFinite(count) && count <= int.MaxValue ? (uint)count : 0u;
    }
}

/// <summary>
/// 装备强化表解析器（对应 upgrade_rules.h ReadUpgradeRules，完整保留 15 列与 10 列候选整表校验兼容）。
/// </summary>
public static class UpgradeRuleParser
{
    private static readonly string[] RarityNames =
        ["`common`", "`uncommon`", "`rare`", "`unique`", "`epic`", "`chronicle`"];

    public static bool UpgradeReal(string token, out float result)
    {
        return ItemScriptSectionHelpers.StrictNonNegativeFloat(token, out result);
    }

    public static UpgradeRules ReadUpgradeRules(string text)
    {
        var rule = new UpgradeRules();
        var fields = ItemScriptSectionHelpers.ReadQuestFields(text);

        var notice = ItemScriptSectionHelpers.QuestValues(fields, "[notice]");
        if (notice.Count > 0)
        {
            if (notice.Count != 1 || !ItemScriptSectionHelpers.QuestInteger(notice[0], out int noticeLevel) || noticeLevel < 0)
                return new UpgradeRules();
            rule.NoticeLevel = noticeLevel;
        }

        var rows = ItemScriptSectionHelpers.QuestValues(fields, "[table]");
        if (rows.Count == 0)
            return new UpgradeRules();

        // 2009 版强化表为每行 10 列，Citris 版在尾部新增 5 个属性列（共 15 列）。
        // 行数总词元数可能同时被 15 与 10 整除，必须对整个候选表做完整逐行合法性校验。
        ReadOnlySpan<int> candidateWidths = [15, 10];
        foreach (int width in candidateWidths)
        {
            if ((rows.Count % width) != 0 || (rows.Count / width) > 255)
                continue;

            var steps = new List<UpgradeStep>(rows.Count / width);
            bool valid = true;
            for (int at = 0; at < rows.Count && valid; at += width)
            {
                for (int col = 0; col < width; col++)
                {
                    if (!UpgradeReal(rows[at + col], out _))
                    {
                        valid = false;
                        break;
                    }
                }
                if (!valid)
                    break;

                Span<uint> members = stackalloc uint[5];
                for (int col = 0; col < 5; col++)
                {
                    if (!ItemScriptSectionHelpers.QuestInteger(rows[at + 5 + col], out int val) || val < 0)
                    {
                        valid = false;
                        break;
                    }
                    members[col] = (uint)val;
                }
                if (!valid)
                    break;

                var step = new UpgradeStep
                {
                    FailureProbability = members[0],
                    Penalty = members[1],
                    Downgrade = members[2],
                    Material = members[3],
                    MaterialCount = members[4],
                };

                if (step.FailureProbability > 100000 ||
                    step.Penalty < 1 ||
                    step.Penalty > 3 ||
                    step.Material == 0 ||
                    step.MaterialCount == 0)
                {
                    valid = false;
                }

                if (valid)
                    steps.Add(step);
            }

            if (valid)
            {
                rule.Steps = steps;
                break;
            }
        }

        if (rule.Steps.Count == 0)
            return new UpgradeRules();

        var rarity = ItemScriptSectionHelpers.QuestValues(fields, "[cost weights by rarity]");
        var types = ItemScriptSectionHelpers.QuestValues(fields, "[type]");
        if (rarity.Count != rule.RarityCost.Length ||
            types.Count != rule.TypeCost.Length ||
            !ItemScriptSectionHelpers.QuestNumbers(fields, "[cost]", out var costs) ||
            costs.Count != rule.Costs.Length)
        {
            return new UpgradeRules();
        }

        for (int i = 0; i < rarity.Count; i++)
        {
            if (!UpgradeReal(rarity[i], out rule.RarityCost[i]))
                return new UpgradeRules();
        }
        for (int i = 0; i < types.Count; i++)
        {
            if (!UpgradeReal(types[i], out rule.TypeCost[i]))
                return new UpgradeRules();
        }
        for (int i = 0; i < costs.Count; i++)
        {
            if (costs[i] < 0)
                return new UpgradeRules();
            rule.Costs[i] = (uint)costs[i];
        }

        string[] rarityTags =
        [
            "[destroy level by rarity]",
            "[max upgrade level by rarity]",
            "[upgrade failed bonus weight by rarity]",
            "[correction grade by rarity]",
        ];

        for (int tag = 0; tag < rarityTags.Length; tag++)
        {
            var values = ItemScriptSectionHelpers.QuestValues(fields, rarityTags[tag]);
            if ((values.Count % 2) != 0)
                return new UpgradeRules();

            Span<bool> seen = stackalloc bool[6];
            for (int i = 0; i < values.Count; i += 2)
            {
                int index = Array.IndexOf(RarityNames, values[i]);
                if (index < 0 || seen[index])
                    return new UpgradeRules();
                seen[index] = true;

                if (tag == 2)
                {
                    if (!UpgradeReal(values[i + 1], out rule.BonusWeight[index]))
                        return new UpgradeRules();
                }
                else
                {
                    if (!ItemScriptSectionHelpers.QuestInteger(values[i + 1], out int value) || value < 0)
                        return new UpgradeRules();
                    if (tag == 0) rule.DestroyLevel[index] = value;
                    if (tag == 1) rule.MaximumLevel[index] = value;
                    if (tag == 3) rule.GradeCorrection[index] = (uint)value;
                }
            }
        }

        // ACT8 版 etc/upgrade.etc 的 "[disjoint bonus item] 3243" 被 // 注释掉（amplifyupgrade.etc 仍有 3244）。
        // 2009 版客户端时期该键属可选（ACT4 UpgradeTable 缺省即不产出碎装赠品），缺失按 0 处理。
        if (!ReadOptionalNonNegativeScalar(fields, "[disjoint bonus item]", out uint bonusItem) ||
            !ReadSingleNonNegativeScalar(fields, "[equip level const]", out uint bonusMinGrade) ||
            !ReadSingleNonNegativeScalar(fields, "[upgrade const for bonus item count]", out uint bonusMinUpgrade))
        {
            return new UpgradeRules();
        }

        rule.BonusItem = bonusItem;
        rule.BonusMinimumGrade = bonusMinGrade;
        rule.BonusMinimumUpgrade = bonusMinUpgrade;
        rule.Valid = true;
        return rule;
    }

    private static bool ReadSingleNonNegativeScalar(
        Dictionary<string, List<List<string>>> fields,
        string tag,
        out uint result)
    {
        result = 0;
        if (!ItemScriptSectionHelpers.QuestNumbers(fields, tag, out var values) || values.Count != 1 || values[0] < 0)
            return false;
        result = (uint)values[0];
        return true;
    }

    /// <summary>
    /// 可选标量：键缺失时返回 true 并给出缺省值（ACT8 etc/upgrade.etc 的 [disjoint bonus item] 被注释）；
    /// 键存在时仍要求恰有 1 个非负整数。
    /// </summary>
    private static bool ReadOptionalNonNegativeScalar(
        Dictionary<string, List<List<string>>> fields,
        string tag,
        out uint result)
    {
        result = 0;
        if (!ItemScriptSectionHelpers.QuestNumbers(fields, tag, out var values))
            return false;
        if (values.Count == 0)
            return true;
        if (values.Count != 1 || values[0] < 0)
            return false;
        result = (uint)values[0];
        return true;
    }
}

/// <summary>
/// 装备强化券定义（对应 upgrade_ticket.h UpgradeTicket）。
/// </summary>
public readonly record struct UpgradeTicket(uint Item, byte Level);

/// <summary>
/// Citris 原生强化券等级表（对应 upgrade_ticket.h）。
/// </summary>
public static class UpgradeTicketRules
{
    public static readonly IReadOnlyList<UpgradeTicket> CitrisUpgradeTickets =
    [
        new(7273, 7),
        new(7274, 10),
        new(7275, 12),
        new(7465, 7),
        new(2_681_543, 8),
        new(2_681_587, 5),
    ];

    public const uint UpgradeProtectionItemId = 8050u;
    public const uint AmplifyProtectionItemId = 10014791u;

    public static uint ProtectionTicketItemId(byte mode) =>
        mode == 0 ? UpgradeProtectionItemId : mode == 1 ? AmplifyProtectionItemId : 0u;

    public static byte UpgradeTicketLevel(uint item)
    {
        for (int i = 0; i < CitrisUpgradeTickets.Count; i++)
        {
            if (CitrisUpgradeTickets[i].Item == item)
                return CitrisUpgradeTickets[i].Level;
        }
        return 0;
    }
}
