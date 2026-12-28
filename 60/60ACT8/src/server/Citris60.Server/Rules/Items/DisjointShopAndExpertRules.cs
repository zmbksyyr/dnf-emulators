namespace Citris60.Server;

/// <summary>
/// 分解暴击本地策略配置（对应 disjoint_policy.h DisjointPolicy）。
/// </summary>
public sealed class DisjointPolicy
{
    public bool AlwaysJackpot { get; set; }

    public static DisjointPolicy Load(string databasePath)
    {
        string dir = Path.GetDirectoryName(databasePath) ?? string.Empty;
        string iniPath = Path.Combine(dir, "disjoint.ini");
        return new DisjointPolicy
        {
            AlwaysJackpot = ItemScriptSectionHelpers.ReadIniUInt("Disjoint", "AlwaysJackpot", 0, iniPath) == 1,
        };
    }
}

/// <summary>
/// 玩家副职业分解机产出池条目（对应 disjoint_shop.h DisjointPoolEntry）。
/// </summary>
public struct DisjointPoolEntry
{
    public uint Item;
    public uint Weight;
}

/// <summary>
/// 副职业分解机等级/稀有度产出参数（对应 disjoint_shop.h DisjointShopResult）。
/// </summary>
public sealed class DisjointShopResult
{
    public uint BaseItem { get; set; }
    public uint Additional { get; set; }
    public uint Jackpot { get; set; }
    public uint JackpotPercent { get; set; }
    public float BaseFactor { get; set; }
    public float AdditionalFactor { get; set; }
}

/// <summary>
/// 副职业分解师摆摊分解机全量规则（对应 disjoint_shop.h DisjointShopRules）。
/// </summary>
public sealed class DisjointShopRules
{
    public uint FeeLimit { get; set; }
    public uint BaseDivisor { get; set; }
    public uint AdditionalDivisor { get; set; }
    public uint MinimumWear { get; set; }
    public uint MaximumWear { get; set; }
    public uint MinimumExperience { get; set; }
    public uint MaximumExperience { get; set; }
    public Dictionary<uint, List<DisjointPoolEntry>> Additional { get; set; } = [];
    public Dictionary<uint, List<DisjointPoolEntry>> Jackpot { get; set; } = [];
    public Dictionary<(uint MachineIndex, uint Rarity, uint Kind), DisjointShopResult> Results { get; set; } = [];
    public bool Valid { get; set; }
}

/// <summary>
/// 玩家在线分解机摆摊状态（对应 disjoint_shop.h DisjointShopState）。
/// </summary>
public sealed class DisjointShopState
{
    public bool Open { get; set; }
    public uint Fee { get; set; }
    public byte Town { get; set; }
    public byte Area { get; set; }
    public ushort X { get; set; }
    public ushort Y { get; set; }
    public string Title { get; set; } = string.Empty;
    public byte[] TitleBytes { get; set; } = [];
}

