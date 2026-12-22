using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Bag = System.Collections.Generic.List<(int Slot,long ItemId,long Count)>;
namespace FreshRoot;

public sealed partial class CharStore
{
    // Preserve the registered instance when an in-place gear upgrade changes its ID.
    private static string UpdateRegisteredGear(CharRow row,string state,int slot,uint item)
    {
        var (skill,rows)=ProjectSkillSwitch(row);
        if(!rows.Any(x=>x.List==0 && x.Slot==slot))return state;
        return WithSkillSwitch(state,skill,rows.Select(x=>x.List==0 && x.Slot==slot ? x with {Item=item} : x));
    }

    internal static bool GearSlotsOpen(CharRow row,params int[] slots)
    {
        var root=JsonNode.Parse(row.StateJson).AsObject();
        return slots.All(x=>x==-1 || x>=0 && !EpicLocked(root,x));
    }

    private static bool LockedForCraft(JsonObject root,int slot)=>EpicLocked(root,slot);
    private static bool CraftBagRow(CharRow row,JsonObject root,Bag bag,int slot,long item) =>
        item>0 && slot>=3 && slot<=374 && !EpicLocked(root,slot) && bag.Count(x=>x.Slot==slot)==1 &&
        bag.Any(x=>x.Slot==slot && x.ItemId==item && x.Count>0);

    private static bool ClearBagPosition(JsonObject root,CharRow row,int slot,bool unused)
    {
        if(EpicLocked(root,slot))return false;
        foreach(var key in new[]{"durability","unsealed","change_ability","equipment_craft"})
            (root[key] as JsonObject)?.Remove(slot.ToString());
        return true;
    }

    private static bool PlanLandMaterial(CharRow row,long item,int amount,List<(uint,int,long,long)> lines)
    {
        var root=JsonNode.Parse(row.StateJson).AsObject();
        foreach(var stack in GetInventory(row).Where(x=>x.ItemId==item && x.Count>0 && !EpicLocked(root,x.Slot)).OrderBy(x=>x.Slot))
        {
            int take=(int)Math.Min(amount,stack.Count);
            lines.Add((0,stack.Slot,item,take));
            if((amount-=take)==0)break;
        }
        return amount==0;
    }

    private static JsonObject PrepareBagRemoval(CharRow row,List<(uint,int,long,long)> lines,out Bag bag)
    {
        var root=JsonNode.Parse(row.StateJson).AsObject();
        bag=GetInventory(row);
        foreach(var (_,slot,item,count) in lines)
            if(count>int.MaxValue || count<=0 || !EpicSpend(root,bag,slot,item,(int)count))return null;
        return root;
    }

    private static bool PlaceInBag(CharRow row,Bag bag,long item,int count,out (int Slot,bool IsNew) place,bool gear=false)
    {
        var root=JsonNode.Parse(row.StateJson).AsObject();
        int at=gear ? -1 : bag.FindIndex(x=>x.ItemId==item && !EpicLocked(root,x.Slot));
        if(at>=0)
        {
            var old=bag[at];
            place=(old.Slot,false);
            if(old.Count<1 || old.Count>uint.MaxValue-count)return false;
            bag[at]=(old.Slot,item,old.Count+count);
            return true;
        }
        var range=gear ? (Start:9,End:64) : CategoryRange(item);
        int end=Math.Min(range.End,range.Start+23+GetExpansionExtraSlots(row));
        int slot=FirstFreeSlot(bag.Select(x=>x.Slot).ToHashSet(),range.Start,end);
        place=(slot,true);
        if(slot<0 || EpicLocked(root,slot))return false;
        bag.Add((slot,item,count));
        return true;
    }

    private static string WriteReceivedItems(CharRow row,string state,Bag bag)
    {
        var updated=WithInventory(state,bag);
        return GetInventory(row with {StateJson=updated}).OrderBy(x=>x.Slot)
            .SequenceEqual(bag.OrderBy(x=>x.Slot)) ? updated : null;
    }

    private CharRow SaveUpgrade(CharRow row,JsonObject root,Bag bag,int key,CraftState after,bool destroyed,int cost)
    {
        var craft=GetCraftState(row);
        if(destroyed)
        {
            ClearBagPosition(root,row,key,false);
            craft.Remove(key);
        }
        else craft[key]=after;
        string state=WithInventory(root.ToJsonString(),bag);
        if(destroyed && key>=65536)state=WithEquipment(state,GetEquipment(row).Where(x=>x.EquipSlot!=key-65536).ToList());
        return CommitCharacterState(row,WithCraftState(WithGold(state,GetGold(row)-cost),craft));
    }
}
