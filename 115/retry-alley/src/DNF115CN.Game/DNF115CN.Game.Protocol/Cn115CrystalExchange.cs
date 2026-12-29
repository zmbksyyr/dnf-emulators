#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

// [SERVER_POLICY] This local town offer uses the live NPC purchase week, not the wall-calendar
// week. A preview is bound to the active week, stack state, quantity and owner. No free grant.
public sealed partial class Cn115CreatedItemExchange
{
    public Func<DateTimeOffset,string>? PurchaseWeek { get; init; }
    private WindowOutcome CrystalExchange(long account,long character,string[] args,Action selected)
    {
        const uint box=490026353,source=490026303;
        const string path="stackable/490026001/chn_490026353.stk",materialPath="stackable/490026001/chn_490026303.stk";
        if(PurchaseWeek==null || characters.Find(account,character) is not { TutorialCompleted:true } role || args.Length is <2 or >4)return InvalidEvent;
        if(args.Length==2)return new(true,"[活动兑换] 水晶盒每件消耗4份490026303，每周账号限150件。输入 !eventshop 490026353 数量 预览。");
        if(!uint.TryParse(args[2],NumberStyles.None,CultureInfo.InvariantCulture,out var count) || count is 0 or >150 || args[2]!=count.ToString(CultureInfo.InvariantCulture))return InvalidEvent;
        bool commit=args.Length==4;string supplied=commit?args[3]:"";
        if(commit && (supplied.Length!=16 || !supplied.All(char.IsAsciiHexDigitUpper)))return InvalidEvent;
        var moment=time.GetUtcNow();var week=PurchaseWeek(moment);
        if(!DateOnly.TryParseExact(week,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out _))return InvalidEvent;
        var prefix=FormattableString.Invariant($"crystal-v1:{character}:{week}:{count}:");var key=prefix+supplied;var identity=Encoding.ASCII.GetBytes(key);
        WindowOutcome Replay()=>new(true,$"[活动兑换记录] {box} ×{count} 已兑换，不重复扣除。",true,Value:(int)box);
        WindowOutcome Full()=>new(false,$"[活动兑换] {box} 账号每周限兑150件，未扣除。");
        if(commit && purchases.FindPurchase(account,character,key,identity) is { } saved)
        {
            selected();return saved.Status==CashShopStatus.Replayed?Replay():InvalidEvent;
        }
        var item=shop.Stackable(box);var material=shop.Stackable(source);
        if(item==null || item.Path.Replace('\\','/')!=path || material==null || material.Path.Replace('\\','/')!=materialPath ||
            !PvfStackableInventoryRules.Read(material).AccountCommon || SqliteAccountMaterialStore.Contains(source))return InvalidEvent;
        var rule=PvfConsumableRules.Read(item,false);var dates=calendar.ReadItemDates(item);var price=Cn115NpcPurchase.MaterialCosts(item,count,true);
        var limit=Cn115NpcPurchase.DailyLimit(item,count,null,week,calendar);
        if(!dates.MayUse(moment) || rule.Type!="[etc]" || rule.MinimumLevel!=1 || role.Level<rule.MinimumLevel || !rule.Jobs.SequenceEqual(new[]{"[all]"}) ||
            price==null || price.Count!=1 || !price.TryGetValue(source,out var cost) || cost!=checked(4u*count) ||
            limit is not {AccountWide:true,Maximum:150} || limit.LimitCommodity!=box || limit.Quantity!=count || limit.Window!="npc:weekly:"+week)return InvalidEvent;
        uint used=purchases.NpcPurchaseLimits(account,character).SingleOrDefault(r=>r.ScopeCharacter==0 && r.Item==box && r.Window==limit.Window)?.Quantity??0;
        if(used>150-count)return Full();
        Cn115NpcPurchase.Payment payment;
        try { payment=Cn115NpcPurchase.Plan(item,count,inventory.MaterialItems(role),new Dictionary<uint,uint>(),shop,false,purchaseWeek:week,localCalendar:calendar); }
        catch(InvalidDataException ex) when(ex.Message=="Insufficient carried NPC materials")
        { return new(false,$"[活动兑换] {box} ×{count} 需要可用材料 {source} ×{cost}，未扣除。"); }
        if(payment.Gold!=0 || payment.Limit!=limit || payment.Materials is not { } materials || materials.Shared.Count!=0 || materials.Items.Count==0
            || materials.Items.Any(m=>m.Before.Item!=source))return InvalidEvent;
        var code=Code(account,character,box,source,cost,materials,purchases.ReceiptCount(account,prefix),FormattableString.Invariant($"crystal-v1:{week}:{count}:{used}"));
        if(commit && code!=supplied)return InvalidEvent;
        var plan=shop.Plan(payment.Remaining,new[]{(box,count)});if(plan==null)return new(false,"[活动兑换] 背包没有足够空间，未扣除。");
        if(!commit)return new(true,$"[活动兑换] {source} ×{cost} 换 {box} ×{count}，确认：!eventshop {box} {count} {code}",Code:code);
        void Verify()
        {
            selected();var now=time.GetUtcNow();if(!dates.MayUse(now) || PurchaseWeek(now)!=week)throw new InvalidDataException("Crystal exchange period changed");
        }
        var result=purchases.Purchase(account,character,key,box,0,plan.NewItems,stackUpdates:plan.Updates,limit:limit,
            requestIdentity:identity,materials:materials,ensureCurrentSelection:Verify);
        return result.Status switch
        {
            CashShopStatus.Applied=>new(true,$"[活动兑换] 已用 {source} ×{cost} 换取 {box} ×{count}。",true,Value:(int)box),
            CashShopStatus.Replayed=>Replay(),CashShopStatus.PurchaseLimit=>Full(),
            _=>new(false,"[活动兑换] 物品状态变化，请重新预览。")
        };
    }
}
