using System;
using System.Linq;
using System.Text.Json.Nodes;
namespace FreshRoot;
public sealed partial class CharStore {
 public const uint EnlightenmentQuest=12313;
 public const long EnlightenmentItem=10313702;
 public static bool LegacyScrollEligible(CharRow row)=>row!=null && row.Level>=100 && GetGrowType(row)>>4==2 &&
  GetAcceptedQuests(row).Contains(6413u) && GetCompletedQuests(row).Contains(6412u) &&
  !GetCompletedQuests(row).Any(id=>id is 6413 or EnlightenmentQuest);
 public static bool EnlightenmentEligible(CharRow row)=>row!=null&&row.Level>=100&&(GetGrowType(row)>>4)==2&&QuestCatalog.CharacterEligible(row,EnlightenmentQuest)&&GetCompletedQuests(row).Contains(12301u)&&GetAcceptedQuests(row).Contains(EnlightenmentQuest)&&!GetCompletedQuests(row).Contains(EnlightenmentQuest);
 public static bool EnlightenmentReady(CharRow row){try{return JsonNode.Parse(row.StateJson)?["npc_quest_ready"]?["12313"]?.GetValue<bool>()==true;}catch{return false;}}
 public CharRow MeetEnlightenmentNpc(CharRow expected){
  if(!EnlightenmentEligible(expected)&&!LegacyScrollEligible(expected))return null;if(EnlightenmentReady(expected))return expected;
  var root=JsonNode.Parse(expected.StateJson).AsObject();var flags=root["npc_quest_ready"] as JsonObject??new JsonObject();flags["12313"]=true;root["npc_quest_ready"]=flags;
  return CommitCharacterState(expected,root.ToJsonString());
 }
 public (CharRow Row,int Slot) FinishEnlightenmentScroll(CharRow expected){
  bool legacy=LegacyScrollEligible(expected);
  if((!legacy&&!EnlightenmentEligible(expected))||!EnlightenmentReady(expected)||AwakeningDialogue.HasScroll(expected))return(null,-1);
  var inventory=GetInventory(expected);int slot=FirstFreeSlot(inventory.Select(x=>x.Slot).ToHashSet(),177,232);if(slot<0)return(null,-1);
  // PVF stackable type quest0, stack limit1: a reward is its own quest-bag row.
  inventory.Add((slot,EnlightenmentItem,1));var completed=GetCompletedQuests(expected).Concat(legacy?new uint[]{6413}:new uint[]{EnlightenmentQuest,6413}).Distinct().ToList();
  var active=GetAcceptedQuests(expected).Except(completed).ToList();string state=WithCompletedQuests(WithAcceptedQuests(WithInventory(expected.StateJson,inventory),active),completed);
  var root=JsonNode.Parse(state).AsObject();(root["npc_quest_ready"] as JsonObject)?.Remove("12313");return(CommitCharacterState(expected,root.ToJsonString()),slot);
 }
}
