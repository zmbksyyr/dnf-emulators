namespace Citris60.Server;

/// <summary>
/// 宝珠附魔请求（对应 equipment.h BeadEnchantRequest）。
/// </summary>
public struct BeadEnchantRequest
{
    public ushort BeadSlot;
    public byte EquipmentSpace;
    public ushort EquipmentSlot;
}

/// <summary>
/// 装备穿戴规则（对应 equipment.h EquipmentRule）。
/// </summary>
public sealed class EquipmentRule
{
    public bool Valid { get; set; }
    public ushort Slot { get; set; } = ushort.MaxValue;
    public byte MinimumLevel { get; set; }
    public byte CreatureMinimumLevel { get; set; }
    public uint CreatureSubtype { get; set; }
    public bool ClearAvatar { get; set; }
    public uint Jobs { get; set; }
    public string Type { get; set; } = string.Empty;
}

/// <summary>
/// 装备穿脱交换请求（对应 equipment.h EquipmentMove）。
/// </summary>
public struct EquipmentMove
{
    public byte BagSpace;
    public ushort BagSlot;
    public ushort EquipmentSlot;
    public uint BagItem;
    public uint EquippedItem;
}

/// <summary>
/// 装备、宝珠附魔与穿脱协议规则（对应 equipment.h）。
/// </summary>
public static class EquipmentRules
{
    public static bool ReadBeadEnchantRequest(ReadOnlySpan<byte> body, out BeadEnchantRequest result)
    {
        result = default;
        if ((body.Length != 6 && body.Length != 16) ||
            body[0] != 0 ||
            (body[3] != 0 && body[3] != 3) ||
            !ItemScriptSectionHelpers.AllZero(body[6..]))
        {
            return false;
        }

        var parsed = new BeadEnchantRequest
        {
            BeadSlot = (ushort)(body[1] | (body[2] << 8)),
            EquipmentSpace = body[3],
            EquipmentSlot = (ushort)(body[4] | (body[5] << 8)),
        };

        if (parsed.BeadSlot < 3 ||
            (parsed.EquipmentSpace == 0 && (parsed.EquipmentSlot < 3 || parsed.BeadSlot == parsed.EquipmentSlot)) ||
            (parsed.EquipmentSpace == 3 && parsed.EquipmentSlot > 22))
        {
            return false;
        }

        result = parsed;
        return true;
    }

    public static bool ReadBeadCardId(string text, out uint card)
    {
        card = 0;
        var tokens = PvfScriptHelpers.ItemScriptTokens(text);
        bool bead = false;
        bool found = false;
        uint parsed = 0;

        for (int i = 0; i < tokens.Count; i++)
        {
            if (tokens[i] == "[stackable type]")
            {
                if (bead || i + 1 >= tokens.Count || tokens[i + 1] != "`[enchant waste]`")
                    return false;
                bead = true;
            }
            if (tokens[i] == "[monster card id]")
            {
                if (found || i + 1 >= tokens.Count || !PvfScriptHelpers.CommerceNumber(tokens[i + 1], out parsed) || parsed == 0)
                    return false;
                found = true;
            }
        }

        if (!bead || !found)
            return false;

        card = parsed;
        return true;
    }

    public static bool CardAllowsEquipment(string card, string equipmentType)
    {
        var tokens = PvfScriptHelpers.ItemScriptTokens(card);
        int begin = tokens.IndexOf("[string data]");
        if (begin < 0)
            return false;
        int end = tokens.IndexOf("[/string data]", begin + 1);
        if (end < 0 || end - begin < 3)
            return false;

        for (int i = begin + 2; i < end; i++)
        {
            if (tokens[i] == equipmentType)
                return true;
        }
        return false;
    }

