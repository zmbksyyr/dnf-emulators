#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

// [SERVER_POLICY] Private town exchange for the 15 authored Christmas prices.
// No NPC attribution, expiry-list bulk import, free issue or substitute currency.
public sealed partial class Cn115CreatedItemExchange
{
    private const uint LegacyMaterial=10090764;
    private const string MaterialPath="stackable/10090001/10090764.stk";
    private readonly ICharacterStore characters;
    private readonly Cn115Inventory inventory;
    private readonly Cn115ShopInventory shop;
    private readonly SqliteCashShopStore purchases;
    private readonly TimeProvider time;
    private readonly Cn115LocalActivityCalendar calendar;
    private static readonly WindowOutcome Invalid=new(false,"[冬季兑换] 请核对角色、物品或预览码，重新预览。");

    public Cn115CreatedItemExchange(PvfGameContent live,ICharacterStore characters,Cn115Inventory inventory,
        Cn115ShopInventory shop,SqliteCashShopStore purchases,TimeProvider? clock=null)
    {
        calendar=inventory.LocalCalendar ?? throw new InvalidOperationException("Winter exchange needs the local calendar");
        if(!string.Equals(live.Source.Fingerprint,Cn115LocalActivityCalendar.Baseline,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Winter exchange requires the pinned source");
        this.characters=characters;this.inventory=inventory;this.shop=shop;this.purchases=purchases;time=clock??TimeProvider.System;
        RegisterEventMaterials(live,shop);
        // This exact dependency is still named in the secondary list of this PVF.
        // Verify both the mapping and the script before adding it to this in-memory store.
        if(!live.Documents.Index("stackable_expire").TryGetValue((int)LegacyMaterial,out var path)
            || live.Documents.Resolve("stackable",path)!=MaterialPath)
            throw new InvalidDataException("Unexpected legacy material path");
        var doc=live.Documents.Script(MaterialPath);var tokens=doc.GetProperty("tokens");
        var candidate=new PvfContentRecord(LegacyMaterial,MaterialPath,doc.GetProperty("sha256").GetString()!,
            DNF115CN.Pvf.PvfDocuments.Sections(tokens),tokens);
        if(PvfStackableInventoryRules.Read(candidate).Type!="[material]" || SqliteAccountMaterialStore.Contains(LegacyMaterial))
            throw new InvalidDataException("Unexpected legacy material kind");
        if(shop.Stackable(LegacyMaterial)==null)shop.RegisterCurrentPvfStackable(LegacyMaterial,MaterialPath);
        if(shop.Stackable(LegacyMaterial)?.Path!=MaterialPath)throw new InvalidDataException("Legacy material collision");
    }

    private static string Code(long account,long character,uint id,uint source,uint cost,PurchaseMaterials items,long revision,string channel="winter-v1")
    {
        var text=new StringBuilder(FormattableString.Invariant($"{channel}:{account}:{character}:{id}:{source}:{cost}:{revision}"));
        foreach(var debit in items.Items.OrderBy(r=>r.Before.Instance))
        {
            var row=debit.Before;
            text.Append(FormattableString.Invariant($":{row.Instance}:{row.Address.Space}:{row.Address.Slot}:{Convert.ToHexString(row.State)}"));
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(text.ToString())))[..16];
    }

    public WindowOutcome Execute(long account,long character,string[] args,Action selected)
    {
        selected();
        if(args.Length==0 || args[0]!="!winter" || characters.Find(account,character) is not { TutorialCompleted:true } role)
            return Invalid;
        if(args.Length==1)return new(true,"[冬季兑换·单机] !winter supply 预览材料包。8355~8361 用 8353，8362~8369 用 10090764。!winter 编号 预览，!winter recycle 编号 半价回收。");
        if(args[1]=="supply")return SupplyWinter(role,args,selected);
        if(args[1]=="recycle")return RecycleWinter(role,args,selected);
        if(args.Length is not (2 or 3) || !uint.TryParse(args[1],NumberStyles.None,CultureInfo.InvariantCulture,out var id)
            || id is <8355 or >8369 || args[1]!=id.ToString(CultureInfo.InvariantCulture))return Invalid;
        bool commit=args.Length==3;string supplied=commit?args[2]:"";
        if(commit && (supplied.Length!=16 || !supplied.All(char.IsAsciiHexDigitUpper)))return Invalid;
        var prefix=FormattableString.Invariant($"winter-v1:{character}:{id}:");
        var key=prefix+supplied;var identity=Encoding.ASCII.GetBytes(key);
        WindowOutcome Replay()=>new(true,$"[冬季兑换记录] {id} ×1 已兑换，不重复扣除。",true,Value:(int)id);
        if(commit && purchases.FindPurchase(account,character,key,identity) is { } existing)
        {
            selected();return existing.Status==CashShopStatus.Replayed?Replay():Invalid;
        }
        var item=shop.Stackable(id);
        if(item==null || item.Path.Replace('\\','/').ToLowerInvariant()!=$"stackable/event/christmas/event_{id}.stk")return Invalid;
        var dates=calendar.ReadItemDates(item);var rule=PvfConsumableRules.Read(item);
        var price=Cn115NpcPurchase.MaterialCosts(item,1);uint source=id<=8361?8353u:LegacyMaterial;
        if(dates.Created==null || !dates.MayUse(time.GetUtcNow()) || rule.ExpirationLocal!=null || role.Level<rule.MinimumLevel
            || rule.Type!=(id<=8361?"[etc]":"[waste]") || !rule.Jobs.SequenceEqual(new[]{"[all]"})
            || price==null || price.Count!=1 || !price.TryGetValue(source,out uint cost) || cost==0)return Invalid;
        var rows=inventory.MaterialItems(role);
        Cn115NpcPurchase.Payment payment;
        try
        {
            payment=Cn115NpcPurchase.Plan(item,1,rows,new Dictionary<uint,uint>(),shop,neverExpire:false);
        }
        catch(InvalidDataException)
        {
            return new(false,$"[冬季兑换] {id} ×1 需要可用材料 {source} ×{cost}，未扣除。");
        }
        if(payment.Gold!=0 || payment.Limit!=null || payment.Materials is not { } materials || materials.Shared.Count!=0
            || materials.Items.Count==0 || materials.Items.Any(m=>m.Before.Item!=source))return Invalid;
        string code=Code(account,character,id,source,cost,materials,purchases.ReceiptCount(account,prefix));
        if(commit && supplied!=code)return Invalid;
        var plan=shop.Plan(payment.Remaining,new[]{(id,1u)});
        if(plan==null)return new(false,"[冬季兑换] 背包没有足够空间，未扣除。");
        if(!commit)return new(true,$"[冬季兑换] {source} ×{cost} 换 {id} ×1，确认：!winter {id} {code}",Code:code);
        void Verify()
        {
            selected();if(!dates.MayUse(time.GetUtcNow()))throw new InvalidDataException("Exchange time changed");
        }
        var result=purchases.Purchase(account,character,key,id,0,plan.NewItems,stackUpdates:plan.Updates,
            requestIdentity:identity,materials:materials,ensureCurrentSelection:Verify);
        return result.Status switch
        {
            CashShopStatus.Applied=>new(true,$"[冬季兑换] 已用 {source} ×{cost} 换取 {id} ×1。",true,Value:(int)id),
            CashShopStatus.Replayed=>Replay(),
            _=>new(false,"[冬季兑换] 物品状态变化，请重新预览。")
        };
    }
}
