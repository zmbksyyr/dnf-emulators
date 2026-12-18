using System;
using System.Linq;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Security.Cryptography;
namespace FreshRoot;
public sealed partial class CharStore {
 public sealed record TalismanItem(int Slot,uint Item,byte[] Sockets);
 private sealed record BoxReward(uint Id,string[] Jobs,int[] Grows,int Level);
 private static readonly Lazy<BoxReward[]> TalismanBoxPool=new(()=>{using var input=typeof(CharStore).Assembly.GetManifestResourceStream("FreshRoot.talisman-box-pool.json")!;return JsonSerializer.Deserialize<BoxReward[]>(input)!;});
 private static readonly Lazy<BoxReward[]> SaintTalismanBoxPool=new(()=>{using var input=typeof(CharStore).Assembly.GetManifestResourceStream("FreshRoot.saint-talisman-box-pool.json")!;return JsonSerializer.Deserialize<BoxReward[]>(input)!;});
 private static readonly string[] BoxJobs={"swordman","fighter","gunner","mage","priest","at gunner","thief","at fighter","at mage","demonic swordman","creator mage","at swordman","knight","demonic lancer","at priest","gun blader"};
 public static List<TalismanItem> GetTalismanItems(CharRow row){var data=JsonNode.Parse(row.StateJson)?["talisman_inventory"];return data==null?new():JsonSerializer.Deserialize<List<TalismanItem>>(data.ToJsonString())!;}
 public static readonly HashSet<long> RuneStoneBoxIds = new() { 10317422, 10329039, 490026412, 10321127, 10310787 };
 public (CharRow Row,TalismanItem Reward,long Remaining,long SourceItemId) OpenGuideTalismanBox(CharRow expected,int sourceSlot){
  if(expected==null||expected.Job<0||expected.Job>=BoxJobs.Length)return(null,null,0,0);
  var inventory=GetInventory(expected);
  int at=inventory.FindIndex(i=>i.Slot==sourceSlot&&(i.ItemId==490014161||i.ItemId==10317420||RuneStoneBoxIds.Contains(i.ItemId))&&i.Count>0);
  if(at<0)return(null,null,0,0);
  var source=inventory[at];
  var bag=GetTalismanItems(expected);
  TalismanItem reward;
  if(RuneStoneBoxIds.Contains(source.ItemId)){
   int slot=Enumerable.Range(80,240).FirstOrDefault(i=>bag.All(b=>b.Slot!=i),-1);
   if(slot<0)return(null,null,0,0);
   uint runeId=EvildomBossRewards.DrawRandomRune(Random.Shared);
   reward=new TalismanItem(slot,runeId,new byte[3]);
  }else{
   var candidates=(source.ItemId==10317420?SaintTalismanBoxPool.Value:TalismanBoxPool.Value).Where(i=>i.Level<=expected.Level&&(i.Jobs.Contains("all")||i.Jobs.Contains(BoxJobs[expected.Job]))&&(i.Grows.Length==0||i.Grows.Contains(GetGrowType(expected)&15))).ToArray();if(candidates.Length==0)return(null,null,0,0);
   int slot=Enumerable.Range(0,80).FirstOrDefault(i=>bag.All(b=>b.Slot!=i),-1);if(slot<0)return(null,null,0,0);
   // PVF family1/mode3: own profession 10000, rarity2 10000. Each item is
   // independent; three distinct socket camps come from runesystem.etc (1..5).
   var camps=new byte[]{1,2,3,4,5};for(int i=0;i<3;i++){int j=RandomNumberGenerator.GetInt32(i,5);(camps[i],camps[j])=(camps[j],camps[i]);}
   reward=new TalismanItem(slot,candidates[RandomNumberGenerator.GetInt32(candidates.Length)].Id,camps.Take(3).ToArray());
  }
  bag.Add(reward);
  inventory.RemoveAt(at);long remaining=source.Count-1;if(remaining>0)inventory.Add((source.Slot,source.ItemId,remaining));
  var root=JsonNode.Parse(WithInventory(expected.StateJson,inventory)).AsObject();root["talisman_inventory"]=JsonSerializer.SerializeToNode(bag);
  var saved=CommitCharacterState(expected,root.ToJsonString());return(saved,saved==null?null:reward,remaining,source.ItemId);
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
