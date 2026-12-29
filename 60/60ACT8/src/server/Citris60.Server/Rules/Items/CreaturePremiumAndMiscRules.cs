namespace Citris60.Server;

/// <summary>
/// 宠物饱食度消耗与恢复通用参数（对应 creature_rules.h CreatureCommonRule）。
/// </summary>
public sealed class CreatureCommonRule
{
    public bool Valid { get; set; }
    public uint SpendSeconds { get; set; }
    public uint ChargeSeconds { get; set; }
    public uint Maximum { get; set; }
    public uint FeedThreshold { get; set; }
}

/// <summary>
/// 宠物物种等级上限与装备槽权限定义（对应 creature_rules.h CreatureDefinition）。
/// </summary>
public sealed class CreatureDefinition
{
    public bool Valid { get; set; }
    public uint Species { get; set; }
    public uint Subtype { get; set; }
    public uint OutputItemKey { get; set; }
    public uint StartLevel { get; set; }
    public uint MaximumLevel { get; set; }
    public uint PermissionLevel { get; set; }
    public uint EvolutionCreatureId { get; set; }
    public int EvolutionLevel { get; set; } = -1;
    public bool RequiresEvolutionQuest { get; set; }
    public byte ArtifactSlots { get; set; }
}

/// <summary>
/// 宠物进化链路解析结果（用于 GM 进化/经验自动进化与副本经验自动进化同源计算）。
/// </summary>
public readonly record struct CreatureEvolutionTarget(
    uint ItemKey,
    uint Species,
    byte MaximumLevel,
    byte StartLevel,
    bool Evolved,
    bool PendingQuestEvolution);

/// <summary>
/// 宠物蛋/宠物本体装备脚本属性（对应 creature_rules.h CreatureEquipmentRule）。
/// </summary>
public sealed class CreatureEquipmentRule
{
    public bool Valid { get; set; }
    public uint Species { get; set; }
    public uint Subtype { get; set; }
    public uint Output { get; set; }
}

/// <summary>
/// 宠物饲料消耗品规则（对应 creature_rules.h CreatureFeedRule）。
/// </summary>
public sealed class CreatureFeedRule
{
    public bool Valid { get; set; }
    public uint MinimumLevel { get; set; }
    public uint CoolTime { get; set; }
    public uint Duration { get; set; }
    public uint Restore { get; set; }
    public int ChargeRate { get; set; }
}

/// <summary>
/// 宠物配置、升级经验表与饲料规则解析（对应 creature_rules.h）。
/// </summary>
public static class CreatureRules
{
    public static CreatureCommonRule ReadCreatureCommonRule(string text)
    {
        var rule = new CreatureCommonRule();
        var tokens = PvfScriptHelpers.ItemScriptTokens(text);
        bool threshold = false;

        for (int i = 0; i + 1 < tokens.Count; i++)
        {
            string tag = tokens[i];
            if (tag == "[second per fill point spend]")
            {
                if (!PvfScriptHelpers.CommerceNumber(tokens[++i], out uint val))
                    return new CreatureCommonRule();
                rule.SpendSeconds = val;
            }
            else if (tag == "[second per fill point charge]")
            {
                if (!PvfScriptHelpers.CommerceNumber(tokens[++i], out uint val))
                    return new CreatureCommonRule();
                rule.ChargeSeconds = val;
            }
            else if (tag == "[MAX fill point]")
            {
                if (!PvfScriptHelpers.CommerceNumber(tokens[++i], out uint val))
                    return new CreatureCommonRule();
                rule.Maximum = val;
            }
            else if (tag == "[fill point to eat feed]")
            {
                if (!PvfScriptHelpers.CommerceNumber(tokens[++i], out uint val))
                    return new CreatureCommonRule();
                rule.FeedThreshold = val;
                threshold = true;
            }
        }

        rule.Valid = rule.SpendSeconds is > 0 and <= 86400 &&
                     rule.ChargeSeconds is > 0 and <= 86400 &&
                     rule.Maximum is > 0 and <= byte.MaxValue &&
                     threshold &&
                     rule.FeedThreshold <= rule.Maximum;
        return rule;
    }

    public static CreatureEquipmentRule ReadCreatureEquipment(string text)
    {
        var rule = new CreatureEquipmentRule();
        ItemDefinition item = PvfScriptHelpers.ParseItemDefinition(text, stackable: false);
        if (!item.Valid || item.Space != 7 || item.Begin != 0)
            return rule;

        var tokens = PvfScriptHelpers.ItemScriptTokens(text);
        for (int i = 0; i + 1 < tokens.Count; i++)
        {
            string tag = tokens[i];
            if (tag == "[creature species]")
            {
                if (!PvfScriptHelpers.CommerceNumber(tokens[i + 1], out uint val))
                    return new CreatureEquipmentRule();
                rule.Species = val;
            }
            else if (tag == "[sub type]")
            {
                if (!PvfScriptHelpers.CommerceNumber(tokens[i + 1], out uint val))
                    return new CreatureEquipmentRule();
                rule.Subtype = val;
            }
            else if (tag == "[output index]")
            {
                if (!PvfScriptHelpers.CommerceNumber(tokens[i + 1], out uint val))
                    return new CreatureEquipmentRule();
                rule.Output = val;
            }
        }

        rule.Valid = rule.Species != 0;
        return rule;
    }

