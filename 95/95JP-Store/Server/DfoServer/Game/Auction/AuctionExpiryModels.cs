using System.Collections.Immutable;

namespace DfoServer.Game.Auction;

/// <summary>
/// 每笔到期挂牌选择一种退回途径。普通物品和金币寄售使用托管邮件，钱包材料直退余额及实收保证金。
/// <see cref="Delivered"/> = false 表示这一行**没有被结算**（条件更新影响 0 行：已被下架/成交或并发结算），
/// 此时状态与邮件都不动 —— 绝不重复退钱、也绝不把同一件道具退两次。
/// </summary>
internal sealed record AuctionExpiryRow(int ListingId, int ItemTemplateId, AuctionCustodyMail? Mail)
{
    public DfoServer.Game.Currency.CurrencyKind? WalletRefund { get; init; }
    public bool Delivered { get; init; }
    // 提交前复验全部来源内容，旧数量或旧来源不得退款。
    public AuctionListing? Source { get; init; }

    /// <summary>结算结果说明（投递成功的记 `mail_id=`，被跳过的记原因）。</summary>
    public string? Note { get; init; }
}

/// <summary>
/// 到期结算的**只读规划**：要结算哪几行、每行采用何种退回途径。
///
/// <see cref="Skipped"/> 记「看见了但没能结算」的行（模板解析失败、邮件文本超限等）：
/// 这些行留在 `state=0`，下一次访问重试 —— 与取消上架同一条规则
/// （解不出模板就不能流转状态，否则道具真的没了）。
/// </summary>
internal sealed record AuctionExpiryPlan(
    long SellerCharacterId,
    ImmutableArray<AuctionExpiryRow> Rows,
    ImmutableArray<string> Skipped,
    long SettledAtUnix)
{
    /// <summary>没有到期行（或没有选中角色）：什么都不做。</summary>
    public static readonly AuctionExpiryPlan None = new(0, [], [], 0);

    public bool IsEmpty => Rows.IsDefaultOrEmpty;
}

/// <summary>到期结算的提交结果：逐行说明投递了什么、哪几行被跳过。</summary>
internal sealed record AuctionExpiryResult(ImmutableArray<AuctionExpiryRow> Rows, ImmutableArray<string> Skipped)
{
    public DfoServer.Game.Characters.Character? UpdatedSeller { get; init; }
    public DfoServer.Game.Inventory.Models.InventoryResult? Refresh { get; init; }
    public static readonly AuctionExpiryResult None = new([], []);

    /// <summary>本次真正结算（已退回钱包或已投递邮件）的行数。</summary>
    public int SettledCount => Rows.IsDefaultOrEmpty ? 0 : Rows.Count(row => row.Delivered);
}
