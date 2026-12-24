using System;
using System.Linq;
using System.Collections.Generic;
namespace FreshRoot;
public sealed partial class CharStore {
 public CharRow ResetLearnedSkills(CharRow expected) {
  var skills=GetSkills(expected);var planned=new Dictionary<int,(int Level,int Slot)>(skills);
  var floors=SkillBranches.Initial(GetGrowType(expected),expected.Level,expected.Job).ToDictionary(x=>x[0],x=>x[1]);
  foreach(var floor in AwakeningFreeSkills.Floors(expected, SkillLearningLevel(expected, DateTimeOffset.UtcNow.ToUnixTimeSeconds())))floors[floor.Key]=Math.Max(floors.GetValueOrDefault(floor.Key),floor.Value);
  long refund=0;bool questDiscount=GetCompletedQuests(expected).Contains(SkillQuestDiscounts.QuestId);
  foreach(var pair in skills) {
   var def=SkillBranches.Get(expected.Job,pair.Key,GetGrowType(expected));if(def==null)continue;
   int floor=floors.GetValueOrDefault(pair.Key);
   if(pair.Value.Level<=floor)continue;
   if(!def.UsesTp)for(int rank=floor+1;rank<=pair.Value.Level;rank++)refund+=SkillQuestDiscounts.Cost(expected.Job,pair.Key,def,rank,questDiscount);
   if(floor==0)planned.Remove(pair.Key);else planned[pair.Key]=(floor,pair.Value.Slot);
  }
  SkillBranches.Grant(planned,GetGrowType(expected),expected.Level,expected.Job);
  // A complete known-skill reset leaves only free ranks. Remove legacy SP
  // bookkeeping residue too; retain the residual charge for unknown skills.
  bool unknown=planned.Keys.Any(id=>SkillBranches.Get(expected.Job,id,GetGrowType(expected))==null);
  long remaining=unknown?Math.Max(0,GetSpSpent(expected)-refund):0;
  return CommitCharacterState(expected,WithSkillsAndSpSpent(expected.StateJson,planned,remaining));
 }
}
