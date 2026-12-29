namespace Citris60.Server;

/// <summary>
/// 点券商城商品目录行（对应 cash_shop.h CashGoods）。
/// </summary>
public sealed class CashGoods
{
    public uint Id { get; set; }
    public uint Category { get; set; }
    public uint Item { get; set; }
    public uint Count { get; set; }
    public uint Gold { get; set; }
    public uint Medal { get; set; }
    public uint Cera { get; set; }
    public uint Sticker { get; set; }
    public uint LimitGroup { get; set; }
    public byte Period { get; set; }
    public bool GiftDisallowed { get; set; }
    public bool GiftOnly { get; set; }
}

/// <summary>
/// 点券礼包自选分组条目（对应 cash_shop.h CashPackageChoice）。
/// </summary>
public struct CashPackageChoice
{
    public uint Package;
    public ushort Group;
    public ushort Index;

    public CashPackageChoice(uint package = 0, ushort group = 0, ushort index = 0)
    {
        Package = package;
        Group = group;
        Index = index;
    }
}

/// <summary>
/// 单笔点券商城选购请求（对应 cash_shop.h CashSelection）。
/// </summary>
public sealed class CashSelection
{
    public uint Goods { get; set; }
    public byte Option { get; set; }
    public byte Period { get; set; }
    public byte Payment { get; set; }
    public List<(uint Item, byte Option)> ItemOptions { get; set; } = [];
    public List<CashPackageChoice> PackageChoices { get; set; } = [];

    public CashSelection Clone()
    {
        return new CashSelection
        {
            Goods = Goods,
            Option = Option,
            Period = Period,
            Payment = Payment,
            ItemOptions = [.. ItemOptions],
            PackageChoices = [.. PackageChoices],
        };
    }
}

/// <summary>
/// 点券商城目录解析、购买请求解析与回包构建（对应 cash_shop.h）。
/// </summary>
public static class CashShopRules
{
    public static bool IsCashShopPurchaseState(bool dead, bool loading) => !dead && !loading;

    public static bool IsCashNonAvatarSelection(byte option, byte period) =>
        option == byte.MaxValue && (period == 0 || period == byte.MaxValue);

    public static Dictionary<uint, CashGoods> ReadCashGoods(string text)
    {
        var result = new Dictionary<uint, CashGoods>();
        var giftDisallowed = new HashSet<uint>();
        var giftOnly = new HashSet<uint>();
        var tokens = PvfScriptHelpers.ItemScriptTokens(text);

        for (int i = 0; i < tokens.Count; i++)
        {
            string section = tokens[i];
            if (section is "[gift disallowance]" or "[gift only]")
            {
                string flagEndTag = "[/" + section[1..];
                HashSet<uint> targetSet = section == "[gift disallowance]" ? giftDisallowed : giftOnly;
                for (++i; i < tokens.Count && tokens[i] != flagEndTag; i++)
                {
                    if (PvfScriptHelpers.CommerceNumber(tokens[i], out uint flaggedId) && flaggedId != 0)
                        targetSet.Add(flaggedId);
                }
                if (i == tokens.Count)
                    return [];
                continue;
            }

            bool avatar = section == "[avatar]";
            bool package = section == "[package]";
            if (!avatar &&
                !package &&
                section != "[coin]" &&
                section != "[item]" &&
                section != "[premium]" &&
                section != "[creature]")
            {
                continue;
            }

            string endTag = "[/" + section[1..];
            int endIdx = tokens.IndexOf(endTag, i + 1);
            if (endIdx < 0)
                return [];

            int sectionTokens = endIdx - (i + 1);
            int width = avatar ? 6 : package ? 11 : 9;
            if (package &&
                (sectionTokens % 10) == 0 &&
                (sectionTokens < 16 || tokens[i + 1 + 15].StartsWith('`')))
            {
                width = 10;
            }

            for (++i; i < endIdx; i += width)
            {
                if (endIdx - i < width)
                    return [];

                // Citris 60 newcashshop.etc 中未上架装扮（如天空套）使用 goodsId = -1 占位，直接跳过。
                if (tokens[i] == "-1")
                    continue;

                var row = new CashGoods
                {
                    Category = avatar ? 0u
                             : section == "[coin]" ? 1u
                             : section == "[premium]" ? 5u
                             : package ? 4u
                             : section == "[creature]" ? 3u
                             : 2u,
                };

                Span<uint> values = stackalloc uint[11];
                bool valid = true;
                for (int j = 0; j < width; j++)
                {
                    if ((package && j is 5 or 8 or 9) ||
                        (!package && !avatar && j == 6) ||
                        (avatar && j == 5))
                    {
                        continue;
                    }
                    valid = PvfScriptHelpers.CommerceNumber(tokens[i + j], out values[j]) && valid;
                }

                if (!valid || values[0] == 0 || values[1] == 0)
                    return [];

                row.Id = values[0];
                row.Item = values[1];
                if (avatar)
                {
                    if (values[2] > byte.MaxValue)
                        return [];
                    row.Period = (byte)values[2];
                    row.Count = 1;
                    row.Sticker = values[3];
                    row.LimitGroup = values[4];
                }
                else if (package)
                {
                    row.Count = 1;
                    row.Gold = values[2];
                    row.Medal = values[3];
                    row.Cera = values[4];
                    row.Sticker = values[6];
                    row.LimitGroup = values[7];
                }
                else
                {
                    row.Count = values[2];
                    row.Gold = values[3];
                    row.Medal = values[4];
                    row.Cera = values[5];
                    row.Sticker = values[7];
                    row.LimitGroup = values[8];
                }

                if (row.Count == 0 ||
                    row.Count > int.MaxValue ||
                    row.Cera > int.MaxValue ||
                    row.Gold > int.MaxValue)
                {
                    return [];
                }

                // 防御性兜底：runtime/Script.pvf 已直接移除无定价且无对应契约定义的失效商品（如 goodsId=100022 阿拉德大陆商贸许可证），
                // 若后续底包仍混入零价契约行则直接跳过；80001521 与 80001558 亦已在 PVF 直接拆分，不再做代码硬编码重映射。
                if (row.Category == 5 && row.Cera == 0 && row.Gold == 0 && row.Medal == 0)
                    continue;

                // Citris 60 newcashshop.etc 的 [package] 若仍存在其他重复商品号，按原版行为保留先出现条目，不清空整个商城目录。
                result.TryAdd(row.Id, row);
            }

            if (i != endIdx)
                return [];
        }

        foreach (CashGoods item in result.Values)
        {
            item.GiftDisallowed = giftDisallowed.Contains(item.Id);
            item.GiftOnly = giftOnly.Contains(item.Id);
        }

        return result;
    }

