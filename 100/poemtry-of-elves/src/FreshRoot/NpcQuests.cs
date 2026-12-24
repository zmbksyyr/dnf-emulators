using System;
using System.Linq;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
namespace FreshRoot;
public static class NpcQuests {
 public sealed record Definition(uint Id,string Type,int[] Data);
 public const int CacheSchemaVersion=1;
 private static Lazy<Dictionary<uint,Definition>> Catalog=new(Load,true);
 public static void ResetForTests()=>Catalog=new Lazy<Dictionary<uint,Definition>>(Load,true);
 public static int Warmup()=>Catalog.Value.Count;
 private static Dictionary<uint,Definition> Load(){
  var cached=PvfModuleCache.LoadOrBuild<Definition[]>("npc-quests",CacheSchemaVersion,BuildFromPvf);
  if(cached!=null)return IncludeDimension(cached.ToDictionary(q=>q.Id));
  var a=typeof(NpcQuests).Assembly;using var f=a.GetManifestResourceStream(a.GetManifestResourceNames().Single(n=>n.EndsWith("npc-quests.json")));
  var map=JsonSerializer.Deserialize<Definition[]>(f).ToDictionary(q=>q.Id);
  return IncludeDimension(map);
 }
 private static Dictionary<uint,Definition> IncludeDimension(Dictionary<uint,Definition> map){
  map[8891]=new(8891,"`[meet npc]`",[400001346]);map[8892]=new(8892,"`[meet npc]`",[400001345]);map[8893]=new(8893,"`[meet npc]`",[400001345]);
  map.Remove(12451); // Handled by the Blade story trigger on both data paths.
  return map;
 }
 private static Definition[]? BuildFromPvf(){
  if(!PvfResources.TryGetList("list/quest.lst",out var list))return null;
  var result=new List<Definition>();
  foreach(var kv in list){
   if(!PvfResources.TryRead(kv.Value,out var text))continue;
   string type=Section(text,"type");
   if(type!="`[meet npc]`"&&type!="`[seek n meet npc]`")continue;
   string data=SectionRaw(text,"int data");
   var nums=new List<int>();
   foreach(var part in data.Split((char[])null,StringSplitOptions.RemoveEmptyEntries))
    if(int.TryParse(part,out int n))nums.Add(n);
   result.Add(new Definition(kv.Key,type,nums.ToArray()));
  }
  return result.Count>0?result.ToArray():null;
 }
 private static string Section(string text,string tag){
  var m=System.Text.RegularExpressions.Regex.Match(text,"(?im)^\\["+System.Text.RegularExpressions.Regex.Escape(tag)+@"\]\s*\r?\n([^\r\n]*)");
  return m.Success?m.Groups[1].Value.Trim():"";
 }
 private static string SectionRaw(string text,string tag){
  var m=System.Text.RegularExpressions.Regex.Match(text,"(?im)^\\["+System.Text.RegularExpressions.Regex.Escape(tag)+@"\]\s*\r?\n([\s\S]*?)(?=^\[(?:/"+System.Text.RegularExpressions.Regex.Escape(tag)+@"|[^\]]+)\]\s*$|\z)");
  return m.Success?m.Groups[1].Value.Trim():"";
 }
 public static bool Handles(uint id)=>Catalog.Value.ContainsKey(id);
 public static bool Eligible(CharRow row,uint id)=>row!=null&&Handles(id)&&QuestCatalog.CharacterEligible(row,id)&&CharStore.GetAcceptedQuests(row).Contains(id)&&!CharStore.GetCompletedQuests(row).Contains(id);
 public static uint Remaining(CharRow row,uint id){
  var q=Catalog.Value[id];int count=(q.Data.Length-1)/2;uint mask=0;
  long missing=0;for(int i=0;i<count;i++)missing+=Math.Max(0,q.Data[i*2+1]-QuestCollectionDrops.Held(row,q.Data[i*2]));mask=(uint)Math.Min(511,missing);
  if(!AwakeningDialogue.Ready(row,id))mask|=1u<<(count==0?0:9);
  return mask;
 }
 public static int[] Items(uint id)=>Catalog.Value[id].Data.SkipLast(1).ToArray();
}
public sealed partial class CharStore {
 public CharRow MeetQuestNpc(CharRow row,uint id){
  if(!NpcQuests.Eligible(row,id))return null;
  if(AwakeningDialogue.Ready(row,id))return row;
  var root=JsonNode.Parse(row.StateJson).AsObject();var flags=root["npc_quest_ready"] as JsonObject??new JsonObject();flags[id.ToString()]=true;root["npc_quest_ready"]=flags;
  return CommitCharacterState(row,root.ToJsonString());
 }
 public CharRow ResetQuestNpc(CharRow row,uint id){
  var root=JsonNode.Parse(row.StateJson).AsObject();(root["npc_quest_ready"] as JsonObject)?.Remove(id.ToString());return CommitCharacterState(row,root.ToJsonString());
 }
 public (CharRow Row,List<(int Slot,long Item,long Count)> Updates) FinishQuestNpc(CharRow row,uint id){
  if(WorldTreeStory.Handles(id))return FinishWorldTreeStory(row,id);
  var updates=new List<(int Slot,long Item,long Count)>();if(!NpcQuests.Eligible(row,id)||NpcQuests.Remaining(row,id)!=0)return(null,updates);
  var inv=GetInventory(row);var data=NpcQuests.Items(id);
  for(int j=0;j<data.Length;j+=2){long left=data[j+1];for(int i=inv.Count-1;i>=0&&left>0;i--)if(inv[i].ItemId==data[j]){var item=inv[i];long used=Math.Min(left,item.Count);left-=used;inv.RemoveAt(i);if(item.Count>used)inv.Add((item.Slot,item.ItemId,item.Count-used));updates.Add((item.Slot,item.Count>used?item.ItemId:4294967295L,item.Count-used));}if(left>0)return(null,new());}
  if(id==8893 && !BladeSongGrant(inv,490025141,1,updates,GetExpansionExtraSlots(row)))return(null,new());
  if(!PlanGuideReward(row,id,inv,updates))return(null,new());
  var state=WithCompletedQuests(WithAcceptedQuests(WithInventory(row.StateJson,inv),GetAcceptedQuests(row).Where(q=>q!=id).ToList()),GetCompletedQuests(row).Append(id).Distinct().ToList());
  var root=JsonNode.Parse(state).AsObject();MarkGuideReward(root,id);(root["npc_quest_ready"] as JsonObject)?.Remove(id.ToString());var changed=ApplyClassQuest(row,id,root.ToJsonString());
  var saved=changed==null?null:CommitCharacterState(row,changed);return(saved,saved==null?new():updates);
 }
}

