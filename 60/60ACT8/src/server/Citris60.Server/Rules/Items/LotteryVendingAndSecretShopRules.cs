namespace Citris60.Server;

/// <summary>
/// 袖珍罐/魔盒/自动售货机单条候选产出（对应 lottery_rules.h LotteryChoice）。
/// </summary>
public struct LotteryChoice
{
    public uint Item;
    public uint Count;
    public uint Weight;
    public uint Notice;

    public LotteryChoice(uint item = 0, uint count = 1, uint weight = 0, uint notice = 0)
    {
        Item = item;
        Count = count;
        Weight = weight;
        Notice = notice;
    }
}

/// <summary>
/// 袖珍罐抽奖规则（对应 lottery_rules.h LotteryRule）。
/// </summary>
public sealed class LotteryRule
{
    public bool Valid { get; set; }
    public bool Upgrade { get; set; }
    public uint MinimumLevel { get; set; } = 1;
    public LotteryChoice Default { get; set; } = new(0, 1, 0, 0);
    public List<LotteryChoice> Choices { get; set; } = [];
}

/// <summary>
/// 强化型袖珍罐随机强化等级段（对应 lottery_rules.h LotteryUpgradeBand）。
/// </summary>
public struct LotteryUpgradeBand
{
    public uint Minimum;
    public uint Maximum;
    public uint Weight;
}

/// <summary>
/// 封印之锁多倍魔盒规则（对应 lottery_rules.h MultiLotteryRule）。
/// </summary>
public sealed class MultiLotteryRule
{
    public bool Valid { get; set; }
    public List<LotteryRule> Groups { get; set; } = [];
    public List<(uint Item, uint Count)> Costs { get; set; } = [];
}

/// <summary>
/// 封印之锁分类元数据（对应 lottery_rules.h MultiLotteryCategory）。
/// </summary>
public readonly record struct MultiLotteryCategory(string? Type, string? Section);

/// <summary>
/// 袖珍罐与封印之锁魔盒规则（对应 lottery_rules.h）。
/// </summary>
public static class LotteryRules
{
    public static LotteryRule ReadLotteryRule(string text)
    {
        var rule = new LotteryRule();
        var sections = ItemScriptSectionHelpers.ReadDropSections(text);
        if (!sections.TryGetValue("[stackable type]", out var typeTokens) || typeTokens.Count == 0)
            return rule;

        string name = typeTokens[0];
        bool legacy = name == "`[legacy]`";
        rule.Upgrade = name == "`[upgradable legacy]`";
        if (!legacy && !rule.Upgrade && name != "`[stackable legacy]`")
            return rule;

        if (sections.TryGetValue("[minimum level]", out var levelTokens))
        {
            if (levelTokens.Count != 1 || !PvfScriptHelpers.CommerceNumber(levelTokens[0], out uint minLevel))
                return rule;
            rule.MinimumLevel = minLevel;
        }

        if (!sections.TryGetValue("[int data]", out var dataTokens))
            return rule;

        // Citris 扩展（s140）：`[legacy]` 罐默认每组 2 数（item, weight）且 count 恒为 1；
        // 若脚本带 `[citris legacy count]` 节，则改按 `[stackable legacy]` 布局解析：
        // 前缀 2 数 = 默认 item/count，之后每 3 数 = item/weight/count（客户端仍按 `[legacy]` 右键发 CMD29 LOTTERY）。
        bool countedLegacy = legacy && sections.ContainsKey("[citris legacy count]");
        bool plainLegacy = legacy && !countedLegacy;
        int prefix = plainLegacy ? 1 : 2;
        int stride = plainLegacy ? 2 : 3;
        if (dataTokens.Count < prefix || ((dataTokens.Count - prefix) % stride) != 0)
            return rule;

        var numbers = new List<uint>(dataTokens.Count);
        foreach (string token in dataTokens)
        {
            if (!PvfScriptHelpers.CommerceNumber(token, out uint number))
                return rule;
            numbers.Add(number);
        }

        var defaultChoice = new LotteryChoice(numbers[0], plainLegacy ? 1u : numbers[1], 0, 0);
        if (defaultChoice.Count == 0)
            return rule;
        rule.Default = defaultChoice;

        ulong total = 0;
        for (int i = prefix; i < numbers.Count; i += stride)
        {
            var choice = new LotteryChoice(
                numbers[i],
                plainLegacy ? 1u : numbers[i + 2],
                numbers[i + 1],
                0);
            total += choice.Weight;
            if (choice.Count == 0 || total > 100000)
                return new LotteryRule();
            rule.Choices.Add(choice);
        }

        rule.Valid = true;
        return rule;
    }