    /// <summary>
    /// 宠物胶囊（[equipment type] [creature] [sub type] 2，无 [creature species]）的随机奖励表：
    /// [int data] 段每行 `itemId weight`（胶囊 A/B 都是 5 只蛋各 1000）。数据非法返回空表。
    /// </summary>
    public static List<(uint Item, uint Weight)> ReadCreatureCapsuleRewards(string text)
    {
        var result = new List<(uint Item, uint Weight)>();
        if (string.IsNullOrEmpty(text))
            return result;

        int start = text.IndexOf("[int data]", StringComparison.Ordinal);
        if (start < 0)
            return result;
        int bodyStart = start + "[int data]".Length;
        int end = text.IndexOf("[/int data]", bodyStart, StringComparison.Ordinal);
        if (end < 0)
            return result;

        string block = text.Substring(bodyStart, end - bodyStart);
        foreach (string rawLine in block.Split('\n'))
        {
            string line = rawLine.Trim();
            int comment = line.IndexOf("//", StringComparison.Ordinal);
            if (comment >= 0)
                line = line.Substring(0, comment).Trim();
            if (line.Length == 0)
                continue;

            string[] parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 2 ||
                !uint.TryParse(parts[0], out uint item) || item == 0 ||
                !uint.TryParse(parts[1], out uint weight) || weight == 0)
            {
                return [];
            }
            result.Add((item, weight));
        }
        return result;
    }

    public static CreatureDefinition ReadCreatureDefinition(string equipment, string creature)
    {
        var rule = new CreatureDefinition();
        CreatureEquipmentRule item = ReadCreatureEquipment(equipment);
        if (!item.Valid)
            return rule;

        rule.Species = item.Species;
        rule.Subtype = item.Subtype;
        rule.OutputItemKey = item.Output;

        var tokens = PvfScriptHelpers.ItemScriptTokens(creature);
        for (int i = 0; i + 1 < tokens.Count; i++)
        {
            string tag = tokens[i];
            if (tag == "[start level]")
            {
                if (!PvfScriptHelpers.CommerceNumber(tokens[i + 1], out uint val))
                    return new CreatureDefinition();
                rule.StartLevel = val;
            }
            else if (tag == "[max level]")
            {
                if (!PvfScriptHelpers.CommerceNumber(tokens[i + 1], out uint val))
                    return new CreatureDefinition();
                rule.MaximumLevel = val;
            }
            else if (tag == "[permission level]")
            {
                if (!PvfScriptHelpers.CommerceNumber(tokens[i + 1], out uint val))
                    return new CreatureDefinition();
                rule.PermissionLevel = val;
            }
            else if (tag == "[evolution creature id]")
            {
                if (ItemScriptSectionHelpers.StrictInt64(tokens[i + 1], out long val) && val > 0 && val <= byte.MaxValue)
                    rule.EvolutionCreatureId = (uint)val;
            }
            else if (tag == "[evolution level]")
            {
                if (ItemScriptSectionHelpers.StrictInt64(tokens[i + 1], out long val) && val >= -1 && val <= byte.MaxValue)
                    rule.EvolutionLevel = (int)val;
            }
            else if (tag == "[evolution quest]")
            {
                if (ItemScriptSectionHelpers.StrictInt64(tokens[i + 1], out long val))
                    rule.RequiresEvolutionQuest = val != 0;
            }

            if (tag == "[artifact slot]")
            {
                for (++i; i < tokens.Count && tokens[i] != "[/artifact slot]"; i++)
                {
                    if (tokens[i] == "`red`") rule.ArtifactSlots |= 1;
                    else if (tokens[i] == "`blue`") rule.ArtifactSlots |= 2;
                    else if (tokens[i] == "`green`") rule.ArtifactSlots |= 4;
                    else return new CreatureDefinition();
                }
                if (i == tokens.Count)
                    return new CreatureDefinition();
            }
        }

        rule.Valid = rule.Species != 0 &&
                     rule.StartLevel != 0 &&
                     rule.StartLevel <= rule.MaximumLevel &&
                     rule.MaximumLevel <= byte.MaxValue;
        return rule;
    }

    /// <summary>
    /// 按 PVF 进化链解析宠物目标形态：
    /// ignoreEvolutionQuest=false 时仅触发 [evolution quest] == 0 且达到 [evolution level] 的自动进化；
    /// ignoreEvolutionQuest=true 时沿 [output index] + [evolution creature id] 进化至最终形态（供 //creature evolution 使用）。
    /// </summary>
    public static CreatureEvolutionTarget ResolveEvolutionChain(
        PvfReader pvf,
        IReadOnlyDictionary<uint, string> equipmentList,
        IReadOnlyDictionary<uint, string> speciesMap,
        uint startItemKey,
        CreatureDefinition startDef,
        byte projectedLevel,
        bool ignoreEvolutionQuest)
    {
        uint curItem = startItemKey;
        CreatureDefinition curDef = startDef;
        bool evolved = false;
        bool pendingQuest = false;
        var visited = new HashSet<uint> { curItem };

        for (int step = 0; step < 8; step++)
        {
            if (curDef.EvolutionCreatureId == 0 ||
                curDef.OutputItemKey == 0 ||
                curDef.EvolutionLevel <= 0 ||
                !visited.Add(curDef.OutputItemKey))
            {
                break;
            }

            if (!ignoreEvolutionQuest)
            {
                if (projectedLevel < curDef.EvolutionLevel)
                    break;
                if (curDef.RequiresEvolutionQuest)
                {
                    pendingQuest = true;
                    break;
                }
            }

            if (!equipmentList.TryGetValue(curDef.OutputItemKey, out string? nextEqPath))
                break;

            string nextEqText = pvf.ReadText("equipment/" + nextEqPath);
            CreatureEquipmentRule nextEq = ReadCreatureEquipment(nextEqText);
            if (!nextEq.Valid ||
                nextEq.Subtype != 0 ||
                nextEq.Species != curDef.EvolutionCreatureId ||
                !speciesMap.TryGetValue(nextEq.Species, out string? nextSpPath))
            {
                break;
            }

            CreatureDefinition nextDef = ReadCreatureDefinition(nextEqText, pvf.ReadText("creature/" + nextSpPath));
            if (!nextDef.Valid)
                break;

            curItem = curDef.OutputItemKey;
            curDef = nextDef;
            evolved = true;
        }

        return new CreatureEvolutionTarget(
            curItem,
            curDef.Species,
            (byte)curDef.MaximumLevel,
            (byte)curDef.StartLevel,
            evolved,
            pendingQuest);
    }

    public static List<uint> ReadCreatureExperience(string text)
    {
        var result = new List<uint> { 0 };
        foreach (string token in PvfScriptHelpers.ItemScriptTokens(text))
        {
            if (!PvfScriptHelpers.CommerceNumber(token, out uint value) ||
                value <= result[^1] ||
                value > int.MaxValue)
            {
                return [];
            }
            result.Add(value);
        }
        return result.Count > 1 ? result : [];
    }

    public static CreatureFeedRule ReadCreatureFeedRule(string text)
    {
        var rule = new CreatureFeedRule();
        var tokens = PvfScriptHelpers.ItemScriptTokens(text);
        bool feed = false;
        bool data = false;

        for (int i = 0; i + 1 < tokens.Count; i++)
        {
            string tag = tokens[i];
            if (tag == "[stackable type]")
            {
                feed = tokens[i + 1] == "`[feed]`";
            }
            else if (tag == "[creature minimum level]")
            {
                if (!PvfScriptHelpers.CommerceNumber(tokens[i + 1], out uint minLevel))
                    return new CreatureFeedRule();
                rule.MinimumLevel = minLevel;
            }
            else if (tag == "[cool time]")
            {
                if (!PvfScriptHelpers.CommerceNumber(tokens[i + 1], out uint coolTime))
                    return new CreatureFeedRule();
                rule.CoolTime = coolTime;
            }
            else if (tag == "[int data]")
            {
                if (i + 4 >= tokens.Count ||
                    tokens[i + 4] != "[/int data]" ||
                    !PvfScriptHelpers.CommerceNumber(tokens[i + 1], out uint duration) ||
                    !PvfScriptHelpers.CommerceNumber(tokens[i + 3], out uint restore) ||
                    !ItemScriptSectionHelpers.StrictInt64(tokens[i + 2], out long rate) ||
                    rate < -100 ||
                    rate > 1000)
                {
                    return new CreatureFeedRule();
                }

                rule.Duration = duration;
                rule.Restore = restore;
                rule.ChargeRate = (int)rate;
                data = true;
            }
        }

        rule.Valid = feed &&
                     data &&
                     rule.Restore is > 0 and <= byte.MaxValue &&
                     rule.Duration <= 86400 &&
                     rule.CoolTime <= 86_400_000;
        return rule;
    }
}