/// <summary>
/// 副职业分解机规则解析与城镇可摆摊区域判定（对应 disjoint_shop.h）。
/// 保留累计权重 &gt; 10000 时调用 DnfLog.Warn 输出告警并继续按原值加载，绝不拒绝启动！
/// </summary>
public static class DisjointShopRuleHelpers
{
    public static bool ReadDisjointShopRules(
        string text,
        out DisjointShopRules result,
        bool legacy = false,
        string? scriptName = null)
    {
        result = new DisjointShopRules();
        var tokens = PvfScriptHelpers.ItemScriptTokens(text);
        var parsed = new DisjointShopRules();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        bool NextInt(ref int idx, out uint val)
        {
            val = 0;
            return idx < tokens.Count && PvfScriptHelpers.CommerceNumber(tokens[idx++], out val) && val <= int.MaxValue;
        }

        bool NextReal(ref int idx, out float val)
        {
            val = 0;
            return idx < tokens.Count && ItemScriptSectionHelpers.StrictNonNegativeFloat(tokens[idx++], out val);
        }

        for (int i = 0; i < tokens.Count;)
        {
            string tag = tokens[i++];
            if (tag is "[limit disjoint gold]" or "[base const]" or "[additional const]")
            {
                if (!seen.Add(tag) || !NextInt(ref i, out uint scalar))
                    return false;
                if (tag == "[limit disjoint gold]") parsed.FeeLimit = scalar;
                else if (tag == "[base const]") parsed.BaseDivisor = scalar;
                else parsed.AdditionalDivisor = scalar;
            }
            else if (tag is "[endurance reduce]" or "[gain exp]")
            {
                if (!seen.Add(tag) || !NextInt(ref i, out uint low) || !NextInt(ref i, out uint high) || low > high)
                    return false;
                if (tag == "[endurance reduce]")
                {
                    parsed.MinimumWear = low;
                    parsed.MaximumWear = high;
                }
                else
                {
                    parsed.MinimumExperience = low;
                    parsed.MaximumExperience = high;
                }
            }
            else if (tag is "[additional result]" or "[big win result]")
            {
                if (!seen.Add(tag))
                    return false;
                string close = tag == "[additional result]" ? "[/additional result]" : "[/big win result]";
                var groups = tag == "[additional result]" ? parsed.Additional : parsed.Jackpot;

                while (i < tokens.Count && tokens[i] != close)
                {
                    var row = new DisjointPoolEntry();
                    if (!NextInt(ref i, out uint group) ||
                        group == 0 ||
                        !NextInt(ref i, out row.Item) ||
                        row.Item == 0 ||
                        !NextInt(ref i, out row.Weight) ||
                        row.Weight == 0 ||
                        row.Weight > 10000)
                    {
                        return false;
                    }

                    if (!groups.TryGetValue(group, out var list))
                    {
                        list = [];
                        groups[group] = list;
                    }
                    list.Add(row);
                }

                if (i == tokens.Count)
                    return false;
                i++;
            }
            else if (tag == "[disjoint result]")
            {
                if (!seen.Add(tag))
                    return false;

                int keyWidth = legacy ? 2 : 3;
                while (i < tokens.Count && tokens[i] != "[/disjoint result]")
                {
                    Span<uint> key = stackalloc uint[3];
                    for (int field = 0; field < keyWidth; field++)
                    {
                        if (!NextInt(ref i, out key[field]))
                            return false;
                    }

                    var row = new DisjointShopResult();
                    if (key[0] > byte.MaxValue ||
                        key[1] > 5 ||
                        key[2] > 1 ||
                        !NextInt(ref i, out uint baseItem) ||
                        baseItem == 0 ||
                        !NextReal(ref i, out float baseFactor) ||
                        !NextInt(ref i, out uint additional) ||
                        !NextInt(ref i, out uint jackpot) ||
                        !NextInt(ref i, out uint jackpotPercent) ||
                        jackpotPercent > 100 ||
                        !NextReal(ref i, out float additionalFactor))
                    {
                        return false;
                    }

                    row.BaseItem = baseItem;
                    row.BaseFactor = baseFactor;
                    row.Additional = additional;
                    row.Jackpot = jackpot;
                    row.JackpotPercent = jackpotPercent;
                    row.AdditionalFactor = additionalFactor;

                    if (!parsed.Results.TryAdd((key[0], key[1], key[2]), row))
                        return false;
                }

                if (i == tokens.Count)
                    return false;
                i++;
            }
        }

        if (seen.Count != 8 ||
            parsed.BaseDivisor == 0 ||
            parsed.AdditionalDivisor == 0 ||
            parsed.MinimumWear == 0 ||
            parsed.Results.Count == 0)
        {
            return false;
        }

        foreach (var pair in parsed.Results)
        {
            DisjointShopResult row = pair.Value;
            if ((row.Additional != 0 && !parsed.Additional.ContainsKey(row.Additional)) ||
                (row.Jackpot != 0 && !parsed.Jackpot.ContainsKey(row.Jackpot)))
            {
                return false;
            }
        }

        // 原版服务端允许分解机池累计权重超过 10000 固定摇奖上限：输出告警并保持原始行序和权重加载，绝不拒绝启动！
        WarnOverflowingDisjointPools(parsed, scriptName);

        parsed.Valid = true;
        result = parsed;
        return true;
    }

    public static void WarnOverflowingDisjointPools(DisjointShopRules rules, string? scriptName = null)
    {
        string sourceLabel = string.IsNullOrWhiteSpace(scriptName)
            ? "character/disjoint"
            : (scriptName.StartsWith("character/", StringComparison.OrdinalIgnoreCase) ? scriptName : $"character/{scriptName}");

        WarnGroup("additional result", rules.Additional);
        WarnGroup("big win result", rules.Jackpot);

        void WarnGroup(string tag, Dictionary<uint, List<DisjointPoolEntry>> groups)
        {
            foreach (var kv in groups)
            {
                ulong total = 0;
                foreach (DisjointPoolEntry entry in kv.Value)
                    total += entry.Weight;

                if (total > 10000)
                {
                    DnfLog.Warn(
                        "server",
                        $"PVF disjoint pool {sourceLabel} [{tag}] group={kv.Key} total_weight={total} exceeds roll_range=10000; loaded unchanged; trailing rewards may be truncated");
                }
            }
        }
    }