    /// <summary>
    /// s174：`[upgradable legacy]` 罐的随机强化等级（ItemAttr 低 5 位）只能落在可强化的主装备
    /// （武器/防具/首饰）上。称号、宠物（[creature]/[artifact *]）与装扮（* avatar）本身没有强化概念，
    /// 若也写 ItemAttr，客户端会把它们显示成「+6 宠物蛋（比士地）」这类不存在的强化物品。
    /// </summary>
    public static bool CanRollLegacyUpgrade(string equipmentType) => equipmentType is
        "`[weapon]`" or "`[coat]`" or "`[shoulder]`" or "`[pants]`" or "`[shoes]`" or
        "`[waist]`" or "`[amulet]`" or "`[wrist]`" or "`[ring]`";

    public static LotteryChoice SelectLotteryReward(LotteryRule rule, uint roll)
    {
        uint cumulative = 0;
        for (int i = 0; i < rule.Choices.Count; i++)
        {
            var choice = rule.Choices[i];
            cumulative += choice.Weight;
            if (roll < cumulative)
                return choice;
        }
        return rule.Default;
    }

    public static bool ShouldAnnounceLegacy(string parameters, string rewardScript, byte upgrade)
    {
        var config = ItemScriptSectionHelpers.ReadDropSections(parameters);
        var item = ItemScriptSectionHelpers.ReadDropSections(rewardScript);

        var rarity = ItemScriptSectionHelpers.DropNumbers(item, "[rarity]");
        var minimum = ItemScriptSectionHelpers.DropNumbers(config, "[notice legacy with rarity]");
        var reinforce = ItemScriptSectionHelpers.DropNumbers(config, "[notice legacy with upgrade]");

        if (rarity.Count == 1 && minimum.Count == 1 && rarity[0] >= minimum[0])
            return true;
        if (reinforce.Count == 1 && upgrade >= reinforce[0])
            return true;

        return item.TryGetValue("[equipment type]", out var typeTokens) &&
               typeTokens.Count > 0 &&
               config.TryGetValue("[notice legacy with type]", out var allowedTypes) &&
               typeTokens[0].Contains(" avatar]", StringComparison.Ordinal) &&
               allowedTypes.Contains(typeTokens[0]);
    }

    public static MultiLotteryCategory GetMultiLotteryCategory(byte kind) => kind switch
    {
        0 or 3 => new("`[random upgradable legacy]`", "[RANDOMBOX]"),
        1 => new("`[random ss upgradable legacy]`", "[RANDOMBOX_SAMSUNG]"),
        2 => new("`[random goblin upgradable legacy]`", "[RANDOMBOX_GOBLIN]"),
        _ => new(null, null),
    };

    // ACT8 客户端 MULTI_BOX_LOTTERY 请求不带 kind（只有 u16 boxSlot + u16 keySlot），
    // 分类改由魔盒脚本自身的 [stackable type] 推导（对应官方 CStackableItem 内部分类）。
    public static MultiLotteryCategory GetMultiLotteryCategoryByType(string? stackableType) => stackableType switch
    {
        "`[random upgradable legacy]`" => new("`[random upgradable legacy]`", "[RANDOMBOX]"),
        "`[random ss upgradable legacy]`" => new("`[random ss upgradable legacy]`", "[RANDOMBOX_SAMSUNG]"),
        "`[random goblin upgradable legacy]`" => new("`[random goblin upgradable legacy]`", "[RANDOMBOX_GOBLIN]"),
        _ => new(null, null),
    };