/// <summary>
/// 契约/黑钻服务枚举（对应 premium.h PremiumKind）。
/// </summary>
public enum PremiumKind : ushort
{
    // 2009 旧版「X & Fighter」三契约（premiumlist.etc type 9/10/11，物品 18/19/20）：
    // 勇猛之契约=武器越级+5 / 守护之契约=防具越级+5 / 祝福之契约=首饰越级+5（均 30 天，另含负重+50%、复活币+2）。
    AttackFighter = 9,
    DefenseFighter = 10,
    MagicDefenseFighter = 11,
    Monarch = 22,
    Expert = 27,
    Auction = 29,
    Lethe = 33,
    QqPcRoom = 44,
    BlackDiamond = 256,
}

/// <summary>
/// 账号已激活的契约/黑钻到期状态（对应 premium.h PremiumState）。
/// </summary>
public struct PremiumState
{
    public ushort Kind;
    public long ExpiresAt;

    public PremiumState(ushort kind = 0, long expiresAt = 0)
    {
        Kind = kind;
        ExpiresAt = expiresAt;
    }
}

/// <summary>
/// 契约购买或赠送时长记录（对应 premium.h PremiumPurchase）。
/// </summary>
public struct PremiumPurchase
{
    public ushort Kind;
    public uint Seconds;

