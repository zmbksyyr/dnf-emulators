using System;using System.Linq;using System.Collections.Generic;using System.Text.Json;using System.Text.Json.Nodes;
namespace FreshRoot;
public static partial class DungeonRewards {
 public sealed record Gear(long Id,int Level,int Rarity,int Weight);
 private static readonly Lazy<Gear[]> Gears=new(()=>{using var f=PvfAssetCache.Open("FreshRoot.dungeon-rewards.json");return JsonSerializer.Deserialize<Gear[]>(f)!;});
 public static int ExploreGearPoints(long id)=>Gears.Value.FirstOrDefault(g=>g.Id==id)?.Rarity switch {4=>1,5=>50,_=>0};
 public static bool IsDropGear(long id) => id > 0 && !CharStore.IsRune(id) && !CharStore.IsTalisman(id)
    && (CharStore.IsKnownEquipment(id) || IsEquipment(id));
 // Same client encoding as the equipment adjustment ticket. Quantity remains one.
 public static uint NewQuality() => EncodeQuality(Random.Shared.Next(101));
 public static uint EncodeQuality(int percent) => percent == 100 ? 999999998u : 999999893u + (uint)percent;
 public static bool IsEquipment(long id)=>Gears.Value.Any(g=>g.Id==id)||QuestRewards.IsEquipment(id);
 // The full gear catalog also contains untranslated CHN templates. Keep it for
 // inventory classification, but never issue unresolved-name templates as cards.
 private static readonly Lazy<HashSet<long>> NamedCardItems=new(()=>{using var f=PvfAssetCache.Open("FreshRoot.card-reward-items.json")!;return JsonSerializer.Deserialize<HashSet<long>>(f)!;});
 public static uint Card(int level){var all=Gears.Value.Where(g=>g.Id<400000000&&g.Level<=level&&g.Rarity is 0 or 1 or 2&&NamedCardItems.Value.Contains(g.Id)&&EquipmentMetadata.WornSlot(g.Id) is >=11 and <=23).ToArray();if(all.Length==0)throw new System.IO.InvalidDataException("No named card rewards for level "+level);int top=all.Max(g=>g.Level);var pool=all.Where(g=>g.Level>=top-5).ToArray();return checked((uint)pool[Random.Shared.Next(pool.Length)].Id);}
 public static List<(long Item,long Count)> Wisdom(byte difficulty)=>PrepareWisdom(difficulty).Rewards;

}
public sealed partial class CharStore {
 public CharRow GrantDungeonLoot(CharRow expected,string key,List<(long Item,long Count)> rewards,int gold=0,int goldCost=0,uint groundQuality=0){
  var planned=PlanDungeonLoot(expected,key,rewards,gold,goldCost,groundQuality);
  if(planned==null || ReferenceEquals(planned,expected))return planned;
  return CommitCharacterState(expected,planned.StateJson);
 }
 internal static CharRow PlanDungeonLoot(CharRow expected,string key,List<(long Item,long Count)> rewards,int gold=0,int goldCost=0,uint groundQuality=0){
  var state=JsonNode.Parse(expected.StateJson)!.AsObject();var receipts=state["dungeon_reward_receipts"]?.DeepClone() as JsonObject??new JsonObject();if(receipts.ContainsKey(key))return expected;
  if(gold<0 || goldCost<0 || GetGold(expected)<goldCost || (long)GetGold(expected)+gold-goldCost>int.MaxValue)return null;
  var craft=GetCraftState(expected);bool rolled=false;
  var inv=GetInventory(expected);var durability=GetDurability(expected);var special=GetTalismanItems(expected);
  List<PetItem>? pets=null;
  foreach(var reward in rewards){if(reward.Count<=0)return null;
   if(IsPetGrant(reward.Item)){
    pets??=PetInventory.Read(expected);
    if(!TryPlacePet(pets,reward.Item,reward.Count,out _))return null;
    continue;
   }
   if(IsTalisman(reward.Item))return null; // Talisman sockets require the dedicated generator.
   if(IsRune(reward.Item)){
    const int start=80,end=319;
    if(reward.Count>end-start+1)return null;
    for(int i=0;i<reward.Count;i++){int runeSlot=FirstFreeSlot(special.Select(x=>x.Slot).ToHashSet(),start,end);if(runeSlot<0)return null;special.Add(new TalismanItem(runeSlot,checked((uint)reward.Item),new byte[3]));}continue;
   }
   bool gear=DungeonRewards.IsDropGear(reward.Item);int limit=DungeonRewards.StoryStackLimit(reward.Item);
   if(limit!=int.MaxValue && reward.Count>limit)return null;
   int existing=gear?-1:inv.FindIndex(i=>i.ItemId==reward.Item && (limit==int.MaxValue || i.Count<=limit-reward.Count));if(existing>=0){var old=inv[existing];inv[existing]=(old.Slot,old.ItemId,checked(old.Count+reward.Count));continue;}
   if(gear && reward.Count!=1)return null;
   var range=gear?(Start:9,End:32+GetExpansionExtraSlots(expected)):CategoryRange(reward.Item);int slot=FirstFreeSlot(inv.Select(i=>i.Slot).ToHashSet(),range.Start,range.End);if(slot<0)return null;inv.Add((slot,reward.Item,reward.Count));if(gear){
    durability[slot]=RepairCatalog.MaxDurability((int)reward.Item);
    craft[slot]=new CraftState(reward.Item,Quality:groundQuality!=0 && rewards.Count==1 ? groundQuality : DungeonRewards.NewQuality());
    rolled=true;
  }
  }
  var json=WithInventory(expected.StateJson,inv);
  if(pets!=null)json=PetInventory.Write(json,PetInventory.NormalizeSeeds(pets));
  if(rolled)json=WithCraftState(json,craft);foreach(var item in durability)json=WithDurability(json,item.Key,item.Value);state=JsonNode.Parse(json)!.AsObject();if(gold>0||goldCost>0)state["gold"]=GetGold(expected)+gold-goldCost;state["talisman_inventory"]=JsonSerializer.SerializeToNode(special);if(key.StartsWith("raid-final:",StringComparison.Ordinal)||key.StartsWith("raid-p1:",StringComparison.Ordinal)){
   if(state["raid_pending"] is not JsonObject pending || !pending.Remove(key))return null;
   if(pending.Count==0)state.Remove("raid_pending");
  }
  receipts[key]=true;state["dungeon_reward_receipts"]=receipts;return expected with {StateJson=state.ToJsonString()};
 }
}