    public static bool ReadSingleCashPurchase(ReadOnlySpan<byte> body, out CashSelection result)
    {
        result = new CashSelection();
        if ((body.Length != 9 && body.Length != 16) ||
            body[0] != 0 ||
            body[1] != 1 ||
            body[2] > 1 ||
            !ItemScriptSectionHelpers.AllZero(body[9..]))
        {
            return false;
        }

        result.Option = body[3];
        result.Period = body[4];
        result.Goods = BinaryHelpers.RdU32(body.Slice(5, 4));
        result.Payment = body[2];
        return result.Goods != 0;
    }

    public static bool ReadCashPurchases(ReadOnlySpan<byte> body, out List<CashSelection> result)
    {
        result = [];
        if (ReadSingleCashPurchase(body, out CashSelection single))
        {
            result.Add(single);
            return true;
        }

        if (body.Length < 2 || body[0] != 0 || body[1] == 0 || body[1] > 36)
            return false;

        int count = body[1];
        int used = 2;
        var selections = new List<CashSelection>(count);

        for (int i = 0; i < count; i++)
        {
            if (body.Length - used < 8)
                return false;

            var row = body.Slice(used, 8);
            uint goods = BinaryHelpers.RdU32(row.Slice(3, 4));
            if (row[0] > 1 || goods == 0 || row[7] > 35)
                return false;

            var selection = new CashSelection
            {
                Goods = goods,
                Option = row[1],
                Period = row[2],
                Payment = row[0],
            };
            int itemOptionCount = row[7];
            used += 8;

            for (int j = 0; j < itemOptionCount; j++)
            {
                if (body.Length - used < 5)
                    return false;
                uint item = BinaryHelpers.RdU32(body.Slice(used, 4));
                if (item == 0 || selection.ItemOptions.Exists(x => x.Item == item))
                    return false;
                selection.ItemOptions.Add((item, body[used + 4]));
                used += 5;
            }

            if (used == body.Length || body[used] > 35)
                return false;

            int choices = body[used++];
            for (int j = 0; j < choices; j++)
            {
                if (body.Length - used < 8)
                    return false;
                var choice = new CashPackageChoice(
                    BinaryHelpers.RdU32(body.Slice(used, 4)),
                    BinaryHelpers.RdU16(body.Slice(used + 4, 2)),
                    BinaryHelpers.RdU16(body.Slice(used + 6, 2)));

                if (choice.Package == 0 ||
                    selection.PackageChoices.Exists(x => x.Package == choice.Package && x.Group == choice.Group))
                {
                    return false;
                }
                selection.PackageChoices.Add(choice);
                used += 8;
            }

            selections.Add(selection);
        }

        int paddedLength = (used + 15) & ~15;
        if ((body.Length != used && body.Length != paddedLength) ||
            !ItemScriptSectionHelpers.AllZero(body[used..]))
        {
            return false;
        }

        result = selections;
        return true;
    }

