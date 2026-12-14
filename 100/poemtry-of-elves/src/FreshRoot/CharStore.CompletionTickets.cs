using System;
using System.Linq;
using System.Text.Json.Nodes;
namespace FreshRoot;
public sealed partial class CharStore {
 public CharRow EnsureStarterAwakeningTickets(CharRow row)
 {
    if ((GetGrowType(row) >> 4) != 0) return row;
    var state = JsonNode.Parse(row.StateJson)!.AsObject();
    if (state["starter_awaken_tickets"]?.GetValue<bool>() == true) return row;
    var inv = GetInventory(row);
    var used = inv.Select(x=>x.Slot).ToHashSet();
    foreach (long ticket in new long[]{490710141,490710142})
    {
        if (inv.Any(x=>x.ItemId==ticket && x.Count>0)) continue;
        int slot = FirstFreeSlot(used,65,88+GetExpansionExtraSlots(row));
        if (slot < 0) return row; // Retry on next login, without a partial grant.
        used.Add(slot);
        inv.Add((slot,ticket,1));
    }
    state["starter_awaken_tickets"] = true;
    return CommitCharacterState(row, WithInventory(state.ToJsonString(),inv)) ?? row;
 }

 public (CharRow Row,long Remaining) CommitCompletionTicket(CharRow expected,int slot,long ticket,uint[] quests,int slotBit,byte? grow) {
  var inv=GetInventory(expected);int index=inv.FindIndex(i=>i.Slot==slot&&i.ItemId==ticket&&i.Count>0);if(index<0)return(null,0);
  var item=inv[index];inv.RemoveAt(index);long remaining=item.Count-1;if(remaining>0)inv.Add((slot,ticket,remaining));
  var complete=GetCompletedQuests(expected).Concat(quests).Distinct().ToList();var accepted=GetAcceptedQuests(expected).Except(complete).ToList();
  string state=WithCompletedQuests(WithAcceptedQuests(WithInventory(expected.StateJson,inv),accepted),complete);
  if(slotBit!=0)state=WithEquipSlotStat(state,GetEquipSlotStat(expected)|slotBit);
  if(grow.HasValue){var root=JsonNode.Parse(state).AsObject();root["grow_type"]=grow.Value;var skills=GetSkills(expected);SkillBranches.Grant(skills,grow.Value,expected.Level,expected.Job);state=WithSkillsAndSpSpent(root.ToJsonString(),skills,GetSpSpent(expected));}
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