    public static MultiLotteryRule ReadMultiLotteryRule(string text, string section)
    {
        var result = new MultiLotteryRule();
        if (string.IsNullOrEmpty(section))
            return result;

        var tokens = PvfScriptHelpers.ItemScriptTokens(text);
        int begin = tokens.IndexOf(section);
        if (begin < 0)
            return result;

        string close = "[/" + section[1..];
        int end = tokens.IndexOf(close, begin);
        if (end < 0)
            return result;

        for (int at = begin + 1; at < end;)
        {
            string tag = tokens[at++];
            if (tag is not ("[int data]" or "[sealing removal item]"))
                return new MultiLotteryRule();

            string stopTag = "[/" + tag[1..];
            int stop = tokens.IndexOf(stopTag, at);
            if (stop < 0 || stop >= end)
                return new MultiLotteryRule();

            var numbers = new List<uint>(stop - at);
            while (at < stop)
            {
                if (!PvfScriptHelpers.CommerceNumber(tokens[at++], out uint number))
                    return new MultiLotteryRule();
                numbers.Add(number);
            }
            at++; // 跳过 stopTag

            if (tag == "[int data]")
            {
                if (numbers.Count < 3 || ((numbers.Count - 3) % 4) != 0 || numbers[1] == 0)
                    return new MultiLotteryRule();

                var group = new LotteryRule
                {
                    Default = new LotteryChoice(numbers[0], numbers[1], 0, numbers[2]),
                };

                ulong weight = 0;
                for (int i = 3; i < numbers.Count; i += 4)
                {
                    weight += numbers[i + 1];
                    if (numbers[i + 2] == 0 || weight > uint.MaxValue)
                        return new MultiLotteryRule();
                    group.Choices.Add(new LotteryChoice(numbers[i], numbers[i + 2], numbers[i + 1], numbers[i + 3]));
                }
                group.Valid = true;
                result.Groups.Add(group);
            }
            else
            {
                if (result.Costs.Count > 0 ||
                    numbers.Count == 0 ||
                    numbers[0] > 100 ||
                    numbers.Count != 1 + 2 * (int)numbers[0])
                {
                    return new MultiLotteryRule();
                }

                for (int i = 1; i < numbers.Count; i += 2)
                {
                    uint costItem = numbers[i];
                    uint costCount = numbers[i + 1];
                    if (costItem == 0 || costCount == 0 || result.Costs.Exists(c => c.Item == costItem))
                        return new MultiLotteryRule();
                    result.Costs.Add((costItem, costCount));
                }
            }
        }

        result.Valid = result.Groups.Count is > 0 and <= 100 && result.Costs.Count > 0;
        return result;
    }

    public static List<LotteryUpgradeBand> ReadLotteryUpgradeBands(string text)
    {
        var sections = ItemScriptSectionHelpers.ReadDropSections(text);
        if (!sections.TryGetValue("[upgrade with legacy]", out var found) ||
            found.Count == 0 ||
            (found.Count % 3) != 0)
        {
            return [];
        }

        var bands = new List<LotteryUpgradeBand>(found.Count / 3);
        ulong total = 0;
        for (int i = 0; i < found.Count; i += 3)
        {
            var band = new LotteryUpgradeBand();
            if (!PvfScriptHelpers.CommerceNumber(found[i], out band.Minimum) ||
                !PvfScriptHelpers.CommerceNumber(found[i + 1], out band.Maximum) ||
                !PvfScriptHelpers.CommerceNumber(found[i + 2], out band.Weight) ||
                band.Minimum > band.Maximum ||
                band.Maximum > 31 ||
                (total += band.Weight) > 10000)
            {
                return [];
            }
            bands.Add(band);
        }

        return total == 10000 ? bands : [];
    }
}

/// <summary>
/// 自动售货机奖池组（对应 vending_rules.h VendingGroup）。
/// </summary>
public sealed class VendingGroup
{
    public uint Id { get; set; }
    public uint Material { get; set; }
    public uint Cost { get; set; }
    public ulong Total { get; set; }
    public List<LotteryChoice> Rewards { get; set; } = [];
}