    /// <summary>
    /// 60ACT8 国服客户端（2010-07 脱壳 DNF.exe）CMD 67 直购/购物车请求解析。
    /// 实测 5 次真实购买（goods=100063 金库升级 / 100000 复活币 / 100017 黄金蜜蜡 / 105004 宠物饲料）均为同一布局，
    /// 与 Citris2009 相同：**每行商品不含 payment 字节**（payment 固定按 0 处理）。
    ///   [0]=0(直购) [1]=count(1..36)
    ///   每行：[option:u8][period:u8][goods:u32][itemOptionCount:u8]
    ///         + itemOptionCount*(item:u32 + option:u8)
    ///         + packageChoiceCount:u8 + packageChoiceCount*(package:u32 + group:u16 + index:u16)
    /// 整包按 16 字节 AES 块补零：单件 16B = 00 01 FF 00 &lt;goods u32&gt; 00 00 00 00 00 00 00。
    /// </summary>
    public static bool ReadAct8CashPurchases(ReadOnlySpan<byte> body, out List<CashSelection> result)
    {
        result = [];
        if (body.Length < 3 || body[0] != 0)
            return false;
        return ReadAct8CashRows(body, 1, out result);
    }

    /// <summary>
    /// 60ACT8 客户端 CMD 67 赠送请求：[mode=1:u8][nameLen:u32][recipient][count:u8]{无 payment 行}*count。
    /// </summary>
    public static bool ReadAct8CashGiftPurchases(
        ReadOnlySpan<byte> body,
        out string recipientRawName,
        out List<CashSelection> result)
    {
        recipientRawName = string.Empty;
        result = [];

        if (body.Length < 7 || body[0] != 1)
            return false;

        uint nameLength = BinaryHelpers.RdU32(body.Slice(1, 4));
        if (nameLength == 0 || nameLength > 30 || body.Length < 5 + (int)nameLength + 1)
            return false;

        ReadOnlySpan<byte> nameSpan = body.Slice(5, (int)nameLength);
        if (nameSpan.IndexOf((byte)0) >= 0)
            return false;

        if (!ReadAct8CashRows(body, 5 + (int)nameLength, out List<CashSelection> selections))
            return false;

        recipientRawName = System.Text.Encoding.Latin1.GetString(nameSpan);
        result = selections;
        return true;
    }

    private static bool ReadAct8CashRows(ReadOnlySpan<byte> body, int used, out List<CashSelection> result)
    {
        result = [];
        if (used >= body.Length)
            return false;

        int count = body[used++];
        if (count == 0 || count > 36)
            return false;

        var selections = new List<CashSelection>(count);
        for (int i = 0; i < count; i++)
        {
            // 每行头 7 字节：[option:u8][period:u8][goods:u32][itemOptionCount:u8]
            if (body.Length - used < 7)
                return false;

            byte option = body[used];
            byte period = body[used + 1];
            uint goods = BinaryHelpers.RdU32(body.Slice(used + 2, 4));
            int itemOptionCount = body[used + 6];
            if (goods == 0 || itemOptionCount > 35)
                return false;

            var selection = new CashSelection
            {
                Goods = goods,
                Option = option,
                Period = period,
                Payment = 0,
            };
            used += 7;

            for (int j = 0; j < itemOptionCount; j++)
            {
                if (body.Length - used < 5)
                    return false;
                uint item = BinaryHelpers.RdU32(body.Slice(used, 4));
                if (item == 0 || selection.ItemOptions.Exists(x => x.Item == item))
                    return false;
                selection.ItemOptions.Add((item, body[used + 4]));
                used += 5;
            }

            if (used >= body.Length || body[used] > 35)
                return false;

            int choices = body[used++];
            for (int j = 0; j < choices; j++)
            {
                if (body.Length - used < 8)
                    return false;
                var choice = new CashPackageChoice(
                    BinaryHelpers.RdU32(body.Slice(used, 4)),
                    BinaryHelpers.RdU16(body.Slice(used + 4, 2)),
                    BinaryHelpers.RdU16(body.Slice(used + 6, 2)));

                if (choice.Package == 0 ||
                    selection.PackageChoices.Exists(x => x.Package == choice.Package && x.Group == choice.Group))
                {
                    return false;
                }
                selection.PackageChoices.Add(choice);
                used += 8;
            }

            selections.Add(selection);
        }

        int paddedLength = (used + 15) & ~15;
        if ((body.Length != used && body.Length != paddedLength) ||
            !ItemScriptSectionHelpers.AllZero(body[used..]))
        {
            return false;
        }

        result = selections;
        return true;
    }

