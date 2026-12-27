using System;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn110WeaponBias
{
    // Native 14286f0/14287b0: choose a weighted row first, then split eligible
    // weapons by own/other job. Keep the selected row's quantity, not just its ID.
    public PvfBoosterTable.Candidate Pick(PvfBoosterTable.Group pool, Random random, CharacterRecord? player)
    {
        var selected = PvfBoosterTable.Pick(pool, random.Next(pool.Candidates.Sum(c => c.Weight)));
        if (player == null || lookup(selected.Item) is not { Rarity: >= 0 } original ||
            !jobs.TryGetValue(player.Job, out var job) || !rules.ContainsKey((job, player.Growth))) return selected;
        var eligible = pool.Candidates.Where(c => c.Weight > 0 && lookup(c.Item) is { } w &&
            w.Rarity == original.Rarity && w.Legacy == original.Legacy).ToArray();
        var own = eligible.Where(c => IsOwn(c.Item, player)).ToArray();
        var other = eligible.Where(c => !IsOwn(c.Item, player)).ToArray();
        if (own.Length == 0 || other.Length == 0) return selected;
        var group = new PvfBoosterTable.Group(1, random.Next(2) == 0 ? own : other);
        return PvfBoosterTable.Pick(group, random.Next(group.Candidates.Sum(c => c.Weight)));
    }
}

public sealed partial class PvfContentRewardPools
{
    public Cn110WeaponBias? WeaponBias { get; set; }

    public PvfContentRewardRecipe.Selection[] Expand(PvfContentRewardRecipe.Selection selected,
        Random random, CharacterRecord? character)
    {
        var pool = Pool(selected);
        if (pool == null) return [selected];
        if (selected.Count is 0 or > 1024) throw new InvalidDataException("Excessive virtual reward quantity");
        if (pool.Candidates.Length == 0) return [];
        var result = new PvfContentRewardRecipe.Selection[checked((int)selected.Count)];
        for (int i = 0; i < result.Length; i++)
        {
            var row = WeaponBias != null ? WeaponBias.Pick(pool, random, character)
                : PvfBoosterTable.Pick(pool, random.Next(pool.Candidates.Sum(c => c.Weight)));
            result[i] = new(row.Item, row.Quantity, selected.Equipment);
        }
        return result;
    }
}
