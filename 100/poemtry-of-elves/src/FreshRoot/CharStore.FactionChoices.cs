using System;using System.Linq;using System.Text.Json.Nodes;
namespace FreshRoot;
public static class FactionQuests {
 public static bool Handles(uint id)=>id is >=3870 and <=3874;
 public static uint Choice(CharRow row)=>row==null?0u:JsonNode.Parse(row.StateJson)?["faction_choice"]?.GetValue<uint>()??0u;
 public static bool Visible(CharRow row,uint id){
  if(row==null)return true;
  if(id is 3868 or 3869)return Choice(row)==0&&!CharStore.GetCompletedQuests(row).Any(Handles)&&!CharStore.GetAcceptedQuests(row).Any(Handles);
  if(!Handles(id))return true;
  if(!QuestCatalog.CharacterEligible(row,id))return false;
  uint choice=Choice(row);

  var done=CharStore.GetCompletedQuests(row);
  if(done.Any(Handles))return false;
  if(choice!=0)return choice==id;
  var pending=CharStore.GetAcceptedQuests(row).FirstOrDefault(q=>Handles(q)&&QuestCatalog.CharacterEligible(row,q));
  return pending==0||pending==id;
 }
}
public sealed partial class CharStore {
 public CharRow PrepareFactionChoice(CharRow expected,uint quest){
  if(expected==null||!FactionQuests.Handles(quest)||expected.Level<85||!QuestCatalog.CharacterEligible(expected,quest))return null;
  var completed=GetCompletedQuests(expected);uint parent=expected.Job==11?3869u:3868u;
  if(!completed.Contains(parent)||completed.Any(FactionQuests.Handles)||!FactionQuests.Visible(expected,quest))return null;uint chosen=FactionQuests.Choice(expected);
  if(chosen!=0&&chosen!=quest)return null;if(chosen==quest)return expected;
  string state=WithAcceptedQuests(expected.StateJson,GetAcceptedQuests(expected).Where(q=>!FactionQuests.Handles(q)).Append(quest).ToList());
  var root=JsonNode.Parse(state).AsObject();root["faction_choice"]=quest;return CommitCharacterState(expected,root.ToJsonString());
 }
 }
