#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Session=DNF115CN.Persistence.SqliteWindowActivityStore.Session;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115BoxOperations(PvfGameContent live,Cn115ShopInventory shop)
{
    public Cn115CollectBoxCatalog Catalog { get; } = new(Cn115TitleCollectWiring.ScriptElement(live,Cn115CollectBoxCatalog.Script));
    public Cn115CollectBoxBuffCatalog Buffs { get; } = new(Cn115TitleCollectWiring.ScriptElement(live,Cn115CollectBoxBuffCatalog.Script));
    // [SERVER_POLICY] Per-character archival collection: top-level historic dates do not
    // invalidate storage or confiscate a deposit. Never mint rewards from visible ids.
    public WindowOutcome Execute(Session session,string[] args)
    {
        if(args.Length<3 || !int.TryParse(args[2],out int index) || !Catalog.TryFind(index,out var box) || !box.PositionLayoutVerified)
            return new(false,"[收集箱] !box view 箱号 / !box put 箱号 格位 背包格 / !box take 箱号 格位");
        var held=session.Deposits(index);
        if(args[1]=="view" && args.Length==3)
        {
            var stats=Buffs.ForSlots(box,held.Select(p=>new Cn115CollectBoxSlot(p.Key,p.Value,1)));
            string values=string.Join("，",stats.OrderBy(p=>p.Key).Select(p=>$"{p.Key}+{p.Value}"));
            return new(true,$"[收集箱 {index}] {held.Count}/{box.Positions.Count(x=>x.ItemId>0)} {values}",Value:held.Count);
        }
        if(args.Length<4 || !int.TryParse(args[3],out int position) || !box.HasPosition(position))return new(false,"无效格位");
        var cell=box.Positions.Single(p=>p.Slot==position);uint item=checked((uint)cell.ItemId);
        if(!box.VisibleItems.Contains(item) || !IsSupported(item))return new(false,"该槽不接受此物品");
        var range=shop.Destination(item);
        if(range.Space!=0)return new(false,"不支持此背包分区");
        bool Take()=>session.Withdraw(index,position,item,range.First,range.Last);
        if(args[1]=="take" && args.Length==4)
        {
            if(held.GetValueOrDefault(position)!=item || !Take())return new(false,"格位为空或背包已满，未取出");
            return new(true,$"[收集箱] 已取回 {item}",true,Value:held.Count-1);
        }
        bool swap=args[1]=="swap" && args.Length==6;
        if(!swap && (args[1]!="put" || args.Length!=5))return new(false,"请指定放入或取出操作");
        if(!short.TryParse(args[4],out var slot) || slot<range.First || slot>range.Last)return new(false,"背包格无效");
        if(swap)
        {
            if(held.GetValueOrDefault(position)!=item || !long.TryParse(args[5],out long instance)
                || !session.Inventory().Any(i=>i.Instance==instance && i.Address.Space==0 && i.Address.Slot==slot && i.Item==item)
                || !Take())return new(false,"替换条件或背包发生变化");
        }
        else if(held.ContainsKey(position))return new(false,"该格已有物品");
        if(!session.Deposit(index,position,slot,item))return new(false,"背包物品不符，未放入");
        return new(true,$"[收集箱] 已存入 {item}，格位 {position}",true,Value:held.Count+(swap?0:1));
    }

    public bool IsSupported(uint item) => item!=0 && live.Items.FindStackable(item)!=null && shop.Reject(item,true)==null;
}
