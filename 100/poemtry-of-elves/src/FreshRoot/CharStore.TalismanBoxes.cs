using System;
using System.Linq;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Security.Cryptography;
namespace FreshRoot;
public sealed partial class CharStore {
 public sealed record TalismanItem(int Slot,uint Item,byte[] Sockets);
 private sealed record BoxReward(uint Id,string[] Jobs,int[] Grows,int Level){ public int Rarity {get;init;} }
 private static Lazy<BoxReward[]> TalismanBoxPool=new(LoadTalismanPool, true);
 private static Lazy<BoxReward[]> SaintTalismanBoxPool=new(LoadSaintTalismanPool, true);
 private static readonly string[] BoxJobs={"swordman","fighter","gunner","mage","priest","at gunner","thief","at fighter","at mage","demonic swordman","creator mage","at swordman","knight","demonic lancer","at priest","gun blader"};
 public static List<TalismanItem> GetTalismanItems(CharRow row){var data=JsonNode.Parse(row.StateJson)?["talisman_inventory"];return data==null?new():JsonSerializer.Deserialize<List<TalismanItem>>(data.ToJsonString())!;}
 public static readonly HashSet<long> RuneStoneBoxIds = new() { 10317422, 10329039, 490026412, 10321127, 10310787 };
 public (CharRow Row,TalismanItem Reward,long Remaining,long SourceItemId) OpenGuideTalismanBox(CharRow expected,int sourceSlot){
  if(expected==null||expected.Job<0||expected.Job>=BoxJobs.Length)return(null,null,0,0);
  var catalog=RuneBoxCatalog.Value;
  if(catalog==null)return(null,null,0,0);
  var inventory=GetInventory(expected);
  int at=inventory.FindIndex(i=>i.Slot==sourceSlot&&i.Count>0&&catalog.Boxes.ContainsKey(i.ItemId));
  if(at<0)return(null,null,0,0);
  var source=inventory[at];
  var def=catalog.Boxes[source.ItemId];
  var choice=RuneBoxCatalog.GetChoice(def.Family,def.Mode);
  if(choice==null)return(null,null,0,0);
  var bag=GetTalismanItems(expected);
  string job=BoxJobs[expected.Job];int grow=GetGrowType(expected)&15;
  bool ownBranch=choice.JobWeight>=10000||(choice.JobWeight>0&&RandomNumberGenerator.GetInt32(10000)<choice.JobWeight);
  int[] rarities=OrderedBoxRarities(choice);
  TalismanItem reward;
  if(def.Family==0){
   int slot=Enumerable.Range(80,240).FirstOrDefault(i=>bag.All(b=>b.Slot!=i),-1);
   if(slot<0)return(null,null,0,0);
   uint? runeId=DrawBoxRune(rarities,ownBranch,job,grow);
   if(runeId==null)return(null,null,0,0);
   reward=new TalismanItem(slot,runeId.Value,new byte[3]);
  }else if(def.Family is 1 or 2){
   int slot=Enumerable.Range(0,80).FirstOrDefault(i=>bag.All(b=>b.Slot!=i),-1);
   if(slot<0)return(null,null,0,0);
   uint? talismanId=DrawBoxTalisman(def.Family,expected,job,grow,rarities,ownBranch);
   if(talismanId==null)return(null,null,0,0);
   // PVF runesystem.etc camp 1..5: each talisman rolls 3 distinct socket camps.
   var camps=new byte[]{1,2,3,4,5};for(int i=0;i<3;i++){int j=RandomNumberGenerator.GetInt32(i,5);(camps[i],camps[j])=(camps[j],camps[i]);}
   reward=new TalismanItem(slot,talismanId.Value,camps.Take(3).ToArray());
  }else return(null,null,0,0);
  bag.Add(reward);
  inventory.RemoveAt(at);long remaining=source.Count-1;if(remaining>0)inventory.Add((source.Slot,source.ItemId,remaining));
  var root=JsonNode.Parse(WithInventory(expected.StateJson,inventory)).AsObject();root["talisman_inventory"]=JsonSerializer.SerializeToNode(bag);
  var saved=CommitCharacterState(expected,root.ToJsonString());return(saved,saved==null?null:reward,remaining,source.ItemId);
 }
 private static int[] OrderedBoxRarities(RuneBoxCatalog.Choice choice){
  var positive=choice.Pools.Where(p=>p.Weight>0).ToArray();
  int first;
  if(positive.Length==0)first=choice.Pools[RandomNumberGenerator.GetInt32(choice.Pools.Length)].Rarity;
  else{
   int total=positive.Sum(p=>p.Weight);int roll=RandomNumberGenerator.GetInt32(total);first=positive[^1].Rarity;
   foreach(var p in positive){if(roll<p.Weight){first=p.Rarity;break;}roll-=p.Weight;}
  }
  return new[]{first}.Concat(choice.Pools.Select(p=>p.Rarity).Where(r=>r!=first).Distinct()).ToArray();
 }
 private static uint? DrawBoxRune(int[] rarities,bool ownBranch,string job,int grow){
  foreach(int rarity in rarities){
   var ids=EvildomBossRewards.ItemsForRarity(rarity);
   if(ids.Length==0)continue;
   if(ownBranch){
    var own=ids.Where(id=>RuneJobMatches((uint)id,job,grow)).ToArray();
    if(own.Length>0)return (uint)own[RandomNumberGenerator.GetInt32(own.Length)];
   }
   return (uint)ids[RandomNumberGenerator.GetInt32(ids.Length)];
  }
  return null;
 }
 private static bool RuneJobMatches(uint itemId,string job,int grow){
  var meta=RuneBoxCatalog.RuneMeta(itemId);
  if(meta==null)return false;
  if(!string.IsNullOrEmpty(meta.Job)&&meta.Job!=job)return false;
  if(meta.Grow>0&&meta.Grow!=grow)return false;
  return true;
 }
 private static uint? DrawBoxTalisman(int family,CharRow expected,string job,int grow,int[] rarities,bool ownBranch){
  var pool=family==2?SaintTalismanBoxPool.Value:TalismanBoxPool.Value;
  if(pool.Length==0)return null;
  foreach(int rarity in rarities){
   var rarityPool=pool.Where(i=>i.Rarity==0||i.Rarity==rarity).ToArray();
   if(rarityPool.Length==0)continue;
   var levelPool=rarityPool.Where(i=>i.Level<=expected.Level).ToArray();
   if(levelPool.Length>0)rarityPool=levelPool;
   BoxReward[] candidates=rarityPool;
   if(ownBranch){
    var own=rarityPool.Where(i=>(i.Jobs.Contains("all")||i.Jobs.Contains(job))&&(i.Grows.Length==0||i.Grows.Contains(grow))).ToArray();
    if(own.Length>0)candidates=own;
   }
   if(candidates.Length>0)return candidates[RandomNumberGenerator.GetInt32(candidates.Length)].Id;
  }
  return null;
 }
 public (CharRow Row,TalismanItem Reward,bool Upgraded) CompoundRuneOrTalisman(CharRow expected,byte mode,ushort[] sourceSlots){
  if(expected==null||expected.Job<0||expected.Job>=BoxJobs.Length||sourceSlots==null||sourceSlots.Length==0)return(null,null,false);
  var distinct=sourceSlots.Distinct().ToArray();
  if(distinct.Length!=sourceSlots.Length)return(null,null,false);
  var bag=GetTalismanItems(expected);
  var sources=new List<TalismanItem>();
  foreach(var sl in distinct){
   var found=bag.FirstOrDefault(b=>b.Slot==sl);
   if(found==null)return(null,null,false);
   sources.Add(found);
  }
  bool isRune=sources.All(x=>(x.Slot>=80&&x.Slot<320)&&IsRune(x.Item));
  bool isTalisman=sources.All(x=>x.Slot<80&&IsTalisman(x.Item));
  if(!isRune&&!isTalisman)return(null,null,false);
  if(sources.Count!=3 || (isRune && sources.Select(x=>EvildomBossRewards.RuneRarity(x.Item)).Distinct().Count()!=1))return(null,null,false);
  foreach(var src in sources)bag.Remove(src);
  bool upgraded=false;
  TalismanItem reward;
  if(isRune){
   int slot=Enumerable.Range(80,240).FirstOrDefault(i=>bag.All(b=>b.Slot!=i),-1);
   if(slot<0)return(null,null,false);
   int baseRarity=sources.Max(x=>EvildomBossRewards.RuneRarity(x.Item));
   int targetRarity=baseRarity;
   if(baseRarity<EvildomBossRewards.MaxRuneRarity&&RandomNumberGenerator.GetInt32(100)<35){targetRarity=baseRarity+1;upgraded=true;}
   uint runeId=EvildomBossRewards.DrawRune(targetRarity,Random.Shared);
   reward=new TalismanItem(slot,runeId,new byte[3]);
  }else{
   int slot=Enumerable.Range(0,80).FirstOrDefault(i=>bag.All(b=>b.Slot!=i),-1);
   if(slot<0)return(null,null,false);
   var pool=mode==1
    ? TalismanBoxPool.Value.Where(i=>i.Level<=expected.Level&&(i.Jobs.Contains("all")||i.Jobs.Contains(BoxJobs[expected.Job]))&&(i.Grows.Length==0||i.Grows.Contains(GetGrowType(expected)&15))).ToArray()
    : TalismanBoxPool.Value.Where(i=>i.Level<=expected.Level).ToArray();
   if(pool.Length==0)pool=TalismanBoxPool.Value;
   var camps=new byte[]{1,2,3,4,5};for(int i=0;i<3;i++){int j=RandomNumberGenerator.GetInt32(i,5);(camps[i],camps[j])=(camps[j],camps[i]);}
   reward=new TalismanItem(slot,pool[RandomNumberGenerator.GetInt32(pool.Length)].Id,camps.Take(3).ToArray());
  }
  bag.Add(reward);
  var root=JsonNode.Parse(expected.StateJson).AsObject();
  root["talisman_inventory"]=JsonSerializer.SerializeToNode(bag);
  var saved=CommitCharacterState(expected,root.ToJsonString());
  return(saved,saved==null?null:reward,upgraded);
 }
 public (CharRow Row,List<(ushort Slot,uint Item,bool Upgraded)> Awards) AutomaticCompoundRunes(CharRow expected,byte family,byte mode,int rarity){
  var awards=new List<(ushort,uint,bool)>();
  if(expected==null||expected.Job<0||expected.Job>=BoxJobs.Length)return(null,awards);
  var bag=GetTalismanItems(expected);
  bool isTalisman=family==1;
  var matching=isTalisman
   ? bag.Where(x=>x.Slot<80&&IsTalisman(x.Item)).OrderBy(x=>x.Slot).ToList()
   : bag.Where(x=>((x.Slot>=80&&x.Slot<320)&&IsRune(x.Item))&&EvildomBossRewards.RuneRarity(x.Item)==rarity).OrderBy(x=>x.Slot).ToList();
  int groups=matching.Count/3;
  if(groups<=0)return(null,awards);
  for(int g=0;g<groups;g++){
   var batch=matching.GetRange(g*3,3);
   foreach(var src in batch)bag.Remove(src);
   bool upgraded=false;
   TalismanItem reward;
   if(!isTalisman){
    int slot=Enumerable.Range(80,240).FirstOrDefault(i=>bag.All(b=>b.Slot!=i),-1);
    if(slot<0)break;
    int targetRarity=rarity;
    if(rarity<EvildomBossRewards.MaxRuneRarity&&RandomNumberGenerator.GetInt32(100)<35){targetRarity=rarity+1;upgraded=true;}
    uint runeId=EvildomBossRewards.DrawRune(targetRarity,Random.Shared);
    reward=new TalismanItem(slot,runeId,new byte[3]);
   }else{
    int slot=Enumerable.Range(0,80).FirstOrDefault(i=>bag.All(b=>b.Slot!=i),-1);
    if(slot<0)break;
    var pool=mode==1
     ? TalismanBoxPool.Value.Where(i=>i.Level<=expected.Level&&(i.Jobs.Contains("all")||i.Jobs.Contains(BoxJobs[expected.Job]))&&(i.Grows.Length==0||i.Grows.Contains(GetGrowType(expected)&15))).ToArray()
     : TalismanBoxPool.Value.Where(i=>i.Level<=expected.Level).ToArray();
    if(pool.Length==0)pool=TalismanBoxPool.Value;
    var camps=new byte[]{1,2,3,4,5};for(int i=0;i<3;i++){int j=RandomNumberGenerator.GetInt32(i,5);(camps[i],camps[j])=(camps[j],camps[i]);}
    reward=new TalismanItem(slot,pool[RandomNumberGenerator.GetInt32(pool.Length)].Id,camps.Take(3).ToArray());
   }
   bag.Add(reward);
   awards.Add(((ushort)reward.Slot,reward.Item,upgraded));
  }
  if(awards.Count==0)return(null,awards);
  var root=JsonNode.Parse(expected.StateJson).AsObject();
  root["talisman_inventory"]=JsonSerializer.SerializeToNode(bag);
  var saved=CommitCharacterState(expected,root.ToJsonString());
  return(saved,awards);
 }
 public static List<TalismanItem> GetWornTalismans(CharRow row){var data=JsonNode.Parse(row.StateJson)?["worn_talisman"];return data==null?new():JsonSerializer.Deserialize<List<TalismanItem>>(data.ToJsonString())!;}
 public CharRow CommitTalismanMove(CharRow expected,List<TalismanItem> bag,List<TalismanItem> worn){
  var root=JsonNode.Parse(expected.StateJson).AsObject();
  root["talisman_inventory"]=JsonSerializer.SerializeToNode(bag);
  root["worn_talisman"]=JsonSerializer.SerializeToNode(worn);
  return CommitCharacterState(expected,root.ToJsonString());
 }
}
