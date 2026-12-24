using System;
using System.Linq;
using System.Text.Json.Nodes;
namespace FreshRoot;
public static class AwakeningDialogue {
 public static bool Handles(uint quest)=>quest is >=6420 and <=6423;
 public static bool Ready(CharRow row,uint quest){try{return JsonNode.Parse(row.StateJson)?["npc_quest_ready"]?[quest.ToString()]?.GetValue<bool>()==true;}catch{return false;}}
 public static bool HasScroll(CharRow row)=>row!=null&&CharStore.GetInventory(row).Any(i=>i.ItemId==CharStore.EnlightenmentItem&&i.Count>0);
 public static uint Remaining(CharRow row,uint quest)=>quest==6420?(HasScroll(row)?0u:1u)|(Ready(row,quest)?0u:512u):Ready(row,quest)?0u:1u;
 public static bool Eligible(CharRow row,uint quest)=>Handles(quest)&&row!=null&&row.Level>=100&&(CharStore.GetGrowType(row)>>4)==2&&QuestCatalog.CharacterEligible(row,quest)&&CharStore.GetAcceptedQuests(row).Contains(quest)&&!CharStore.GetCompletedQuests(row).Contains(quest)&&(CharStore.GetCompletedQuests(row).Contains(quest==6420?12313u:quest-1) || quest==6420 && CharStore.GetCompletedQuests(row).Contains(6413u));
}
public sealed partial class CharStore {
 public CharRow MeetAwakeningRoy(CharRow expected,uint quest){
  if(quest==6422||!AwakeningDialogue.Eligible(expected,quest)||quest==6420&&!AwakeningDialogue.HasScroll(expected))return null;
  if(AwakeningDialogue.Ready(expected,quest))return expected;
  var root=JsonNode.Parse(expected.StateJson).AsObject();var flags=root["npc_quest_ready"] as JsonObject??new JsonObject();flags[quest.ToString()]=true;root["npc_quest_ready"]=flags;return CommitCharacterState(expected,root.ToJsonString());
 }
 public CharRow MarkAwakeningTrialComplete(CharRow expected){
  if(!AwakeningDialogue.Eligible(expected,6422))return null;if(AwakeningDialogue.Ready(expected,6422))return expected;
  var root=JsonNode.Parse(expected.StateJson).AsObject();var flags=root["npc_quest_ready"] as JsonObject??new JsonObject();flags["6422"]=true;root["npc_quest_ready"]=flags;return CommitCharacterState(expected,root.ToJsonString());
 }
 public (CharRow Row,int Slot,long Remaining) FinishAwakeningRoy(CharRow expected,uint quest){
  if(!AwakeningDialogue.Eligible(expected,quest)||AwakeningDialogue.Remaining(expected,quest)!=0)return(null,-1,0);
  var inventory=GetInventory(expected);int slot=-1;long remaining=0;
  if(quest==6420){int index=inventory.FindIndex(i=>i.ItemId==EnlightenmentItem&&i.Count>0);if(index<0)return(null,-1,0);var item=inventory[index];slot=item.Slot;remaining=item.Count-1;inventory.RemoveAt(index);if(remaining>0)inventory.Add((slot,item.ItemId,remaining));}
  var done=GetCompletedQuests(expected).Append(quest).Distinct().ToList();var active=GetAcceptedQuests(expected).Except(done).ToList();string state=WithCompletedQuests(WithAcceptedQuests(WithInventory(expected.StateJson,inventory),active),done);
  var root=JsonNode.Parse(state).AsObject();(root["npc_quest_ready"] as JsonObject)?.Remove(quest.ToString());
  if(quest==6423) state=ThirdAwakeningState(expected,root);
  else state=root.ToJsonString();
  return(CommitCharacterState(expected,state),slot,remaining);
 }

 public static CharRow RestoreCompletedThirdAwakening(CharRow row){
  byte grow=GetGrowType(row);
  var profile=AwakeningProfiles.Get(row.Job,grow&15,3);
  if((grow>>4)!=2 || profile==null || row.Level<profile.MinLevel ||
     !profile.Quests.Contains(6423u) || profile.Quests.Except(GetCompletedQuests(row)).Any()) return row;
  return row with {StateJson=ThirdAwakeningState(row,JsonNode.Parse(row.StateJson).AsObject())};
 }
 private static string ThirdAwakeningState(CharRow expected,JsonObject root){
   var skills=GetSkills(expected);long refund=0;bool questDiscount=GetCompletedQuests(expected).Contains(SkillQuestDiscounts.QuestId);foreach(int id in AwakeningRetiredSkills.For(expected.Job))if(skills.Remove(id,out var old)){
    var def=SkillBranches.Get(expected.Job,id,GetGrowType(expected));if(def!=null&&!def.UsesTp)for(int rank=1;rank<=old.Level;rank++)refund+=SkillQuestDiscounts.Cost(expected.Job,id,def,rank,questDiscount);
   }
   byte grow=(byte)((GetGrowType(expected)&15)|48);root["grow_type"]=grow;SkillBranches.Grant(skills,grow,expected.Level,expected.Job);
   return WithSkillsAndSpSpent(root.ToJsonString(),skills,Math.Max(0,GetSpSpent(expected)-refund));
 }
}
