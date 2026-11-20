// Cash shop catalog (商城), S4 only. Step 1: list + buy + cera deduction.
// Step 2: purchase limits -- the 10 fashion items are limited to 1 per
// character (LimitPerCharacter = 1); the 6 starter equipment items are
// unlimited (0). The limit is a DESIGN choice: the S4 CSVs name the
// limit packet (noti 706 CASH_SHOP_PURCHASE_LIMIT_INFO) and the
// limit-buy command (cmd 252 BUY_CERASHOP_LIMIT_ITEM) but define no
// per-item limit values; 1-per-character for avatar pieces is the
// natural reading (you only ever need one of each avatar piece).
// Calibrate from the S4 PVF before any real-client shop test.
//
// The catalog is the server's own list. The real S4 client carries its
// shop catalog client-side (no shop-list packet exists in the S4 CSVs --
// the C2S side has only CERA / BUY / REFUND / PICKUP / CASH_INVENTORY
// / CHECK_SHOP_ENTRANCE commands and the S2C side only CERA /
// CASH_SHOP_PURCHASE_LIMIT_INFO / CASH_INVENTORY / CERASHOP_BONUS_ITEM
// notifications), so the list reply on opcode 876 (see
// CashShopPackets.ShopList) is a DESIGNED shape, not a captured one:
// it exists so the server's catalog is fetchable and verifiable.
//
// Items: the 10 HF-proven avatar (fashion) ids -- the 云栖 set, job 11,
// verified rendering on the real client in the 37.8 captures -- plus
// the 6 starter equipment ids the rewrite already grants at character
// creation. Prices are PLACEHOLDERS (1500 cera fashion / 100 cera
// equipment): no PVF price data exists on this VM yet; calibrate from
// the S4 PVF before any real-client shop test and update the numbers
// here, not in the handlers.

namespace DnfServer.Game.Shop;

public enum CashShopItemKind : byte
{
    Fashion = 0,    // avatar /时装 (slots 0-9)
    Equipment = 1,  // worn equipment (slots 12-25)
}

// LimitPerCharacter: 0 = unlimited; N = at most N bought by one
// character (enforced in the buy flow, recorded in cash_purchases).
public sealed record CashShopItem(uint ItemId, string Name, uint PriceCera, CashShopItemKind Kind, uint LimitPerCharacter = 0)
{
    public bool IsLimited => LimitPerCharacter > 0;
}

public sealed record CashPurchase(uint ItemId, uint Count, uint PriceCera, string PurchasedAt);

public static class CashShop
{
    // Fashion: the 10 云栖 avatar ids (slots 0-9). Names are slot
    // labels only -- the real item names are PVF data, not known here.
    // Equipment: the 6 starter ids (slots 12/14/15/16/17/18).
    public static readonly IReadOnlyList<CashShopItem> Catalog = new[]
    {
        new CashShopItem(412550259, "时装·部位0", 1500, CashShopItemKind.Fashion, 1),
        new CashShopItem(412560179, "时装·部位1", 1500, CashShopItemKind.Fashion, 1),
        new CashShopItem(412570139, "时装·部位2", 1500, CashShopItemKind.Fashion, 1),
        new CashShopItem(412500218, "时装·部位3", 1500, CashShopItemKind.Fashion, 1),
        new CashShopItem(412510190, "时装·部位4", 1500, CashShopItemKind.Fashion, 1),
        new CashShopItem(412540195, "时装·部位5", 1500, CashShopItemKind.Fashion, 1),
        new CashShopItem(412520176, "时装·部位6", 1500, CashShopItemKind.Fashion, 1),
        new CashShopItem(412530161, "时装·部位7", 1500, CashShopItemKind.Fashion, 1),
        new CashShopItem(412580084, "时装·部位8", 1500, CashShopItemKind.Fashion, 1),
        new CashShopItem(401590136, "时装·部位9", 1500, CashShopItemKind.Fashion, 1),
        new CashShopItem(101010912, "新手装备·武器", 100, CashShopItemKind.Equipment),
        new CashShopItem(10400, "新手装备·上衣", 100, CashShopItemKind.Equipment),
        new CashShopItem(14400, "新手装备·下装", 100, CashShopItemKind.Equipment),
        new CashShopItem(12400, "新手装备·头肩", 100, CashShopItemKind.Equipment),
        new CashShopItem(18400, "新手装备·腰带", 100, CashShopItemKind.Equipment),
        new CashShopItem(16400, "新手装备·鞋", 100, CashShopItemKind.Equipment),
    };

    // Limited items in catalog order -- these are the noti 706 slot
    // indices (step 2: slots 0..9 = the 10 fashion items). The 56
    // slots in the decoded 706 body are the limited-item slots; the
    // remaining slots stay at the -100 sentinel.
    public static readonly IReadOnlyList<CashShopItem> LimitedItems =
        Catalog.Where(i => i.IsLimited).ToList();

    // Slot index of a limited item in the noti 706 body, or -1 when
    // the item is not limited.
    public static int LimitedSlotOf(uint itemId)
    {
        for (int i = 0; i < LimitedItems.Count; i++)
        {
            if (LimitedItems[i].ItemId == itemId)
                return i;
        }
        return -1;
    }

    public static CashShopItem? TryGet(uint itemId)
        => Catalog.FirstOrDefault(i => i.ItemId == itemId);
}
