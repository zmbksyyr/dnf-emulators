using System;
using System.Linq;
using System.IO;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
namespace FreshRoot;
public sealed partial class CharStore {
 public CharRow SortInventory(CharRow expected,uint category,uint order){
  int first=category switch{1=>9,2=>65,3=>121,4=>177,9=>289,10=>233,_=>-1};
  if(expected==null||first<0||order!=0)return null;
  int last=category==9?360:Math.Min(first+31+GetExpansionExtraSlots(expected),first+55);
  var inv=GetInventory(expected);if(inv.Select(i=>i.Slot).Distinct().Count()!=inv.Count)return null;
  var selected=inv.Where(i=>i.Slot>=first&&i.Slot<=last).OrderBy(i=>i.Slot).ToArray();
  var locks=GetBagSortLocks(expected);
  var occupied=selected.Where(i=>locks.Contains(i.Slot)).Select(i=>i.Slot).ToHashSet();
  var mapping=new Dictionary<int,int>();int slot=first;
  foreach(var item in selected.Where(i=>!locks.Contains(i.Slot))){
   while(occupied.Contains(slot))slot++;
   if(slot>last)return null;
   if(item.Slot!=slot)mapping[item.Slot]=slot;
   slot++;
  }
  if(mapping.Count==0)return expected;
  var next=inv.Select(i=>mapping.TryGetValue(i.Slot,out int to)?(Slot:to,i.ItemId,i.Count):i).ToList();
  var root=JsonNode.Parse(WithInventory(expected.StateJson,next)).AsObject();
  foreach(string key in new[]{"unsealed","durability","equipment_craft","change_ability","sort_lock"})if(root[key] is JsonObject attributes){
   var saved=mapping.Keys.ToDictionary(i=>i,i=>attributes[i.ToString()]?.DeepClone());
   foreach(int oldSlot in mapping.Keys)attributes.Remove(oldSlot.ToString());
   foreach(var pair in mapping)if(saved.TryGetValue(pair.Key,out var v)&&v!=null)attributes[pair.Value.ToString()]=v;
  }
  return CommitCharacterState(expected,root.ToJsonString());
 }
 public CharRow SortAvatarInventory(CharRow expected,uint order){
  if(expected==null||order!=0)return null;
  var root=JsonNode.Parse(expected.StateJson).AsObject();
  if(root["avatar_inventory"]==null)return expected;
  var items=GetAvatarInventory(expected).OrderBy(i=>i.Slot).ToArray();
  if(root["avatar_inventory"] is not JsonArray raw||raw.Count!=items.Length||
     items.Select(i=>i.Slot).Distinct().Count()!=items.Length)return null;
  var locks=GetAvatarSortLocks(expected);
  var occupied=items.Where(i=>locks.Contains(i.Slot)).Select(i=>i.Slot).ToHashSet();
  var mapping=new Dictionary<int,int>();int slot=0;
  foreach(var item in items.Where(i=>!locks.Contains(i.Slot))){
   while(occupied.Contains(slot))slot++;
   if(item.Slot!=slot)mapping[item.Slot]=slot;
   slot++;
  }
  if(mapping.Count==0)return expected;
  var itemByOld=items.ToDictionary(i=>i.Slot);
  var packed=new JsonArray();
  var reordered=raw.Select(i=>i.DeepClone().AsArray()).Select(copy=>{
   int old=copy[0].GetValue<int>();
   if(mapping.TryGetValue(old,out int to))copy[0]=to;
   return copy;
  }).OrderBy(copy=>copy[0].GetValue<int>()).ToArray();
  foreach(var copy in reordered)packed.Add(copy);
  root["avatar_inventory"]=packed;
  if(root["avatar_dyes"]!=null)root["avatar_dyes"]=System.Text.Json.JsonSerializer.SerializeToNode(
      AvatarTints(expected).ToDictionary(x=>mapping.GetValueOrDefault(x.Key,x.Key),x=>x.Value));
  if(root[SkillSwitchKey]?["slots"] is JsonObject bindings){
   foreach(var (key,value) in bindings.ToArray()){
    if(value is not JsonObject binding||binding["list"]?.GetValue<int>()!=1)continue;
    int old=binding["slot"]?.GetValue<int>()??-1;
    int dest=mapping.GetValueOrDefault(old,old);
    if(itemByOld.TryGetValue(old,out var it)&&it.ItemId==binding["item"]?.GetValue<long>())binding["slot"]=dest;
    else bindings.Remove(key);
   }
  }
  return CommitCharacterState(expected,root.ToJsonString());
 }
 public CharRow? SortMiangBag(CharRow row,bool compass,uint order){
  if(order!=0)return null;
  var items=compass?JadeInventory.ReadCompasses(row):JadeInventory.Read(row);
  if(items.Select(i=>i.Slot).Distinct().Count()!=items.Count || items.Any(i=>i.Raw.Length!=153 ||
     (compass ? i.Slot is <0 or >=100 : !JadeInventory.CanOccupy(i.ItemId,i.Slot))))return null;
  var result=items.Where(i=>i.Slot>=200).ToList();
  foreach(var page in items.Where(i=>i.Slot<200).GroupBy(i=>i.Slot/100)){
   int slot=page.Key*100;
   foreach(var item in page.OrderBy(i=>i.ItemId).ThenBy(i=>i.Slot)){
    var raw=(byte[])item.Raw.Clone();
    BitConverter.GetBytes((ushort)slot).CopyTo(raw,0);
    result.Add(item with{Slot=slot++,Raw=raw});
   }
  }
  return CommitCharacterState(row,compass?JadeInventory.WriteCompassState(row.StateJson,result):JadeInventory.WriteState(row.StateJson,result));
 }
 public CharRow SortTalismanInventory(CharRow expected,uint order){
  if(expected==null||order!=0)return null;
  var bag=GetTalismanItems(expected);var locks=GetTalismanSortLocks(expected);var result=new List<TalismanItem>();
  result.AddRange(bag.Where(i=>i.Slot>=320));
  foreach(var (start,end) in new[]{(0,79),(80,319)}){
   var group=bag.Where(i=>i.Slot>=start&&i.Slot<=end).ToArray();
   if(group.Length==0)continue;
   var lockedSlots=group.Where(i=>locks.Contains(i.Slot)).ToDictionary(i=>i.Slot);
   var occupied=lockedSlots.Keys.ToHashSet();int slot=start;
   foreach(var item in group.Where(i=>!locks.Contains(i.Slot)).OrderBy(i=>i.Item)){
    while(occupied.Contains(slot))slot++;
    result.Add(item with{Slot=slot});
    slot++;
   }
   result.AddRange(lockedSlots.Values);
  }
  return CommitTalismanMove(expected,result,GetWornTalismans(expected));
 }
 public CharRow SortPersonalCargo(CharRow expected,uint order){
  if(expected==null||order!=0)return null;
  var items=GetPersonalCargo(expected);if(items.Count>GetCargoCapacity(expected)||items.Select(i=>i.Slot).Distinct().Count()!=items.Count)return null;
  var locks=GetPersonalCargoSortLocks(expected);
  var occupied=items.Where(i=>locks.Contains(i.Slot)).Select(i=>i.Slot).ToHashSet();
  var targets=new Dictionary<int,int>();int slot=0;
  foreach(var item in items.Where(i=>!locks.Contains(i.Slot)).OrderBy(i=>i.ItemId).ThenBy(i=>i.Slot)){
   while(occupied.Contains(slot))slot++;
   if(item.Slot!=slot)targets[item.Slot]=slot;
   slot++;
  }
  if(targets.Count==0)return expected;
  var moved=items.Select(i=>targets.TryGetValue(i.Slot,out int to)?i with{Slot=to}:i).OrderBy(i=>i.Slot).ToArray();
  var root=JsonNode.Parse(expected.StateJson).AsObject();
  root["personal_cargo_items"]=new JsonArray(moved.Select(i=>(JsonNode)new JsonArray(i.Slot,i.ItemId,i.Count)).ToArray());
  foreach(string name in new[]{"unsealed","durability","equipment_craft","change_ability","sort_lock"})if(root[name] is JsonObject attributes){
   var saved=items.ToDictionary(i=>i.Slot,i=>attributes[(131072+i.Slot).ToString()]?.DeepClone());
   foreach(var item in items)attributes.Remove((131072+item.Slot).ToString());
   foreach(var pair in targets)if(saved.TryGetValue(pair.Key,out var v)&&v!=null)attributes[(131072+pair.Value).ToString()]=v;
   foreach(var item in items)if(!targets.ContainsKey(item.Slot)&&saved.TryGetValue(item.Slot,out var v)&&v!=null)attributes[(131072+item.Slot).ToString()]=v;
  }
  return CommitCharacterState(expected,root.ToJsonString());
 }
}
public sealed partial class GameServer {
 private static uint SortField(byte[] b,ref int at,byte tag){
  if(at>=b.Length||b[at++]!=tag)throw new InvalidDataException();uint v=0;
  for(int shift=0;shift<=28;shift+=7){if(at>=b.Length)throw new InvalidDataException();byte x=b[at++];if(shift==28&&x>15)throw new InvalidDataException();v|=(uint)(x&127)<<shift;if(x<128)return v;}throw new InvalidDataException();
 }
 private static byte[] SortAck(bool ok,uint list){var p=new List<byte>{8};uint v=list;while(v>=128){p.Add((byte)(v|128));v>>=7;}p.Add((byte)v);p.Add(16);p.Add(0);var b=new List<byte>{ok?(byte)1:(byte)0};if(!ok)Wire.PutU16(b,0);Wire.PutU32(b,(uint)p.Count);b.AddRange(p);return b.ToArray();}
 private async Task HandleSortInventoryAsync(Stream stream,GameSession s,byte[] body){
  uint list=0;CharRow row=null;
  try{
   if(body.Length<10||body.Length>22||BitConverter.ToUInt32(body,0)!=body.Length-4)throw new InvalidDataException();
   int at=4;list=SortField(body,ref at,16);uint category=SortField(body,ref at,24),order=SortField(body,ref at,32);
   if(at!=body.Length)throw new InvalidDataException();
   if(CurrentPlayer(s)&&s.Phase=="Town")row=(list==47 || (list==48 && s.MiangPlacedSlot<0))?_store.SortMiangBag(s.Selected,list==48,order):list==0?_store.SortInventory(s.Selected,category,order):list==1?_store.SortAvatarInventory(s.Selected,order):list==2?_store.SortPersonalCargo(s.Selected,order):list==12?_store.SortAccountCargo(s.Selected,order):list==46?_store.SortTalismanInventory(s.Selected,order):null;
  }catch(InvalidDataException){}
  if(row==null){_log.Write($"DIAG sort-rejected list={list} body={Convert.ToHexString(body.AsSpan(0,Math.Min(body.Length,22)))}");await SendAsync(stream,s,1,20,SortAck(false,list),"sort20-rejected");return;}
  ApplyTicketRow(s,row);
  if(list==1){
   await SendAvatarInventoryAsync(stream,s);
   if(CharStore.ProjectSkillSwitch(row).Rows.Any(r=>r.List==1))
    await SendSkillSwitchAsync(stream,s,"sort-avatar-switch");
  }
  else if(list==47)await SendJadesAsync(stream,s);
  else if(list==48)await SendCompassesAsync(stream,s);
  else if(list==46)await SendAsync(stream,s,0,13,TalismanInventory(row),"sort-talisman13");
  else if(list==2)await SendAsync(stream,s,0,13,Packets.PersonalCargo13(row),"sort-cargo13");
  else if(list==12)await SendAsync(stream,s,0,13,AccountCargo13(s),"sort-account-cargo13");
  else await SendAsync(stream,s,0,13,Packets.ItemMain13Town((uint)Math.Max(0,CharStore.GetGold(row)),CharStore.GetInventory(row),CharStore.GetExpansionExtraSlots(row),CharStore.GetUnsealed(row),CharStore.GetDurability(row),CharStore.GetItemEnchant(row),CharStore.GetBagSortLocks(row)),"sort-main13");
  await SendAsync(stream,s,1,20,SortAck(true,list),"sort20");
 }

