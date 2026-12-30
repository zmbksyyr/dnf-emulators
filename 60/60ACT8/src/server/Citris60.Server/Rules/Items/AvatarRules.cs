namespace Citris60.Server;

/// <summary>
/// 装扮合成器请求（对应 avatar_compound.h AvatarCompoundRequest）。
/// </summary>
public struct AvatarCompoundRequest
{
    public ushort ToolSlot;
    public ushort FirstSlot;
    public ushort SecondSlot;
    public ushort Option;
    public uint FirstItem;
    public uint SecondItem;
    public uint RequestedItem;
    public bool Random;
    public byte Mode;
}

/// <summary>
/// 装扮单部位合成池与概率（对应 avatar_compound.h AvatarCompoundPart）。
/// </summary>
public sealed class AvatarCompoundPart
{
    public uint Rate { get; set; }
    public uint UpperRate { get; set; }
    public List<(uint Item, uint Weight)> Rare { get; set; } = [];
    public List<(uint Item, uint Weight)> Normal { get; set; } = [];
}

/// <summary>
/// 装扮合成规则表（对应 avatar_compound.h AvatarCompoundRule）。
/// </summary>
public sealed class AvatarCompoundRule
{
    public bool Valid { get; set; }
    public uint Grade { get; set; }
    public uint UpperGrade { get; set; }
    public AvatarCompoundPart[] Parts { get; set; } = CreateParts();
    public List<(uint Item, uint Weight)> Materials { get; set; } = [];
    public List<(uint Item, uint Weight)> UpperMaterials { get; set; } = [];

    private static AvatarCompoundPart[] CreateParts()
    {
        var arr = new AvatarCompoundPart[8];
        for (int i = 0; i < arr.Length; i++)
            arr[i] = new AvatarCompoundPart();
        return arr;
    }
}

/// <summary>
/// 装扮合成协议解析与权重池规则（对应 avatar_compound.h）。
/// </summary>
public static class AvatarCompoundRules
{
    private static readonly string[] PartNames =
        ["hat", "hair", "face", "coat", "pants", "shoes", "neck", "belt"];

    public static bool ReadAvatarCompoundRequest(ReadOnlySpan<byte> body, out AvatarCompoundRequest request)
    {
        request = default;
        if ((body.Length != 22 && body.Length != 32) || !ItemScriptSectionHelpers.AllZero(body[22..]))
            return false;

        request.ToolSlot = BinaryHelpers.RdU16(body[..2]);
        request.FirstSlot = BinaryHelpers.RdU16(body.Slice(2, 2));
        request.FirstItem = BinaryHelpers.RdU32(body.Slice(4, 4));
        request.SecondSlot = BinaryHelpers.RdU16(body.Slice(8, 2));
        request.SecondItem = BinaryHelpers.RdU32(body.Slice(10, 4));
        request.RequestedItem = BinaryHelpers.RdU32(body.Slice(14, 4));
        request.Option = BinaryHelpers.RdU16(body.Slice(18, 2));
        request.Random = body[20] == 1;
        request.Mode = body[21];

        return request.ToolSlot is >= 3 and <= 231 &&
               request.FirstSlot <= 104 &&
               request.SecondSlot <= 104 &&
               request.FirstSlot != request.SecondSlot &&
               request.FirstItem != 0 &&
               request.SecondItem != 0 &&
               request.Option <= 99 &&
               body[20] <= 1 &&
               request.Mode <= 1;
    }

    public static uint ReadUpperBindCubeRateBonus(string text)
    {
        var tokens = PvfScriptHelpers.ItemScriptTokens(text);
        for (int i = 0; i + 1 < tokens.Count; i++)
        {
            if (tokens[i] == "[upper bind cube rate bonus]")
                return PvfScriptHelpers.CommerceNumber(tokens[i + 1], out uint value) && value <= 10000 ? value : 0u;
        }
        return 0;
    }

