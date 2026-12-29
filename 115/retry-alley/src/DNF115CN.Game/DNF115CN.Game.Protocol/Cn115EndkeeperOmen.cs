#nullable enable
using System;
using System.Globalization;
using System.Linq;
using DNF115CN.Persistence;
using Session=DNF115CN.Persistence.SqliteWindowActivityStore.Session;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115EndkeeperOmen(PvfEndkeeperEntryCatalog catalog,Cn115ShopInventory shop)
{
    // No preview icon, simulated balance or separate inventory write. A missing placement
    // plan leaves the exact prize claimable. A failed insert rolls back the whole action.
    public bool? TryDeliver(Session session,string key,uint item)
    {
        if(!catalog.OmenPool.Contains(item))return false;
        if(shop.Reject(item,allowQuest:true)!=null)return null;
        var plan=shop.Plan(session.Inventory(),new[]{(item,1u)},allowQuestItems:true);
        if(plan==null)return null;
        return session.Deliver(key,item,1,plan.NewItems,plan.Updates);
    }

    public WindowOutcome Execute(Session session,string[] args)
    {
        if(args.Length==1 || (args.Length==2 && args[1]=="view"))
        {
            var normal=session.OmenBalance(PvfEndkeeperEntryCatalog.NormalId);
            var high=session.OmenBalance(PvfEndkeeperEntryCatalog.EventId);
            string Show(EndkeeperOmenBalance b)=>b.Held+"/4"+(b.Pending==0?"":$" 待领{b.Pending}件：!omen claim {b.Ticket}");
            return new(true,$"[调律征兆] 普通 {Show(normal)}；高效 {Show(high)}",Value:normal.Pending+high.Pending);
        }
        if(args.Length!=3 || args[1]!="claim" || !long.TryParse(args[2],NumberStyles.None,CultureInfo.InvariantCulture,out var ticket) || ticket<=0)
            return new(false,"[调律征兆] !omen 查询 / !omen claim 编号");
        return session.ClaimOmen(ticket,TryDeliver) switch
        {
            true=>new(true,"[调律征兆] 已放入背包",true),
            false=>new(false,"[调律征兆] 没有此待领奖励"),
            null=>new(false,"[调律征兆] 背包或物品条件不满足，奖励已保留")
        };
    }
}