    public PremiumPurchase(ushort kind = 0, uint seconds = 0)
    {
        Kind = kind;
        Seconds = seconds;
    }
}

/// <summary>
/// 单种契约特权参数定义（对应 premium.h PremiumDefinition）。
/// </summary>
public sealed class PremiumDefinition
{
    public uint Days { get; set; }
    public ushort SkillAllowance { get; set; }
    public ushort ExperiencePercent { get; set; }
    /// <summary>premiumlist.etc [inventory limit] N：道具栏负重上限 +N%（旧版三契约 50）。</summary>
    public uint InventoryLimitPercent { get; set; }
    /// <summary>premiumlist.etc [gold bonus] `[true]`：升级时金币奖励（旧版三契约）。</summary>
    public bool GoldBonus { get; set; }
    /// <summary>premiumlist.etc [items] 段：开通时随赠的道具（冒险家礼包 1/3：雷米的援助、猫头鹰等）。</summary>
    public List<(uint Item, uint Count)> BonusItems { get; set; } = [];
    /// <summary>premiumlist.etc [coin] N：开通时补充的复活币数量（冒险家礼包 1/3 等）。</summary>
    public uint BonusCoin { get; set; }
    public Dictionary<string, ushort> EquipmentAllowance { get; set; } = new(StringComparer.Ordinal);
}

/// <summary>
/// 霸王/达人/拍卖行优惠券/黑钻契约规则与通知编码（对应 premium.h）。
/// </summary>
public static class PremiumRules
{
    private readonly record struct PremiumBinding(uint Item, ushort Term, ushort Effect, uint DaysOverride = 0);

    private static readonly PremiumBinding[] Bindings =
    [
        new(30, 17, 22), new(31, 18, 22), new(32, 19, 22), new(33, 20, 22), new(34, 21, 22), new(35, 22, 22),
        new(43, 23, 27), new(44, 24, 27), new(45, 25, 27), new(46, 26, 27), new(47, 27, 27),
        new(137, 30, 29), new(193, 30, 29), new(741, 36, 22), new(742, 37, 27),
        // 阿拉德大陆商贸许可证（item 16，stackable/cash/shop_private.stk，premiumlist.etc [type] 8「个人商店」30 天）：
        // [premium] 商品 100022 已上架，绑定到 effect=8/term=8
        new(16, 8, 8),
        // 遗忘之契约（레테의 계약，effect=33）：194(1天)/196(30天)/197(1天特价)/198(1天活动)/720(3天)/743(15天)/744(10天)
        new(194, 31, 33), new(196, 32, 33), new(197, 34, 33), new(198, 34, 33),
        new(720, 35, 33), new(743, 38, 33), new(744, 39, 33), new(820, 33, 33, 5),
        // 旧版三契约（stackable/cash/atk_fighter.stk=18 勇猛 / def_fighter.stk=19 守护 / magicdef_fighter.stk=20 祝福）：
        // premiumlist.etc [type] 9/10/11（공격/방어/마방엔파이터），term=30，按 premiumlist 自身 term 取天数。
        // 参照 ACT4 Java CeraShopSpecialItems：18→9、19→10、20→11。
        new(18, 9, 9), new(19, 10, 10), new(20, 11, 11),
        // 旧版会员类礼包（stackable/cash/package_adventurer.stk=9 冒险家礼包1→premiumlist type 1；
        // package_vacation.stk=11 冒险家礼包2→type 3；memshop_premium1.stk=22 成员店礼品→type 13；
        // memshop_premium2.stk=23 成员店礼品→type 14）。参照 ACT4 Java CeraShopSpecialItems：
        // 9→1、11→3、22→13、23→14。type 1/3 的 [items]/[coin] 在开通时随赠（雷米的援助/猫头鹰/复活币）。
        new(9, 1, 1), new(11, 3, 3), new(22, 13, 13), new(23, 14, 14),
        // 商城 [premium] 商品 100236 黑钻会员（30天）2000 点券 → 道具令牌 2682001
        // （stackable/cash/chn_blackdiamond_30day.stk，参照 ACT12 游侠 V1.0 的 2682001 做法）：
        // 语义同标准黑钻令牌：只按 DaysOverride=30 天开通账号黑钻（service_id=256，客户端下发 kind=43），
        // 不把令牌本身放进背包。term=43 是 premiumlist.etc 里黑钻在客户端/目录侧对应的 type
        // （CitrisPremiumKind(256)=43；catalog.ContainsKey(binding.Effect) 对 256 恒为 false）。
        new(2682001, 43, (ushort)PremiumKind.BlackDiamond, 30),
    ];