    public static AvatarCompoundRule ReadAvatarCompoundRule(string text)
    {
        var rule = new AvatarCompoundRule();
        var tokens = PvfScriptHelpers.ItemScriptTokens(text);

        for (int i = 0; i < tokens.Count; i++)
        {
            string tag = tokens[i];
            if (tag is "[grade]" or "[upper grade]")
            {
                if (++i >= tokens.Count || !PvfScriptHelpers.CommerceNumber(tokens[i], out uint gradeVal))
                    return new AvatarCompoundRule();
                if (tag == "[grade]")
                    rule.Grade = gradeVal;
                else
                    rule.UpperGrade = gradeVal;
            }
            else if (tag is "[rare rate]" or "[upper rare rate]")
            {
                bool upper = tag == "[upper rare rate]";
                string endTag = upper ? "[/upper rare rate]" : "[/rare rate]";
                for (++i; i < tokens.Count && tokens[i] != endTag; i += 2)
                {
                    int part = 0;
                    while (part < 8 && tokens[i] != $"`{PartNames[part]}`")
                        part++;
                    if (part == 8 ||
                        i + 1 >= tokens.Count ||
                        !PvfScriptHelpers.CommerceNumber(tokens[i + 1], out uint rate) ||
                        rate > 10000)
                    {
                        return new AvatarCompoundRule();
                    }
                    if (upper)
                        rule.Parts[part].UpperRate = rate;
                    else
                        rule.Parts[part].Rate = rate;
                }
                if (i == tokens.Count)
                    return new AvatarCompoundRule();
            }
            else
            {
                int part = 0;
                while (part < 8 && tag != $"[{PartNames[part]} avatar]")
                    part++;
                bool material = tag is "[material]" or "[material_upper]";
                if (part == 8 && !material)
                    continue;

                if (++i >= tokens.Count || !PvfScriptHelpers.CommerceNumber(tokens[i], out uint count) || count > 10000)
                    return new AvatarCompoundRule();

                string endTag = "[/" + tag[1..];
                uint rows = 0;
                for (++i; i < tokens.Count && tokens[i] != endTag; i += 2, rows++)
                {
                    if (i + 1 >= tokens.Count ||
                        !PvfScriptHelpers.CommerceNumber(tokens[i], out uint item) ||
                        !PvfScriptHelpers.CommerceNumber(tokens[i + 1], out uint weight) ||
                        item == 0 ||
                        weight == 0 ||
                        weight > int.MaxValue)
                    {
                        return new AvatarCompoundRule();
                    }

                    if (material)
                    {
                        (tag == "[material]" ? rule.Materials : rule.UpperMaterials).Add((item, weight));
                    }
                    else
                    {
                        (rows < count ? rule.Parts[part].Rare : rule.Parts[part].Normal).Add((item, weight));
                    }
                }
                if (i == tokens.Count || rows < count || (material && rows != count))
                    return new AvatarCompoundRule();
            }
        }

        rule.Valid = rule.Grade != 0 && rule.UpperGrade != 0 && rule.Materials.Count > 0;
        return rule;
    }

    /// <summary>
    /// 2026-12-23 s185 巅峰模式「模块5 · 合成必中」专用稀有池：
    /// 原表稀有池（暗黑/黄金至尊魅影等，每项权重 1）去重后 + 管家稀有装扮套装（QolRareVoucherRules.Sets(job) 同部位项，权重 1）。
    /// 鬼剑士(job 0)去重后恰好 4 套各 25%：冥域天空·深渊骑士 / 暗黑至尊魅影 / 黄金至尊魅影 / 稀有克隆；
    /// 其他职业 = 原表 2 套（暗黑/黄金御武霸者等）+ 稀有克隆 = 3 项各 1/3（atgunner 套装表暂无克隆 → 仅原表 2 项）。
    /// </summary>
    /// <remarks>
    /// 2026-12-24 s225 BUG 修复：QolRareVoucherRules.Sets 的 Items 顺序是
    ///   [帽子, 头发, 脸部, 胸部(breast), 上衣(coat), 下装, 腰带(waist), 鞋]（见 PartLabels），
    /// 而 EquipmentRule.Slot 的编号是 [hat 0, hair 1, face 2, coat 3, pants 4, shoes 5, breast 6, waist 7, skin 8]。
    /// 之前直接用 Items[slot] 取件 → 上衣(slot 3) 取到 breast(slot 6) 的件，后续 resultRule.Slot == firstRule.Slot
    /// 校验失败 → error 23「只能合成同类型装扮」。这里做 Slot → 套装 Items 下标 的换算（skin 无对应件 = -1）。
    /// </remarks>
    private static readonly int[] RareSetIndexForSlot = [0, 1, 2, 4, 5, 7, 3, 6, -1];