    public static uint RollDisjointPool(IReadOnlyList<DisjointPoolEntry>? pool, Random random)
    {
        if (pool is null || pool.Count == 0)
            return 0;

        uint roll = (uint)random.Next(10000);
        ulong cumulative = 0;
        foreach (DisjointPoolEntry entry in pool)
        {
            cumulative += entry.Weight;
            if (roll < cumulative)
                return entry.Item;
        }
        return 0;
    }

    public static bool DisjointShopAreaMap(string town, byte area, out string map)
    {
        map = string.Empty;
        var tokens = PvfScriptHelpers.ItemScriptTokens(town);
        for (int i = 0; i + 2 < tokens.Count; i++)
        {
            if (tokens[i] != "[area]")
                continue;
            if (!PvfScriptHelpers.CommerceNumber(tokens[i + 1], out uint id))
                return false;
            if (id != area)
                continue;
            string path = tokens[i + 2];
            if (path.Length < 3 || path[0] != '`' || path[^1] != '`')
                return false;
            map = path[1..^1];
            return true;
        }
        return false;
    }

    public static bool DisjointShopPosition(string map, ushort x, ushort y)
    {
        var tokens = PvfScriptHelpers.ItemScriptTokens(map);
        int it = tokens.IndexOf("[virtual movable area]");
        if (it < 0)
            return false;
        int end = tokens.IndexOf("[/virtual movable area]", it + 1);
        if (end < 0 || ((end - it - 1) % 4) != 0)
            return false;

        bool inside = false;
        for (int pos = it + 1; pos < end; pos += 4)
        {
            Span<long> box = stackalloc long[4];
            for (int k = 0; k < 4; k++)
            {
                if (!ItemScriptSectionHelpers.StrictInt64(tokens[pos + k], out box[k]) ||
                    box[k] < int.MinValue ||
                    box[k] > int.MaxValue)
                {
                    return false;
                }
            }
            if (box[2] <= 0 || box[3] <= 0)
                return false;
            inside = inside || (x >= box[0] && x <= box[0] + box[2] && y >= box[1] && y <= box[1] + box[3]);
        }
        return inside;
    }
}

/// <summary>
/// 副职业配方索引条目（对应 expert_job.h ExpertRecipeEntry）。
/// </summary>
public sealed class ExpertRecipeEntry
{
    public uint Recipe { get; set; }
    public uint RelatedItem { get; set; }
    public uint Level { get; set; }

    public ExpertRecipeEntry() { }

    public ExpertRecipeEntry(uint recipe, uint relatedItem, uint level)
    {
        Recipe = recipe;
        RelatedItem = relatedItem;
        Level = level;
    }
}

/// <summary>
/// 副职业等级差成功率与熟练度区间（对应 expert_job.h ExpertCompoundRate）。
/// </summary>
public sealed class ExpertCompoundRate
{
    public uint Percent { get; set; }
    public uint MinimumExperience { get; set; }
    public uint MaximumExperience { get; set; }

    public ExpertCompoundRate() { }

    public ExpertCompoundRate(uint percent, uint minExp, uint maxExp)
    {
        Percent = percent;
        MinimumExperience = minExp;
        MaximumExperience = maxExp;
    }
}

/// <summary>
/// 副职业分解机修理规则（对应 expert_job.h ExpertRepairRule）。
/// </summary>
public struct ExpertRepairRule
{
    public uint FullCost;
    public uint MaximumEndurance;

    public ExpertRepairRule(uint fullCost = 0, uint maximumEndurance = 0)
    {
        FullCost = fullCost;
        MaximumEndurance = maximumEndurance;
    }
}

