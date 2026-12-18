using DfoServer.Game.Characters;
using DfoServer.Game.Currency;
using DfoServer.Game.Inventory.Models;
using DfoServer.Game.Inventory.Services;
using DfoServer.GameWorld.Items;

namespace DfoServer.Game.Auction;

internal static class AuctionWalletItems
{
    public static bool Matches(byte list, ushort slot, int itemId) =>
        list is 0 or 36 && slot is >= 354 and <= 365 && CurrencyWallet.MaterialSlots[slot - 354] == itemId;

    public static CurrencyKind? Kind(int itemId) => CurrencyWallet.RewardKind(itemId) switch
    {
        CurrencyKind kind when kind is >= CurrencyKind.BlackCube and <= CurrencyKind.EpicSoul => kind,
        _ => null
    };

    // 每次只允许一种材料和一笔金币发生变化。金额和数量使用带符号的宽类型检查边界。
    public static InventorySnapshot? Adjust(InventorySnapshot before, CurrencyKind kind, int quantity, long gold)
    {
        long balance = CurrencyWallet.Get(before, kind) + quantity;
        long coins = before.Gold + gold;
        if (balance is < 0 or > int.MaxValue || coins is < 0 or > int.MaxValue) return null;
        return CurrencyWallet.Set(before, kind, balance) with { Gold = (uint)coins };
    }

    public static bool Exact(Character actor, InventoryPlan plan, CurrencyKind kind, int quantity, long gold)
    {
        if (!ReferenceEquals(actor.Inventory, plan.Before) ||
            Adjust(plan.Before, kind, quantity, gold) is not { } expected) return false;
        return plan.After.AccountWallet.Same(expected.AccountWallet) &&
            (plan.After with { AccountWallet = expected.AccountWallet }) == expected;
    }
}

internal sealed partial class AuctionService
{
    AuctionRegisterDecision PlanRegisterWallet(Character seller, AuctionRegisterRequest request, long now, CurrencyKind kind)
    {
        if (!AuctionWalletItems.Matches(request.SourceList, request.SourceSlot, request.ItemTemplateId) ||
            !items.TryGet(request.ItemTemplateId, out var template))
            return AuctionRegisterDecision.Reject(AuctionRegisterError.ItemNotFound);
        if (template.Kind != ItemKind.Material || template.AccountMaterial is not null || template.IsPremiumService ||
            pieces.ByPiece.ContainsKey(template.Id))
            return AuctionRegisterDecision.Reject(AuctionRegisterError.ItemNotTradable);
        var before = seller.Inventory;
        if (request.ItemCount > CurrencyWallet.Get(before, kind) || request.ItemCount > template.StackLimit)
            return AuctionRegisterDecision.Reject(AuctionRegisterError.InvalidRequest);
        var core = InventoryRewardGrantService.Create(template, request.ItemCount, DateTimeOffset.FromUnixTimeSeconds(now));
        if (core.ExpireTime != 0 || TransferBlocked(core, template) is not null)
            return AuctionRegisterDecision.Reject(AuctionRegisterError.ItemNotTradable);
        int buyout = request.BuyoutPrice;
        int starting = request.StartingPrice < 0 ? buyout > 0 ? buyout : 1 : request.StartingPrice;
        if (starting > before.AuctionGoldLimit || buyout > before.AuctionGoldLimit ||
            buyout > 0 && (starting > buyout || (long)buyout * request.ItemCount + ListingDepositGold > int.MaxValue))
            return AuctionRegisterDecision.Reject(AuctionRegisterError.PriceOutOfRange);
        if (store.CountSellerListings(seller.Id, now) >= SellerListingCap)
            return AuctionRegisterDecision.Reject(AuctionRegisterError.ListingLimit);
        if (AuctionWalletItems.Adjust(before, kind, -request.ItemCount, -ListingDepositGold) is not { } after)
            return AuctionRegisterDecision.Reject(AuctionRegisterError.InsufficientGold);
        int hours = AuctionDurationResolution.Resolve(request.DurationHours).Applied;
        return AuctionRegisterDecision.Ok(new(new(InventoryListType.Main, (short)request.SourceSlot),
            request.SourceList, request.SourceSlot, template.Id, (byte)core.Kind, request.ItemCount, itemEntrySnapshot(core),
            starting, buyout, hours, now, checked(now + hours * 3600L),
            new InventoryPlan(before, after, "auction_register", new(seller)), null)
        { DepositGold = ListingDepositGold });
    }
}