/// <summary>
/// 自动售货机规则解析与摇奖（对应 vending_rules.h）。
/// </summary>
public static class VendingRules
{
    public static bool ReadVendingGroups(string text, out List<VendingGroup> groups)
    {
        groups = [];
        var tokens = PvfScriptHelpers.ItemScriptTokens(text);
        var group = new VendingGroup();
        bool open = false;

        for (int i = 0; i < tokens.Count;)
        {
            string tag = tokens[i++];
            if (tag == "[item group]")
            {
                if (open)
                {
                    groups.Clear();
                    return false;
                }
                open = true;
                group = new VendingGroup();
            }
            else if (tag == "[/item group]")
            {
                if (!open || group.Id == 0 || group.Cost == 0 || group.Total == 0 || group.Rewards.Count == 0 ||
                    groups.Exists(previous => previous.Id == group.Id))
                {
                    groups.Clear();
                    return false;
                }
                groups.Add(group);
                open = false;
            }
            else if (open && tag == "[group num]")
            {
                if (i == tokens.Count || !PvfScriptHelpers.CommerceNumber(tokens[i++], out uint id))
                {
                    groups.Clear();
                    return false;
                }
                group.Id = id;
            }
            else if (open && tag == "[material]")
            {
                if (i + 1 >= tokens.Count ||
                    !PvfScriptHelpers.CommerceNumber(tokens[i++], out uint mat) ||
                    !PvfScriptHelpers.CommerceNumber(tokens[i++], out uint cost) ||
                    cost > int.MaxValue)
                {
                    groups.Clear();
                    return false;
                }
                group.Material = mat;
                group.Cost = cost;
            }
            else if (open && tag == "[output]")
            {
                while (i < tokens.Count && tokens[i] != "[/output]")
                {
                    var row = new LotteryChoice();
                    if (i + 3 >= tokens.Count ||
                        !PvfScriptHelpers.CommerceNumber(tokens[i++], out row.Item) ||
                        !PvfScriptHelpers.CommerceNumber(tokens[i++], out row.Weight) ||
                        !PvfScriptHelpers.CommerceNumber(tokens[i++], out row.Count) ||
                        !PvfScriptHelpers.CommerceNumber(tokens[i++], out uint notice) ||
                        row.Count == 0 ||
                        row.Count > int.MaxValue ||
                        notice > 1)
                    {
                        groups.Clear();
                        return false;
                    }
                    row.Notice = notice != 0 ? 1u : 0u;
                    group.Total += row.Weight;
                    if (group.Total > uint.MaxValue)
                    {
                        groups.Clear();
                        return false;
                    }
                    group.Rewards.Add(row);
                }

                if (i == tokens.Count)
                {
                    groups.Clear();
                    return false;
                }
                i++; // 跳过 [/output]
            }
            else
            {
                groups.Clear();
                return false;
            }
        }

        return !open && groups.Count > 0;
    }

    public static LotteryChoice SelectVendingReward(VendingGroup group, ulong roll)
    {
        for (int i = 0; i < group.Rewards.Count; i++)
        {
            var row = group.Rewards[i];
            if (roll < row.Weight)
                return row;
            roll -= row.Weight;
        }
        return new LotteryChoice(0, 0, 0, 0);
    }
}

/// <summary>
/// 加百利神秘商店单件在售商品（对应 secret_shop.h SecretShopSale）。
/// </summary>
public struct SecretShopSale
{
    public uint Item;
    public uint Type;
    public uint Price;
    public uint Limit;
    public uint Material;
    public uint MaterialCount;
}

/// <summary>
/// 单场通关生成的神秘商店实例状态（对应 secret_shop.h SecretShopPlan）。
/// </summary>
public sealed class SecretShopPlan
{
    public uint Npc { get; set; } = 1000;
    public List<SecretShopSale> Sales { get; set; } = [];
    public Dictionary<long, Dictionary<uint, uint>> Purchased { get; set; } = [];
}

/// <summary>
/// 加百利神秘商店刷新规则与商品随机生成（对应 secret_shop.h SecretShopRules）。
/// </summary>
public sealed class SecretShopRules
{
    public struct NpcRow
    {
        public uint Group;
        public uint Npc;
        public uint Weight;
    }

