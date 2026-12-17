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
  var mapping=selected.Select((item,index)=>(item.Slot,To:first+index)).ToDictionary(x=>x.Slot,x=>x.To);
  if(mapping.All(x=>x.Key==x.Value))return expected;
  var next=inv.Select(i=>mapping.TryGetValue(i.Slot,out int slot)?(Slot:slot,i.ItemId,i.Count):i).ToList();
  var root=JsonNode.Parse(WithInventory(expected.StateJson,next)).AsObject();
  foreach(string key in new[]{"unsealed","durability","equipment_craft","change_ability"})if(root[key] is JsonObject attributes){
   var saved=mapping.Keys.ToDictionary(i=>i,i=>attributes[i.ToString()]?.DeepClone());
   foreach(int slot in mapping.Keys)attributes.Remove(slot.ToString());
   foreach(var pair in mapping)if(saved[pair.Key]!=null)attributes[pair.Value.ToString()]=saved[pair.Key];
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
  // Keep the player's order and all instance fields, including any future fields.
  var slots=items.Select((item,index)=>(item.Slot,index)).ToDictionary(x=>x.Slot,x=>x.index);
  if(slots.All(pair=>pair.Key==pair.Value))return expected;
  var packed=new JsonArray();
  foreach(var item in raw.OrderBy(i=>i[0].GetValue<int>())){
   var copy=item.DeepClone().AsArray();
   copy[0]=packed.Count;
   packed.Add(copy);
  }
  root["avatar_inventory"]=packed;
  if(root[SkillSwitchKey]?["slots"] is JsonObject bindings){
   // A stale binding must not become valid when an identical item fills a hole.
   foreach(var (key,value) in bindings.ToArray()){
    if(value is not JsonObject binding||binding["list"]?.GetValue<int>()!=1)continue;
    int old=binding["slot"]?.GetValue<int>()??-1;
    if(slots.TryGetValue(old,out int dest)&&items[dest].ItemId==binding["item"]?.GetValue<long>())
     binding["slot"]=dest;
    else bindings.Remove(key);
   }
  }
  return CommitCharacterState(expected,root.ToJsonString());
 }
 public CharRow SortTalismanInventory(CharRow expected,uint order){
  if(expected==null||order!=0)return null;
  var bag=GetTalismanItems(expected);var result=bag.Where(i=>i.Slot>=320).ToList();
  foreach(var group in new[]{bag.Where(i=>i.Slot<80).OrderBy(i=>i.Item),bag.Where(i=>i.Slot>=80&&i.Slot<320).OrderBy(i=>i.Item)}){
   int at=group.Any()&&group.First().Slot>=80?80:0;foreach(var item in group)result.Add(item with{Slot=at++});
  }
  return CommitTalismanMove(expected,result,GetWornTalismans(expected));
 }
 public CharRow SortPersonalCargo(CharRow expected,uint order){
  if(expected==null||order!=0)return null;
  var items=GetPersonalCargo(expected).OrderBy(i=>i.ItemId).ThenBy(i=>i.Slot).ToArray();
  if(items.Length>GetCargoCapacity(expected)||items.Select(i=>i.Slot).Distinct().Count()!=items.Length)return null;
  var root=JsonNode.Parse(expected.StateJson).AsObject();
  root["personal_cargo_items"]=new JsonArray(items.Select((i,n)=>(JsonNode)new JsonArray(n,i.ItemId,i.Count)).ToArray());
  foreach(string name in new[]{"unsealed","durability","equipment_craft","change_ability"})if(root[name] is JsonObject attributes){
   var saved=items.ToDictionary(i=>i.Slot,i=>attributes[(131072+i.Slot).ToString()]?.DeepClone());
   foreach(var item in items)attributes.Remove((131072+item.Slot).ToString());
   for(int i=0;i<items.Length;i++)if(saved[items[i].Slot]!=null)attributes[(131072+i).ToString()]=saved[items[i].Slot];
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
   if(CurrentPlayer(s)&&s.Phase=="Town")row=list==0?_store.SortInventory(s.Selected,category,order):list==1?_store.SortAvatarInventory(s.Selected,order):list==2?_store.SortPersonalCargo(s.Selected,order):list==46?_store.SortTalismanInventory(s.Selected,order):null;
  }catch(InvalidDataException){}
  if(row==null){_log.Write($"DIAG sort-rejected list={list} body={Convert.ToHexString(body.AsSpan(0,Math.Min(body.Length,22)))}");await SendAsync(stream,s,1,20,SortAck(false,list),"sort20-rejected");return;}
  ApplyTicketRow(s,row);
  if(list==1){
   await SendAvatarInventoryAsync(stream,s);
   if(CharStore.ProjectSkillSwitch(row).Rows.Any(r=>r.List==1))
    await SendSkillSwitchAsync(stream,s,"sort-avatar-switch");
  }
  else if(list==46)await SendAsync(stream,s,0,13,TalismanInventory(row),"sort-talisman13");
  else if(list==2)await SendAsync(stream,s,0,13,Packets.PersonalCargo13(row),"sort-cargo13");
  else await SendAsync(stream,s,0,13,Packets.ItemMain13Town((uint)Math.Max(0,CharStore.GetGold(row)),CharStore.GetInventory(row),CharStore.GetExpansionExtraSlots(row),CharStore.GetUnsealed(row),CharStore.GetDurability(row),CharStore.GetItemEnchant(row)),"sort-main13");
  await SendAsync(stream,s,1,20,SortAck(true,list),"sort20");
 }
}
