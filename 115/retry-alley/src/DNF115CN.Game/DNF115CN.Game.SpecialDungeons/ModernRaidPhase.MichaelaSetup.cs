#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Game.Protocol;
using DNF115CN.Pvf;

namespace DNF115CN.Game.SpecialDungeons;

public sealed partial class ModernRaidPhase
{
    // Members, RNG, type symbols and monster generations are already checkpointed by the run/phase.
    public sealed record MichaelaSetup(int Preset, int Arrival, int Chains);
    private MichaelaSetup? opening;
    internal int? MichaelaArrival => rules.Judgment == null ? opening?.Arrival : judgment?.Arrival;
    internal const string MichaelaMove = "michaela move all";
    private const string Angry = "1p angry object";

    private bool ExecuteMichaelaOpening(PvfSection action)
    {
        if (rules.Index != 1 || rules.MichaelaOpening is not {} data || Symbol("phase") != 1) return false;
        var values = action.Values;
        switch (action.Name)
        {
            case "summon objects by preset with location":
            {
                int[] keys = action.Integers;
                if (opening != null || worldMonsters.Count != 0 || keys.Length != values.Count || keys.Length != data.Presets.Count ||
                    !keys.ToHashSet().SetEquals(data.Presets.Keys)) throw new InvalidDataException("Unexpected Michaela opening preset");
                // [SERVER_POLICY] uniform choice in script order, using the run's persisted PRNG.
                int key = keys[Choose(keys.Length)];
                opening = new(key, -1, 0);
                foreach (var placement in data.Presets[key])
                {
                    // Marker 901 is part of the preset but has no playable dungeon, HP, or encounter.
                    if (placement.Dungeon == null) continue;
                    if (!SpawnWorldMonster(placement.Location, placement.Type)) throw new InvalidDataException("Michaela location already occupied");
                    // [SERVER_POLICY] an active, unengaged opening object starts in the ordinary state.
                    objects[placement.State] = "normal";
                    SetSymbol(placement.Type + " hp", placement.StaticHp!.Value);
                }
                return true;
            }
            case "move all party to location" when opening != null && Symbol("ui phase") == 1:
            {
                if (values.Count != 1 || action.Integers is not [int target] || target != 1 || !rules.Locations.Any(l => l.Index == target))
                    throw new InvalidDataException("Invalid Michaela arrival");
                opening = opening with { Arrival = target };
                effects.Add(new Effect(MichaelaMove, values.ToArray()) { AtMilliseconds = nowMilliseconds });
                Revision++;
                return true;
            }
            case "add michaela buff count" when opening != null && values.Count == 2 && values[0].Text == "chains_of_precepts":
            {
                if (action.Integers is not [int amount] || amount <= 0 || amount > data.ChainLimit - opening.Chains)
                    throw new InvalidDataException("Michaela chain count out of bounds");
                opening = opening with { Chains = opening.Chains + amount };
                Revision++;
                return true;
            }
            case "pick random angry object" when opening != null:
            {
                // [SERVER_POLICY] choose once from living, actually deployed script candidates.
                string[] candidates = values.Select(v => MichaelaLabel(v.Text ?? throw new InvalidDataException("Invalid angry target")))
                    .Where(name => worldMonsters.ContainsValue(name) && objects.GetValueOrDefault(name) == "live")
                    .Distinct(StringComparer.Ordinal).ToArray();
                string chosen = candidates.Length == 0 ? "invalid" : candidates[Choose(candidates.Length)];
                if (objects.GetValueOrDefault(Angry) != chosen)
                {
                    objects[Angry] = chosen;
                    Revision++;
                    events.Enqueue(new Event("on change symbol", 0, 0, Angry));
                }
                return true;
            }
        }
        return false;
    }

    private void RestoreMichaelaOpening(MichaelaSetup? saved)
    {
        if ((!IsMichaela || rules.Judgment != null) && saved == null) return;
        var moves = effects.Where(e => e.Name == MichaelaMove).ToArray();
        bool scoped = IsMichaela && rules.Index == 1 && rules.MichaelaOpening != null;
        if (saved == null)
        {
            if (moves.Length != 0 || (scoped && (worldMonsters.Count != 0 || (Symbol("phase") == 1 && !Failed))))
                throw new InvalidDataException("Missing Michaela opening snapshot");
            return;
        }
        if (!scoped || Symbol("phase") != 1 || !rules.MichaelaOpening!.Presets.TryGetValue(saved.Preset, out var placed) ||
            saved.Arrival != 1 || saved.Chains < 0 || saved.Chains > rules.MichaelaOpening.ChainLimit ||
            moves.Length > 1 || moves.Any(e => e.Values.Length != 1 || e.Values[0].Text != null || e.Values[0].Bits != saved.Arrival))
            throw new InvalidDataException("Invalid Michaela opening snapshot");
        var active = placed.Where(x => x.Dungeon.HasValue).ToArray();
        if (active.Length != worldMonsters.Count || active.Where((x,i) => worldGenerations.GetValueOrDefault(x.Location) != i+1L).Any() || worldSerial != active.Length || active.Any(x => worldMonsters.GetValueOrDefault(x.Location) != x.Type ||
            objects.GetValueOrDefault(x.Type) != "live" || objects.GetValueOrDefault(x.State) != "normal" ||
            Symbol(x.Type + " hp") <= 0 || Symbol(x.Type + " hp") > x.StaticHp) ||
            !active.Any(x => x.Index is >= 151 and <= 154 && x.Type == objects.GetValueOrDefault(Angry)))
            throw new InvalidDataException("Invalid Michaela opening object or target");
        opening = saved;
    }
}
