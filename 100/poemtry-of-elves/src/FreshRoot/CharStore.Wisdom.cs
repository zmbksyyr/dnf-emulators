using System.Linq;
using System.Text.Json.Nodes;
namespace FreshRoot;
public sealed partial class CharStore {
 public static bool WisdomQuest(uint quest)=>quest is 12122 or 12174 or 12176 or 12177 or 6226 or 6227 or 6228 or 8720 or 12196 or 12171 or 12384||SirocoQuestChain.Handles(quest)||EpicQuests.IsSimpleTrigger(quest);
 public static bool WisdomReady(CharRow row,uint quest)=>row!=null&&WisdomQuest(quest)&&JsonNode.Parse(row.StateJson)?["wisdom_map_ready"]?[quest.ToString()]?.GetValue<bool>()==true;
 public CharRow SetWisdomReady(CharRow expected,uint quest,bool ready) {
  if(expected==null||!WisdomQuest(quest))return null;
  var root=JsonNode.Parse(expected.StateJson).AsObject();var flags=root["wisdom_map_ready"] as JsonObject??new JsonObject();
  flags[quest.ToString()]=ready;root["wisdom_map_ready"]=flags;return CommitCharacterState(expected,root.ToJsonString());
 }
 public CharRow FinishWisdom(CharRow expected,uint quest) {
  if(!WisdomReady(expected,quest)||!GetAcceptedQuests(expected).Contains(quest)||GetCompletedQuests(expected).Contains(quest))return null;
  var state=WithCompletedQuests(WithAcceptedQuests(expected.StateJson,GetAcceptedQuests(expected).Where(q=>q!=quest).ToList()),GetCompletedQuests(expected).Append(quest).ToList());
  var root=JsonNode.Parse(state).AsObject();(root["wisdom_map_ready"] as JsonObject)?.Remove(quest.ToString());return CommitCharacterState(expected,root.ToJsonString());
 }
}
