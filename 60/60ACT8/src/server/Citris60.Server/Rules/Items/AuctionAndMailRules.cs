namespace Citris60.Server;

/// <summary>
/// 拍卖行物品分类表解析与树形分类匹配规则（对应 auction_catalog.h，保留 Citris 12 列与扩展 13 列兼容）。
/// </summary>
public static class AuctionCatalogRules
{
    private static readonly Dictionary<ushort, ushort> CategoryRanges = new()
    {
        { 0, 56 }, { 1, 7 }, { 11, 17 }, { 21, 27 }, { 31, 37 }, { 41, 47 }, { 51, 55 },
        { 61, 108 }, { 62, 68 }, { 71, 77 }, { 81, 87 }, { 91, 97 }, { 101, 107 }, { 111, 116 }, { 121, 130 }, { 131, 137 },
        { 140, 238 }, { 141, 151 }, { 156, 166 }, { 171, 181 }, { 186, 196 }, { 201, 211 }, { 216, 226 }, { 227, 237 },
        { 250, 348 }, { 251, 261 }, { 266, 276 }, { 281, 291 }, { 296, 306 }, { 311, 321 }, { 326, 336 }, { 337, 347 },
        { 350, 448 }, { 351, 361 }, { 366, 376 }, { 381, 391 }, { 396, 406 }, { 411, 421 }, { 426, 436 }, { 437, 447 },
        { 450, 548 }, { 451, 461 }, { 466, 476 }, { 481, 491 }, { 496, 506 }, { 511, 521 }, { 526, 536 }, { 537, 547 },
        { 550, 648 }, { 551, 561 }, { 566, 576 }, { 581, 591 }, { 596, 606 }, { 611, 621 }, { 626, 636 }, { 637, 647 },
        { 750, 848 }, { 751, 761 }, { 766, 776 }, { 781, 791 }, { 796, 806 }, { 811, 821 }, { 826, 836 }, { 837, 847 },
        { 1000, 1006 }, { 10000, 10001 },
    };

    /// <summary>
    /// 解析 etc/iteminfo.dat 拍卖分类映射（支持 Citris 12 列与扩展 13 列格式）。
    /// </summary>
    public static bool ReadAuctionCategories(string text, out Dictionary<uint, ushort> result, int width = 13)
    {
        result = [];
        if (width != 12 && width != 13)
            return false;

        var tokens = PvfScriptHelpers.ItemScriptTokens(text);
        if (tokens.Count == 0 || (tokens.Count % width) != 0)
            return false;

        var rows = new Dictionary<uint, ushort>(tokens.Count / width);
        for (int i = 0; i < tokens.Count; i += width)
        {
            if (!ItemScriptSectionHelpers.StrictUInt64(tokens[i], out ulong id) ||
                id == 0 ||
                id > uint.MaxValue ||
                !ItemScriptSectionHelpers.StrictUInt64(tokens[i + width - 1], out ulong category) ||
                category > ushort.MaxValue)
            {
                return false;
            }
            rows[(uint)id] = (ushort)category;
        }

        result = rows;
        return true;
    }

    public static bool AuctionCategoryMatches(ushort requested, ushort actual)
    {
        if (requested == ushort.MaxValue || requested == 10002)
            return true;
        return CategoryRanges.TryGetValue(requested, out ushort upperBound)
            ? actual > requested && actual < upperBound
            : requested == actual;
    }
}

/// <summary>
/// 拍卖行上架登记请求（对应 auction_rules.h AuctionRegistration）。
/// </summary>
public struct AuctionRegistration
{
    public byte Space;
    public byte Slot;
    public uint Item;
    public uint Count;
    public uint Bid;
    public uint Buyout;
}

/// <summary>
/// 拍卖行上架请求解析与报价上限校验（对应 auction_rules.h）。
/// </summary>
public static class AuctionRules
{
    public const uint MaxAuctionPriceExclusive = 300_000_000u;

