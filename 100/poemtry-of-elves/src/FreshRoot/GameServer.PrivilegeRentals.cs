#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

internal static partial class PrivilegeRentals
{
    internal readonly record struct Piece(long Item,int Upgrade,byte Forge,uint Card);
    private static readonly Lazy<HashSet<long>> Restricted = new(BuildRestrictedItems);
    private static HashSet<long> BuildRestrictedItems() => Packages.Values
        .SelectMany(x=>Enumerable.Range(0,12).Select(i=>(long)x[i*4])).ToHashSet();
    internal static bool Available => Packages.Count==129;
    internal static bool Contains(long item)=>item is >=400000000 and <490000000 && Restricted.Value.Contains(item);
    internal static Piece[]? Find(int job,int index,bool buff)
    {
        if (!Packages.TryGetValue((job,index,buff),out var source) || source.Length!=48) return null;
        var pieces=new Piece[12];
        for (int i=0;i<pieces.Length;i++)
            pieces[i]=new(source[i*4],source[i*4+1],checked((byte)source[i*4+2]),checked((uint)source[i*4+3]));
        return pieces;
    }
}

public sealed partial class CharStore
{
    // 只处理本服直接标了来源的这一类租件，穿在身上的和移过格的都跟随每件自己的标记。
    // 不按格号或物品名推断归属。所有新旧装备都在临时计划内移动，任一步失败不提交。
    internal static CharRow? PlanPrivilegeLease(CharRow row,PrivilegeRentals.Piece[] pieces,
        bool buff,long until,int[] slots,Action<string> report)
    {
        byte kind=(byte)(buff ? 10 : 9);
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (until<=now || pieces.Length!=12 || slots.Length!=12 ||
            pieces.Select(p=>WornSlotForEquipment(p.Item)).Distinct().Count()!=12 ||
            pieces.Any(p=>!PrivilegeRentals.Contains(p.Item) || WornSlotForEquipment(p.Item) is <11 or 17 or >23))
            return null;
        int minimum=pieces.Max(p=>EquipmentMetadata.WearLevel(p.Item));
        if (row.Level<minimum)
        {
            report($"本角色礼遇已生效，当前 {row.Level} 级，{(buff?"增益":"主")}套需要 {minimum} 级，本次未占用名额");
            return null;
        }
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        var worn=GetEquipment(row).ToList();
        var bag=GetInventory(row);
        var craft=GetCraftState(row);
        if (bag.GroupBy(x=>x.Slot).Any(g=>g.Count()!=1) || worn.GroupBy(x=>x.EquipSlot).Any(g=>g.Count()!=1))
            return null;
        var old=craft.Where(p=>p.Value.PrivilegeLease==kind && p.Value.GrowthUntil>now).ToArray();
        foreach (var (key,entry) in old)
        {
            if (!PrivilegeRentals.Contains(entry.Item) || !entry.NoDisassembly || !entry.NoEpicExchange ||
                key<3 || key>=131072 || LockedForCraft(root,key))
            {
                report("原租赁装备被锁定或位置有变化，请解锁并重新打开窗口");
                return null;
            }
            int removed=key>=65536
                ? worn.RemoveAll(x=>x.EquipSlot==key-65536 && x.ItemId==entry.Item)
                : bag.RemoveAll(x=>x.Slot==key && x.ItemId==entry.Item && x.Count==1);
            if (removed!=1 || !ClearBagPosition(root,row,key,false)) return null;
        }
        // 从不移动非租赁装备挤出空间，也不把原套装从持久记录中提前删除。
        string state=WithInventory(WithEquipment(root.ToJsonString(),worn),bag);
        var cleared=row with {StateJson=state};
        if (!GetEquipment(cleared).OrderBy(i=>i.EquipSlot).SequenceEqual(worn.OrderBy(i=>i.EquipSlot)) ||
            !GetInventory(cleared).OrderBy(i=>i.Slot).SequenceEqual(bag.OrderBy(i=>i.Slot))) return null;
        for (int i=0;i<12;i++)
        {
            if (!PlaceInBag(cleared,bag,pieces[i].Item,1,out var receipt,gear:true) || !receipt.IsNew)
            {
                report("装备栏空间不足，收回同类租装后需要 12 个空格");
                return null;
            }
            slots[i]=receipt.Slot;
        }
        string? inserted=WriteReceivedItems(cleared,state,bag);
        if (inserted==null) return null;
        craft=GetCraftState(row with {StateJson=inserted});
        for (int i=0;i<12;i++)
        {
            var p=pieces[i];
            craft[slots[i]]=new(p.Item,Upgrade:p.Upgrade,Forge:p.Forge,EnchantCard:p.Card,
                NoDisassembly:true,NoEpicExchange:true,GrowthUntil:until,PrivilegeLease:kind);
        }
        var after=row with {StateJson=WithCraftState(inserted,craft)};
        if (until<=DateTimeOffset.UtcNow.ToUnixTimeSeconds()) return null;
        var recorded=GetCraftState(after);
        if (slots.Any(k=>!recorded.TryGetValue(k,out var staged) || staged!=craft[k]) ||
            !GetInventory(after).OrderBy(i=>i.Slot).SequenceEqual(bag.OrderBy(i=>i.Slot))) return null;
        return after;
    }
}