    public static ushort CitrisPremiumKind(ushort kind) =>
        kind == (ushort)PremiumKind.BlackDiamond ? (ushort)43 : kind;

    /// <summary>
    /// 查询黑钻/网吧等特权的通关经验加成百分比：优先读取 PVF etc/premiumlist.etc 定义；
    /// 缺失时黑钻回退经典 5% 通关经验加成、其余回退 0%，避免因配置缺省（如缺少 type 44）断开连接。
    /// </summary>
    public static ushort ResolveClearExperiencePercent(
        IReadOnlyDictionary<ushort, PremiumDefinition> definitions,
        PremiumKind kind)
    {
        ushort defKey = kind == PremiumKind.BlackDiamond
            ? CitrisPremiumKind((ushort)kind)
            : (ushort)kind;

        if (definitions.TryGetValue(defKey, out PremiumDefinition? definition))
            return definition.ExperiencePercent;

        return kind == PremiumKind.BlackDiamond ? (ushort)5 : (ushort)0;
    }

    public static Dictionary<ushort, PremiumDefinition> ReadPremiumDefinitions(string source)
    {
        var result = new Dictionary<ushort, PremiumDefinition>();
        var groups = new List<List<string>> { new() };
        var tokens = PvfScriptHelpers.ItemScriptTokens(source);
        ushort type = 0;

        bool NumberAt(int at, out uint n)
        {
            n = 0;
            return at >= 0 && at < tokens.Count && PvfScriptHelpers.CommerceNumber(tokens[at], out n);
        }

        for (int i = 0; i < tokens.Count; i++)
        {
            string tag = tokens[i];
            if (tag == "[overequip list]")
            {
                i++;
                while (i < tokens.Count && tokens[i] != "[/overequip list]")
                {
                    if (!NumberAt(i++, out uint n) || n == 0 || n > 32 || tokens.Count - i < (int)n)
                        return [];

                    var group = new List<string>((int)n);
                    for (uint k = 0; k < n; k++)
                        group.Add(tokens[i++]);
                    groups.Add(group);
                }
                if (i == tokens.Count)
                    return [];
            }
            else if (tag == "[type]")
            {
                if (!NumberAt(++i, out uint n) || n == 0 || n >= 45 || result.ContainsKey((ushort)n))
                    return [];
                type = (ushort)n;
                result[type] = new PremiumDefinition();
            }
            else if (type != 0 && tag is "[term]" or "[over skill]" or "[exp]")
            {
                if (!NumberAt(++i, out uint n) || n > 3650)
                    return [];

                if (tag == "[term]")
                    result[type].Days = n;
                else if (tag == "[exp]")
                    result[type].ExperiencePercent = (ushort)n;
                else if (n <= byte.MaxValue)
                    result[type].SkillAllowance = (ushort)n;
                else
                    return [];
            }
            else if (type != 0 && tag == "[over equipinfo]")
            {
                if (!NumberAt(++i, out uint n) || n > 32)
                    return [];

                for (uint row = 0; row < n; row++)
                {
                    if (!NumberAt(++i, out uint group) ||
                        !NumberAt(++i, out uint allowance) ||
                        group == 0 ||
                        group >= groups.Count ||
                        allowance > byte.MaxValue)
                    {
                        return [];
                    }

                    foreach (string slot in groups[(int)group])
                        result[type].EquipmentAllowance[slot] = (ushort)allowance;
                }
            }
            else if (type != 0 && tag == "[inventory limit]")
            {
                if (!NumberAt(++i, out uint n) || n > 1000)
                    return [];
                result[type].InventoryLimitPercent = n;
            }
            else if (type != 0 && tag == "[gold bonus]")
            {
                if (i + 1 >= tokens.Count)
                    return [];
                result[type].GoldBonus = tokens[++i] == "`[true]`";
            }
            else if (type != 0 && tag == "[items]")
            {
                // 开通时随赠道具：每行「道具ID 数量」，直到 [/items]。
                while (++i < tokens.Count && tokens[i] != "[/items]")
                {
                    if (i + 1 >= tokens.Count ||
                        !PvfScriptHelpers.CommerceNumber(tokens[i], out uint item) ||
                        !PvfScriptHelpers.CommerceNumber(tokens[i + 1], out uint itemCount) ||
                        item == 0 || itemCount == 0 || itemCount > int.MaxValue)
                    {
                        return [];
                    }
                    result[type].BonusItems.Add((item, itemCount));
                    i++;
                }
                if (i == tokens.Count)
                    return [];
            }
            else if (type != 0 && tag == "[coin]")
            {
                if (!NumberAt(++i, out uint coin) || coin > 10000)
                    return [];
                result[type].BonusCoin = coin;
            }
        }

        return result;
    }

