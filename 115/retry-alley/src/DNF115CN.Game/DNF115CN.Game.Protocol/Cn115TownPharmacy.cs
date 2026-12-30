#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115CreatedItemExchange
{
    // [SERVER_POLICY] Optional town barter, not a native effect of 8120.
    // No change to the shared consume-only shape or to either output's cooldown.
    public static bool PharmacyCatalog(Cn115ShopInventory catalog,Cn115LocalActivityCalendar cal,DateTimeOffset at)
    {
        if(catalog.Stackable(8120) is not { } item || item.Path.Replace('\\','/')!="stackable/event/common/event_8120.stk" ||
            !cal.ReadItemDates(item).MayUse(at))return false;
        var rule=PvfConsumableRules.Read(item);
        if(rule.Type!=Cn115TownMovePotion.Type || rule.Hp!=null || rule.Mp!=null || Cn115TownMovePotion.IsConsumeOnly(item,rule) ||
            item.Sections.TryGetProperty("[action type]",out _))return false;
        foreach(uint id in new uint[]{8389,8390})
        {
            if(catalog.Stackable(id) is not { } output || !cal.ReadItemDates(output).MayUse(at) ||
                output.Path.Replace('\\','/')!=FormattableString.Invariant($"stackable/event/christmas/event_{id}.stk"))return false;
            var effect=PvfConsumableRules.Read(output);
            if(effect.Type!="[waste]" || effect.CooldownGroup!=10 || effect.CooldownMilliseconds!=10000 ||
                (id==8389?effect.Hp:effect.Mp) is not {Percent:true,Amount:15,Duration:5000,Target:"myself"} ||
                (id==8389?effect.Mp:effect.Hp)!=null)return false;
        }
        return true;
    }

    private WindowOutcome PharmacyTrade(CharacterRecord role,string[] args,Action selected)
    {
        if(args.Length is not (2 or 3))return InvalidEvent;
        bool commit=args.Length==3;string supplied=commit?args[2]:"";
        if(commit && (supplied.Length!=16 || !supplied.All(char.IsAsciiHexDigitUpper)))return InvalidEvent;
        long account=role.AccountId,character=role.Id;
        string prefix=FormattableString.Invariant($"pharmacy-v1:{character}:");
        string key=prefix+supplied;var identity=Encoding.ASCII.GetBytes(key);
        WindowOutcome Replay()=>new(true,"[活动兑换记录] 8120 已换药，不重复扣发。",true,Value:8120);
        if(commit && purchases.FindPurchase(account,character,key,identity) is { } old)
        {
            selected();return old.Status==CashShopStatus.Replayed?Replay():InvalidEvent;
        }
        var now=time.GetUtcNow();
        if(role.Level<1 || !PharmacyCatalog(shop,calendar,now))return InvalidEvent;
        var rows=inventory.MaterialItems(role);
        var before=rows.Where(r=>r.Item==8120 && r.Address.Space==0 && r.Address.Slot>=3 && r.State.Length==212 &&
            r.Sockets.Length==0 && r.Auxiliary.Length==0 && r.Fusion is not {Length:>0} && BinaryPrimitives.ReadInt16LittleEndian(r.State)==r.Address.Slot &&
            BinaryPrimitives.ReadUInt32LittleEndian(r.State.AsSpan(2))==8120 && BinaryPrimitives.ReadUInt32LittleEndian(r.State.AsSpan(6)) is >0 and <=1000 &&
            !Cn115ItemExpiration.IsExpired(r.State,null,now,false)).OrderBy(r=>r.Address.Slot).FirstOrDefault();
        if(before==null)return new(false,"[活动兑换] 背包需要 8120 ×1，未扣除。");
        uint count=BinaryPrimitives.ReadUInt32LittleEndian(before.State.AsSpan(6));byte[]? left=null;
        if(count>1){left=before.State.ToArray();BinaryPrimitives.WriteUInt32LittleEndian(left.AsSpan(6),count-1);}
        var payment=new PurchaseMaterials(new[]{new InventoryConsumption(before,left)},Array.Empty<EquipmentSharedConsumption>());
        string code=Code(account,character,8120,8389,1,payment,purchases.ReceiptCount(account,prefix),"pharmacy-v1:8389+8390");
        if(commit && supplied!=code)return InvalidEvent;
        var remaining=rows.Where(x=>x.Instance!=before.Instance || left!=null).Select(x=>x.Instance==before.Instance?x with {State=left!}:x).ToArray();
        var plan=shop.Plan(remaining,new[]{(8389u,1u),(8390u,1u)});
        if(plan==null)return new(false,"[活动兑换] 背包没有足够空间，未扣除。");
        if(!commit)return new(true,$"[活动兑换] 单机换药 8120 ×1 换 8389、8390 各1，确认：!eventshop mix {code}",Code:code);
        void Verify()
        {
            selected();var stamp=time.GetUtcNow();
            if(!PharmacyCatalog(shop,calendar,stamp) || Cn115ItemExpiration.IsExpired(before.State,null,stamp,false))throw new InvalidDataException("Pharmacy state changed");
        }
        var result=purchases.Purchase(account,character,key,8389,0,plan.NewItems,stackUpdates:plan.Updates,requestIdentity:identity,materials:payment,ensureCurrentSelection:Verify);
        return result.Status switch
        {
            CashShopStatus.Applied=>new(true,"[活动兑换] 已用 8120 ×1 换取 8389、8390 各1。",true,Value:8120),
            CashShopStatus.Replayed=>Replay(),
            _=>new(false,"[活动兑换] 物品状态变化，请重新预览。")
        };
    }
}
