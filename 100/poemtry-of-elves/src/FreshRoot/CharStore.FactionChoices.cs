using System;using System.Linq;using System.Text.Json.Nodes;
namespace FreshRoot;
public static class FactionQuests {
 public static bool Handles(uint id)=>id is >=3870 and <=3874;
 public static uint Choice(CharRow row)=>row==null?0u:JsonNode.Parse(row.StateJson)?["faction_choice"]?.GetValue<uint>()??0u;
 public static bool Visible(CharRow row,uint id)=>!Handles(id)||Choice(row)==0||Choice(row)==id;
}
public sealed partial class CharStore {
 public CharRow PrepareFactionChoice(CharRow expected,uint quest){
  if(expected==null||!FactionQuests.Handles(quest)||expected.Level<85||!QuestCatalog.CharacterEligible(expected,quest))return null;
  var completed=GetCompletedQuests(expected);uint parent=expected.Job==11?3869u:3868u;
  if(!completed.Contains(parent))return null;uint chosen=FactionQuests.Choice(expected);
  if(chosen!=0&&chosen!=quest)return null;if(chosen==quest)return expected;
  // Old skip-past-quests selected answer0 without a player choice. Repair only the five faction leaves on explicit acceptance.
  string state=WithCompletedQuests(expected.StateJson,completed.Where(q=>!FactionQuests.Handles(q)).ToList());
  state=WithAcceptedQuests(state,GetAcceptedQuests(expected).Where(q=>!FactionQuests.Handles(q)).Append(quest).ToList());
  var root=JsonNode.Parse(state).AsObject();root["faction_choice"]=quest;return CommitCharacterState(expected,root.ToJsonString());
 }
 public CharRow ResetFactionChoice(CharRow expected,uint quest){
  if(expected==null||FactionQuests.Choice(expected)!=quest||GetCompletedQuests(expected).Contains(quest))return expected;
  var root=JsonNode.Parse(expected.StateJson).AsObject();root.Remove("faction_choice");return CommitCharacterState(expected,root.ToJsonString());
 }
}