 private static byte[] SortLockAck(bool ok,byte list,ushort slot){
  if(ok)return new byte[]{1,list,(byte)(slot&0xFF),(byte)(slot>>8)};
  return new byte[]{0,1,0,list};
 }
 private async Task HandleBagSortLockAsync(Stream stream,GameSession s,ushort op,byte[] body){
  byte list=0;ushort slot=0;bool ok=false;
  if(CurrentPlayer(s)&&s.Phase=="Town"&&body.Length==3&&s.Selected!=null){
   list=body[0];slot=BitConverter.ToUInt16(body,1);
   var result=_store.SetSortLock(s.Selected,list,slot,op==705);
   if(result.Row!=null){
    ok=true;
    if(!ReferenceEquals(result.Row,s.Selected))ApplyTicketRow(s,result.Row);
    if(list==12){
     foreach(var viewer in _online.Values.Where(v=>CurrentPlayer(v)&&v.Account==s.Account&&v.Phase=="Town").ToArray())
      await SendToSessionAsync(viewer,0,13,AccountCargo13(viewer),"sort-lock-account-cargo13");
    }
   }
   _log.Write($"DIAG sort-lock op={op} list={list} slot={slot} ok={ok} outcome={result.Outcome}");
  }else{
   _log.Write($"DIAG sort-lock-rejected op={op} len={body.Length} phase={s.Phase}");
  }
  await SendAsync(stream,s,1,op,SortLockAck(ok,list,slot),ok?"sort-lock-ack":"sort-lock-reject");
 }
}
