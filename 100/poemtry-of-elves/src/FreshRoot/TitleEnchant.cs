using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
namespace FreshRoot;

// 称号宝珠（[enchant waste] 里只为称号做的那几颗）→ 附魔卡号。
// 卡号取自宝珠脚本的 [monster card id]，客户端用它渲染称号 tooltip 的附魔行。
public static class TitleBeads
{
    public sealed record Pool(ushort Group,int[][] Options);
    public static readonly Lazy<Dictionary<long,Pool>> Pools=new(()=>{
        using var f=typeof(TitleBeads).Assembly.GetManifestResourceStream("FreshRoot.elf-title-rolls.json")!;
        return JsonSerializer.Deserialize<Dictionary<long,Pool>>(f)!;
    });
    public static bool Supports(long item) => Cards.Value.ContainsKey(item) || item is >=490710808 and <=490710841;
    internal static uint Draw(long item) {
        if(!Pools.Value.TryGetValue(item,out var pool))return 0;
        int ticket=Random.Shared.Next(pool.Options.Sum(o=>o[1]));
        foreach(var option in pool.Options)
            if((ticket-=option[1])<0)return (uint)pool.Group | ((uint)option[0]<<16);
        throw new InvalidDataException("Empty title enchant table");
    }
    public static readonly Lazy<Dictionary<long,uint>> Cards=new(()=>{
        using var f=typeof(TitleBeads).Assembly.GetManifestResourceStream("FreshRoot.title-beads.json")!;
        return JsonSerializer.Deserialize<Dictionary<long,uint>>(f)!;});
}

public sealed partial class CharStore
{
    // Use the same per-slot state as equipment moves, including duplicate titles.


    // 称号宝珠附魔：op19 之外的 272 号命令，body 与 S100 EquipmentEnchantRequest 一致
    // （U8 0 / U16 材料槽 / U8 目标 list / U16 目标槽 / U32 选择上下文）。材料是宝珠，
    // 目标是背包(0)或已穿戴(3)的称号。
    public CharRow? EnchantSeasonTitle(CharRow expected,ushort materialSlot,byte list,ushort targetSlot,uint context,out string reason)
    {
        reason="";
        if(context!=0){reason=$"context={context}";return null;}
        var inv=GetInventory(expected);
        var bead=inv.FirstOrDefault(i=>i.Slot==materialSlot&&i.Count>0);
        if(bead.ItemId==0){reason=$"material slot {materialSlot} empty";return null;}
        if(!TitleBeads.Supports(bead.ItemId)){reason=$"not a title bead: {bead.ItemId}";return null;}
        long targetItem=0;
        if(list==0)
        {
            if(targetSlot==materialSlot){reason="self target";return null;}
            targetItem=inv.FirstOrDefault(i=>i.Slot==targetSlot&&i.Count>0).ItemId;
        }
        else if(list==3) targetItem=GetEquipment(expected).FirstOrDefault(e=>ActorSlotForEquipSlot(e.EquipSlot)==targetSlot).ItemId;
        else {reason=$"list={list}";return null;}
        if(targetItem==0){reason=$"target slot {targetSlot} empty (list {list})";return null;}
        if(!GiftCatalog.IsTitle(targetItem)){reason=$"target {targetItem} is not a title";return null;}
        if(bead.ItemId is >=490710808 and <=490710841 && targetItem is not (400330435 or 400330436)){
            reason="not an eligible elf title";return null;
        }
        uint card=bead.ItemId switch {490710840=>490710842u,490710841=>490710843u,_=>TitleBeads.Cards.Value.GetValueOrDefault(bead.ItemId)};
        uint roll=TitleBeads.Draw(bead.ItemId);
        if(card==0 && roll==0){reason="missing title option";return null;}
        var key=list==3 ? 65536+InternalSlotForActorSlot(targetSlot) : targetSlot;
        var map=GetCraftState(expected);
        var old=map.GetValueOrDefault(key)??new CraftState(targetItem);
        if(old.Item!=targetItem || (card!=0 && old.EnchantCard==card)){reason="stale or unchanged title";return null;}
        map[key]=old with {EnchantCard=card,TitleTable=(ushort)roll,TitleOption=(ushort)(roll>>16),TitleRoll=0};
        ConsumeFromSlot(inv,materialSlot,bead.ItemId,1);
        return CommitCharacterState(expected,WithCraftState(WithInventory(expected.StateJson,inv),map));
    }
}

