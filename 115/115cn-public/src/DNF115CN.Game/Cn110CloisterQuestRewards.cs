using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class Cn110CloisterQuestRewards
{
    public sealed record Entry(int Stage, uint Recipe, uint Count, int Probability);
    public int TotalProbability { get; }
    public Entry[] Entries { get; }

    public Cn110CloisterQuestRewards(IReadOnlyList<PvfToken> operation, IReadOnlyList<PvfToken> legion)
    {
        TotalProbability = PvfSpecialFields.Integer(legion, "total probability rate");
        var values = PvfSpecialFields.Integers(operation, "dungeon operation clear reward");
        if (TotalProbability <= 0 || values.Length % 5 != 0)
            throw new InvalidDataException("Invalid Cloister quest reward table");
        var entries = new List<Entry>();
        for (int i = 0; i < values.Length; i += 5)
        {
            if (values[i] < 0 || values[i + 1] <= 0 || values[i + 2] <= 0 ||
                values[i + 3] < 0 || values[i + 3] > TotalProbability || values[i + 4] != 1)
                throw new InvalidDataException("Unsupported Cloister quest clear reward");
            entries.Add(new(values[i], checked((uint)values[i + 1]), checked((uint)values[i + 2]), values[i + 3]));
        }
        Entries = entries.ToArray();
    }

    public static Cn115ContentRewards.Draw[] Resolve(PvfLegionCatalog.Definition rule,
        LegionRun run, LegionRun.Member member, SpecialDungeonUsage allowance, bool succeeded,
        SqliteCharacterStore? characters, PvfQuestChain? quests, SqliteInventoryStore storage,
        Cn115ContentRewards rewards, Random random)
    {
        if (!succeeded || allowance.Amount == 0 || member.DisconnectedAt.HasValue ||
            run.Content != "Dimension Cloister" || characters == null || quests == null ||
            rule.CloisterQuestRewards is not { } catalog ||
            !rule.Operations.TryGetValue(run.SelectedId, out var operation) || operation.Type != 8)
            return [];

        // Only still-incomplete collection quests create demand. Group shared items so
        // multiple quest declarations cannot multiply the material allowance.
        var limits = characters.ActiveQuests(member.Account, member.Character)
            .Where(q => q.Remaining != 0)
            .Select(q => quests.Objective(q.Id)).OfType<PvfQuestObjectives.Collect>()
            .SelectMany(q => q.Items).GroupBy(i => i.Item)
            .ToDictionary(g => g.Key, g => checked((uint)g.Max(i => i.Count)));
        var requests = catalog.Entries
            .Where(r => r.Stage == run.RewardStageIndex && random.Next(catalog.TotalProbability) < r.Probability)
            .Select(r => new Cn115ContentRewards.Request(r.Recipe, r.Count, "quest")).ToArray();
        return rewards.ResolveQuestRewards(requests, storage.List(member.Account, member.Character), random, limits);
    }
}
