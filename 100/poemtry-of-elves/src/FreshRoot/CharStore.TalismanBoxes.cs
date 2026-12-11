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
 private static readonly string[] BoxJobs={"swordman","fighter","gunner","mage","priest","at gunner","thief","at fighter","at mage","demonic swordman","creator mage","at swordman","knight","demonic lancer","at priest","gun blader"};
 public static List<TalismanItem> GetTalismanItems(CharRow row){var data=JsonNode.Parse(row.StateJson)?["talisman_inventory"];return data==null?new():JsonSerializer.Deserialize<List<TalismanItem>>(data.ToJsonString())!;}
 public (CharRow Row,TalismanItem Reward,long Remaining) OpenGuideTalismanBox(CharRow expected,int sourceSlot){
  if(expected==null||expected.Job<0||expected.Job>=BoxJobs.Length)return(null,null,0);
  var inventory=GetInventory(expected);int at=inventory.FindIndex(i=>i.Slot==sourceSlot&&i.ItemId==490014161&&i.Count>0);if(at<0)return(null,null,0);
  var candidates=TalismanBoxPool.Value.Where(i=>i.Level<=expected.Level&&(i.Jobs.Contains("all")||i.Jobs.Contains(BoxJobs[expected.Job]))&&(i.Grows.Length==0||i.Grows.Contains(GetGrowType(expected)&15))).ToArray();if(candidates.Length==0)return(null,null,0);
  var bag=GetTalismanItems(expected);int slot=Enumerable.Range(0,80).FirstOrDefault(i=>bag.All(b=>b.Slot!=i),-1);if(slot<0)return(null,null,0);
  // PVF family1/mode3: own profession 10000, rarity2 10000. Each item is
  // independent; three distinct socket camps come from runesystem.etc (1..5).
  var camps=new byte[]{1,2,3,4,5};for(int i=0;i<3;i++){int j=RandomNumberGenerator.GetInt32(i,5);(camps[i],camps[j])=(camps[j],camps[i]);}
  var reward=new TalismanItem(slot,candidates[RandomNumberGenerator.GetInt32(candidates.Length)].Id,camps.Take(3).ToArray());bag.Add(reward);
  var source=inventory[at];inventory.RemoveAt(at);long remaining=source.Count-1;if(remaining>0)inventory.Add((source.Slot,source.ItemId,remaining));
  var root=JsonNode.Parse(WithInventory(expected.StateJson,inventory)).AsObject();root["talisman_inventory"]=JsonSerializer.SerializeToNode(bag);
  var saved=CommitCharacterState(expected,root.ToJsonString());return(saved,saved==null?null:reward,remaining);
 }
 public static List<TalismanItem> GetWornTalismans(CharRow row){var data=JsonNode.Parse(row.StateJson)?["worn_talisman"];return data==null?new():JsonSerializer.Deserialize<List<TalismanItem>>(data.ToJsonString())!;}
 public CharRow CommitTalismanMove(CharRow expected,List<TalismanItem> bag,List<TalismanItem> worn){
  var root=JsonNode.Parse(expected.StateJson).AsObject();
  root["talisman_inventory"]=JsonSerializer.SerializeToNode(bag);
  root["worn_talisman"]=JsonSerializer.SerializeToNode(worn);
  return CommitCharacterState(expected,root.ToJsonString());
 }
}