    public static EquipmentRule ReadEquipmentRule(string text)
    {
        var rule = new EquipmentRule();
        ItemDefinition definition = PvfScriptHelpers.ParseItemDefinition(text, stackable: false);
        if (!definition.Valid || (definition.Space != 0 && definition.Space != 1 && definition.Space != 7))
            return rule;

        ReadOnlySpan<string> normalTypes =
        [
            "`[weapon]`", "`[title name]`", "`[coat]`", "`[shoulder]`", "`[pants]`",
            "`[shoes]`", "`[waist]`", "`[amulet]`", "`[wrist]`", "`[ring]`",
        ];
        ReadOnlySpan<string> avatarTypes =
        [
            "`[hat avatar]`", "`[hair avatar]`", "`[face avatar]`", "`[coat avatar]`",
            "`[pants avatar]`", "`[shoes avatar]`", "`[breast avatar]`", "`[waist avatar]`", "`[skin avatar]`",
        ];
        ReadOnlySpan<string> petTypes =
        [
            "`[creature]`", "`[artifact red]`", "`[artifact blue]`", "`[artifact green]`",
        ];
        ReadOnlySpan<string> usableJobs =
        [
            "`[swordman]`", "`[fighter]`", "`[gunner]`", "`[mage]`",
            "`[priest]`", "`[at gunner]`", "`[thief]`",
        ];

        var tokens = PvfScriptHelpers.ItemScriptTokens(text);
        for (int i = 0; i < tokens.Count; i++)
        {
            if (tokens[i] == "[clear avatar]")
            {
                if (i + 1 >= tokens.Count || (tokens[i + 1] != "0" && tokens[i + 1] != "1"))
                    return new EquipmentRule();
                rule.ClearAvatar = tokens[i + 1] == "1";
            }

            if (tokens[i] == "[equipment type]")
            {
                if (i + 1 >= tokens.Count)
                    return new EquipmentRule();

                string nextToken = tokens[i + 1];
                if (definition.Space == 1)
                {
                    int type = 0;
                    while (type < avatarTypes.Length && nextToken != avatarTypes[type])
                        type++;
                    if (type == avatarTypes.Length)
                        return new EquipmentRule();
                    rule.Slot = (ushort)type;
                }
                else if (definition.Space == 7)
                {
                    int type = 0;
                    while (type < petTypes.Length && nextToken != petTypes[type])
                        type++;
                    if (type == petTypes.Length)
                        return new EquipmentRule();
                    rule.Slot = (ushort)(19 + type);
                }
                else
                {
                    int type = 0;
                    while (type < normalTypes.Length && nextToken != normalTypes[type])
                        type++;
                    if (type == normalTypes.Length)
                        return new EquipmentRule();
                    rule.Slot = (ushort)(9 + type);
                }
                rule.Type = nextToken;
            }

            if (tokens[i] == "[sub type]" && definition.Space == 7)
            {
                if (i + 1 >= tokens.Count || !PvfScriptHelpers.CommerceNumber(tokens[i + 1], out uint subType))
                    return new EquipmentRule();
                rule.CreatureSubtype = subType;
            }

            if (tokens[i] is "[minimum level]" or "[creature minimum level]")
            {
                int valueAt = i + 1;
                if (valueAt >= tokens.Count ||
                    !ItemScriptSectionHelpers.StrictUInt64(tokens[valueAt], out ulong value) ||
                    value > byte.MaxValue)
                {
                    return new EquipmentRule();
                }

                if (tokens[i] == "[creature minimum level]")
                    rule.CreatureMinimumLevel = (byte)value;
                else
                    rule.MinimumLevel = (byte)value;
            }

            if (tokens[i] == "[usable job]")
            {
                for (++i; i < tokens.Count && tokens[i] != "[/usable job]"; i++)
                {
                    if (tokens[i] == "`[all]`")
                    {
                        rule.Jobs = 0x7Fu;
                    }
                    else
                    {
                        int job = 0;
                        while (job < usableJobs.Length && tokens[i] != usableJobs[job])
                            job++;
                        if (job == usableJobs.Length)
                            return new EquipmentRule();
                        rule.Jobs |= 1u << job;
                    }
                }
            }
        }

        rule.Valid = rule.Slot != ushort.MaxValue && rule.Jobs != 0;
        return rule;
    }