    public static bool ReadCashGiftPurchases(
        ReadOnlySpan<byte> body,
        out string recipientRawName,
        out List<CashSelection> result)
    {
        recipientRawName = string.Empty;
        result = [];

        if (body.Length < 7 || body[0] != 1)
            return false;

        uint nameLength = BinaryHelpers.RdU32(body.Slice(1, 4));
        if (nameLength == 0 || nameLength > 30 || body.Length < 5 + (int)nameLength + 1)
            return false;

        ReadOnlySpan<byte> nameSpan = body.Slice(5, (int)nameLength);
        if (nameSpan.IndexOf((byte)0) >= 0)
            return false;

        int used = 5 + (int)nameLength;
        int count = body[used++];
        if (count == 0 || count > 36)
            return false;

        var selections = new List<CashSelection>(count);
        for (int i = 0; i < count; i++)
        {
            if (body.Length - used < 8)
                return false;

            var row = body.Slice(used, 8);
            uint goods = BinaryHelpers.RdU32(row.Slice(3, 4));
            if (row[0] > 1 || goods == 0 || row[7] > 35)
                return false;

            var selection = new CashSelection
            {
                Goods = goods,
                Option = row[1],
                Period = row[2],
                Payment = row[0],
            };
            int itemOptionCount = row[7];
            used += 8;

            for (int j = 0; j < itemOptionCount; j++)
            {
                if (body.Length - used < 5)
                    return false;
                uint item = BinaryHelpers.RdU32(body.Slice(used, 4));
                if (item == 0 || selection.ItemOptions.Exists(x => x.Item == item))
                    return false;
                selection.ItemOptions.Add((item, body[used + 4]));
                used += 5;
            }

            if (used == body.Length || body[used] > 35)
                return false;

            int choices = body[used++];
            for (int j = 0; j < choices; j++)
            {
                if (body.Length - used < 8)
                    return false;
                var choice = new CashPackageChoice(
                    BinaryHelpers.RdU32(body.Slice(used, 4)),
                    BinaryHelpers.RdU16(body.Slice(used + 4, 2)),
                    BinaryHelpers.RdU16(body.Slice(used + 6, 2)));

                if (choice.Package == 0 ||
                    selection.PackageChoices.Exists(x => x.Package == choice.Package && x.Group == choice.Group))
                {
                    return false;
                }
                selection.PackageChoices.Add(choice);
                used += 8;
            }

            selections.Add(selection);
        }

        int paddedLength = (used + 15) & ~15;
        if ((body.Length != used && body.Length != paddedLength) ||
            !ItemScriptSectionHelpers.AllZero(body[used..]))
        {
            return false;
        }

        recipientRawName = System.Text.Encoding.Latin1.GetString(nameSpan);
        result = selections;
        return true;
    }

    public static byte[] CashPurchaseReply(
        bool success,
        byte error,
        uint category,
        uint goods,
        IReadOnlyList<(uint Item, uint Count)> rewards,
        uint ordinal = 1,
        uint total = 1,
        byte mode = 0)
    {
        var body = new ByteBuffer(32 + rewards.Count * 8);
        body.U8(success ? (byte)1 : (byte)0);
        if (!success)
            body.U8(error);
        body.U8(mode);
        body.U32(category);
        body.U32(goods);
        body.U32(ordinal);
        body.U32(total);
        body.U32(uint.MaxValue);
        if (success)
        {
            body.U16((ushort)rewards.Count);
            for (int i = 0; i < rewards.Count; i++)
            {
                body.U32(rewards[i].Item);
                body.U32(rewards[i].Count);
            }
        }
        return body.Raw();
    }
}

/// <summary>
/// 礼包或福袋单条奖励项（对应 package_rewards.h PackageReward）。
/// </summary>
public struct PackageReward
{
    public uint Item;
    public uint Count;
    public uint Days;
    /// <summary>装扮属性序号（[avatar]/[special avatar] 抽取行第 5 列）；NoOption 表示该条奖励不带指定属性。</summary>
    public uint Option;

    public const uint NoOption = uint.MaxValue;

    public PackageReward(uint item = 0, uint count = 0, uint days = 0)
    {
        Item = item;
        Count = count;
        Days = days;
        Option = NoOption;
    }
}

/// <summary>
/// 福袋/徽章盒随机抽取分组（对应 package_rewards.h BoosterGroup）。
/// </summary>
public sealed class BoosterGroup
{
    public uint Draws { get; set; }
    public uint Total { get; set; }
    /// <summary>是否为 [avatar]/[special avatar] 装扮分组（行内第 5 列是装扮属性序号）。</summary>
    public bool Avatar { get; set; }
    public List<(PackageReward Reward, uint Weight)> Choices { get; set; } = [];
}