    public static bool ResolvePremiumPurchase(
        uint item,
        uint count,
        IReadOnlyDictionary<ushort, PremiumDefinition> catalog,
        out PremiumPurchase result)
    {
        result = default;
        if (count == 0)
            return false;

        foreach (PremiumBinding binding in Bindings)
        {
            if (binding.Item != item)
                continue;

            // 黑钻的存储 kind=256（PremiumKind.BlackDiamond）不在 premiumlist.etc 的 [type] 表中，
            // 客户端/定义表对应的是 type 43（CitrisPremiumKind(256)=43）。原判断 catalog.ContainsKey(binding.Effect)
            // 对 256 恒为 false，会让所有 effect=256 的绑定（如黑钻令牌 2682001）被判无效。
            if (!catalog.TryGetValue(binding.Term, out PremiumDefinition? termDef) ||
                !catalog.ContainsKey(CitrisPremiumKind(binding.Effect)) ||
                termDef.Days == 0)
            {
                return false;
            }

            uint days = binding.DaysOverride != 0 ? binding.DaysOverride : termDef.Days;
            ulong seconds = (ulong)days * 86400UL * count;
            if (seconds > int.MaxValue)
                return false;

            result = new PremiumPurchase(binding.Effect, (uint)seconds);
            return true;
        }
        return false;
    }

    public static bool PremiumActive(IEnumerable<PremiumState> states, PremiumKind kind, long now)
    {
        ushort target = (ushort)kind;
        foreach (PremiumState state in states)
        {
            if (state.Kind == target && state.ExpiresAt > now)
                return true;
        }
        return false;
    }

    /// <summary>
    /// 汇总所有生效中的契约对某装备部位（[weapon]/[coat]/… ）提供的越级穿戴额度（premiumlist [over equipinfo]），取最大值。
    /// 霸王契约（type 22，全部位 +5）与旧版勇猛/守护/祝福之契约（type 9/10/11，分别只给 武器/防具六件/首饰三件 +5）共用。
    /// </summary>
    public static ushort EquipmentAllowanceFor(
        IEnumerable<PremiumState> states,
        IReadOnlyDictionary<ushort, PremiumDefinition> catalog,
        string slotType,
        long now)
    {
        ushort best = 0;
        foreach (PremiumState state in states)
        {
            if (state.ExpiresAt <= now || state.Kind == 0)
                continue;
            if (!catalog.TryGetValue(CitrisPremiumKind(state.Kind), out PremiumDefinition? definition))
                continue;
            if (definition.EquipmentAllowance.TryGetValue(slotType, out ushort allowance) && allowance > best)
                best = allowance;
        }
        return best;
    }

    /// <summary>
    /// 汇总所有生效中的契约提供的道具栏负重上限加成百分比（premiumlist [inventory limit]，旧版三契约各 +50）。
    /// </summary>
    public static uint InventoryLimitPercentFor(
        IEnumerable<PremiumState> states,
        IReadOnlyDictionary<ushort, PremiumDefinition> catalog,
        long now)
    {
        uint total = 0;
        foreach (PremiumState state in states)
        {
            if (state.ExpiresAt <= now || state.Kind == 0)
                continue;
            if (!catalog.TryGetValue(CitrisPremiumKind(state.Kind), out PremiumDefinition? definition))
                continue;
            total += definition.InventoryLimitPercent;
        }
        return Math.Min(total, 1000u);
    }

    /// <summary>旧版三契约道具：18 勇猛之契约 / 19 守护之契约 / 20 祝福之契约（premium type 9/10/11）。</summary>
    public static bool IsLegacyFighterContract(uint item) => item is 18 or 19 or 20;

