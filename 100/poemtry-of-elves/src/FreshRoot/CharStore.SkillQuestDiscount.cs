using System;
using System.Linq;
using System.Collections.Generic;
using System.Text.Json.Nodes;
namespace FreshRoot;
public sealed partial class CharStore
{
    // Client prices skill training with the PVF [sp discount quest] reduction once
    // quest 6413 is complete. Legacy saves learned these ranks at full SP cost, so
    // reimburse that difference once (tracked by skill_quest_discount in state).
    public CharRow? NormalizeSkillQuestDiscount(CharRow expected)
    {
        try
        {
            if (expected == null) return null;
            if (!GetCompletedQuests(expected).Contains(SkillQuestDiscounts.QuestId)) return null;
            var root = JsonNode.Parse(expected.StateJson)?.AsObject();
            if (root == null || root.ContainsKey("skill_quest_discount")) return null;
            byte grow = GetGrowType(expected);
            var floors = SkillBranches.Initial(grow, expected.Level, expected.Job).ToDictionary(x => x[0], x => x[1]);
            long discount = 0;
            // Reimburse only recorded ranks. Derived awakening ranks never cost SP.
            var skills = GetStoredSkills(expected);
            foreach (var pair in skills)
            {
                var def = SkillBranches.Get(expected.Job, pair.Key, grow);
                if (def == null || def.UsesTp) continue;
                int floor = floors.GetValueOrDefault(pair.Key);
                for (int rank = floor + 1; rank <= pair.Value.Level; rank++)
                    discount += SkillQuestDiscounts.DiscountFor(expected.Job, pair.Key, rank);
            }
            root["skill_quest_discount"] = true;
            long spent = Math.Max(0L, GetSpSpent(expected) - discount);
            string state = WithSkillsAndSpSpent(root.ToJsonString(), skills, spent);
            return CommitCharacterState(expected, state);
        }
        catch
        {
            return null;
        }
    }
    // Apply the quest-6413 reimbursement only to the isolated duel ledger.
    public CharRow? NormalizeDuelSkillQuestDiscount(CharRow expected)
    {
        try
        {
            if (expected == null || !GetCompletedQuests(expected).Contains(SkillQuestDiscounts.QuestId)) return null;
            var root = JsonNode.Parse(expected.StateJson)?.AsObject();
            const string marker = "duel_skill_quest_discount";
            if (root == null || root.ContainsKey(marker) || root["duel_skills"] is not JsonArray) return null;
            byte grow = GetGrowType(expected);
            var floors = SkillBranches.Initial(grow, expected.Level, expected.Job, duel: true).ToDictionary(x => x[0], x => x[1]);
            var skills = GetDuelSkills(expected);
            var legacyFreeRanks = DuelLegacyFreeRanks(expected, skills);
            long discount = 0;
            foreach (var pair in skills)
            {
                var def = SkillBranches.Get(expected.Job, pair.Key, grow);
                if (def == null || def.UsesTp) continue;
                int floor = Math.Max(floors.GetValueOrDefault(pair.Key), legacyFreeRanks.Contains(pair.Key) ? 1 : 0);
                for (int rank = floor + 1; rank <= pair.Value.Level; rank++)
                    discount += SkillQuestDiscounts.DiscountFor(expected.Job, pair.Key, rank);
            }
            root[marker] = true;
            long spent = Math.Max(0L, GetDuelSpSpent(expected) - discount);
            string state = WithDuelSkillsAndSpSpent(root.ToJsonString(), skills, spent, legacyFreeRanks);
            return CommitCharacterState(expected, state);
        }
        catch { return null; }
    }
}