/// <summary>
/// 礼包奖励列表、福袋随机抽取与全服播报判定规则（对应 package_rewards.h）。
/// </summary>
public static class PackageRewardRules
{
    public static bool ShouldAnnounceBooster(string script, uint source, uint reward)
    {
        var tokens = PvfScriptHelpers.ItemScriptTokens(script);
        bool common = false;
        bool specific = false;
        bool hasSpecific = false;

        for (int i = 0; i < tokens.Count; i++)
        {
            bool special = tokens[i] == "[uncommon items]";
            if (!special && tokens[i] != "[common items]")
                continue;

            uint box = 0;
            if (special && (++i == tokens.Count || !PvfScriptHelpers.CommerceNumber(tokens[i], out box)))
                return false;
            if (special && box == source)
                hasSpecific = true;

            while (i + 1 < tokens.Count)
            {
                if (!PvfScriptHelpers.CommerceNumber(tokens[i + 1], out uint item))
                    break;
                i++;
                if (item == reward)
                {
                    if (!special)
                        common = true;
                    else if (box == source)
                        specific = true;
                }
            }
        }
        return hasSpecific ? specific : common;
    }

    public static bool ReadPackageRewards(string text, out List<PackageReward> rewards)
    {
        rewards = [];
        var tokens = PvfScriptHelpers.ItemScriptTokens(text);

        for (int i = 0; i < tokens.Count; i++)
        {
            if (tokens[i] != "[package data]" && tokens[i] != "[package data include usable period]")
                continue;

            bool timed = tokens[i] == "[package data include usable period]";
            string endTag = "[/" + tokens[i][1..];
            int stride = timed ? 3 : 2;

            for (++i; i < tokens.Count && tokens[i] != endTag; i += stride)
            {
                var row = new PackageReward();
                if (tokens.Count - i < stride ||
                    !PvfScriptHelpers.CommerceNumber(tokens[i], out row.Item) ||
                    !PvfScriptHelpers.CommerceNumber(tokens[i + 1], out row.Count) ||
                    row.Item == 0 ||
                    row.Count == 0 ||
                    row.Count > int.MaxValue ||
                    (timed && (!PvfScriptHelpers.CommerceNumber(tokens[i + 2], out row.Days) || row.Days > 36500)) ||
                    rewards.Count >= 100)
                {
                    rewards.Clear();
                    return false;
                }
                rewards.Add(row);
            }

            if (i == tokens.Count)
            {
                rewards.Clear();
                return false;
            }
        }
        return rewards.Count > 0;
    }

    public static bool ReadBoosterGroups(string text, out List<BoosterGroup> groups)
    {
        groups = [];
        var tokens = PvfScriptHelpers.ItemScriptTokens(text);
        int at = tokens.IndexOf("[booster info]");
        if (at < 0)
            return false;
        int end = tokens.IndexOf("[/booster info]", at);
        if (end < 0)
            return false;

        uint totalDraws = 0;
        for (++at; at < end;)
        {
            string section = tokens[at++];
            if (section is not ("[stackable]" or "[cera]" or "[equipment]" or "[creature]" or "[etc]" or "[special creature]" or "[emblem]" or "[avatar]" or "[special avatar]"))
            {
                groups.Clear();
                return false;
            }

            // [avatar]/[special avatar]：每行 5 列（道具 / 权重 / 数量 / 保留列 / 装扮属性序号），
            // 与 [stackable] 等 3 列分组不同；见 stackable/cash/wildavatar_bear.stk（item 52 鬼剑士礼包）。
            bool avatarSection = section is "[avatar]" or "[special avatar]";

            var group = new BoosterGroup { Avatar = section is "[avatar]" or "[special avatar]" };
            if (at == end ||
                !PvfScriptHelpers.CommerceNumber(tokens[at++], out uint draws) ||
                draws == 0 ||
                draws > 100 - totalDraws)
            {
                groups.Clear();
                return false;
            }
            group.Draws = draws;
            totalDraws += draws;

            string closeTag = "[/" + section[1..];
            while (at < end && tokens[at] != closeTag)
            {
                var row = new PackageReward();
                if (end - at < 2 ||
                    !PvfScriptHelpers.CommerceNumber(tokens[at++], out row.Item) ||
                    !PvfScriptHelpers.CommerceNumber(tokens[at++], out uint weight) ||
                    row.Item == 0 ||
                    weight > uint.MaxValue - group.Total)
                {
                    groups.Clear();
                    return false;
                }

                // 兼容 Citris 60 PVF 部分礼盒（如 #100000000/#100000002/#100000003）紧邻闭合标签的末条奖励漏写数量，默认按 1 处理
                if (avatarSection)
                {
                    if (end - at < 3 ||
                        !PvfScriptHelpers.CommerceNumber(tokens[at++], out row.Count) ||
                        !PvfScriptHelpers.CommerceNumber(tokens[at++], out _) ||
                        !PvfScriptHelpers.CommerceNumber(tokens[at++], out uint option) ||
                        row.Count == 0 ||
                        row.Count > int.MaxValue ||
                        option > byte.MaxValue)
                    {
                        groups.Clear();
                        return false;
                    }
                    row.Option = option;
                }
                else if (at < end && tokens[at] == closeTag)
                {
                    row.Count = 1;
                }
                else if (at >= end ||
                         !PvfScriptHelpers.CommerceNumber(tokens[at++], out row.Count) ||
                         row.Count == 0 ||
                         row.Count > int.MaxValue)
                {
                    groups.Clear();
                    return false;
                }

                group.Total += weight;
                group.Choices.Add((row, weight));
            }

            if (at == end || group.Total == 0)
            {
                groups.Clear();
                return false;
            }
            at++;
            groups.Add(group);
        }

        return groups.Count > 0;
    }