    /// <summary>
    /// 旧版三契约开通时的随赠福利（按游戏内道具说明文案）：赠送 50 个魔力果汁（item 1085）+ 补充 2 个复活币。
    /// 商城直接开通与背包右键使用共用。
    /// </summary>
    public static bool AppendLegacyContractPerks(GameServices services, List<QuestItemGrant> grants, AccountTrade trade)
    {
        if (!ItemRewardGrantRules.MakeItemRewardGrant(services, 1085, 50, out QuestItemGrant juice))
            return false;
        grants.Add(juice);
        if (trade.RevivalCredit > int.MaxValue - 2u)
            return false;
        trade.RevivalCredit += 2;
        return true;
    }

    /// <summary>
    /// 旧版会员类礼包（premiumlist [type] 1 冒险家礼包1 / 3 冒险家礼包2 / 13、14 成员店礼品 等）
    /// 开通时按 premiumlist [items] 发随赠道具、[coin] 补充复活币。
    /// 旧版三契约（18/19/20）不走这里，按其道具说明文案由 AppendLegacyContractPerks 处理。
    /// </summary>
    public static bool AppendPremiumTokenPerks(
        GameServices services,
        IReadOnlyDictionary<ushort, PremiumDefinition> catalog,
        ushort kind,
        List<QuestItemGrant> grants,
        AccountTrade trade)
    {
        if (!catalog.TryGetValue(CitrisPremiumKind(kind), out PremiumDefinition? definition))
            return true;

        for (int i = 0; i < definition.BonusItems.Count; i++)
        {
            (uint item, uint count) = definition.BonusItems[i];
            if (!ItemRewardGrantRules.MakeItemRewardGrant(services, item, count, out QuestItemGrant grant))
                return false;
            grants.Add(grant);
        }

        if (definition.BonusCoin > 0)
        {
            if (trade.RevivalCredit > int.MaxValue - definition.BonusCoin)
                return false;
            trade.RevivalCredit += definition.BonusCoin;
        }
        return true;
    }

    public static uint PremiumSeconds(PremiumState state, long now)
    {
        return state.ExpiresAt <= now
            ? 0u
            : (uint)Math.Min((long)int.MaxValue, state.ExpiresAt - now);
    }

    public static bool PremiumUpdateRequired(PremiumState? previous, PremiumState current, long now)
    {
        long expires = current.ExpiresAt > now ? current.ExpiresAt : 0L;
        return previous.HasValue ? previous.Value.ExpiresAt != expires : expires != 0L;
    }

    public static byte[] BuildPremiumUpdate(PremiumState state, long now)
    {
        ushort kind = CitrisPremiumKind(state.Kind);
        if (kind >= 45)
            return [];

        var output = new ByteBuffer(7);
        output.U16(2);
        output.U8((byte)kind);
        output.U32(PremiumSeconds(state, now));
        return output.Raw();
    }
}

/// <summary>
/// 角色等级携带金币上限表解析（对应 gold_limits.h）。
/// </summary>
public static class GoldLimitRules
{
    public static bool ReadGoldLimits(string text, out uint[] limits)
    {
        limits = new uint[100];
        var fields = ItemScriptSectionHelpers.ReadQuestFields(text);
        if (!ItemScriptSectionHelpers.QuestNumbers(fields, "[gold limit from level]", out var values) ||
            values.Count == 0 ||
            (values.Count % 2) != 0)
        {
            return false;
        }

        Span<bool> assigned = stackalloc bool[100];
        for (int i = 0; i < values.Count; i += 2)
        {
            int level = values[i];
            int limit = values[i + 1];
            if (level is < 0 or >= 100 || limit < 0 || assigned[level])
            {
                Array.Clear(limits);
                return false;
            }
            assigned[level] = true;
            limits[level] = (uint)limit;
        }
        return true;
    }
}

/// <summary>
/// Citris 客户端键位绑定数据校验与包解析（对应 key_bindings.h，兼容原版 60 端 130 字节与扩展 154 字节）。
/// </summary>
public static class KeyBindingRules
{
    public const int NativeKeyBindingBytes = 130;
    public const int CitrisKeyBindingBytes = 154;

    private static bool ValidKeySlots(ReadOnlySpan<byte> keys, int slotCount)
    {
        if (keys.Length < slotCount * 2)
            return false;

        for (int i = 0; i < slotCount; i++)
        {
            uint code = (uint)(keys[i * 2] | (keys[i * 2 + 1] << 8));
            if (code > 134)
                return false;
        }
        return true;
    }

    public static bool ValidKeyBindings(ReadOnlySpan<byte> keys)
        => keys.Length == CitrisKeyBindingBytes && ValidKeySlots(keys, 66);