    public static bool ReadAuctionRegistration(ReadOnlySpan<byte> body, out AuctionRegistration result)
    {
        result = default;
        if ((body.Length != 18 && body.Length != 32) || !ItemScriptSectionHelpers.AllZero(body[18..]))
            return false;

        var parsed = new AuctionRegistration
        {
            Space = body[0],
            Slot = body[1],
            Item = BinaryHelpers.RdU32(body.Slice(2, 4)),
            Count = BinaryHelpers.RdU32(body.Slice(6, 4)),
            Bid = BinaryHelpers.RdU32(body.Slice(10, 4)),
            Buyout = BinaryHelpers.RdU32(body.Slice(14, 4)),
        };

        if (parsed.Item == 0 ||
            parsed.Count == 0 ||
            parsed.Count > int.MaxValue ||
            parsed.Bid == 0 ||
            parsed.Buyout == 0 ||
            parsed.Bid >= MaxAuctionPriceExclusive ||
            parsed.Buyout >= MaxAuctionPriceExclusive ||
            parsed.Bid > parsed.Buyout)
        {
            return false;
        }

        result = parsed;
        return true;
    }
}

/// <summary>
/// 拍卖行托管挂单行（对应 auction_state.h AuctionEscrow 及 data/auction_store.cpp）。
/// </summary>
public sealed class AuctionEscrow
{
    public long Id { get; set; }
    public long Seller { get; set; }
    public long CreatedAt { get; set; }
    public long Deadline { get; set; }
    public long Bidder { get; set; }
    public long Revision { get; set; }
    public CharacterItem Item { get; set; } = new();
    public uint Bid { get; set; }
    public uint Buyout { get; set; }
    public uint HighestBid { get; set; }
    public uint FeePercent { get; set; } = 5;
    /// <summary>s255：该笔挂单上架时实际收取的押金（金币；系统默认 10,000，可由活动 57 覆盖）；撤单/未成交/到期/成交都按此值处理。</summary>
    public uint DepositGold { get; set; } = 10_000;
    public string SellerName { get; set; } = string.Empty;
    public string BidderName { get; set; } = string.Empty;
    public bool Closed { get; set; }

    public AuctionEscrow Clone()
    {
        var copy = (AuctionEscrow)MemberwiseClone();
        copy.Item = Item.Clone();
        return copy;
    }
}

/// <summary>
/// 拍卖行上架/撤单事务请求与状态结果（对应 auction_state.h AuctionTrade）。
/// </summary>
public sealed class AuctionTrade
{
    public AuctionEscrow Listing { get; set; } = new();
    public bool Cancel { get; set; }
    public bool ListingLimitReached { get; set; }
    /// <summary>s255：活动 57 覆盖的手续费率（0..100）；-1 = 系统默认（普通 5% / 有拍卖行优惠券 3%）。</summary>
    public int FeePercentOverride { get; set; } = -1;
}

/// <summary>
/// 玩家发信邮资与金币事务载体（对应 mail_state.h PlayerMailTrade）。
/// </summary>
public sealed class PlayerMailTrade
{
    public string Recipient { get; set; } = string.Empty;
    public string Body { get; set; } = string.Empty;
    public string RequestKey { get; set; } = string.Empty;
    public uint Gold { get; set; }
    public uint Postage { get; set; }
}

/// <summary>
/// 角色邮箱信件及附件记录（对应 mail_state.h MailAttachment 及 data/mail_store.cpp）。
/// </summary>
public sealed class MailAttachment
{
    public long Id { get; set; }
    public long AuctionId { get; set; }
    public long CreatedAt { get; set; }
    public long MailGroup { get; set; }
    public CharacterItem Item { get; set; } = new();
    public uint Gold { get; set; }
    /// <summary>s201：邮件携带的点券数额（活动 13 点券狂欢活动 = GM 邮件发点券；领取时按此值直接充入账号点券，不走背包道具）。</summary>
    public uint Cera { get; set; }
    public string Sender { get; set; } = string.Empty;
    public string Subject { get; set; } = string.Empty;
    public string Body { get; set; } = string.Empty;
    public bool Claimed { get; set; }
    public bool Read { get; set; }
    public bool Kept { get; set; }

    public MailAttachment Clone()
    {
        var copy = (MailAttachment)MemberwiseClone();
        copy.Item = Item.Clone();
        return copy;
    }
}