    public static List<PackageReward> RollBoosterRewards(IReadOnlyList<BoosterGroup> groups, Random random)
    {
        var rewards = new List<PackageReward>();
        for (int g = 0; g < groups.Count; g++)
        {
            BoosterGroup group = groups[g];
            for (uint draw = 0; draw < group.Draws; draw++)
            {
                uint roll = (uint)random.NextInt64(0L, group.Total);
                for (int c = 0; c < group.Choices.Count; c++)
                {
                    var row = group.Choices[c];
                    if (roll < row.Weight)
                    {
                        rewards.Add(row.Reward);
                        break;
                    }
                    roll -= row.Weight;
                }
            }
        }
        return rewards;
    }
}

/// <summary>
/// 点券礼包嵌套展开、自选校验与装扮定选属性预分发规则（对应 cash_package_grant.h）。
/// </summary>
public static class CashPackageGrantRules
{
    public static bool AppendCashPackageGrant(
        PvfReader? pvf,
        IReadOnlyDictionary<uint, string> stackableList,
        IReadOnlyDictionary<uint, string> equipmentList,
        Func<uint, ItemDefinition> resolveItemDefinition,
        IReadOnlyDictionary<ushort, PremiumDefinition> premiumCatalog,
        uint item,
        uint count,
        uint days,
        long now,
        AccountTrade trade,
        List<QuestItemGrant> grants,
        List<(uint Item, uint Count)> display,
        HashSet<uint> ancestors,
        CashSelection? extras = null)
    {
        if (count == 0 || count > int.MaxValue || display.Count >= 100 || ancestors.Count >= 16)
            return false;

        SpecialRewardResult special = SpecialRewardGrantRules.AppendSpecialReward(premiumCatalog, item, count, days, trade);
        if (special == SpecialRewardResult.Invalid)
            return false;
        if (special == SpecialRewardResult.Applied)
        {
            display.Add((item, count));
            return true;
        }

        if (pvf is not null && stackableList.TryGetValue(item, out string? stackPath))
        {
            string script = pvf.ReadText("stackable/" + stackPath);
            var fields = ItemScriptSectionHelpers.ReadQuestFields(script);
            var type = ItemScriptSectionHelpers.QuestValues(fields, "[stackable type]");
            bool isCeraPackage = type.Count > 0 && type[0] == "`[cera package]`";
            bool isCeraBooster = type.Count > 0 && type[0] == "`[cera booster]`";

            // 装扮随机礼包（脚本含 [booster info] + [avatar]/[special avatar] 组）：
            //  - 60ACT8 商城 PVF 已把商城在售的这类礼包改为 [cera package] 并补 [package data include usable period]
            //    代表件表，客户端购买时会弹「装扮套装属性设置」窗口，CMD67 的 itemOptionCount 段按代表件 id 上送
            //    每件所选属性序号（extras.ItemOptions）。
            //  - 服务端按 [booster info] 权重随机抽变体，再按 [equipment type] 部位把玩家所选属性套到抽到的同部位
            //    变体上（同一部位多件/多次都套同一个选择）；没上送选项的（仍为 [cera booster] 的脚本）沿旧逻辑。
            if ((isCeraPackage || isCeraBooster) &&
                PackageRewardRules.ReadBoosterGroups(script, out List<BoosterGroup> avatarGroups) &&
                avatarGroups.Exists(g => g.Avatar))
            {
                if (days != 0)
                    return false;

                return AppendBoosterAvatarGrant(
                    pvf,
                    stackableList,
                    equipmentList,
                    resolveItemDefinition,
                    premiumCatalog,
                    item,
                    count,
                    now,
                    trade,
                    grants,
                    display,
                    ancestors,
                    extras,
                    avatarGroups);
            }

            if (isCeraPackage)
            {
                if (days != 0 || !ancestors.Add(item))
                    return false;

                if (!PackageRewardRules.ReadPackageRewards(script, out var nested))
                    return false;

                if (fields.TryGetValue("[package data selection]", out var choiceGroups))
                {
                    if (extras is null)
                        return false;

                    for (int group = 0; group < choiceGroups.Count; group++)
                    {
                        int selIdx = extras.PackageChoices.FindIndex(x => x.Package == item && x.Group == (ushort)group);
                        var values = choiceGroups[group];
                        if (selIdx < 0 || (values.Count % 2) != 0)
                            return false;

                        CashPackageChoice selected = extras.PackageChoices[selIdx];
                        if (selected.Index >= values.Count / 2)
                            return false;

                        var reward = new PackageReward();
                        if (!PvfScriptHelpers.CommerceNumber(values[2 * selected.Index], out reward.Item) ||
                            !PvfScriptHelpers.CommerceNumber(values[2 * selected.Index + 1], out reward.Count) ||
                            reward.Item == 0 ||
                            reward.Count == 0)
                        {
                            return false;
                        }
                        nested.Add(reward);
                        extras.PackageChoices.RemoveAt(selIdx);
                    }
                }

                foreach (PackageReward reward in nested)
                {
                    ulong amount = (ulong)reward.Count * count;
                    if (amount > int.MaxValue ||
                        !AppendCashPackageGrant(
                            pvf,
                            stackableList,
                            equipmentList,
                            resolveItemDefinition,
                            premiumCatalog,
                            reward.Item,
                            (uint)amount,
                            reward.Days,
                            now,
                            trade,
                            grants,
                            display,
                            ancestors,
                            extras))
                    {
                        return false;
                    }
                }

                ancestors.Remove(item);
                return true;
            }
        }

        int first = grants.Count;
        long expiresAt = days != 0 ? now + (long)days * 86400L : 0L;
        if (!ItemRewardGrantRules.AppendItemRewardGrants(pvf, stackableList, equipmentList, resolveItemDefinition, item, count, grants, expiresAt))
            return false;

        if (grants[first].Item.Space == 1)
        {
            if (pvf is null ||
                !equipmentList.TryGetValue(item, out string? equipPath) ||
                !AvatarShopRules.ReadAvatarAbilityCount(PvfScriptHelpers.ItemScriptTokens(pvf.ReadText("equipment/" + equipPath)), out int abilities))
            {
                return false;
            }

            byte option = byte.MaxValue;
            if (extras is not null)
            {
                int optIdx = extras.ItemOptions.FindIndex(x => x.Item == item);
                if (optIdx >= 0)
                {
                    option = extras.ItemOptions[optIdx].Option;
                    extras.ItemOptions.RemoveAt(optIdx);
                }
            }

            if (option != byte.MaxValue && (abilities == 0 || option >= abilities))
                return false;

            for (int i = first; i < grants.Count; i++)
            {
                grants[i].Item.Durability = abilities != 0
                    ? (option == byte.MaxValue ? (uint)Random.Shared.Next(abilities) : option)
                    : 0u;
            }
        }

        display.Add((item, count));
        return true;
    }

