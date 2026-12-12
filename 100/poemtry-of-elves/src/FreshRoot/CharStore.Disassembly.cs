using System;using System.Linq;using System.Collections.Generic;using System.Text.Json.Nodes;
namespace FreshRoot;
public sealed partial class CharStore {
 public (CharRow Row,List<(ushort Slot,uint ItemId,uint Granted)> Rewards) CommitDisassembly(CharRow expected,IReadOnlyList<ushort> slots,IReadOnlyList<(uint ItemId,uint Qty)> rewards){
  if(expected==null||slots.Count==0||slots.Distinct().Count()!=slots.Count)return(null,null);var inv=GetInventory(expected);
  if(slots.Any(slot=>!inv.Any(i=>i.Slot==slot&&i.Count==1)))return(null,null);
  inv.RemoveAll(i=>slots.Contains((ushort)i.Slot));var result=new List<(ushort,uint,uint)>();
  foreach(var r in rewards){if(r.Qty==0)return(null,null);int at=inv.FindIndex(i=>i.ItemId==r.ItemId);int slot;if(at>=0){var old=inv[at];slot=old.Slot;inv[at]=(slot,old.ItemId,checked(old.Count+r.Qty));}else{var range=CategoryRange(r.ItemId);slot=FirstFreeSlot(inv.Select(i=>i.Slot).ToHashSet(),range.Start,range.End);if(slot<0)return(null,null);inv.Add((slot,r.ItemId,r.Qty));}result.Add(((ushort)slot,r.ItemId,r.Qty));}
  var root=JsonNode.Parse(WithInventory(expected.StateJson,inv))!.AsObject();foreach(string key in new[]{"unsealed","durability","equipment_craft","change_ability"})if(root[key] is JsonObject attrs)foreach(var slot in slots)attrs.Remove(slot.ToString());var saved=CommitCharacterState(expected,root.ToJsonString());return(saved,saved==null?null:result);
 }
}