    public static bool ReadEquipmentMove(ReadOnlySpan<byte> body, out EquipmentMove move)
    {
        move = default;
        if (body.Length < 22)
            return false;

        bool forward = (body[0] is 0 or 1 or 7) && body[11] == 3;
        bool reverse = body[0] == 3 && (body[11] is 0 or 1 or 7);
        if (!forward && !reverse)
            return false;

        if (forward)
        {
            move.BagSpace = body[0];
            move.BagSlot = BinaryHelpers.RdU16(body.Slice(1, 2));
            move.BagItem = BinaryHelpers.RdU32(body.Slice(3, 4));
            move.EquipmentSlot = BinaryHelpers.RdU16(body.Slice(12, 2));
            move.EquippedItem = BinaryHelpers.RdU32(body.Slice(14, 4));
        }
        else
        {
            // 支持客户端从穿戴栏反向拖拽至背包/装扮栏/宠物栏卸下或替换，统一归一化到 BagSpace 与 EquipmentSlot
            move.EquipmentSlot = BinaryHelpers.RdU16(body.Slice(1, 2));
            move.EquippedItem = BinaryHelpers.RdU32(body.Slice(3, 4));
            move.BagSpace = body[11];
            move.BagSlot = BinaryHelpers.RdU16(body.Slice(12, 2));
            move.BagItem = BinaryHelpers.RdU32(body.Slice(14, 4));
        }

        uint count = BinaryHelpers.RdU32(body.Slice(7, 4));
        uint sourceItem = forward ? move.BagItem : move.EquippedItem;
        if (count > 1 || (forward && sourceItem != 0 && count != 1))
            return false;

        bool slotValid =
            (move.BagSpace == 0 && move.BagSlot >= 3 && move.BagSlot <= 40 && move.EquipmentSlot >= 9 && move.EquipmentSlot <= 18) ||
            (move.BagSpace == 1 && move.BagSlot <= 104 && move.EquipmentSlot <= 8) ||
            (move.BagSpace == 7 && ((move.BagSlot < 140 && move.EquipmentSlot == 19) ||
                                    (move.BagSlot >= 140 && move.BagSlot <= 188 && move.EquipmentSlot >= 20 && move.EquipmentSlot <= 22)));

        return slotValid && (move.BagItem != 0 || move.EquippedItem != 0);
    }

    public static byte[] BuildEquipmentMoveReply(EquipmentMove move, bool success)
    {
        var output = new ByteBuffer(12);
        output.U8(success ? (byte)1 : (byte)0);
        if (!success)
        {
            output.U8(0x15);
            output.U8(move.BagSpace);
            output.U8(3);
        }
        else
        {
            output.U8(move.BagSpace);
            output.U16(move.BagSlot);
            output.U32(1);
            output.U8(3);
            output.U16(move.EquipmentSlot);
        }
        return output.Raw();
    }
}

/// <summary>
/// 消耗品冷却与效果维持规则（对应 consumable.h ConsumableRule）。
/// </summary>
public sealed class ConsumableRule
{
    public bool Valid { get; set; }
    public uint MinimumLevel { get; set; } = 1;
    public uint CoolTime { get; set; }
    public uint CoolGroup { get; set; }
    public bool HasCoolGroup { get; set; }
    public bool TownEffect { get; set; }
    public bool SharedEffect { get; set; }
    public bool Unlimited { get; set; }
    public bool Disguise { get; set; }
    /// <summary>[string data] 的字符串值（去掉反引号），如 [disguise] 道具的 `monster` / `npc`。</summary>
    public string DataString { get; set; } = "";
    /// <summary>[int data] 块内的整数序列，如 [disguise] 道具的 targetId、持续秒数。</summary>
    public List<uint> DataInts { get; set; } = [];
    public uint EffectDuration { get; set; }
    public byte[] EffectMaintenance { get; set; } = new byte[4];
    public byte[] CoolMaintenance { get; set; } = new byte[3];
    public float ExperienceBonus { get; set; }
}