    public static List<(uint Item, uint Weight)> BuildPeakRarePool(AvatarCompoundPart part, int job, int slot, Func<uint, bool>? accept = null)
    {
        var pool = new List<(uint Item, uint Weight)>();
        var seen = new HashSet<uint>();
        void Add(uint item)
        {
            if (item != 0 && (accept is null || accept(item)) && seen.Add(item)) pool.Add((item, 1));
        }
        if (part is not null)
        {
            for (int i = 0; i < part.Rare.Count; i++) Add(part.Rare[i].Item);
        }
        if (slot >= 0 && slot < RareSetIndexForSlot.Length)
        {
            int setIndex = RareSetIndexForSlot[slot];
            if (setIndex >= 0)
            {
                foreach (QolRareVoucherRules.SetDef def in QolRareVoucherRules.Sets(job))
                {
                    if (def.Items.Length > setIndex) Add(def.Items[setIndex]);
                }
            }
        }
        return pool;
    }

    public static uint SelectCompoundAvatar(IReadOnlyList<(uint Item, uint Weight)> pool, ulong roll)
    {
        for (int i = 0; i < pool.Count; i++)
        {
            var row = pool[i];
            if (roll < row.Weight)
                return row.Item;
            roll -= row.Weight;
        }
        return 0;
    }
}

/// <summary>
/// 商城装扮购买报价与能力项选择结果（对应 avatar_shop.h AvatarPurchase）。
/// </summary>
public struct AvatarPurchase
{
    public uint Gold;
    public uint Medal;
    public uint Cera;
    public long ExpiresAt;
    public ushort Option;
    public byte[]? Sockets;
}

/// <summary>
/// 商城装扮兑换券、能力列表与期限报价解析（对应 avatar_shop.h）。
/// </summary>
public static class AvatarShopRules
{
    public static uint AvatarVoucherType(string text)
    {
        var tokens = PvfScriptHelpers.ItemScriptTokens(text);
        bool voucher = false;
        uint type = 0;

        for (int i = 0; i + 1 < tokens.Count; i++)
        {
            if (tokens[i] == "[stackable type]")
                voucher = tokens[i + 1] == "`[avatar gift]`";
            if (tokens[i] == "[avatar gift type]" && !PvfScriptHelpers.CommerceNumber(tokens[i + 1], out type))
                return 0;
        }
        return voucher && type is >= 1 and <= 9 ? type : 0u;
    }

    public static bool ReadAvatarAbilityCount(IReadOnlyList<string> tokens, out int count)
    {
        count = 0;
        for (int i = 0; i < tokens.Count; i++)
        {
            if (tokens[i] != "[avatar select ability]")
                continue;

            for (++i; i < tokens.Count && tokens[i] != "[/avatar select ability]";)
            {
                int width = tokens[i] == "`[SKILL_LEVEL]`" ? 4 : 3;
                if (tokens.Count - i < width ||
                    tokens[i].Length == 0 ||
                    tokens[i + 1].Length == 0 ||
                    tokens[i][0] != '`' ||
                    tokens[i + 1][0] != '`')
                {
                    return false;
                }
                for (int j = 1; j < width; j++)
                {
                    if (tokens[i + j].Length == 0 || tokens[i + j][0] == '[')
                        return false;
                }
                if (++count > 100)
                    return false;
                i += width;
            }
            if (i == tokens.Count)
                return false;
        }
        return true;
    }

