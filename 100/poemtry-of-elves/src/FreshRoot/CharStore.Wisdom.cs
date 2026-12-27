using System.Linq;
using System.Text.Json.Nodes;
namespace FreshRoot;
public sealed partial class CharStore {
 public static bool WisdomQuest(uint quest)=>SoulTournament.IsStep(quest)||SpecialObjectives.Single(quest)||QuestSeries.Trigger(quest)||SeasonCatalog.ProofQuest(quest)||quest is ExpertJobs.DisassemblyLesson or 12122 or 12174 or 12176 or 12177 or 6226 or 6227 or 6228 or 8720 or 12196 or 12483 or 12171 or 12384||SirocoQuestChain.Handles(quest)||EpicQuests.IsSimpleTrigger(quest);
 public static bool WisdomReady(CharRow row,uint quest)=>row!=null && (quest==355 ? GetCompletedQuests(row).Contains(2674u) :
  WisdomQuest(quest)&&JsonNode.Parse(row.StateJson)?["wisdom_map_ready"]?[quest.ToString()]?.GetValue<bool>()==true);
 public CharRow SetWisdomReady(CharRow expected,uint quest,bool ready) {
  if(expected==null||!WisdomQuest(quest))return null;
  var current=ListCharacters(expected.AccountId).FirstOrDefault(c=>c.Id==expected.Id)??expected;
  var root=JsonNode.Parse(current.StateJson).AsObject();var flags=root["wisdom_map_ready"] as JsonObject??new JsonObject();
  flags[quest.ToString()]=ready;root["wisdom_map_ready"]=flags;return CommitCharacterState(current,root.ToJsonString());
 }
 public CharRow FinishWisdom(CharRow expected,uint quest) {
  if(expected==null)return null;
  var current=ListCharacters(expected.AccountId).FirstOrDefault(c=>c.Id==expected.Id)??expected;
  if(!WisdomReady(current,quest)||!GetAcceptedQuests(current).Contains(quest)||GetCompletedQuests(current).Contains(quest))return null;
  var state=WithCompletedQuests(WithAcceptedQuests(current.StateJson,GetAcceptedQuests(current).Where(q=>q!=quest).ToList()),GetCompletedQuests(current).Append(quest).ToList());
  if(quest==12483) {
   var inv=GetInventory(current);
   if(!BladeSongGrant(inv,490022949,1,new(),GetExpansionExtraSlots(current)))return null;
   state=WithInventory(state,inv);
  }
  var root=JsonNode.Parse(state).AsObject();(root["wisdom_map_ready"] as JsonObject)?.Remove(quest.ToString());
  state=ApplyClassQuest(current,quest,root.ToJsonString());
  return state==null?null:CommitCharacterState(current,state);
 }
}