/// <summary>
/// 消耗品规则解析（对应 consumable.h）。
/// </summary>
public static class ConsumableRules
{
    public static ConsumableRule ReadConsumableRule(string text)
    {
        var rule = new ConsumableRule();
        var tokens = PvfScriptHelpers.ItemScriptTokens(text);
        bool effectType = false;
        bool animation = false;
        bool forcedTownEffect = false;

        bool NumberAt(int at, out uint val)
        {
            val = 0;
            if (at < 0 || at >= tokens.Count)
                return false;
            if (!ItemScriptSectionHelpers.StrictInt64(tokens[at], out long parsed) || parsed < 0 || parsed > int.MaxValue)
                return false;
            val = (uint)parsed;
            return true;
        }

        for (int i = 0; i < tokens.Count; i++)
        {
            string tag = tokens[i];
            if (tag == "[stackable type]")
            {
                if (i + 1 >= tokens.Count)
                    return new ConsumableRule();
                string stType = tokens[i + 1];
                if (stType is "`[waste]`" or "`[throw]`")
                {
                    rule.Valid = true;
                }
                else if (stType == "`[unlimited waste]`")
                {
                    rule.Valid = true;
                    rule.Unlimited = true;
                }
                else if (stType == "`[expert town potion]`")
                {
                    rule.Valid = true;
                    forcedTownEffect = true;
                }
                else if (stType == "`[disguise]`")
                {
                    rule.Valid = true;
                    forcedTownEffect = true;
                    rule.Disguise = true;
                }
                effectType = stType == "`[etc]`" && i + 2 < tokens.Count && tokens[i + 2] == "0";
            }
            else if (tag == "[shared effect]")
            {
                if (!NumberAt(i + 1, out uint flag) || flag > 1)
                    return new ConsumableRule();
                rule.SharedEffect = flag == 1;
            }
            else if (tag == "[string data]" && i + 1 < tokens.Count)
            {
                string path = tokens[i + 1];
                animation = path.Length > 6 && path[0] == '`' && path.EndsWith(".ani`", StringComparison.Ordinal);
                if (!animation && path.Length >= 2 && path[0] == '`')
                    rule.DataString = path.Trim('`').Trim();
                // 跳过 [/string data]，块内文本不参与后续字段解析
                if (i + 2 < tokens.Count && tokens[i + 2] == "[/string data]")
                    i += 2;
            }
            else if (tag == "[int data]")
            {
                // [disguise] 道具：[int data] targetId durationSec [/int data]
                int j = i + 1;
                while (j < tokens.Count && tokens[j] != "[/int data]")
                {
                    if (NumberAt(j, out uint n))
                        rule.DataInts.Add(n);
                    j++;
                }
                i = j < tokens.Count ? j : tokens.Count - 1;
            }
            else if (tag == "[stat change duration]")
            {
                if (!NumberAt(i + 1, out uint duration))
                    return new ConsumableRule();
                rule.EffectDuration = duration;
            }
            else if (tag is "[effect maintenance]" or "[cooltime maintenance]")
            {
                bool effect = tag == "[effect maintenance]";
                int count = effect ? rule.EffectMaintenance.Length : rule.CoolMaintenance.Length;
                for (int n = 0; n < count; n++)
                {
                    if (!NumberAt(i + n + 1, out uint flag) || flag > 1)
                        return new ConsumableRule();
                    if (effect)
                        rule.EffectMaintenance[n] = (byte)flag;
                    else
                        rule.CoolMaintenance[n] = (byte)flag;
                }
            }
            else if (tag == "[exp bonus rate]")
            {
                if (i + 1 >= tokens.Count || !ItemScriptSectionHelpers.StrictNonNegativeFloat(tokens[i + 1], out float bonus))
                    return new ConsumableRule();
                rule.ExperienceBonus = bonus;
            }
            else if (tag == "[minimum level]")
            {
                if (!NumberAt(i + 1, out uint minLevel))
                    return new ConsumableRule();
                rule.MinimumLevel = minLevel;
            }
            else if (tag == "[cool time]")
            {
                if (!NumberAt(i + 1, out uint coolTime))
                    return new ConsumableRule();
                rule.CoolTime = coolTime;
            }
            else if (tag == "[cooltime group]")
            {
                if (!NumberAt(i + 1, out uint coolGroup))
                    return new ConsumableRule();
                rule.CoolGroup = coolGroup;
                rule.HasCoolGroup = true;
            }
        }

        rule.TownEffect = forcedTownEffect || (effectType && animation);
        rule.Valid = rule.Valid || rule.TownEffect;
        return rule;
    }

