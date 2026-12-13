using System;using System.IO;using System.Linq;using System.Collections.Generic;using System.Text.Json;using System.Text.Json.Nodes;
namespace FreshRoot;
public static class MedalDaphne {
 public sealed record Cost(uint Item,long Amount,bool AccountCommon);
 public sealed record Offer(long ItemId,long Gold,Cost[] Materials,bool SinglePurchase,int MinimumPurchaseLevel,JsonElement[] Limits);
 public sealed record Gem(string[] Attributes,long[] Medals);
 public sealed record Catalog(Dictionary<long,bool> Flags,Dictionary<long,Gem> Gems,Dictionary<long,Offer> Offers,Dictionary<long,string[]> Emblems,Dictionary<string,string[]> Sockets);
 public static readonly Lazy<Catalog> Data=new(()=>{using var f=typeof(MedalDaphne).Assembly.GetManifestResourceStream("FreshRoot.medal-daphne.json")!;return JsonSerializer.Deserialize<Catalog>(f)!;});
 public static bool Dedicated(long item)=>Data.Value.Flags.ContainsKey(item)||Data.Value.Gems.ContainsKey(item);
}
public sealed partial class CharStore {
 public sealed record MedalItem(int Slot,long Item,long Count,string Gems="");
 public static List<MedalItem> GetMedals(CharRow row)=>JsonNode.Parse(row.StateJson)?["medal_inventory"]?.Deserialize<List<MedalItem>>()??new();
 private static string WithMedals(string state,List<MedalItem> items){var root=JsonNode.Parse(state)!.AsObject();root["medal_inventory"]=JsonSerializer.SerializeToNode(items);return root.ToJsonString();}
 private static int MedalSlot(List<MedalItem> bag,long item)=>Enumerable.Range(MedalDaphne.Data.Value.Flags.ContainsKey(item)?0:56,56).FirstOrDefault(i=>bag.All(b=>b.Slot!=i),-1);
 public (CharRow? Row,int Slot,long NewCount,bool IsNew) AddMedal(CharRow row,long item,long count){
  if(count<1||!MedalDaphne.Dedicated(item))return(null,-1,0,false);var bag=GetMedals(row);bool flag=MedalDaphne.Data.Value.Flags.ContainsKey(item);int slot=-1;long total=0;
  if(flag){if(count>56)return(null,-1,0,false);for(int i=0;i<count;i++){slot=MedalSlot(bag,item);if(slot<0)return(null,-1,0,false);bag.Add(new(slot,item,1));}total=1;}
  else{var old=bag.FirstOrDefault(b=>b.Item==item);slot=old?.Slot??MedalSlot(bag,item);if(slot<0)return(null,-1,0,false);total=checked((old?.Count??0)+count);if(total>int.MaxValue)return(null,-1,0,false);if(old!=null)bag.Remove(old);bag.Add(new(slot,item,total));}
  return(CommitCharacterState(row,WithMedals(row.StateJson,bag)),slot,total,true);
 }
 public CharRow MigrateMedals(CharRow row){
  var inv=GetInventory(row);var candidates=inv.Where(i=>MedalDaphne.Dedicated(i.ItemId)).ToArray();if(candidates.Length==0)return row;
  var bag=GetMedals(row);foreach(var item in candidates){bool flag=MedalDaphne.Data.Value.Flags.ContainsKey(item.ItemId);if(item.Count>56&&flag)continue;var saved=new List<MedalItem>(bag);bool ok=true;for(int i=0;i<(flag?item.Count:1);i++){int slot=MedalSlot(bag,item.ItemId);if(slot<0){ok=false;break;}bag.Add(new(slot,item.ItemId,flag?1:item.Count));}if(ok)inv.Remove(item);else bag=saved;}
  return CommitCharacterState(row,WithMedals(WithInventory(row.StateJson,inv),bag))??row;
 }
 public CharRow? MoveMedal(CharRow row,byte from,ushort source,byte to,ushort target){
  var bag=GetMedals(row);var eq=GetEquipment(row).ToList();var states=GetCraftState(row);var worn=eq.FirstOrDefault(e=>e.EquipSlot==32);
  if(from==38&&to==3){var item=bag.FirstOrDefault(b=>b.Slot==source);if(item==null||!MedalDaphne.Data.Value.Flags.ContainsKey(item.Item)||(target!=32&&target!=ushort.MaxValue))return null;bag.Remove(item);if(worn.ItemId>0){bag.Add(new(source,worn.ItemId,1,states.GetValueOrDefault(65568)?.Gems??""));eq.RemoveAll(e=>e.EquipSlot==32);}eq.Add((32,(uint)item.Item));states[65568]=new CraftState(item.Item,Gems:item.Gems);}
  else if(from==3&&source==32&&to==38){if(worn.ItemId==0)return null;int slot=target==ushort.MaxValue?MedalSlot(bag,worn.ItemId):target;if(slot<0||slot>=56||bag.Any(b=>b.Slot==slot))return null;bag.Add(new(slot,worn.ItemId,1,states.GetValueOrDefault(65568)?.Gems??""));eq.RemoveAll(e=>e.EquipSlot==32);states.Remove(65568);}
  else if(from==38&&to==38){var item=bag.FirstOrDefault(b=>b.Slot==source);if(item==null||target>=112||(item.Slot<56)!=(target<56))return null;var swap=bag.FirstOrDefault(b=>b.Slot==target);bag.Remove(item);if(swap!=null){bag.Remove(swap);bag.Add(swap with{Slot=source});}bag.Add(item with{Slot=target});}
  else return null;
  return CommitCharacterState(row,WithCraftState(WithEquipment(WithMedals(row.StateJson,bag),eq),states));
 }
 public CharRow? AttachGem(CharRow row,uint medal,ushort material,uint gem,byte socket){
  if(socket>=4||!MedalDaphne.Data.Value.Gems.TryGetValue(gem,out var rule))return null;
  if(!GetEquipment(row).Any(e=>e.EquipSlot==32&&e.ItemId==medal))return null;
  var bag=GetMedals(row);var source=bag.FirstOrDefault(i=>i.Slot==material&&i.Item==gem&&i.Count>0);if(source==null)return null;
  if((rule.Medals.Length>0||MedalDaphne.Data.Value.Flags.GetValueOrDefault(medal))&&!rule.Medals.Contains(medal))return null;
  var states=GetCraftState(row);var state=states.GetValueOrDefault(65568)??new CraftState(medal);var bytes=state.Gems.Length==16?Convert.FromHexString(state.Gems):new byte[8];
  if(BitConverter.ToInt16(bytes,socket*2)==gem-89999)return null;
  for(int i=0;i<4;i++)if(i!=socket){int old=BitConverter.ToInt16(bytes,i*2);if(old>0&&MedalDaphne.Data.Value.Gems.TryGetValue(old+89999,out var existing)&&existing.Attributes.Intersect(rule.Attributes).Any())return null;}
  BitConverter.GetBytes(checked((short)(gem-89999))).CopyTo(bytes,socket*2);states[65568]=state with{Gems=Convert.ToHexString(bytes)};bag.Remove(source);if(source.Count>1)bag.Add(source with{Count=source.Count-1});return CommitCharacterState(row,WithCraftState(WithMedals(row.StateJson,bag),states));
 }
 public sealed record NpcBuyResult(CharRow Row,int Slot,long Item,long Count);
 public NpcBuyResult? BuyDaphne(CharRow row,uint npc,uint shop,long item,uint quantity){
  if(npc!=30||shop!=33||quantity<1||quantity>65535||!MedalDaphne.Data.Value.Offers.TryGetValue(item,out var offer)||offer.Limits.Length>0||(offer.SinglePurchase&&quantity!=1)||row.Level<offer.MinimumPurchaseLevel)return null;
  var inv=GetInventory(row);long goldCost=checked(offer.Gold*quantity);if(goldCost>GetGold(row))return null;
  foreach(var cost in offer.Materials){if(cost.AccountCommon)return null;long amount=checked(cost.Amount*quantity);if(inv.Where(i=>i.ItemId==cost.Item).Sum(i=>i.Count)<amount)return null;foreach(var src in inv.Where(i=>i.ItemId==cost.Item).ToArray()){int n=(int)Math.Min(amount,src.Count);ConsumeFromSlot(inv,src.Slot,src.ItemId,n);amount-=n;if(amount==0)break;}}
  var old=inv.FirstOrDefault(i=>i.ItemId==item);int slot=old.ItemId>0?old.Slot:FirstFreeSlot(inv.Select(i=>i.Slot).ToHashSet(),CategoryRange(item).Start,CategoryRange(item).End);if(slot<0)return null;
  long total=checked(old.Count+quantity);if(total>int.MaxValue)return null;if(old.ItemId>0)inv.Remove(old);inv.Add((slot,item,total));var saved=CommitCharacterState(row,WithGold(WithInventory(row.StateJson,inv),GetGold(row)-(int)goldCost));return saved==null?null:new(saved,slot,item,quantity);
 }
 public CharRow? EquipmentSockets(CharRow row,ushort slot,uint item,ushort material,(ushort Slot,uint Item,byte Socket)[]? entries){
  var inv=GetInventory(row);if(!inv.Any(i=>i.Slot==slot&&i.ItemId==item&&i.Count==1)||!MedalDaphne.Data.Value.Sockets.TryGetValue(EquipmentAdjustments.Part(item),out var types)||EquipmentMetadata.Rarity(item)<2)return null;
  var states=GetCraftState(row);var current=states.GetValueOrDefault(slot)??new CraftState(item);
  if(entries==null){if(current.Emblems!=null||!inv.Any(i=>i.Slot==material&&i.ItemId==2749124&&i.Count>0))return null;ConsumeFromSlot(inv,material,2749124,1);current=current with{Emblems=Enumerable.Repeat(uint.MaxValue,types.Length).ToArray()};}
  else{if(current.Emblems==null||current.Emblems.Length!=types.Length||entries.Length<1||entries.Length>2||entries.Select(i=>i.Socket).Distinct().Count()!=entries.Length)return null;var values=current.Emblems.ToArray();foreach(var e in entries){if(e.Socket>=types.Length||e.Slot==slot||!MedalDaphne.Data.Value.Emblems.TryGetValue(e.Item,out var colors)||(!colors.Contains(types[e.Socket])&&!colors.Contains("[M socket]"))||!inv.Any(i=>i.Slot==e.Slot&&i.ItemId==e.Item&&i.Count>0))return null;ConsumeFromSlot(inv,e.Slot,e.Item,1);values[e.Socket]=e.Item;}current=current with{Emblems=values};}
  states[slot]=current;return CommitCharacterState(row,WithCraftState(WithInventory(row.StateJson,inv),states));
 }
}