    /// <summary>
    /// 装扮随机礼包（[booster info] + [avatar]/[special avatar] 组）购买时的发放与属性套用：
    /// 按权重随机抽变体 → 按 [equipment type] 部位把玩家的「装扮套装属性设置」选择（extras.ItemOptions，
    /// 条目 id 是礼包脚本 [package data include usable period] 里列出的代表件）套到抽到的同部位变体上；
    /// 没上送时沿旧行为（行内第 5 列 option 序号，越界随机）。
    /// </summary>
    private static bool AppendBoosterAvatarGrant(
        PvfReader pvf,
        IReadOnlyDictionary<uint, string> stackableList,
        IReadOnlyDictionary<uint, string> equipmentList,
        Func<uint, ItemDefinition> resolveItemDefinition,
        IReadOnlyDictionary<ushort, PremiumDefinition> premiumCatalog,
        uint item,
        uint count,
        long now,
        AccountTrade trade,
        List<QuestItemGrant> grants,
        List<(uint Item, uint Count)> display,
        HashSet<uint> ancestors,
        CashSelection? extras,
        List<BoosterGroup> avatarGroups)
    {
        if (!ancestors.Add(item) || count > 20)
            return false;

        // 每个部位的代表件：booster 组按出现顺序，该部位的第一个候选件（与客户端窗口列出的行一致）。
        var slotReps = new Dictionary<string, uint>(StringComparer.Ordinal);
        var repItems = new HashSet<uint>();
        for (int g = 0; g < avatarGroups.Count; g++)
        {
            BoosterGroup group = avatarGroups[g];
            if (!group.Avatar)
                continue;
            for (int c = 0; c < group.Choices.Count; c++)
            {
                uint cand = group.Choices[c].Reward.Item;
                string? slot = AvatarEquipmentSlot(pvf, equipmentList, cand);
                if (slot is null || slotReps.ContainsKey(slot))
                    continue;
                slotReps[slot] = cand;
                repItems.Add(cand);
            }
        }

        for (uint box = 0; box < count; box++)
        {
            List<PackageReward> rolled = PackageRewardRules.RollBoosterRewards(avatarGroups, Random.Shared);
            for (int r = 0; r < rolled.Count; r++)
            {
                PackageReward reward = rolled[r];
                int grantStart = grants.Count;
                if (!AppendCashPackageGrant(
                        pvf,
                        stackableList,
                        equipmentList,
                        resolveItemDefinition,
                        premiumCatalog,
                        reward.Item,
                        reward.Count,
                        0,
                        now,
                        trade,
                        grants,
                        display,
                        ancestors,
                        null))
                {
                    return false;
                }

                string? slot = AvatarEquipmentSlot(pvf, equipmentList, reward.Item);
                if (slot is null)
                    continue; // 非装扮（称号/消耗品等）没有属性窗条目

                byte chosen = byte.MaxValue;
                if (extras is not null)
                {
                    int optIdx = slotReps.TryGetValue(slot, out uint rep)
                        ? extras.ItemOptions.FindIndex(x => x.Item == rep)
                        : -1;
                    if (optIdx < 0)
                        optIdx = extras.ItemOptions.FindIndex(x => x.Item == reward.Item);
                    if (optIdx >= 0)
                        chosen = extras.ItemOptions[optIdx].Option;
                }

                int abilities = 0;
                if (equipmentList.TryGetValue(reward.Item, out string? avatarPath))
                    AvatarShopRules.ReadAvatarAbilityCount(
                        PvfScriptHelpers.ItemScriptTokens(pvf.ReadText("equipment/" + avatarPath)),
                        out abilities);

                uint durability;
                if (abilities == 0)
                    durability = 0;
                else if (chosen != byte.MaxValue && chosen < abilities)
                    durability = chosen;
                else if (reward.Option != PackageReward.NoOption && reward.Option < abilities)
                    durability = reward.Option;
                else
                    durability = (uint)Random.Shared.Next(abilities);

                for (int gi = grantStart; gi < grants.Count; gi++)
                {
                    if (grants[gi].Item.Space != 1)
                        continue;
                    grants[gi].Item.Durability = durability;
                }
            }
        }

        // 窗口列出的代表件选项已全部套用：从 extras 中清掉（CashShopHandlers 以 Count==0 校验全部选项被消费）。
        if (extras is not null && extras.ItemOptions.Count > 0)
            extras.ItemOptions.RemoveAll(x => repItems.Contains(x.Item));

        ancestors.Remove(item);
        return true;
    }

