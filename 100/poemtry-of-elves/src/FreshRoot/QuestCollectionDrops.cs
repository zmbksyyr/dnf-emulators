using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
namespace FreshRoot;
public static class QuestCollectionDrops {
 public sealed record Definition(uint Id,int[] Requirements,int[] Dungeons,int[][] Rules);
 private static readonly Lazy<Dictionary<uint,Definition>> Catalog=new(()=>{
  var asm=typeof(QuestCollectionDrops).Assembly;using var file=PvfAssetCache.Open("FreshRoot.quest-collection-drops.json");
  var entries=JsonSerializer.Deserialize<Definition[]>(file).ToDictionary(q=>q.Id);
  foreach(var (id,r) in QuestSeries.Catalog)
   if(r.Mode=="collect")entries.TryAdd(id,new Definition(id,r.Args,r.Dungeons,r.Rules));
  foreach(var (id,item,count) in ExpertJobs.Collections)
   entries[id]=new Definition(id,new[]{item,count},Array.Empty<int>(),Array.Empty<int[]>());
  entries[3473]=new Definition(3473,new[]{(int)CharStore.DestructionFragment,3},Array.Empty<int>(),Array.Empty<int[]>());
  // Character equipment follow-ups require existing clear cubes, no NPC meeting.
  foreach(var (id,cubes) in new[]{(676u,100),(677u,200),(2711u,300)})
   entries[id]=new Definition(id,[3037,cubes],[],[]);
  return entries;
 });
 // Use the same collection rules as GrantQuestCollections when PVF has no tab metadata.
 private static readonly Lazy<HashSet<long>> DropItems = new(() =>
  Catalog.Value.Values.SelectMany(q => q.Rules).Where(r => r.Length >= 5 && r[4] > 0)
   .Select(r => (long)r[4]).ToHashSet());
 internal static bool IsQuestStack(long item) => item is 4365 or 4726 or 4727 || DropItems.Value.Contains(item);
 public static bool Handles(uint quest)=>Catalog.Value.ContainsKey(quest);
 public static Definition Get(uint quest)=>Catalog.Value.GetValueOrDefault(quest);
 public static Dictionary<long,long> Required(Definition q) {
  var result=new Dictionary<long,long>();for(int i=0;i<q.Requirements.Length;i+=2)result[q.Requirements[i]]=result.GetValueOrDefault(q.Requirements[i])+q.Requirements[i+1];return result;
 }
 public static long Held(CharRow row,long item)=>item==0?CharStore.GetGold(row):CharStore.GetInventory(row).Where(i=>i.ItemId==item).Sum(i=>i.Count);
 public static uint Remaining(CharRow row,uint quest) {
  var q=Get(quest);if(q==null)return 1;var required=Required(q);uint mask=0;
  for(int i=0;i<q.Requirements.Length;i+=2)if(Held(row,q.Requirements[i])<required[q.Requirements[i]])mask|=1u<<(i/2);
  return mask;
 }
 public static bool Matches(Definition q,int[] r,uint dungeon,int difficulty,uint code,int kind) {
  bool destinations=q.Dungeons.Length==0;
  for(int i=0;i+1<q.Dungeons.Length;i+=2)if(q.Dungeons[i]==dungeon&&(q.Dungeons[i+1]<0||difficulty>=q.Dungeons[i+1]))destinations=true;
  return destinations&&r[0]==code&&r[1]==kind&&(r[2]==-1||r[2]==dungeon)&&(r[3]<0||difficulty>=r[3]);
 }
}
public sealed partial class CharStore {
 internal (CharRow Row,int Slot) AcceptChalice(CharRow row) {
  if(!QuestCatalog.CanRequestStory(row,5654) || GetCompletedQuests(row).Contains(5654u))return(null,-1);
  var bag=GetInventory(row);
  int slot=-1;
  if(!bag.Any(i=>i.ItemId==4365 && i.Count>0)){
   slot=FirstFreeSlot(bag.Select(i=>i.Slot).ToHashSet(),177,232);
   if(slot<0)return(null,-1);
   bag.Add((slot,4365,1));
  }
  string state=WithAcceptedQuests(WithInventory(row.StateJson,bag),GetAcceptedQuests(row).Append(5654u).Distinct().ToList());
  return(CommitCharacterState(row,state),slot);
 }
 public (CharRow Row,List<(int Slot,long Item,long Count)> Updates) GrantQuestCollections(CharRow expected,uint dungeon,int difficulty,uint code,int kind=1,Func<int> draw=null,bool growthActive=false,bool helperActive=false) {
  var updates=new Dictionary<int,(int Slot,long Item,long Count)>();if(expected==null||difficulty<0||difficulty>4)return(null,new());
  var inv=GetInventory(expected);bool changed=false;
  foreach(uint id in GetAcceptedQuests(expected).Distinct()) {
   var q=QuestCollectionDrops.Get(id);if(q==null||!QuestCatalog.CharacterEligible(expected,id)||GetCompletedQuests(expected).Contains(id))continue;
   var required=QuestCollectionDrops.Required(q);
   foreach(var r in q.Rules) {
    if(!QuestCollectionDrops.Matches(q,r,dungeon,difficulty,code,kind))continue;
    long held=inv.Where(i=>i.ItemId==r[4]).Sum(i=>i.Count);long limit=r[7]<0?required[r[4]]:Math.Min(required[r[4]],r[7]);
    if(held>=limit)continue;int awarded=0;
    bool assisted=helperActive && r[6] is >0 and <100 && CategoryRange(r[4]).Start==177;
    for(int trial=0;trial<r[5];trial++)if(QuestGrowth.Roll(r[6],growthActive,draw,assisted))awarded++;
    long count=Math.Min(awarded,limit-held);if(count<=0)continue;
    int index=inv.FindIndex(i=>i.ItemId==r[4]);int slot;
    if(index>=0){var old=inv[index];slot=old.Slot;inv[index]=(slot,old.ItemId,old.Count+count);updates[slot]=(slot,old.ItemId,old.Count+count);}
    else{slot=FirstFreeSlot(inv.Select(i=>i.Slot).ToHashSet(),177,232);if(slot<0)return(null,new());inv.Add((slot,r[4],count));updates[slot]=(slot,r[4],count);}
    changed=true;
   }
  }
  if(!changed)return(expected,new());var committed=CommitCharacterState(expected,WithInventory(expected.StateJson,inv));return(committed,committed==null?new():updates.Values.ToList());
 }
 public (CharRow Row,List<(int Slot,long Item,long Count)> Updates) FinishQuestCollection(CharRow expected,uint quest) {
  var updates=new List<(int Slot,long Item,long Count)>();var q=QuestCollectionDrops.Get(quest);
  if(expected==null||q==null||!GetAcceptedQuests(expected).Contains(quest)||GetCompletedQuests(expected).Contains(quest)||!QuestCatalog.CharacterEligible(expected,quest)||QuestCollectionDrops.Remaining(expected,quest)!=0)return(null,updates);
  var inv=GetInventory(expected);
  if(quest==3473) {
   // Combine the three-item debit and four-item credit in the same state commit.
   var current=QuestCollectionDrops.Held(expected,DestructionFragment);
   var settled=SetFragmentTotal(expected,current-3+4);
   if(settled==null)return(null,new());
   inv=GetInventory(expected with {StateJson=settled});
   updates.AddRange(inv.Where(i=>i.ItemId==DestructionFragment));
  }
  else foreach(var need in QuestCollectionDrops.Required(q)) {
   if(need.Key==0)continue; // Currency is stored in the wallet, never an inventory slot.
   long remaining=need.Value;
   for(int i=inv.Count-1;i>=0&&remaining>0;i--)if(inv[i].ItemId==need.Key){var item=inv[i];long used=Math.Min(remaining,item.Count);remaining-=used;long left=item.Count-used;inv.RemoveAt(i);if(left>0)inv.Add((item.Slot,item.ItemId,left));updates.Add((item.Slot,left>0?item.ItemId:4294967295L,left));}
   if(remaining>0)return(null,new());
  }
  if(quest is 676 or 677 or 2711){
   // Debit and equipment must commit together, even if the bag is full.
   var items=QuestRewards.Resolve(expected,quest,0xffff).Items;
   if(items.Count!=1||items[0].Count!=1)return(null,new());
   int slot=FirstFreeSlot(inv.Select(i=>i.Slot).ToHashSet(),9,Math.Min(64,32+GetExpansionExtraSlots(expected)));
   if(slot<0)return(null,new());
   inv.Add((slot,items[0].Item,1));
   updates.Add((slot,items[0].Item,1));
  }
  var accepted=GetAcceptedQuests(expected).Where(id=>id!=quest).ToList();var completed=GetCompletedQuests(expected);completed.Add(quest);
  var state=WithCompletedQuests(WithAcceptedQuests(WithInventory(expected.StateJson,inv),accepted),completed);
  if(ExpertJobs.StartType(quest)!=0)state=ExpertJobs.Assign(state,quest);
  if(QuestCollectionDrops.Required(q).TryGetValue(0,out long price)){
   if(price<0||price>GetGold(expected))return(null,new());
   state=WithGold(state,GetGold(expected)-(int)price);
  }
  state=ApplyClassQuest(expected,quest,state);
  var row=state==null?null:CommitCharacterState(expected,state);return(row,row==null?new():updates);
 }
}
