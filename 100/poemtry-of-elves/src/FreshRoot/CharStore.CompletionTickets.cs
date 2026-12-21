using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
namespace FreshRoot;
public sealed partial class CharStore {
 public (CharRow Row,long Remaining) CommitCompletionTicket(CharRow expected,int slot,long ticket,uint[] quests,int slotBit,byte? grow) {
  var inv=GetInventory(expected);int index=inv.FindIndex(i=>i.Slot==slot&&i.ItemId==ticket&&i.Count>0);if(index<0)return(null,0);
  var item=inv[index];inv.RemoveAt(index);long remaining=item.Count-1;if(remaining>0)inv.Add((slot,ticket,remaining));
  var complete=GetCompletedQuests(expected).Concat(quests).Distinct().ToList();var accepted=GetAcceptedQuests(expected).Except(complete).ToList();
  string state=WithCompletedQuests(WithAcceptedQuests(WithInventory(expected.StateJson,inv),accepted),complete);
  if(slotBit!=0)state=WithEquipSlotStat(state,GetEquipSlotStat(expected)|slotBit);
  if(grow.HasValue){var root=JsonNode.Parse(state).AsObject();root["grow_type"]=grow.Value;var skills=GetSkills(expected);SkillBranches.Grant(skills,grow.Value,expected.Level,expected.Job);state=WithSkillsAndSpSpent(root.ToJsonString(),skills,GetSpSpent(expected));}
  return(CommitCharacterState(expected,state),remaining);
 }
 // 99/183 achievement-title ticket: consume one ticket, mark the general title-book
 // quests completed and store the granted titles in their title-book slots
 // (etc/titlebook.etc general category 0), not in the ordinary bag.
 public (CharRow Row,long Remaining) CommitAchievementTicket(CharRow expected,int slot,long ticket,uint[] quests,List<(int Category,int Index,long Item)> titles) {
  var inv=GetInventory(expected);int index=inv.FindIndex(i=>i.Slot==slot&&i.ItemId==ticket&&i.Count>0);if(index<0)return(null,0);
  var item=inv[index];inv.RemoveAt(index);long remaining=item.Count-1;if(remaining>0)inv.Add((slot,ticket,remaining));
  var book=GetTitleBook(expected);
  foreach(var add in titles){
   if(add.Item<=0||!TitleBookCatalog.Fits(add.Category,add.Index,add.Item))return(null,0);
   if(book.Any(e=>e.Category==add.Category&&e.Index==add.Index))return(null,0);
   book.Add(new TitleBookEntry(add.Category,add.Index,add.Item));
  }
  var complete=GetCompletedQuests(expected).Concat(quests).Distinct().ToList();var accepted=GetAcceptedQuests(expected).Except(complete).ToList();
  string state=WithCompletedQuests(WithAcceptedQuests(WithInventory(expected.StateJson,inv),accepted),complete);
  state=WithTitleBook(state,book);
  return(CommitCharacterState(expected,state),remaining);
 }
 // [third awaken clear]: consume one ticket, finish the stage-3 quest chain and
 // run the same ThirdAwakeningState transition as finishing quest 6423 with Roy.
 public (CharRow Row,long Remaining) CommitThirdAwakeningTicket(CharRow expected,int slot,long ticket,uint[] quests) {
  var inv=GetInventory(expected);int index=inv.FindIndex(i=>i.Slot==slot&&i.ItemId==ticket&&i.Count>0);if(index<0)return(null,0);
  var item=inv[index];inv.RemoveAt(index);long remaining=item.Count-1;if(remaining>0)inv.Add((slot,ticket,remaining));
  var before=GetCompletedQuests(expected);var complete=before.Concat(quests).Distinct().ToList();var accepted=GetAcceptedQuests(expected).Except(complete).ToList();
  string state=WithCompletedQuests(WithAcceptedQuests(WithInventory(expected.StateJson,inv),accepted),complete);
  var root=JsonNode.Parse(state)!.AsObject();
  if(root["npc_quest_ready"] is JsonObject ready)foreach(uint q in quests)ready.Remove(q.ToString());
  if(!before.Contains(6423u))state=ThirdAwakeningState(expected,root);else state=root.ToJsonString();
  return(CommitCharacterState(expected,state),remaining);
 }
 // Bulk main-line mark ticket ([gm quest clear] 171 / [lv clear] 182 / [epic quest
 // clear] 181): consume one ticket, mark quests completed, clear npc ready flags and
 // optionally store the granted general titles in the title book, in one commit.
 public (CharRow Row,long Remaining) CommitMainLineTicket(CharRow expected,int slot,long ticket,uint[] quests,List<(int Category,int Index,long Item)> titles) {
  var inv=GetInventory(expected);int index=inv.FindIndex(i=>i.Slot==slot&&i.ItemId==ticket&&i.Count>0);if(index<0)return(null,0);
  var item=inv[index];inv.RemoveAt(index);long remaining=item.Count-1;if(remaining>0)inv.Add((slot,ticket,remaining));
  var book=GetTitleBook(expected);
  foreach(var add in titles){
   if(add.Item<=0||!TitleBookCatalog.Fits(add.Category,add.Index,add.Item))return(null,0);
   if(book.Any(e=>e.Category==add.Category&&e.Index==add.Index))return(null,0);
   book.Add(new TitleBookEntry(add.Category,add.Index,add.Item));
  }
  var complete=GetCompletedQuests(expected).Concat(quests).Distinct().ToList();var accepted=GetAcceptedQuests(expected).Except(complete).ToList();
  string state=WithCompletedQuests(WithAcceptedQuests(WithInventory(expected.StateJson,inv),accepted),complete);
  if(titles.Count>0)state=WithTitleBook(state,book);
  if(quests.Length>0){
   try{
    var root=JsonNode.Parse(state)!.AsObject();
    if(root["npc_quest_ready"] is JsonObject ready)foreach(uint q in quests)ready.Remove(q.ToString());
    state=root.ToJsonString();
   }catch{}
  }
  return(CommitCharacterState(expected,state),remaining);
 }
 public CharRow ReconcileCompletionTickets(CharRow expected) {
  var complete=GetCompletedQuests(expected);var fixedChains=AwakeningProfiles.CompletedAwakeningChains(expected);
  foreach(var chain in AwakeningProfiles.SlotChains)if(complete.Contains(chain[1]))fixedChains=fixedChains.Concat(chain).ToArray();
  complete=complete.Concat(fixedChains).Distinct().ToList();var accepted=GetAcceptedQuests(expected).Except(complete).ToList();
  var skills=GetSkills(expected);SkillBranches.Grant(skills,GetGrowType(expected),expected.Level,expected.Job);
  string state=WithSkillsAndSpSpent(WithCompletedQuests(WithAcceptedQuests(expected.StateJson,accepted),complete),skills,GetSpSpent(expected));
  return state==expected.StateJson?expected:CommitCharacterState(expected,state);
 }
}
