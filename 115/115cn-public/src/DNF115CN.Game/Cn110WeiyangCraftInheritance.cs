using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115WeiyangApproximateCraft
{
    // Native 1157750/1158b50: each source occurrence can be inherited only once.
    private WeiyangOddCn115.Option[] Inherited(PvfWeiyangCompoundOutcomeCatalog.Odd output,
        InventoryItemRecord a, InventoryItemRecord b, bool real)
    {
        var rules = real ? odds.Real : odds.Virtual;
        var pool = WeiyangOddCn115.Read(a.State, real).Concat(WeiyangOddCn115.Read(b.State, real))
            .Where(o => o.Id != 0 && rules.TryGetValue(o.Id, out var rule) && o.Value >= rule.Minimum && o.Value <= rule.Maximum)
            .ToList();
        var result = new WeiyangOddCn115.Option[output.Options];
        for (int i = 0; i < result.Length; i++)
        {
            var candidates = pool.Where(o => real || rules[o.Id].Color == output.Mounts[i]).ToArray();
            if (candidates.Length == 0) throw new InvalidDataException("No valid inherited odd option for output color");
            var selected = candidates[random.Next(candidates.Length)];
            pool.Remove(selected);
            result[i] = selected;
        }
        return result;
    }

    // Native 1158390 and its group/count predicates use actual valid affixes, not item mount sets.
    private (uint Item, WeiyangOddCn115.Option[] Options) ChooseVirtualOutcome(
        PvfWeiyangCompoundOutcomeCatalog _, IReadOnlyList<PvfWeiyangCompoundOutcomeCatalog.Odd> candidates,
        InventoryItemRecord a, InventoryItemRecord b)
    {
        var available = WeiyangOddCn115.Read(a.State, false).Concat(WeiyangOddCn115.Read(b.State, false))
            .Where(o => o.Id != 0 && odds.Virtual.TryGetValue(o.Id, out var rule) && o.Value >= rule.Minimum && o.Value <= rule.Maximum)
            .GroupBy(o => odds.Virtual[o.Id].Color).ToDictionary(g => g.Key, g => g.Count());
        var eligible = candidates.Where(o => o.Mounts.GroupBy(color => color)
            .All(g => available.GetValueOrDefault(g.Key) >= g.Count())).ToArray();
        if (eligible.Length == 0) throw new InvalidDataException("No current PVF virtual output for source colors");
        var output = eligible[random.Next(eligible.Length)];
        return (output.Item, Inherited(output, a, b, real: false));
    }

    private PvfWeiyangCompassCatalog? compoundPopulationEffects;

    // Native 1157e60: initialize the compounded route's remaining followers and base common count.
    private void InitializeCompoundPopulation(int item, byte[] data)
    {
        var route = catalog.Routes[item];
        var population = PvfWeiyangPopulation.Read(catalog.Scripts.GetProperty(catalog.Dungeons[route.Route.Dungeon].Path).GetProperty("tokens"));
        compoundPopulationEffects ??= new PvfWeiyangCompassCatalog(catalog.Rule("miangdevilpalaceinstancebuff.etc").GetProperty("tokens"));
        data[8] = checked((byte)population.FollowerCountFor(data.AsSpan(0, 8), compoundPopulationEffects));
        data[9] = checked((byte)population.CommonCount);
    }
}
