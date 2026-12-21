using System;using System.Linq;using System.Collections.Generic;using System.Text.Json.Nodes;
namespace FreshRoot;
public sealed partial class CharStore {
 public (CharRow Row,List<(ushort Slot,uint ItemId,uint Granted)> Rewards) CommitDisassembly(CharRow expected,IReadOnlyList<ushort> slots,IReadOnlyList<(uint ItemId,uint Qty)> rewards,bool machine=false,CharRow vendor=null,uint fee=0){
  if(expected==null||slots.Count==0||slots.Distinct().Count()!=slots.Count)return(null,null);var inv=GetInventory(expected);
  if(slots.Any(slot=>!inv.Any(i=>i.Slot==slot&&i.Count==1)))return(null,null);
  inv.RemoveAll(i=>slots.Contains((ushort)i.Slot));var result=new List<(ushort,uint,uint)>();
  foreach(var r in rewards){if(r.Qty==0)return(null,null);int at=inv.FindIndex(i=>i.ItemId==r.ItemId);int slot;if(at>=0){var old=inv[at];slot=old.Slot;inv[at]=(slot,old.ItemId,checked(old.Count+r.Qty));}else{var range=CategoryRange(r.ItemId);int end=Math.Min(range.End,range.Start+23+GetExpansionExtraSlots(expected));slot=FirstFreeSlot(inv.Select(i=>i.Slot).ToHashSet(),range.Start,end);if(slot<0)return(null,null);inv.Add((slot,r.ItemId,r.Qty));}result.Add(((ushort)slot,r.ItemId,r.Qty));}
  var root=JsonNode.Parse(WithInventory(expected.StateJson,inv))!.AsObject();foreach(string key in new[]{"unsealed","durability","equipment_craft","change_ability"})if(root[key] is JsonObject attrs)foreach(var slot in slots)attrs.Remove(slot.ToString());
  if(vendor!=null){
    long total=(long)fee*slots.Count;
    if(!machine || fee>10000 || expected.AccountId==vendor.AccountId || total>GetGold(expected) ||
        total+GetGold(vendor)>int.MaxValue || NativeDisassemblyShop.Durability(vendor)<slots.Count)return(null,null);
    var seller=JsonNode.Parse(vendor.StateJson).AsObject();
    seller["expert_job_durability"]=seller["expert_job_durability"].GetValue<int>()-slots.Count;
    Professions.Gain(seller,vendor.Level,slots.Count);
    var buyer=expected with{StateJson=WithGold(root.ToJsonString(),GetGold(expected)-(int)total)};
    var owner=vendor with{StateJson=WithGold(seller.ToJsonString(),GetGold(vendor)+(int)total)};
    return SaveServicePair(expected,buyer,vendor,owner)?(buyer,result):(null,null);
  }
  if(machine){
    int durability=root["expert_job_durability"]?.GetValue<int>()??0;
    if(root["expert_job_type"]?.GetValue<int>()!=3||durability<slots.Count)return(null,null);
    root["expert_job_durability"]=durability-slots.Count;
  }
  if(root["expert_job_type"]?.GetValue<int>()==3){
    Professions.Gain(root,expected.Level,slots.Count);
    if(GetAcceptedQuests(expected).Contains(ExpertJobs.DisassemblyLesson)){
      var flags=root["wisdom_map_ready"] as JsonObject;
      if(flags==null)root["wisdom_map_ready"]=flags=new JsonObject();
      flags[ExpertJobs.DisassemblyLesson.ToString()]=true;
    }
  }
  var saved=CommitCharacterState(expected,root.ToJsonString());return(saved,saved==null?null:result);
 }
}