    public struct Level
    {
        public uint Id;
        public uint First;
        public uint Last;
    }

    public struct Item
    {
        public uint Key;
        public uint Type;
        public uint Price;
        public uint MaterialCount;
        public uint Limit;
        public uint Weight;
    }

    public sealed class Pool
    {
        public uint Count { get; set; }
        public List<Item> Items { get; set; } = [];
    }

    public List<NpcRow> Dungeons { get; set; } = [];
    public List<NpcRow> Npcs { get; set; } = [];
    public List<Level> Levels { get; set; } = [];
    public Dictionary<(uint Npc, uint Group), Pool> DungeonPools { get; set; } = [];
    public Dictionary<(uint Npc, uint Group), Pool> LevelPools { get; set; } = [];
    public uint PriceRandom { get; set; }
    public bool Valid { get; set; }

    public static SecretShopRules Read(string text)
    {
        var result = new SecretShopRules();
        if (string.IsNullOrEmpty(text))
            return result;

        string section = string.Empty;
        uint npc = 0;
        Pool? pool = null;

        using var reader = new StringReader(text);
        string? rawLine;
        while ((rawLine = reader.ReadLine()) is not null)
        {
            int commentAt = rawLine.IndexOf("//", StringComparison.Ordinal);
            string line = commentAt >= 0 ? rawLine[..commentAt] : rawLine;

            int first = 0;
            while (first < line.Length && line[first] <= 32)
                first++;
            if (first == line.Length)
                continue;
            line = line[first..];

            if (line[0] == '[')
            {
                int end = line.IndexOf(']');
                if (end < 0)
                    return new SecretShopRules();

                section = line[..(end + 1)];
                pool = null;
                string[] argParts = SplitWhitespace(line[(end + 1)..]);

                if (section == "[npc]")
                {
                    if (argParts.Length < 1 || !TryParseUInt32(argParts[0], out npc))
                        return new SecretShopRules();
                }
                else if (section == "[price random]")
                {
                    if (argParts.Length < 1 || !TryParseUInt32(argParts[0], out uint pr) || pr > 100)
                        return new SecretShopRules();
                    result.PriceRandom = pr;
                }
                else if (section is "[level]" or "[dungeon]")
                {
                    if (npc == 0 ||
                        argParts.Length < 2 ||
                        !TryParseUInt32(argParts[0], out uint group) ||
                        !TryParseUInt32(argParts[1], out uint count) ||
                        count > 254)
                    {
                        return new SecretShopRules();
                    }

                    var targetDict = section == "[level]" ? result.LevelPools : result.DungeonPools;
                    if (!targetDict.TryGetValue((npc, group), out pool))
                    {
                        pool = new Pool();
                        targetDict[(npc, group)] = pool;
                    }
                    pool.Count = count;
                }
                continue;
            }

            string[] vals = SplitWhitespace(line);
            if (section is "[dungeon npc]" or "[level npc]")
            {
                // A66 仅读取前 3 列基础概率；Citris 尾部额外的 4 列组队倍率属于可选字段
                if (vals.Length < 3 ||
                    !TryParseUInt32(vals[0], out uint g) ||
                    !TryParseUInt32(vals[1], out uint n) ||
                    !TryParseUInt32(vals[2], out uint w) ||
                    w > 10000)
                {
                    return new SecretShopRules();
                }
                (section == "[dungeon npc]" ? result.Dungeons : result.Npcs).Add(new NpcRow { Group = g, Npc = n, Weight = w });
            }
            else if (section == "[level section]")
            {
                if (vals.Length < 3 ||
                    !TryParseUInt32(vals[0], out uint id) ||
                    !TryParseUInt32(vals[1], out uint firstLv) ||
                    !TryParseUInt32(vals[2], out uint lastLv) ||
                    firstLv > lastLv)
                {
                    return new SecretShopRules();
                }
                result.Levels.Add(new Level { Id = id, First = firstLv, Last = lastLv });
            }
            else if (pool is not null)
            {
                if (vals.Length < 6 ||
                    !TryParseUInt32(vals[0], out uint key) ||
                    !TryParseUInt32(vals[1], out uint type) ||
                    !TryParseUInt32(vals[2], out uint price) ||
                    !TryParseUInt32(vals[3], out uint matCount) ||
                    !TryParseUInt32(vals[4], out uint limit) ||
                    !TryParseUInt32(vals[5], out uint weight) ||
                    key == 0 ||
                    type > 1 ||
                    limit == 0 ||
                    limit > int.MaxValue)
                {
                    return new SecretShopRules();
                }
                pool.Items.Add(new Item
                {
                    Key = key,
                    Type = type,
                    Price = price,
                    MaterialCount = matCount,
                    Limit = limit,
                    Weight = weight,
                });
            }
        }

        result.Valid = result.Levels.Count > 0 && result.Npcs.Count > 0;
        return result;
    }

