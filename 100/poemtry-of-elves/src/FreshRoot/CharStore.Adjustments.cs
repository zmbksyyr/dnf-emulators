using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text.Json;
namespace FreshRoot;

public static class EquipmentAdjustments {
 public sealed record QualityRule(int MinimumPercent,int MaximumPercent,int MinimumLevel,string[] Jobs,string[] Parts,int[] ExcludedRarities,int MinimumItemLevel,int MaximumItemLevel,int Kind,int RequiredRarity);
 public sealed record Catalog(Dictionary<long,QualityRule> Quality,Dictionary<long,byte[][]> Myth,Dictionary<long,long[]> Texture,Dictionary<int,Dictionary<long,int>> TextureCosts);
 public static readonly Lazy<Catalog> Data=new(()=>{using var f=typeof(EquipmentAdjustments).Assembly.GetManifestResourceStream("FreshRoot.equipment-adjustments.json")!;return JsonSerializer.Deserialize<Catalog>(f)!;});
 public static string Part(long item) => CharStore.WornSlotForEquipment(item) switch {11=>"[weapon]",12=>"[shoulder]",13=>"[coat]",14=>"[waist]",15=>"[pants]",16=>"[shoes]",18=>"[support]",19=>"[magic stone]",20=>"[earring]",21=>"[amulet]",22=>"[wrist]",23=>"[ring]",_=>""};
 public static bool Allowed(CharRow row,long source,long target) {
  if(!Data.Value.Quality.TryGetValue(source,out var r))return false;
  int level=EquipmentMetadata.Level(target),rarity=EquipmentMetadata.Rarity(target);
  return row.Level>=r.MinimumLevel && r.Jobs.Contains("[all]") && level>=r.MinimumItemLevel && level<=r.MaximumItemLevel && !r.ExcludedRarities.Contains(rarity) && (r.RequiredRarity<0||r.RequiredRarity==rarity) && (r.Parts.Length==0||r.Parts.Contains(Part(target)));
 }
}
public sealed partial class CharStore {
 private static void ConsumeFromSlot(List<(int Slot,long ItemId,long Count)> inv,int slot,long item,int count){int at=inv.FindIndex(i=>i.Slot==slot&&i.ItemId==item);if(at<0||inv[at].Count<count)throw new InvalidDataException("Adjustment material changed");var src=inv[at];inv.RemoveAt(at);if(src.Count>count)inv.Add((slot,item,src.Count-count));}
 public sealed record AdjustmentResult(CharRow Row,int Slot,int MaterialSlot,long Remaining);
 // Both equipment state and consumed materials are committed together.
 public AdjustmentResult? AdjustEquipment(CharRow expected,ushort op,ushort slot,uint requested,ushort materialSlot,byte option=0) {
  var inv=GetInventory(expected);var target=inv.FirstOrDefault(i=>i.Slot==slot);var material=inv.FirstOrDefault(i=>i.Slot==materialSlot);
  if(slot==materialSlot||target.ItemId<=0||material.ItemId<=0||target.Count!=1||material.Count<=0||!IsKnownEquipment(target.ItemId)||(requested!=0&&requested!=target.ItemId)||!EquipmentAdjustments.Allowed(expected,material.ItemId,target.ItemId))return null;
  var rule=EquipmentAdjustments.Data.Value.Quality[material.ItemId];var states=GetCraftState(expected);var current=states.GetValueOrDefault(slot)??new CraftState(target.ItemId);
  if(current.Item!=target.ItemId)current=new CraftState(target.ItemId);
  if(op==81) {
   if(rule.Kind==5)return null;
   int percent=rule.MinimumPercent<0?System.Security.Cryptography.RandomNumberGenerator.GetInt32(101):System.Security.Cryptography.RandomNumberGenerator.GetInt32(rule.MinimumPercent,rule.MaximumPercent+1);
   current=current with{Quality=percent==100?999999998u:999999893u+(uint)percent};
  } else if(op is 1733 or 1826) {
   if((op==1733&&rule.Kind!=0)||(op==1826&&rule.Kind!=5)||!EquipmentAdjustments.Data.Value.Myth.TryGetValue(target.ItemId,out var opts)||opts.Length==0||opts.Length>5||(op==1826&&option>=opts.Length))return null;
   var bytes=current.Myth.Length==10?Convert.FromHexString(current.Myth):new byte[5];
   if(current.Myth.Length!=10)for(int i=0;i<opts.Length;i++)bytes[i]=opts[i][0];
   for(int i=0;i<opts.Length;i++)if(op==1733||i!=option)bytes[i]=opts[i][System.Security.Cryptography.RandomNumberGenerator.GetInt32(opts[i].Length)];
   current=current with{Myth=Convert.ToHexString(bytes)};
  } else return null;
  states[slot]=current;ConsumeFromSlot(inv,materialSlot,material.ItemId,1);
  var saved=CommitCharacterState(expected,WithCraftState(WithInventory(expected.StateJson,inv),states));
  return saved==null?null:new(saved,slot,materialSlot,material.Count-1);
 }
 public AdjustmentResult? ChangeTexture(CharRow expected,ushort slot,byte texture,uint ticket) {
  var inv=GetInventory(expected);var target=inv.FirstOrDefault(i=>i.Slot==slot);
  if(target.ItemId<=0||target.Count!=1||texture>4||!EquipmentAdjustments.Data.Value.Texture.TryGetValue(target.ItemId,out var outputs)||outputs[texture]==target.ItemId)return null;
  var costs=new Dictionary<long,int>();int sourceSlot=-1;long remaining=0;
  if(ticket!=0) {
   if(ticket!=490710296||EquipmentMetadata.Level(target.ItemId)>100)return null;
   var source=inv.FirstOrDefault(i=>i.ItemId==ticket&&i.Count>0);if(source.ItemId==0)return null;sourceSlot=source.Slot;remaining=source.Count-1;ConsumeFromSlot(inv,source.Slot,ticket,1);
  }else costs=EquipmentAdjustments.Data.Value.TextureCosts[texture];
  int gold=GetGold(expected);foreach(var cost in costs){if(cost.Key==0){if(gold<cost.Value)return null;gold-=cost.Value;continue;}if(inv.Where(i=>i.ItemId==cost.Key).Sum(i=>i.Count)<cost.Value)return null;int left=cost.Value;foreach(var source in inv.Where(i=>i.ItemId==cost.Key).ToArray()){int n=(int)Math.Min(left,source.Count);ConsumeFromSlot(inv,source.Slot,source.ItemId,n);left-=n;if(left==0)break;}}
  long output=outputs[texture];int at=inv.FindIndex(i=>i.Slot==slot);inv[at]=(slot,output,1);
  var states=GetCraftState(expected);states[slot]=(states.GetValueOrDefault(slot)??new CraftState(target.ItemId)) with{Item=output};
  string state=WithGold(WithCraftState(WithInventory(expected.StateJson,inv),states),gold);
  var ability=GetChangeAbility(expected);if(ability.TryGetValue(slot,out var old))state=WithChangeAbility(state,slot,(uint)output,old.Packed);
  var saved=CommitCharacterState(expected,state);return saved==null?null:new(saved,slot,sourceSlot,remaining);
 }
}