/// <summary>
/// 副职业生产、熟练度等级与器械升级修理规则集（对应 expert_job.h ExpertProductionRules）。
/// </summary>
public sealed class ExpertProductionRules
{
    public SortedDictionary<uint, ExpertRecipeEntry> Recipes { get; set; } = [];
    public SortedDictionary<int, ExpertCompoundRate> Rates { get; set; } = [];
    public List<uint> ExperienceUpperBounds { get; set; } = [];
    public uint InitialEndurance { get; set; }
    public Dictionary<uint, uint> UpgradeCosts { get; set; } = [];
    public List<ExpertRepairRule> Repairs { get; set; } = [];
    public List<uint> GiveupCosts { get; set; } = [];
    public List<ushort> ClearQuests { get; set; } = [];

    public ExpertRecipeEntry? FindRecipe(uint id)
    {
        foreach (var kv in Recipes)
        {
            if (kv.Value.Recipe == id)
                return kv.Value;
        }
        return null;
    }

    public ExpertRecipeEntry? FindRecipeByRelatedItem(uint relatedItem)
    {
        foreach (var kv in Recipes)
        {
            if (kv.Value.RelatedItem == relatedItem)
                return kv.Value;
        }
        return null;
    }

    public ExpertCompoundRate? RateAt(int difference)
    {
        if (Rates.Count == 0)
            return null;

        ExpertCompoundRate? last = null;
        foreach (var kv in Rates)
        {
            last = kv.Value;
            if (kv.Key >= difference)
                return kv.Value;
        }
        return last;
    }

    public uint LevelAt(uint experience)
    {
        for (int i = 0; i < ExperienceUpperBounds.Count; i++)
        {
            if (ExperienceUpperBounds[i] >= experience)
                return (uint)(i + 1);
        }
        return (uint)ExperienceUpperBounds.Count;
    }
}

/// <summary>
/// 副职业制作、学习、附魔、分解耐久磨损事务数据（对应 expert_job.h ExpertTrade 及 data/expert_store.cpp）。
/// </summary>
public sealed class ExpertTrade
{
    public byte Job { get; set; }
    public uint PreviousExperience { get; set; }
    public uint Experience { get; set; }
    public uint ExperienceCap { get; set; }
    public uint Revision { get; set; }
    public uint Recipe { get; set; }
    public bool Learn { get; set; }
    public bool Enchant { get; set; }
    public bool DirectCardEnchant { get; set; }
    public CharacterItem Equipment { get; set; } = new();
    public uint EnchantCard { get; set; }
    public bool Disjoint { get; set; }
    public uint MachineLevel { get; set; }
    public uint PreviousEndurance { get; set; }
    public uint Endurance { get; set; }
    public List<CharacterSkill> Skills { get; set; } = [];
    public List<QuestItemGrant> CapacityGrants { get; set; } = [];
}

/// <summary>
/// 副职业制作配方材料与产物定义（对应 expert_job.h ExpertRecipe）。
/// </summary>
public sealed class ExpertRecipe
{
    public List<(uint Id, uint Amount)> Materials { get; set; } = [];
    public List<(uint Id, uint Amount)> Products { get; set; } = [];
    public List<(uint Id, uint Amount)> Skills { get; set; } = [];
    public byte Mode { get; set; }
}

