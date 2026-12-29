namespace Citris60.Server;

/// <summary>
/// 点券商城赠送礼物邮件投递载荷。
/// </summary>
public sealed class CashGiftTrade
{
    public string Recipient { get; set; } = string.Empty;
    public string RequestKey { get; set; } = string.Empty;
    public List<CharacterItem> Items { get; set; } = [];
}

/// <summary>
/// AccountTrade 分部类扩展：契约购买、礼包契约直充、商城送礼、拍卖行托管、邮件发信与副职业事务字段（对应 character_store.h AccountTrade）。
/// </summary>
public sealed partial class AccountTrade
{
    public PremiumPurchase Premium { get; set; }
    public List<PremiumPurchase> RewardPremiums { get; set; } = [];
    public CashGiftTrade? CashGift { get; set; }
    public AuctionTrade? Auction { get; set; }
    public PlayerMailTrade? Mail { get; set; }
    public ExpertTrade? Expert { get; set; }
}