    /// <summary>
    /// [unlimited waste] 无限消耗品每次使用按道具说明文案需要额外消耗的副材料（主背包 0 号空间按 slot 升序扣）。
    /// 1125 戮蛊的蛹→白色小晶块 3034×1；1126 大地之神的愤怒 / 1127 子弹霸体→宇宙之眼 3216×1；
    /// 1143 麦瑟·莫纳亨→白色 3034×1 + 无色 3037×1；1144/1147→蓝色 3036×1；1145→红色 3035×1；
    /// 1146→黑色 3033×1；1198 魔剑阿波菲斯→无色 3037×10。
    /// 51 无限猫头鹰 / 80002 / 2680337 / 2680338（说明未写消耗材料）不需要副材料。
    /// </summary>
    public static (uint Item, uint Count)[] UnlimitedWasteMaterials(uint itemId) => itemId switch
    {
        1125 => [(3034, 1)],
        1126 => [(3216, 1)],
        1127 => [(3216, 1)],
        1143 => [(3034, 1), (3037, 1)],
        1144 => [(3036, 1)],
        1145 => [(3035, 1)],
        1146 => [(3033, 1)],
        1147 => [(3036, 1)],
        1198 => [(3037, 10)],
        _ => [],
    };
}

/// <summary>
/// 永久属性增长书、SP/洗点水与复活币道具规则（对应 permanent_item.h PermanentItemRule）。
/// </summary>
public sealed class PermanentItemRule
{
    public byte Effect { get; set; } = 255;
    public uint Amount { get; set; }
    public uint MinimumLevel { get; set; } = 1;

    public bool IsRevivalCoin() => Effect == 13 || Effect == 21;
}

/// <summary>
/// 永久道具规则解析（对应 permanent_item.h）。
/// </summary>
public static class PermanentItemRules
{
    private readonly record struct PermanentEntry(uint Item, byte Effect, uint Amount);

    private static readonly PermanentEntry[] Entries =
    [
        // A66 CUser::increase_status 经验书（effect 1）及永久属性/洗点药剂
        new(1034, 1, 100), new(1035, 1, 1000), new(1036, 1, 10000), new(1037, 1, 100000),
        new(1031, 0, 5), new(1038, 0, 20), new(1039, 4, 50), new(1040, 6, 50),
        new(1041, 5, 50), new(1042, 7, 50), new(1043, 2, 250), new(1044, 3, 250),
        new(1045, 8, 10), new(1046, 9, 10),
        new(3, 10, 0), new(28, 10, 0), new(109, 10, 0), new(161, 10, 0), new(162, 10, 0),
    ];

    public static PermanentItemRule ReadPermanentItemRule(uint item, string text)
    {
        var rule = new PermanentItemRule();
        var tokens = PvfScriptHelpers.ItemScriptTokens(text);
        bool correctType = false;
        bool consumableType = false;

        for (int i = 0; i + 1 < tokens.Count; i++)
        {
            if (tokens[i] == "[stackable type]")
            {
                correctType = tokens[i + 1] == "`[etc]`";
                consumableType = tokens[i + 1] == "`[waste]`";
            }
            if (tokens[i] == "[minimum level]")
            {
                if (!ItemScriptSectionHelpers.StrictInt64(tokens[i + 1], out long value) || value < 1 || value > 255)
                    return new PermanentItemRule();
                rule.MinimumLevel = (uint)value;
            }
        }

        if (correctType)
        {
            foreach (var entry in Entries)
            {
                if (entry.Item == item)
                {
                    rule.Effect = entry.Effect;
                    rule.Amount = entry.Amount;
                    break;
                }
            }
        }

        if (consumableType && (item == 42 || item == 7180 || item == 7181))
        {
            rule.Effect = item == 42 ? (byte)21 : (byte)13;
            rule.Amount = item == 7181 ? 5u : 1u;
        }

        return rule;
    }
}

/// <summary>
/// 限时道具过期规则（对应 item_expiry.h ItemExpiryRule）。
/// </summary>
public struct ItemExpiryRule
{
    public uint Days;
    public long Absolute;
}

