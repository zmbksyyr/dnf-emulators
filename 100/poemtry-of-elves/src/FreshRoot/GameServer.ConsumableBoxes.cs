using System;
using System.Linq;
using System.IO;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;
public sealed partial class CharStore
{
    internal static bool IsLockedForOpening(CharRow row,int slot)
        => EpicLocked(JsonNode.Parse(row.StateJson).AsObject(),slot);
    private static string FinalizeGiftState(CharRow before,GiftCatalog.Plan plan,string state)
    {
        if(plan.GoldDelta!=0)
            state=WithGold(state,checked(GetGold(before)+plan.GoldDelta));
        if(plan.DeferredItems.Count>0){
            var root=JsonNode.Parse(state).AsObject();
            if(root["pending_box_items"]!=null)throw new InvalidDataException("Collect pending items first");
            root["pending_box_items"]=JsonSerializer.SerializeToNode(plan.DeferredItems);
            state=root.ToJsonString();
        }
        return state;
    }
    // These four packs have more individual rewards than a single inventory tab can hold.
    // Save the remaining IDs in the same character transaction; claim on the next character entry.
    internal CharRow DeliverPendingBoxItems(CharRow row)
    {
        if(row==null||!row.StateJson.Contains("\"pending_box_items\""))return row;
        var root=JsonNode.Parse(row.StateJson).AsObject();
        if(root["pending_box_items"] is not JsonArray pending||pending.Count==0)return row;
        var bag=GetInventory(row);var occupied=bag.Select(x=>x.Slot).ToHashSet();
        var added=new List<(int Slot,long Id)>();
        while(pending.Count>0){
            var id=pending[0].GetValue<long>();
            var range=GiftCatalog.DeferredSlotRange(id);
            int free=FirstFreeSlot(occupied,range.Start,Math.Min(range.End,range.Start+23+GetExpansionExtraSlots(row)));
            if(free<0)break;
            bag.Add((free,id,1));added.Add((free,id));occupied.Add(free);pending.RemoveAt(0);
        }
        if(added.Count==0)return row;
        if(pending.Count==0)root.Remove("pending_box_items");
        var state=WriteReceivedItems(row,root.ToJsonString(),bag);
        if(state==null)return row;
        var craft=GetCraftState(row with { StateJson=state });
        bool addedGear=false;
        foreach(var item in added){
            var max=RepairCatalog.MaxDurability((int)item.Id);
            if(max>0)state=WithDurability(state,item.Slot,max);
            if(item.Slot is >=9 and <=64 && DungeonRewards.IsDropGear(item.Id)){
                craft[item.Slot]=new CraftState(item.Id,Quality:DungeonRewards.NewQuality());
                addedGear=true;
            }
        }
        if(addedGear)state=WithCraftState(state,craft);
        return CommitCharacterState(row,state)??row;
    }
}

public sealed partial class GameServer
{
    private static byte[] JarReply(CharRow before,CharRow after,GiftCatalog.Plan plan)
    {
        var award=plan.Rewards.Single();
        var old=CharStore.GetInventory(before);
        var entry=CharStore.GetInventory(after).FirstOrDefault(i=>i.ItemId==award.Item&&!old.Contains(i));
        var data=new List<byte>{1};Wire.PutU16(data,plan.Slot);
        var row=Packets.UpdateItem14(entry.Slot,award.Item,award.Count,CharStore.GetUnsealed(after),
            CharStore.GetDurability(after),CharStore.GetItemEnchant(after));
        if(plan.Craft.TryGetValue(entry.Slot,out var instance) && instance.Item==award.Item && instance.Quality!=0)
            BitConverter.GetBytes(instance.Quality).CopyTo(row,9);
        if(CharStore.GetCraftState(after).TryGetValue(entry.Slot,out var actual) && actual.Item==award.Item && actual.Myth is {Length:10})
            Convert.FromHexString(actual.Myth).CopyTo(row,117);
        data.AddRange(row.AsSpan(3,153).ToArray());
        Wire.PutU32(data,(uint)CharStore.GetGold(after));
        return data.ToArray();
    }
    private async Task UseConsumableBoxAsync(Stream stream,GameSession s,ushort op,ushort slot,long item,uint code=0)
    {
        if(!CurrentPlayer(s)||s.Phase!="Town"||s.Selected==null||s.Selected.AccountId!=s.Account||
            (code!=0&&code!=item)||slot<3||(!GiftCatalog.IsJar(item)&&!GiftCatalog.IsFixedUse(item))){
            await SendAsync(stream,s,1,op,Packets.Fail(20),"invalid-consumable");return;
        }
        byte[] use=[(byte)slot,(byte)(slot>>8),1,0,0,0];
        await OpenGiftAsync(stream,s,use,op);
    }
}