    public static bool ReadAvatarPurchase(
        string text,
        CashSelection selection,
        byte catalogPeriod,
        long now,
        out AvatarPurchase result)
    {
        result = default;
        if (now <= 0 || catalogPeriod == 0 || selection.Period != catalogPeriod)
            return false;

        var tokens = PvfScriptHelpers.ItemScriptTokens(text);
        var periods = new List<(uint[] Row, byte[]? Sockets)>();
        if (!ReadAvatarAbilityCount(tokens, out int abilities))
            return false;

        for (int i = 0; i < tokens.Count; i++)
        {
            if (tokens[i] == "[avatar type select]")
            {
                for (++i; i < tokens.Count && tokens[i] != "[/avatar type select]";)
                {
                    if (tokens.Count - i < 5)
                        return false;

                    var row = new uint[5];
                    for (int j = 0; j < 5; j++)
                    {
                        if (!PvfScriptHelpers.CommerceNumber(tokens[i + j], out row[j]))
                            return false;
                    }
                    i += 5;

                    if (row[4] > 5 || tokens.Count - i < (int)row[4])
                        return false;
                    byte[]? sockets = row[4] > 0 ? new byte[30] : null;
                    for (uint socket = 0; socket < row[4]; socket++, i++)
                    {
                        ushort socketType = AvatarSocketRules.AvatarSocketType(tokens[i]);
                        if (socketType == 0)
                            return false;
                        sockets![6 * (int)socket] = (byte)socketType;
                    }
                    periods.Add((row, sockets));
                }
                if (i == tokens.Count)
                    return false;
            }
        }

        if (periods.Count < catalogPeriod ||
            (abilities != 0 ? selection.Option >= abilities : selection.Option != byte.MaxValue))
        {
            return false;
        }

        (uint[] period, byte[]? selectedSockets) = periods[catalogPeriod - 1];
        if (period[0] > 365 || period[1] > int.MaxValue || period[2] != 0 || period[3] > int.MaxValue || period[4] > 5)
            return false;

        result.Gold = period[1];
        result.Medal = period[2];
        result.Cera = period[3];
        result.ExpiresAt = period[0] == 0 ? 0L : now + (long)period[0] * 86400L;
        result.Option = abilities != 0 ? selection.Option : (ushort)0;
        result.Sockets = selectedSockets;
        return true;
    }
}

/// <summary>
/// 装扮徽章孔位、打孔器与装扮分解徽章规则（对应 avatar_socket.h，完整保留 [avatar emblem] 与 [avatar jewel] 双标签兼容）。
/// </summary>
public static class AvatarSocketRules
{
    private static readonly string[] SocketNames =
        ["`[A socket]`", "`[B socket]`", "`[C socket]`", "`[D socket]`", "`[S socket]`"];

    private static readonly string[] JobTags =
        ["[swordman]", "[fighter]", "[gunner]", "[mage]", "[priest]", "[at gunner]", "[thief]"];

    public static ushort AvatarSocketType(string token)
    {
        for (int i = 0; i < SocketNames.Length; i++)
        {
            if (token == SocketNames[i])
                return (ushort)(1u << i);
        }
        return 0;
    }

