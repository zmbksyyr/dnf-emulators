using System;using System.Linq;using System.Collections.Generic;using System.Text.Json.Nodes;
namespace FreshRoot;
public sealed partial class CharStore {
 public static List<(int Slot,long ItemId,long Count)> GetPersonalCargo(CharRow row){
  var root=JsonNode.Parse(row.StateJson)!.AsObject();var rows=root["personal_cargo_items"] as JsonArray;
  return rows==null?new():rows.Select(n=>(n![0]!.GetValue<int>(),n[1]!.GetValue<long>(),n[2]!.GetValue<long>())).ToList();
 }
 public (CharRow Row,int Slot) MovePersonalCargo(CharRow expected,bool deposit,int sourceSlot,int targetSlot,uint count,long expectedItem){var plan=PlanPersonalCargo(expected,deposit,sourceSlot,targetSlot,count,expectedItem);return(plan.State==null?null:CommitCharacterState(expected,plan.State),plan.Slot);}
 private (string State,int Slot) PlanPersonalCargo(CharRow expected,bool deposit,int sourceSlot,int targetSlot,uint count,long expectedItem,int capacity=-1){
  if(expected==null||count==0)return(null,0);var bag=GetInventory(expected);var cargo=GetPersonalCargo(expected);var source=deposit?bag:cargo;var target=deposit?cargo:bag;
  var item=source.SingleOrDefault(i=>i.Slot==sourceSlot);if(item.ItemId<=0||item.ItemId!=expectedItem||item.Count<count||deposit&&sourceSlot is >=177 and <=232)return(null,0);
  bool gear=IsKnownEquipment(item.ItemId);if(gear&&count!=1)return(null,0);
  var range=deposit?(Start:0,End:(capacity<0?(int)GetCargoCapacity(expected):capacity)-1):CategoryRange(item.ItemId);
  if(targetSlot==ushort.MaxValue){var stack=gear?default:target.FirstOrDefault(i=>i.ItemId==item.ItemId);targetSlot=stack.ItemId>0?stack.Slot:FirstFreeSlot(target.Select(i=>i.Slot).ToHashSet(),range.Start,range.End);}
  if(targetSlot<range.Start||targetSlot>range.End||!deposit&&targetSlot is >=177 and <=232)return(null,0);
  var other=target.SingleOrDefault(i=>i.Slot==targetSlot);if(other.ItemId>0&&(other.ItemId!=item.ItemId||gear)||other.Count>int.MaxValue-count)return(null,0);
  source.Remove(item);if(item.Count>count)source.Add((sourceSlot,item.ItemId,item.Count-count));
  if(other.ItemId>0)target.Remove(other);target.Add((targetSlot,item.ItemId,other.Count+count));
  string state=WithInventory(expected.StateJson,bag);var root=JsonNode.Parse(state)!.AsObject();root["personal_cargo_items"]=new JsonArray(cargo.OrderBy(i=>i.Slot).Select(i=>(JsonNode)new JsonArray(i.Slot,i.ItemId,i.Count)).ToArray());state=root.ToJsonString();
  if(gear){int from=deposit?sourceSlot:131072+sourceSlot,to=deposit?131072+targetSlot:targetSlot;state=WithoutUnsealed(state,to);state=WithoutDurability(state,to);var seals=GetUnsealed(expected);if(seals.TryGetValue(from,out var seal))state=WithUnsealed(WithoutUnsealed(state,from),to,seal.Count,seal.Ids,seal.W1,seal.W2);var dur=GetDurability(expected);if(dur.TryGetValue(from,out int value))state=WithDurability(WithoutDurability(state,from),to,value);state=MoveCraftRecords(state,from,to,false);}
  bool empties=item.Count<=count;
  int lockFrom=deposit?sourceSlot:131072+sourceSlot,lockTo=deposit?131072+targetSlot:targetSlot;
  bool lockWas=StateHasSortLock(expected.StateJson,lockFrom);
  if(empties){
   state=WithSortLock(state,lockFrom,false);
   if(lockWas)state=WithSortLock(state,lockTo,true);
   else if(other.ItemId==0)state=WithSortLock(state,lockTo,false);
  }else if(other.ItemId==0){
   state=WithSortLock(state,lockTo,false);
  }
  return(state,targetSlot);
 }
}
public static partial class Packets {
 public static byte[] PersonalCargo13(CharRow row){var items=CharStore.GetPersonalCargo(row);var data=new List<byte>{2};Wire.PutU16(data,CharStore.GetCargoCapacity(row));Wire.PutU16(data,(ushort)items.Count);
  var seals=CharStore.GetUnsealed(row).Where(p=>p.Key>=131072&&p.Key<196608).ToDictionary(p=>p.Key-131072,p=>p.Value);var dur=CharStore.GetDurability(row).Where(p=>p.Key>=131072&&p.Key<196608).ToDictionary(p=>p.Key-131072,p=>p.Value);
  var locks=CharStore.GetPersonalCargoSortLocks(row);foreach(var item in items.OrderBy(i=>i.Slot)){var core=UpdateItem14(item.Slot,item.ItemId,item.Count,seals,dur).Skip(3).ToArray();if(locks.Contains(item.Slot))core[96]=1;data.AddRange(core);}data.Add(0);return data.ToArray();}
}
