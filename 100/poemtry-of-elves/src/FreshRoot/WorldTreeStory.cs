using System;using System.Linq;using System.Collections.Generic;using System.Text.Json.Nodes;
namespace FreshRoot;
public static class WorldTreeStory {
 public const ushort PortalEvent=10003;
 public const uint Town=156;
 public const byte Area=0;
 public const long Reward=490025698;
 public static bool Handles(uint quest)=>quest is 9758 or 9759;
 // Positions from the live event's 7th_ElvenTown.map, not the older WorldTree minigame.
 public static bool CanSpeak(GameSession s,uint quest){
  if(!Handles(quest))return true;
  if(s.Selected==null||s.Town!=Town||s.Area!=Area)return false;
  int x=quest==9758?697:594,y=quest==9758?378:237;
  return Math.Abs(s.X-x)<=180&&Math.Abs(s.Y-y)<=100&&(quest==9758||CharStore.GetCompletedQuests(s.Selected).Contains(9758u));
 }
}
public sealed partial class CharStore {
 public CharRow NormalizeDenseOre(CharRow expected){
  var inv=GetInventory(expected);var wrong=inv.Where(i=>i.ItemId==490023247&&(i.Slot<121||i.Slot>176)).ToArray();if(wrong.Length==0)return expected;
  long amount=inv.Where(i=>i.ItemId==490023247).Sum(i=>i.Count);if(amount>int.MaxValue)return expected;
  int slot=inv.FirstOrDefault(i=>i.ItemId==490023247&&i.Slot>=121&&i.Slot<=176).Slot;
  if(slot==0)slot=FirstFreeSlot(inv.Select(i=>i.Slot).ToHashSet(),121,Math.Min(176,152+GetExpansionExtraSlots(expected)));if(slot<0)return expected;
  inv.RemoveAll(i=>i.ItemId==490023247);inv.Add((slot,490023247,amount));return CommitCharacterState(expected,WithInventory(expected.StateJson,inv))??expected;
 }
 private uint[] WorldTreeAccountCompleted(CharRow row)=>ListCharacters(row.AccountId).SelectMany(GetCompletedQuests).Where(WorldTreeStory.Handles).Distinct().ToArray();
 public CharRow SyncWorldTreeAccount(CharRow expected){
  var shared=WorldTreeAccountCompleted(expected);var old=GetCompletedQuests(expected);if(shared.All(old.Contains))return expected;
  var completed=old.Concat(shared).Distinct().ToList();return CommitCharacterState(expected,WithCompletedQuests(WithAcceptedQuests(expected.StateJson,GetAcceptedQuests(expected).Except(shared).ToList()),completed))??expected;
 }
 private (CharRow Row,List<(int Slot,long Item,long Count)> Updates) FinishWorldTreeStory(CharRow expected,uint quest){
  lock(_gate){
   var changes=new List<(int,long,long)>();var shared=WorldTreeAccountCompleted(expected);
   if(shared.Contains(quest))return(SyncWorldTreeAccount(expected),changes);
   if(!NpcQuests.Eligible(expected,quest)||NpcQuests.Remaining(expected,quest)!=0||(quest==9759&&!shared.Contains(9758u)))return(null,changes);
   var inv=GetInventory(expected);var old=inv.FirstOrDefault(i=>i.ItemId==WorldTreeStory.Reward);int slot=old.ItemId>0?old.Slot:FirstFreeSlot(inv.Select(i=>i.Slot).ToHashSet(),121,Math.Min(176,152+GetExpansionExtraSlots(expected)));
   if(slot<0||old.Count>int.MaxValue-7)return(null,changes);if(old.ItemId>0)inv.Remove(old);inv.Add((slot,WorldTreeStory.Reward,old.Count+7));
   var completed=GetCompletedQuests(expected).Concat(shared).Append(quest).Distinct().ToList();string state=WithCompletedQuests(WithAcceptedQuests(WithInventory(expected.StateJson,inv),GetAcceptedQuests(expected).Except(completed).ToList()),completed);
   var root=JsonNode.Parse(state)!.AsObject();(root["npc_quest_ready"] as JsonObject)?.Remove(quest.ToString());
   var saved=CommitCharacterState(expected,root.ToJsonString());if(saved!=null)changes.Add((slot,WorldTreeStory.Reward,old.Count+7));return(saved,changes);
  }
 }
}
