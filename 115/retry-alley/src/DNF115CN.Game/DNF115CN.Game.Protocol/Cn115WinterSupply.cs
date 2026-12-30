#nullable enable
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115CreatedItemExchange
{
    // [SERVER_POLICY] Optional single-player town supply. One of each of the 15
    // authored prices; one earned gold per unit. Never a claim about an NPC listing.
    public static CashPurchaseLimit WinterSupplyLimit(DateTimeOffset stamp)
    {
        string period=stamp.ToOffset(Cn115LocalActivityCalendar.Zone).AddHours(-6).ToString("yyyy-MM",CultureInfo.InvariantCulture);
        return new CashPurchaseLimit(true,"npc:winter-supply-v1:"+period,1,1,8353);
    }

    public static (uint Snow,uint Legacy)? WinterSupplyAmounts(Cn115ShopInventory catalog)
    {
        if (catalog.Stackable(8353) is not { } a || catalog.Stackable(LegacyMaterial) is not { } b ||
            a.Path.Replace('\\','/')!="stackable/event/christmas/event_8353.stk" || b.Path.Replace('\\','/')!=MaterialPath ||
            PvfStackableInventoryRules.Read(a).Type!="[material]" || PvfStackableInventoryRules.Read(b).Type!="[material]")return null;
        uint snow=0,legacy=0;
        for(uint id=8355;id<=8369;id++)
        {
            if(catalog.Stackable(id) is not { } product || WinterRecovery(product) is not { } price)return null;
            uint cost=Cn115NpcPurchase.MaterialCosts(product,1)![price.Material];
            if(price.Material==8353)snow=checked(snow+cost);else legacy=checked(legacy+cost);
        }
        return snow==170 && legacy==165 ? (snow,legacy) : null;
    }

    private WindowOutcome SupplyWinter(CharacterRecord role,string[] args,Action selected)
    {
        if(args.Length is not (2 or 3))return Invalid;
        bool commit=args.Length==3;string supplied=commit?args[2]:"";
        if(commit && (supplied.Length!=16 || !supplied.All(char.IsAsciiHexDigitUpper)))return Invalid;
        long account=role.AccountId,character=role.Id;
        string prefix=FormattableString.Invariant($"winter-supply-v1:{character}:");
        string key=prefix+supplied;var identity=Encoding.ASCII.GetBytes(key);
        WindowOutcome Replay()=>new(true,"[冬季兑换记录] 材料包已兑换，不重复扣除。",true,Value:8353);
        WindowOutcome Full()=>new(false,"[冬季兑换] 材料包账号本月限兑1次，未扣除。");
        WindowOutcome Short()=>new(false,"[冬季兑换] 材料包需要335金币，未扣除。");
        if(commit && purchases.FindPurchase(account,character,key,identity) is { } old)
        {
            selected();return old.Status==CashShopStatus.Replayed?Replay():Invalid;
        }
        if(WinterSupplyAmounts(shop) is not { } amounts || role.Level<1)return Invalid;
        uint price=checked(amounts.Snow+amounts.Legacy);
        var now=time.GetUtcNow();var limit=WinterSupplyLimit(now);
        var snow=calendar.ReadItemDates(shop.Stackable(8353)!);var legacy=calendar.ReadItemDates(shop.Stackable(LegacyMaterial)!);
        if(!snow.MayUse(now) || !legacy.MayUse(now))return Invalid;
        if(purchases.NpcPurchaseLimits(account,character).Any(q=>q.ScopeCharacter==0 && q.Window==limit.Window && q.Item==8353 && q.Quantity>=1))return Full();
        long gold=inventory.PersistenceStore.Gold(account,character);
        if(gold<price)return Short();
        string code=Code(account,character,8353,LegacyMaterial,price,new PurchaseMaterials([],[]),purchases.ReceiptCount(account,prefix),
            FormattableString.Invariant($"winter-supply-v1:{limit.Window}:{amounts.Snow}:{amounts.Legacy}:{gold}"));
        if(commit && code!=supplied)return Invalid;
        var plan=shop.Plan(inventory.MaterialItems(role),new[]{(8353u,amounts.Snow),(LegacyMaterial,amounts.Legacy)});
        if(plan==null)return new(false,"[冬季兑换] 背包没有足够空间，未扣除。");
        if(!commit)return new(true,$"[冬季兑换] 单机材料包 335金币换 8353 ×170、10090764 ×165，账号每月限1，确认：!winter supply {code}",Code:code);
        void Verify()
        {
            selected();var stamp=time.GetUtcNow();
            if(WinterSupplyLimit(stamp)!=limit || !snow.MayUse(stamp) || !legacy.MayUse(stamp))throw new InvalidDataException("Supply validity changed");
        }
        var result=purchases.Purchase(account,character,key,8353,0,plan.NewItems,goldPrice:price,stackUpdates:plan.Updates,
            requestIdentity:identity,limit:limit,ensureCurrentSelection:Verify);
        return result.Status switch
        {
            CashShopStatus.Applied=>new(true,"[冬季兑换] 已用335金币换取 8353 ×170、10090764 ×165。",true,Value:8353),
            CashShopStatus.Replayed=>Replay(),
            CashShopStatus.PurchaseLimit=>Full(),
            CashShopStatus.InsufficientGold=>Short(),
            _=>new(false,"[冬季兑换] 物品状态变化，请重新预览。")
        };
    }
}