    /// <summary>装扮装备的 [equipment type] 部位标识（如 `[hair avatar]`）；非装扮返回 null。</summary>
    private static string? AvatarEquipmentSlot(PvfReader pvf, IReadOnlyDictionary<uint, string> equipmentList, uint item)
    {
        if (!equipmentList.TryGetValue(item, out string? path))
            return null;
        List<string> tokens = PvfScriptHelpers.ItemScriptTokens(pvf.ReadText("equipment/" + path));
        for (int i = 0; i + 1 < tokens.Count; i++)
        {
            if (tokens[i] != "[equipment type]")
                continue;
            string t = tokens[i + 1];
            return t.Contains("avatar", StringComparison.OrdinalIgnoreCase) ? t : null;
        }
        return null;
    }

    public static bool AppendCashPackageGrant(
        GameServices services,
        uint item,
        uint count,
        uint days,
        long now,
        AccountTrade trade,
        List<QuestItemGrant> grants,
        List<(uint Item, uint Count)> display,
        HashSet<uint> ancestors,
        CashSelection? extras = null)
        => AppendCashPackageGrant(
            services.Pvf,
            services.StackableList,
            services.EquipmentList,
            services.ResolveItemDefinition,
            services.PremiumDefinitions(),
            item,
            count,
            days,
            now,
            trade,
            grants,
            display,
            ancestors,
            extras);
}
