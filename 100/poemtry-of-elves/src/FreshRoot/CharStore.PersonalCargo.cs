using System;using System.Linq;using System.Collections.Generic;using System.Text.Json.Nodes;
namespace FreshRoot;
public sealed partial class CharStore {
 public static List<(int Slot,long ItemId,long Count)> GetPersonalCargo(CharRow row){
  var root=JsonNode.Parse(row.StateJson)!.AsObject();var rows=root["personal_cargo_items"] as JsonArray;
  return rows==null?new():rows.Select(n=>(n![0]!.GetValue<int>(),n[1]!.GetValue<long>(),n[2]!.GetValue<long>())).ToList();
 }
 public (CharRow Row,int Slot) MovePersonalCargo(CharRow expected,bool deposit,int sourceSlot,int targetSlot,uint count,long expectedItem){var plan=PlanPersonalCargo(expected,deposit,sourceSlot,targetSlot,count,expectedItem);return(plan.State==null?null:CommitCharacterState(expected,plan.State),plan.Slot);}
 private static void SwapPersonalCargoAttributes(JsonObject root,int a,int b){
  foreach(string key in CargoAttributes){
   if(root[key] is not JsonObject map)continue;
   string ka=(131072+a).ToString(),kb=(131072+b).ToString();
   var va=map[ka]?.DeepClone();var vb=map[kb]?.DeepClone();
   map.Remove(ka);map.Remove(kb);
   if(vb!=null)map[ka]=vb;if(va!=null)map[kb]=va;
  }
 }
 private static void RemapPersonalCargoAttributes(JsonObject root,int from,int to){
  foreach(string key in CargoAttributes){
   if(root[key] is not JsonObject map)continue;
   string fk=(131072+from).ToString(),tk=(131072+to).ToString();
   if(map[fk] is JsonNode value){var copy=value.DeepClone();map.Remove(fk);map[tk]=copy;}
  }
 }
 // 个人金库内部移动/交换/合并（list 2 -> 2）。客户端反向拖动时会把目标空位放在 sourceSlot、物品原槽位放在 destinationSlot，
 // 因此哪边有物品就以哪边为源，与账号金库 MoveAccountCargoSlot 保持一致。
 public (CharRow Row,int Slot) MovePersonalCargoSlot(CharRow expected,int sourceSlot,int targetSlot,uint count,long sourceItem){
  if(expected==null||sourceSlot<0||targetSlot<0||sourceSlot==targetSlot)return(null,0);
  int capacity=GetCargoCapacity(expected);
  if(sourceSlot>=capacity||targetSlot>=capacity)return(null,0);
  var list=GetPersonalCargo(expected);
  if(list.Select(x=>x.Slot).Distinct().Count()!=list.Count)return(null,0);
  var src=list.FirstOrDefault(x=>x.Slot==sourceSlot);
  var dst=list.FirstOrDefault(x=>x.Slot==targetSlot);
  if(src.ItemId<=0&&dst.ItemId<=0)return(null,0);
  if(src.ItemId<=0){
   if(count!=0||sourceItem!=0)return(null,0);
   src=dst;dst=default;
   (sourceSlot,targetSlot)=(targetSlot,sourceSlot);
  }
  if(sourceItem!=0&&sourceItem!=src.ItemId)return(null,0);
  bool gear=IsKnownEquipment(src.ItemId);
  if(gear&&count>1)return(null,0);
  var root=JsonNode.Parse(expected.StateJson)!.AsObject();
  var next=new List<(int Slot,long ItemId,long Count)>(list);
  if(dst.ItemId>0&&!gear&&dst.ItemId==src.ItemId){
   uint take=count==0||count>src.Count?(uint)src.Count:count;
   if(take==0||dst.Count+take>int.MaxValue)return(null,0);
   next.RemoveAll(x=>x.Slot==sourceSlot||x.Slot==targetSlot);
   if(src.Count>take)next.Add((sourceSlot,src.ItemId,src.Count-take));
   next.Add((targetSlot,src.ItemId,dst.Count+take));
  }else if(count!=0&&count<src.Count){
   if(dst.ItemId>0)return(null,0);
   next.RemoveAll(x=>x.Slot==sourceSlot||x.Slot==targetSlot);
   next.Add((sourceSlot,src.ItemId,src.Count-count));
   next.Add((targetSlot,src.ItemId,count));
  }else{
   if(dst.ItemId>0)SwapPersonalCargoAttributes(root,sourceSlot,targetSlot);
   else RemapPersonalCargoAttributes(root,sourceSlot,targetSlot);
   next.RemoveAll(x=>x.Slot==sourceSlot||x.Slot==targetSlot);
   next.Add((targetSlot,src.ItemId,src.Count));
   if(dst.ItemId>0)next.Add((sourceSlot,dst.ItemId,dst.Count));
  }
  root["personal_cargo_items"]=new JsonArray(next.OrderBy(x=>x.Slot).Select(x=>(JsonNode)new JsonArray(x.Slot,x.ItemId,x.Count)).ToArray());
  var saved=CommitCharacterState(expected,root.ToJsonString());
  return(saved==null?(null,0):(saved,targetSlot));
 }
 private (string State,int Slot) PlanPersonalCargo(CharRow expected,bool deposit,int sourceSlot,int targetSlot,uint count,long expectedItem,int capacity=-1){
  if(expected==null||count==0)return(null,0);var bag=GetInventory(expected);var cargo=GetPersonalCargo(expected);var source=deposit?bag:cargo;var target=deposit?cargo:bag;
  var item=source.SingleOrDefault(i=>i.Slot==sourceSlot);if(item.ItemId<=0||item.ItemId!=expectedItem||item.Count<count||deposit&&sourceSlot is >=177 and <=232)return(null,0);
  bool gear=IsKnownEquipment(item.ItemId);if(gear&&count!=1)return(null,0);
  var range=deposit?(Start:0,End:(capacity<0?(int)GetCargoCapacity(expected):capacity)-1):CategoryRange(item.ItemId);
  // 从金库取出时客户端会按自身材料/消耗品判断自动给出目标槽（如商城通行证/扩展券给材料栏 160），
  // 服务端按既有 CategoryRange 保留在消耗品栏 65-120；目标槽超出允许范围时自动落到可叠加槽或该栏第一个空槽。
  if(targetSlot==ushort.MaxValue||!deposit&&(targetSlot<range.Start||targetSlot>range.End)){
   var stack=gear?default:target.FirstOrDefault(i=>i.ItemId==item.ItemId);
   targetSlot=stack.ItemId>0?stack.Slot:FirstFreeSlot(target.Select(i=>i.Slot).ToHashSet(),range.Start,range.End);
  }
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
