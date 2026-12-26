using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace FreshRoot;

internal static class DuelSkillRules
{
    // In V34.1.6.0, the skill learner resolves channel type 13 through
    // Etc/PvpParameter.etc [pvp revision level]. The premium check disables
    // contract 27 on the same channel, so its usual five levels do not apply.
    public const int LearningLevel = 85;

    // Matches Script.pvf etc/pvpskillpoint.etc and the level-85 SP total.
    public const int SpBudget = 10_770;

    private sealed record AwakeningRule(int Job, int Branch, int Stage, int[][] Skills);

    // Extracted from the per-stage [pvp awakening skill] sections of the V34.1.6.0
    // client .chr files. An empty section is an explicit list of zero free grants.
    private static readonly Lazy<Dictionary<(int Job, int Branch, int Stage), int[][]>> Grants = new(() =>
    {
        var assembly = typeof(DuelSkillRules).Assembly;
        using var input = assembly.GetManifestResourceStream("FreshRoot.pvp-awakening-grants.json");
        return JsonSerializer.Deserialize<AwakeningRule[]>(input)
            .ToDictionary(rule => (rule.Job, rule.Branch, rule.Stage), rule => rule.Skills);
    });

    public static IEnumerable<int[]> AwakeningGrants(int job, byte grow) => SelectGrants(job, grow, omitted: false);

    public static IEnumerable<int[]> OmittedAwakeningGrants(int job, byte grow) => SelectGrants(job, grow, omitted: true);

    private static IEnumerable<int[]> SelectGrants(int job, byte grow, bool omitted)
    {
        int branch = grow & 15;
        for (int stage = 1; stage <= Math.Min(3, grow >> 4); stage++)
        {
            var profile = AwakeningProfiles.Get(job, branch, stage);
            if (profile == null) continue;
            if (!Grants.Value.TryGetValue((job, branch, stage), out var pvp))
            {
                if (!omitted) foreach (var skill in profile.Skills) yield return skill;
                continue;
            }

            foreach (var skill in profile.Skills)
            {
                var grant = Array.Find(pvp, pair => pair[0] == skill[0]);
                if (omitted ? grant == null : grant != null)
                    yield return omitted ? skill : new[] { skill[0], grant[1], skill[2] };
            }
        }
    }

    public static IEnumerable<int[]> AwakeningPassives(int job, byte grow, int stage)
    {
        if (stage is < 1 or > 3 || (grow >> 4) < stage) yield break;
        var profile = AwakeningProfiles.Get(job, grow & 15, stage);
        if (profile == null) yield break;
        foreach (var skill in profile.Skills)
        {
            if (skill.Length < 3) continue;
            var def = SkillBranches.Get(job, skill[0], grow);
            if (def != null && !def.Active) yield return skill;
        }
    }    // These passives also have verified client action branches keyed on positive rank.
    public static int FormOverrideSkill(int job, byte grow) => (job, grow & 15) switch
    {
        (0, 3) => 340, // Mercilessness (Berserker)
        (11, 1) => 53, // Accedence (Sword Master)
        _ => 0
    };
}