    public uint LevelGroup(uint level)
    {
        for (int i = 0; i < Levels.Count; i++)
        {
            var row = Levels[i];
            if (level >= row.First && level <= row.Last)
                return row.Id;
        }
        return 0;
    }

    public uint SelectNpc(uint dungeon, uint level, uint roll)
    {
        ulong total = 0;
        for (int i = 0; i < Dungeons.Count; i++)
        {
            var row = Dungeons[i];
            if (row.Group == dungeon)
            {
                total += row.Weight;
                if (total > roll)
                    return row.Npc;
            }
        }

        total = 0;
        uint group = LevelGroup(level);
        for (int i = 0; i < Npcs.Count; i++)
        {
            var row = Npcs[i];
            if (row.Group == group)
            {
                total += row.Weight;
                if (total > roll)
                    return row.Npc;
            }
        }
        return 1000;
    }

    public SecretShopPlan Roll(uint dungeon, uint level, Random random)
    {
        if (!Valid)
            return new SecretShopPlan();

        uint npc = SelectNpc(dungeon, level, (uint)random.Next(10000));
        return RollForNpc(npc, dungeon, level, random);
    }

    public SecretShopPlan RollForNpc(uint npc, uint dungeon, uint level, Random random)
    {
        var plan = new SecretShopPlan { Npc = npc };
        if (!Valid || npc == 0)
            return plan;

        if (!DungeonPools.TryGetValue((plan.Npc, dungeon), out Pool? pool))
            LevelPools.TryGetValue((plan.Npc, LevelGroup(level)), out pool);

        if (pool is null)
            return plan;

        var available = new List<Item>(pool.Items);
        while (plan.Sales.Count < pool.Count && available.Count > 0)
        {
            ulong total = 0;
            for (int i = 0; i < available.Count; i++)
                total += available[i].Weight;
            if (total == 0)
                break;

            ulong roll = (ulong)random.NextInt64(0L, (long)total);
            int index = 0;
            for (; index < available.Count; index++)
            {
                if (roll < available[index].Weight)
                    break;
                roll -= available[index].Weight;
            }

            Item row = available[index];
            available.RemoveAt(index);

            if (plan.Sales.Exists(sale => sale.Item == row.Key))
                continue;

            var sale = new SecretShopSale
            {
                Item = row.Key,
                Type = row.Type,
                Limit = row.Limit,
            };

            if (row.Type == 0)
            {
                int direction = random.Next(-1, 2);
                long price = (long)row.Price + direction * ((long)row.Price * PriceRandom / 100);
                if (price < 0 || price > int.MaxValue)
                    continue;
                sale.Price = (uint)price;
            }
            else
            {
                sale.Material = row.Price;
                sale.MaterialCount = row.MaterialCount;
            }

            plan.Sales.Add(sale);
        }

        if (plan.Npc != 1000 && plan.Sales.Count == 0)
            plan.Npc = 1000;

        return plan;
    }

    private static string[] SplitWhitespace(string line) =>
        line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    private static bool TryParseUInt32(string token, out uint value)
    {
        if (ItemScriptSectionHelpers.StrictUInt64(token, out ulong raw) && raw <= uint.MaxValue)
        {
            value = (uint)raw;
            return true;
        }
        value = 0;
        return false;
    }
}