/// <summary>
/// 副职业规则解析、器械升级修理报价与请求解析（对应 expert_job.h）。
/// </summary>
public static class ExpertJobRules
{
    public static bool ReadExpertProductionRules(string text, out ExpertProductionRules result, bool crafting = true)
    {
        result = new ExpertProductionRules();
        var tokens = PvfScriptHelpers.ItemScriptTokens(text);
        var parsed = new ExpertProductionRules();
        bool itemsSeen = false;
        bool ratesSeen = false;

        for (int i = 0; i < tokens.Count; i++)
        {
            if (tokens[i] is "[giveup cost]" or "[clear quests]")
            {
                bool costs = tokens[i] == "[giveup cost]";
                if (costs ? parsed.GiveupCosts.Count > 0 : parsed.ClearQuests.Count > 0)
                    return false;

                for (++i; i < tokens.Count && tokens[i][0] != '['; i++)
                {
                    if (!PvfScriptHelpers.CommerceNumber(tokens[i], out uint value) ||
                        value > int.MaxValue ||
                        (!costs && (value == 0 || value > ushort.MaxValue)))
                    {
                        return false;
                    }
                    if (costs)
                        parsed.GiveupCosts.Add(value);
                    else
                        parsed.ClearQuests.Add((ushort)value);
                }

                if (parsed.GiveupCosts.Count > 256)
                    return false;
                if (i < tokens.Count)
                    i--;
                continue;
            }

            bool upgrade = tokens[i] == "[upgrade cost]";
            bool repair = tokens[i] == "[endurance repair cost]";
            if (upgrade || repair)
            {
                if (upgrade ? parsed.UpgradeCosts.Count > 0 : parsed.Repairs.Count > 0)
                    return false;

                string closeTag = upgrade ? "[/upgrade cost]" : "[/endurance repair cost]";
                int last = tokens.IndexOf(closeTag, i + 1);
                if (last < 0 || ((last - i - 1) % 2) != 0)
                    return false;

                for (++i; i < last; i += 2)
                {
                    if (!PvfScriptHelpers.CommerceNumber(tokens[i], out uint a) ||
                        !PvfScriptHelpers.CommerceNumber(tokens[i + 1], out uint b) ||
                        a > int.MaxValue ||
                        b > int.MaxValue)
                    {
                        return false;
                    }

                    if (upgrade)
                    {
                        if (a == 0 || !parsed.UpgradeCosts.TryAdd(a, b))
                            return false;
                    }
                    else
                    {
                        if (a == 0 || b == 0)
                            return false;
                        parsed.Repairs.Add(new ExpertRepairRule(a, b));
                    }
                }
                continue;
            }

            if (tokens[i] == "[endurance initial value]")
            {
                if (++i >= tokens.Count ||
                    !PvfScriptHelpers.CommerceNumber(tokens[i], out uint initEndurance) ||
                    initEndurance > int.MaxValue)
                {
                    return false;
                }
                parsed.InitialEndurance = initEndurance;
                continue;
            }

            if (tokens[i] == "[expertness exp]")
            {
                if (parsed.ExperienceUpperBounds.Count > 0)
                    return false;

                int last = tokens.IndexOf("[/expertness exp]", i + 1);
                if (last < 0 || ((last - i - 1) % 3) != 0)
                    return false;

                for (++i; i < last; i += 3)
                {
                    if (!PvfScriptHelpers.CommerceNumber(tokens[i], out uint bound) ||
                        bound > int.MaxValue ||
                        !PvfScriptHelpers.CommerceNumber(tokens[i + 1], out uint rate) ||
                        rate > byte.MaxValue ||
                        (parsed.ExperienceUpperBounds.Count > 0 && bound <= parsed.ExperienceUpperBounds[^1]))
                    {
                        return false;
                    }
                    parsed.ExperienceUpperBounds.Add(bound);
                }
                continue;
            }

            bool items = tokens[i] == "[items]";
            bool rates = tokens[i] == "[compound rate]";
            if (!items && !rates)
                continue;

            if (items)
            {
                if (itemsSeen) return false;
                itemsSeen = true;
            }
            else
            {
                if (ratesSeen) return false;
                ratesSeen = true;
            }

            string closeSection = items ? "[/items]" : "[/compound rate]";
            int sectionEnd = tokens.IndexOf(closeSection, i + 1);
            if (sectionEnd < 0 || ((sectionEnd - i - 1) % 4) != 0)
                return false;

            for (++i; i < sectionEnd; i += 4)
            {
                if (!PvfScriptHelpers.CommerceNumber(tokens[i + 1], out uint b) ||
                    !PvfScriptHelpers.CommerceNumber(tokens[i + 2], out uint c) ||
                    !PvfScriptHelpers.CommerceNumber(tokens[i + 3], out uint d))
                {
                    return false;
                }

                if (items)
                {
                    if (!PvfScriptHelpers.CommerceNumber(tokens[i], out uint index) ||
                        d == 0 ||
                        d > ushort.MaxValue ||
                        parsed.Recipes.ContainsKey(index))
                    {
                        return false;
                    }
                    parsed.Recipes[index] = new ExpertRecipeEntry(b, c, d);
                }
                else
                {
                    if (!ItemScriptSectionHelpers.StrictInt64(tokens[i], out long diffLong) ||
                        diffLong < int.MinValue ||
                        diffLong > int.MaxValue ||
                        b > 100 ||
                        c > d)
                    {
                        return false;
                    }
                    int difference = (int)diffLong;
                    if (parsed.Rates.ContainsKey(difference))
                        return false;
                    parsed.Rates[difference] = new ExpertCompoundRate(b, c, d);
                }
            }
        }

        if (parsed.ExperienceUpperBounds.Count == 0 ||
            (crafting && (!itemsSeen || !ratesSeen || parsed.Rates.Count == 0)))
        {
            return false;
        }

        result = parsed;
        return true;
    }

