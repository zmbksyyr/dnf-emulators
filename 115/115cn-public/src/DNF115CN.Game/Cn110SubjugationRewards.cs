using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class Cn110SubjugationRewards
{
    public sealed record Reward(uint Item, int Weight, uint Count);
    private readonly Dictionary<uint, Reward[]> rewards;
    public Cn110SubjugationRewards(IReadOnlyList<PvfToken> tokens, Func<uint, bool> isSubjugation, Func<uint, bool> stackable)
    {
        var found = new Dictionary<uint, List<Reward>>();
        foreach (var block in PvfSpecialFields.Blocks(tokens, "dungeon_index specific reward rate"))
        foreach (var values in PvfSpecialFields.Blocks(block, "dungeon type"))
        {
            if (values.Count < 6 || (values.Count - 1) % 5 != 0 || values.Any(t => !t.IsInteger))
                throw new InvalidDataException("Invalid dungeon-specific clear reward table");
            foreach (var row in values.Skip(1).Select(t => t.Bits).Chunk(5))
            {
                if (row[0] <= 0 || !isSubjugation((uint)row[0])) continue;
                // Native13c7e50/13c8e70: dungeon, type(0), item, weight, count.
                if (row[1] != 0 || row[2] <= 0 || row[3] <= 0 || row[4] <= 0 || !stackable((uint)row[2]))
                    throw new InvalidDataException("Unsupported subjugation clear reward: " + row[0]);
                if (!found.TryGetValue((uint)row[0], out var pool)) found[(uint)row[0]] = pool = new();
                pool.Add(new((uint)row[2], row[3], (uint)row[4]));
            }
        }
        rewards = found.ToDictionary(p => p.Key, p => p.Value.ToArray());
    }

    public static Cn110SubjugationRewards Create(PvfGameContent content) => new(content.Source.Read("etc/itemdropinfo_clearreward.etc"), id =>
    {
        if (!content.Documents.Index("dungeon").TryGetValue(checked((int)id), out var path)) return false;
        var tokens = content.Source.Read(content.Documents.Resolve("dungeon", path));
        bool Has(string label) => tokens.Any(t => t.Kind == 3 && t.Label == label);
        return Has("raid normal dungeon") && (Has("anton dungeon") || Has("normal luke dungeon"));
    }, id => content.Items.FindStackable(id) != null);

    public PvfContentRewardRecipe.Selection[] Roll(QuestAdventureProfile profile, Random random)
    {
        if (!profile.Ordinary || profile.IsWeiyang || profile.DisableCardReward || profile.IsPractice || !rewards.TryGetValue(profile.Id, out var pool)) return [];
        long total = pool.Sum(r => (long)r.Weight), pick = random.NextInt64(total);
        foreach (var reward in pool)
        {
            if (pick < reward.Weight) return [new(reward.Item, reward.Count, null)];
            pick -= reward.Weight;
        }
        throw new InvalidDataException("Invalid subjugation reward weights");
    }
}