    public static bool ParseKeyBindings(ReadOnlySpan<byte> body, out byte[] keys)
    {
        keys = [];
        if (body.Length < 4)
            return false;

        uint declaredLen = BinaryHelpers.RdU32(body.Slice(0, 4));
        if (declaredLen == CitrisKeyBindingBytes)
        {
            const int payload = 4 + CitrisKeyBindingBytes;
            const int padded = (payload + 15) / 16 * 16;
            if ((body.Length != payload && body.Length != padded) ||
                !ItemScriptSectionHelpers.AllZero(body[payload..]))
            {
                return false;
            }

            ReadOnlySpan<byte> candidate = body.Slice(4, CitrisKeyBindingBytes);
            if (!ValidKeyBindings(candidate))
                return false;

            keys = candidate.ToArray();
            return true;
        }

        if (declaredLen == NativeKeyBindingBytes)
        {
            const int payload = 4 + NativeKeyBindingBytes;
            const int padded = (payload + 15) / 16 * 16;
            if ((body.Length != payload && body.Length != padded) ||
                !ItemScriptSectionHelpers.AllZero(body[payload..]))
            {
                return false;
            }

            ReadOnlySpan<byte> candidate = body.Slice(4, NativeKeyBindingBytes);
            if (!ValidKeySlots(candidate, 65))
                return false;

            // 归一化扩展为标准 154 字节存储：第 66 扩展槽补未绑定哨兵 0x0086，尾部 22 字节置 0
            byte[] expanded = new byte[CitrisKeyBindingBytes];
            candidate.CopyTo(expanded);
            BinaryHelpers.WrU16(expanded, NativeKeyBindingBytes, 0x0086);
            keys = expanded;
            return true;
        }

        return false;
    }
}

/// <summary>
/// 角色表情气泡脚本 ID 解析（对应 emotion.h）。
/// </summary>
public static class EmotionRules
{
    public static List<ushort> ReadEmotionIds(string text)
    {
        var tokens = PvfScriptHelpers.ItemScriptTokens(text);
        int at = tokens.IndexOf("[EMOTION INFO]");
        if (at < 0)
            return [];
        int end = tokens.IndexOf("[/EMOTION INFO]", at);
        if (end < 0)
            return [];

        var result = new List<ushort>();
        at++;
        while (at < end)
        {
            if (end - at < 8)
                return [];

            if (!PvfScriptHelpers.CommerceNumber(tokens[at], out uint id) ||
                id > short.MaxValue ||
                !PvfScriptHelpers.CommerceNumber(tokens[at + 1], out uint type) ||
                type > 2 ||
                !PvfScriptHelpers.CommerceNumber(tokens[at + 4], out uint layer) ||
                layer > 1 ||
                !PvfScriptHelpers.CommerceNumber(tokens[at + 5], out uint flip) ||
                flip > 1)
            {
                return [];
            }

            at += 7;
            at = tokens.IndexOf("`$END`", at);
            if (at < 0 || at >= end)
                return [];
            at++;

            if (type != 2)
                result.Add((ushort)id);
        }
        return result;
    }
}

/// <summary>
/// 赛丽亚房间装饰活动全图怪物掉落材料配置（对应 seria_decoration.h SeriaDecorationDrops）。
/// </summary>
public sealed class SeriaDecorationDrops
{
    public const uint RedPaperItemId = 2_680_717u;
    public const uint FirecrackerItemId = 2_680_718u;

    public uint RedPaper { get; set; } = 500;
    public uint Firecracker { get; set; } = 500;

    public static SeriaDecorationDrops Load(string databasePath)
    {
        string dir = Path.GetDirectoryName(databasePath) ?? string.Empty;
        string iniPath = Path.Combine(dir, "seria_decoration.ini");
        return new SeriaDecorationDrops
        {
            RedPaper = ItemScriptSectionHelpers.ReadIniUInt("Materials", "RedPaperBasisPoints", 500, iniPath),
            Firecracker = ItemScriptSectionHelpers.ReadIniUInt("Materials", "FirecrackerBasisPoints", 500, iniPath),
        };
    }

    public void Roll(bool active, Random random, List<GeneratedDrop> drops)
    {
        if (!active)
            return;

        ReadOnlySpan<uint> rates = [RedPaper, Firecracker];
        ReadOnlySpan<uint> items = [RedPaperItemId, FirecrackerItemId];

        for (int i = 0; i < 2; i++)
        {
            if (rates[i] == 0 || rates[i] > 10000)
                continue;
            if ((uint)random.Next(10000) < rates[i])
            {
                drops.Add(new GeneratedDrop
                {
                    ItemId = items[i],
                    AddInfo = 1,
                    Source = "event76-material",
                });
            }
        }
    }
}
