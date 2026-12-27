using System.Collections.Generic;
using System.Linq;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

// CN 1.1.0 RVA e71e10: share the paid reward draw/commit with ordinary rewards.
public static class Cn110LegionQuestRewards
{
    public static Cn115ContentRewards.Request[] Select(PvfLegionCatalog.Definition rule,
        LegionRun run, LegionRun.Member member, SpecialDungeonUsage allowance,
        bool succeeded, SqliteCharacterStore? characters)
    {
        if (characters == null || allowance.Amount == 0 || !succeeded || !run.IsTerminalStage)
            return [];

        IEnumerable<PvfLegionCatalog.ClearQuestReward> candidates;
        if (run.Venus != null && run.Difficulty == "master" && !member.DisconnectedAt.HasValue
            && rule.LateRules is { } late && run.RewardPhase == late.VenusClearQuestReward[0])
        {
            var reward = late.VenusClearQuestReward;
            candidates = [new(late.VenusClearQuest, reward[0], checked((uint)reward[1]), checked((uint)reward[2]))];
        }
        else if (run.Content == "ForestOfAwakeningHard" ||
            (run.Content == "DuskyIsland" && !member.DisconnectedAt.HasValue &&
             rule.Operations.TryGetValue(run.SelectedId, out var operation) && operation.Type == 17))
        {
            candidates = rule.ClearQuestRewards;
        }
        else return [];

        var active = characters.ActiveQuests(member.Account, member.Character).Select(q => (int)q.Id).ToHashSet();
        var completed = characters.CompletedQuests(member.Account, member.Character).ToHashSet();
        return candidates.Where(q => q.Phase == run.RewardPhase && active.Contains(q.Quest) &&
                !completed.Contains(checked((uint)q.Quest)))
            .Select(q => new Cn115ContentRewards.Request(q.Recipe, q.Count, "quest")).ToArray();
    }
}