    public static bool ReadAvatarSocketPlan(string text, out byte[] sockets)
    {
        var buf = new byte[30];
        int count = 0;
        var tokens = PvfScriptHelpers.ItemScriptTokens(text);

        bool AddSocket(string token)
        {
            ushort type = AvatarSocketType(token);
            if (type == 0 || count >= 5)
                return false;
            buf[6 * count++] = (byte)type;
            return true;
        }

        for (int i = 0; i < tokens.Count; i++)
        {
            if (tokens[i] == "[avatar socket]")
            {
                for (++i; i < tokens.Count && tokens[i] != "[/avatar socket]"; i++)
                {
                    if (!AddSocket(tokens[i]))
                    {
                        sockets = new byte[30];
                        return false;
                    }
                }
            }
        }

        for (int i = 0; i < tokens.Count; i++)
        {
            if (tokens[i] != "[avatar type select]")
                continue;

            for (++i; i < tokens.Count && tokens[i] != "[/avatar type select]";)
            {
                if (tokens.Count - i < 5)
                {
                    sockets = new byte[30];
                    return false;
                }
                Span<uint> values = stackalloc uint[5];
                for (int j = 0; j < 5; j++)
                {
                    if (!PvfScriptHelpers.CommerceNumber(tokens[i + j], out values[j]))
                    {
                        sockets = new byte[30];
                        return false;
                    }
                }
                i += 5;
                if (values[4] > 5 || tokens.Count - i < (int)values[4])
                {
                    sockets = new byte[30];
                    return false;
                }
                if (values[4] != 0)
                {
                    for (int j = 0; j < (int)values[4]; j++)
                    {
                        if (!AddSocket(tokens[i + j]))
                        {
                            sockets = new byte[30];
                            return false;
                        }
                    }
                    sockets = buf;
                    return true;
                }
            }
        }

        sockets = buf;
        return count > 0;
    }

    public static bool ReadAvatarDrillAction(string text, out uint mode)
    {
        mode = 0;
        var tokens = PvfScriptHelpers.ItemScriptTokens(text);
        for (int i = 0; i + 2 < tokens.Count; i++)
        {
            if (tokens[i] == "[action type]" && tokens[i + 1] == "`[add avatar socket]`")
                return PvfScriptHelpers.CommerceNumber(tokens[i + 2], out mode) && mode <= 2;
        }
        return false;
    }

    /// <summary>
    /// 读取徽章可镶嵌孔位掩码，同时兼容 [avatar emblem target type] 与早期 [avatar jewel target type] 双标签。
    /// </summary>
    public static ushort ReadAvatarEmblemTargets(string text)
    {
        var tokens = PvfScriptHelpers.ItemScriptTokens(text);
        ushort mask = 0;
        string closing = string.Empty;

        foreach (string token in tokens)
        {
            if (closing.Length == 0)
            {
                if (token == "[avatar emblem target type]")
                    closing = "[/avatar emblem target type]";
                else if (token == "[avatar jewel target type]")
                    closing = "[/avatar jewel target type]";
                continue;
            }
            if (token == closing)
                return mask;

            ushort type = AvatarSocketType(token);
            if (type == 0)
                return 0;
            mask |= type;
        }
        return 0;
    }

    public static uint AvatarDisjointBooster(
        string script,
        uint grade,
        byte part,
        byte job,
        ReadOnlySpan<byte> sockets,
        uint roll)
    {
        if (grade is < 1 or > 3 || part > 8 || job > 6 || sockets.Length < 30)
            return 0;

        var colors = new List<uint>(5);
        for (int i = 0; i < 5; i++)
        {
            for (uint c = 0; c < 5; c++)
            {
                if (sockets[i * 6] == (1u << (int)c) && sockets[i * 6 + 1] == 0)
                    colors.Add(c);
            }
        }

        var tokens = PvfScriptHelpers.ItemScriptTokens(script);
        bool colored = part != 8 && colors.Count > 0;
        string section = colored ? "[avatar disjoint info]" : "[avatar disjoint for parts info]";

        int at = tokens.IndexOf(section);
        if (at < 0)
            return 0;
        if (colored)
            at = tokens.IndexOf(JobTags[job], at);
        if (at < 0)
            return 0;

        uint subOffset = colored ? colors[(int)(roll % (uint)colors.Count)] : part;
        int offset = (int)((grade - 1) * (colored ? 5u : 9u) + subOffset);
        if (tokens.Count - at <= offset + 1)
            return 0;

        return PvfScriptHelpers.CommerceNumber(tokens[at + offset + 1], out uint result) ? result : 0u;
    }
}
