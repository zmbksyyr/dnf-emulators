using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace FreshRoot;

// PVF [sp discount quest] subtracts each rank's cost after quest completion.
// These awakening skills become entirely free; the client cannot buy the missing
// ranks itself. Keep their level-derived ranks in the ordinary skill snapshot.
public static class AwakeningFreeSkills
{
    private sealed record Rule(int Job, int Skill, uint Quest, int[] Costs, int[] Discounts, bool FullyFree);
    private static readonly Lazy<Dictionary<int, Rule[]>> Rules = new(() =>
    {
        var asm = typeof(AwakeningFreeSkills).Assembly;
        using var file = asm.GetManifestResourceStream(asm.GetManifestResourceNames()
            .Single(n => n.EndsWith("awakening-sp-discounts.json")))!;
        var rules = JsonSerializer.Deserialize<Rule[]>(file)!;
        if (rules.Any(r => !r.FullyFree || r.Costs.Length == 0 || r.Discounts.Length == 0 ||
            Enumerable.Range(0, Math.Max(r.Costs.Length, r.Discounts.Length)).Any(i =>
                r.Costs[Math.Min(i, r.Costs.Length - 1)] > r.Discounts[Math.Min(i, r.Discounts.Length - 1)])))
            throw new InvalidOperationException("Awakening auto grants require a full SP discount.");
        return rules.GroupBy(r => r.Job).ToDictionary(g => g.Key, g => g.ToArray());
    });

    public static IEnumerable<KeyValuePair<int, int>> Floors(CharRow row)
    {
        if (!Rules.Value.TryGetValue(row.Job, out var rules)) yield break;
        var completed = CharStore.GetCompletedQuests(row).ToHashSet();
        byte grow = CharStore.GetGrowType(row);
        foreach (var rule in rules)
        {
            if (!completed.Contains(rule.Quest) || (grow >> 4) < 2) continue;
            var profile = AwakeningProfiles.Get(row.Job, grow & 15, 3);
            if (profile == null || !profile.Selectable.Contains(rule.Skill)) continue;
            var def = SkillBranches.Get(row.Job, rule.Skill, grow);
            if (def == null || def.UsesTp) continue;
            int rank = SkillCatalog.Cap(def, row.Level);
            if (rank > 0) yield return new(rule.Skill, rank);
        }
    }

    public static Dictionary<int, (int Level, int Slot)> Apply(CharRow row,
        Dictionary<int, (int Level, int Slot)> skills)
    {
        var used = skills.Values.Select(s => s.Slot).ToHashSet();
        foreach (var floor in Floors(row))
        {
            bool exists = skills.TryGetValue(floor.Key, out var saved);
            if (exists && saved.Level >= floor.Value) continue;
            var def = SkillBranches.Get(row.Job, floor.Key, CharStore.GetGrowType(row))!;
            int slot = exists ? saved.Slot : SkillCatalog.AllocateSlot(used, def.Active);
            used.Add(slot);
            skills[floor.Key] = (floor.Value, slot);
        }
        return skills;
    }

    public static int Cost(CharRow row, int skill, SkillCatalog.Def def, int rank)
    {
        if (Rules.Value.TryGetValue(row.Job, out var rules))
        {
            var rule = rules.SingleOrDefault(r => r.Skill == skill);
            if (rule != null && CharStore.GetCompletedQuests(row).Contains(rule.Quest)) return 0;
        }
        return SkillCatalog.Cost(def, rank);
    }
}