    public static byte PlanExpertMachine(
        ExpertProductionRules rules,
        uint experience,
        uint level,
        uint endurance,
        uint gold,
        bool upgrade,
        out uint cost,
        out uint targetLevel,
        out uint targetEndurance)
    {
        cost = 0;
        targetLevel = 0;
        targetEndurance = 0;

        if (level == 0 || level > rules.Repairs.Count)
            return 19;

        ExpertRepairRule current = rules.Repairs[(int)level - 1];
        if (current.MaximumEndurance == 0 || endurance > current.MaximumEndurance)
            return 19;

        uint fee;
        uint newLevel = level;
        uint newEndurance = endurance;

        if (upgrade)
        {
            if (level >= rules.LevelAt(experience) || level >= rules.Repairs.Count)
                return 19;
            if (!rules.UpgradeCosts.TryGetValue(level + 1, out fee) || fee == 0)
                return 19;
            if (fee > gold)
                return 22;
            newLevel = level + 1;
            newEndurance = rules.Repairs[(int)newLevel - 1].MaximumEndurance;
        }
        else
        {
            fee = current.FullCost - (uint)((ulong)endurance * current.FullCost / current.MaximumEndurance);
            newEndurance = current.MaximumEndurance;
            if (fee > gold)
            {
                uint unit = current.FullCost / current.MaximumEndurance;
                if (unit == 0 || gold < unit)
                    return 22;
                uint gain = Math.Min(gold / unit, current.MaximumEndurance - endurance);
                fee = gain * unit;
                newEndurance = endurance + gain;
            }
        }

        cost = fee;
        targetLevel = newLevel;
        targetEndurance = newEndurance;
        return 0;
    }

    public static bool ReadExpertRecipe(string text, out ExpertRecipe result)
    {
        result = new ExpertRecipe();
        var tokens = PvfScriptHelpers.ItemScriptTokens(text);
        var values = new List<uint>();
        bool seen = false;

        for (int i = 0; i < tokens.Count; i++)
        {
            if (tokens[i] != "[int data]")
                continue;
            if (seen)
                return false;
            seen = true;

            for (++i; i < tokens.Count && tokens[i][0] != '['; i++)
            {
                if (!PvfScriptHelpers.CommerceNumber(tokens[i], out uint value))
                    return false;
                values.Add(value);
            }
            if (i < tokens.Count)
                i--;
        }

        if (!seen)
            return false;

        var parsed = new ExpertRecipe();
        int cursor = 0;
        List<(uint Id, uint Amount)>[] lists = [parsed.Materials, parsed.Products, parsed.Skills];

        foreach (var list in lists)
        {
            if (cursor >= values.Count)
                return false;
            uint count = values[cursor++];
            if (count > (values.Count - cursor) / 2)
                return false;

            for (uint n = 0; n < count; n++)
            {
                uint id = values[cursor++];
                uint amount = values[cursor++];
                if (id == 0 || amount == 0 || amount > int.MaxValue)
                    return false;
                list.Add((id, amount));
            }
        }

        if (cursor < values.Count)
        {
            if (cursor + 1 != values.Count || values[cursor] > 2)
                return false;
            parsed.Mode = (byte)values[cursor];
        }

        result = parsed;
        return true;
    }

    public static bool ReadExpertProduceRequest(ReadOnlySpan<byte> body, out uint recipe, out byte count)
    {
        recipe = 0;
        count = 0;
        if ((body.Length != 5 && body.Length != 16) || !ItemScriptSectionHelpers.AllZero(body[5..]))
            return false;

        recipe = BinaryHelpers.RdU32(body[..4]);
        count = body[4];
        return recipe != 0 && recipe <= int.MaxValue && count != 0;
    }

    public static bool ReadExpertLearnRequest(ReadOnlySpan<byte> body, out uint recipe, out ushort slot)
    {
        recipe = 0;
        slot = 0;
        if ((body.Length != 6 && body.Length != 16) || !ItemScriptSectionHelpers.AllZero(body[6..]))
            return false;

        recipe = BinaryHelpers.RdU32(body[..4]);
        slot = BinaryHelpers.RdU16(body.Slice(4, 2));
        return recipe != 0 && recipe <= int.MaxValue && slot >= 3;
    }
}