/// <summary>
/// 限时道具过期解析与堆叠耐久度编码换算（对应 item_expiry.h）。
/// </summary>
public static class ItemExpiryRules
{
    public const long StackExpiryOrigin = 1_151_679_600L;

    public static bool ReadItemExpiry(string text, out ItemExpiryRule rule)
    {
        rule = default;
        var tokens = PvfScriptHelpers.ItemScriptTokens(text);
        for (int i = 0; i < tokens.Count; i++)
        {
            if (tokens[i] != "[usable period]" && tokens[i] != "[expiration date]")
                continue;
            bool isDays = tokens[i] == "[usable period]";
            if (++i >= tokens.Count)
                return false;
            if (!ItemScriptSectionHelpers.StrictInt64(tokens[i], out long value) ||
                value < 0 ||
                value > int.MaxValue ||
                (isDays && value > ushort.MaxValue))
            {
                return false;
            }
            if (isDays)
                rule.Days = (uint)value;
            else
                rule.Absolute = value;
        }
        return true;
    }

    public static bool NormalizeStackExpiry(ItemExpiryRule rule, long now, ref uint encoded, ref long expiry)
    {
        if (rule.Days == 0 && rule.Absolute == 0 && expiry == 0)
            return true;

        if (expiry == 0)
        {
            if (encoded != 0)
                expiry = StackExpiryOrigin + (long)encoded * 86400L;
            else
                expiry = rule.Days != 0 ? now + (long)rule.Days * 86400L : rule.Absolute;
        }

        if (expiry < StackExpiryOrigin || expiry - StackExpiryOrigin > (long)ushort.MaxValue * 86400L)
            return false;

        encoded = (uint)((expiry - StackExpiryOrigin) / 86400L);
        expiry = StackExpiryOrigin + (long)encoded * 86400L;
        return expiry > now;
    }
}

/// <summary>
/// 装备品级 31 位随机种子生成（对应 item_quality.h）。
/// </summary>
public static class ItemQualityRules
{
    public static int NewEquipmentQualitySeed()
    {
        return (int)Random.Shared.NextInt64(0L, (long)int.MaxValue + 1L);
    }
}

/// <summary>
/// 蜜蜡重封装消耗规则（对应 item_reseal.h）。
/// </summary>
public static class ItemResealRules
{
    public static bool ReadResealCost(string table, ItemCommerce equipment, byte times, out uint cost)
    {
        cost = 0;
        if (!equipment.Valid ||
            equipment.Grade == 0 ||
            equipment.Grade > 99 ||
            equipment.Rarity > 5 ||
            times > 6 ||
            equipment.Attach != "`[sealing]`" ||
            equipment.EquipmentType == "`[title name]`")
        {
            return false;
        }

        var tokens = PvfScriptHelpers.ItemScriptTokens(table);
        var grades = new List<uint>();
        var rarity = new List<uint>();
        var extra = new List<uint>();

        string[] tags = ["[grade]", "[rarity weight]", "[extended rarity weight]"];
        List<uint>[] lists = [grades, rarity, extra];

        for (int i = 0; i < 3; i++)
        {
            int at = tokens.IndexOf(tags[i]);
            if (at < 0)
                return false;
            string endTag = "[/" + tags[i][1..];
            at++;
            for (; at < tokens.Count && tokens[at] != endTag; at++)
            {
                if (!PvfScriptHelpers.CommerceNumber(tokens[at], out uint value))
                    return false;
                lists[i].Add(value);
            }
            if (at == tokens.Count || lists[i].Count == 0)
                return false;
        }

        if (rarity.Count != 6 || extra.Count != 6)
            return false;

        int gradeIdx = Math.Min((int)((equipment.Grade - 1) / 10), grades.Count - 1);
        ulong total = (ulong)grades[gradeIdx] * rarity[(int)equipment.Rarity] +
                      (ulong)extra[(int)equipment.Rarity] * times;
        if (total == 0 || total > int.MaxValue)
            return false;

        cost = (uint)total;
        return true;
    }
}
