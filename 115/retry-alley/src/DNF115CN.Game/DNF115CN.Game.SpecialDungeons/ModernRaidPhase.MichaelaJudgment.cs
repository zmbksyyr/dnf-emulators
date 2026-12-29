#nullable enable
using System;
using System.IO;
using System.Linq;
using DNF115CN.Game.Protocol;
using DNF115CN.Pvf;

namespace DNF115CN.Game.SpecialDungeons;

public sealed partial class ModernRaidPhase
{
    // Only the real world monster has a generation. 606 is a view of 601, not another encounter.
    public sealed record JudgmentSetup(int Preset, int Arrival, int Chains, int Damage=0, int Locks=0,
        long TruthSince=0, long DefeatedAt=0, long FrozenAt=0, long CompletedAt=0);
    private JudgmentSetup? judgment;
    internal long WorldGeneration(int location) => worldGenerations.TryGetValue(location, out long serial) ? serial : 0;

    private bool ExecuteJudgment(PvfSection action)
    {
        if (rules.Judgment is not {} data) return false;
        if (ExecuteJudgmentTerminal(action,data)) return true;
        if (ExecuteJudgmentTransition(action,data)) return true;
        if (Symbol("phase") != 1 || Symbol("ui phase") != 1) return false;
        var cells = action.Values;
        switch (action.Name)
        {
            case "move all party to location":
                if (judgment != null || cells.Count != 1 || action.Integers is not [1] || !rules.Locations.Any(x => x.Index == 1))
                    throw new InvalidDataException("Invalid Judgment arrival");
                judgment = new(0, 1, 0);
                effects.Add(new Effect(MichaelaMove, cells.ToArray()) { AtMilliseconds = nowMilliseconds });
                Revision++;
                return true;
            case "add michaela buff count" when cells.Count == 2 && cells[0].Text == "chains_of_precepts":
                if (judgment is not { Preset:0, Chains:0 } || action.Integers is not [int amount] || amount != data.MaxChains)
                    throw new InvalidDataException("Unexpected Judgment chain grant");
                judgment = judgment with { Chains = amount };
                Revision++;
                return true;
            case "summon objects by preset with location":
                if (judgment is not { Preset:0 } || judgment.Chains != data.MaxChains || worldSerial != 0 ||
                    cells.Count != 1 || action.Integers is not [10] || worldMonsters.Count != 0 ||
                    !SpawnWorldMonster(data.Apostle.Location, data.Apostle.Type))
                    throw new InvalidDataException("Invalid Judgment preset");
                judgment = judgment with { Preset = 10 };
                SetDungeonState(data.Apostle.Dungeon, "open");
                objects[data.Apostle.Symbol] = "normal";
                objects[data.Inner.Symbol] = "normal";
                SetSymbol(data.Apostle.Type + " hp", data.Apostle.Hp);
                return true;
        }
        return false;
    }

    // Resolve the virtual actor through the authored shared-HP relation. Never persist a second HP pool.
    public int? JudgmentHp(int actorIndex)
    {
        if (rules.Judgment is {} second && judgment?.Preset==20 && actorIndex==second.Truth.Index)
            return Symbol(second.Truth.Type+" hp");
        if (rules.Judgment is not {} data || judgment?.Preset != 10 ||
            (actorIndex != data.Apostle.Index && actorIndex != data.Inner.Index)) return null;
        return Symbol(data.Apostle.Type + " hp");
    }

    private void RestoreJudgment(JudgmentSetup? saved)
    {
        if (rules.Judgment is not {} data)
        {
            if (saved != null) throw new InvalidDataException("Judgment state outside Judgment mode");
            return;
        }
        var moves = effects.Where(x => x.Name == MichaelaMove).ToArray();
        if (!IsMichaela || rules.Index != 1 || (Cleared && saved?.Preset!=30) || symbols.ContainsKey(data.Inner.Type + " hp") ||
            objects.ContainsKey(data.Inner.Type) || worldReservations.Count != 0)
            throw new InvalidDataException("Unexpected Judgment state");
        if (saved == null)
        {
            if (Symbol("phase") != 0 || Symbol("ui phase") != 0 || moves.Length != 0 || worldMonsters.Count != 0 ||
                worldSerial != 0 || objects.ContainsKey(data.Apostle.Type) || symbols.ContainsKey(data.Apostle.Type + " hp"))
                throw new InvalidDataException("Missing Judgment snapshot");
            return;
        }
        if (saved.Preset is 0 or 10 && (saved.TruthSince!=0 || saved.DefeatedAt!=0 || saved.FrozenAt!=0 || saved.CompletedAt!=0))
            throw new InvalidDataException("Unexpected terminal Judgment clock");
        if (saved.Preset is 0 or 20 or 30) { RestoreJudgmentTransition(saved,data,moves);return; }
        var a = data.Apostle;
        if (saved.Preset != 10 || saved.Arrival != 1 || saved.Chains != data.MaxChains ||
            Symbol("phase") != 1 || Symbol("ui phase") != 1 || Symbol("phase transition") != 0 ||
            moves.Length > 1 || moves.Any(m => m.Values.Length != 1 || m.Values[0].Text != null || m.Values[0].Bits != 1) ||
            dungeonStates[a.Dungeon] != "open" || worldSerial != 1 || worldMonsters.Count != 1 || worldGenerations.Count != 1 ||
            !worldMonsters.TryGetValue(a.Location, out var name) || name != a.Type ||
            !worldGenerations.TryGetValue(a.Location, out long serial) || serial != 1 ||
            !objects.TryGetValue(a.Type, out var state) || state != "live" || Symbol("is exist " + a.Type) != 1 ||
            !objects.TryGetValue(a.Symbol, out var outer) || outer != "normal" ||
            !objects.TryGetValue(data.Inner.Symbol, out var inner) || inner != "normal" || saved.Damage < 0 || saved.Damage > a.Hp ||
            saved.Locks != Array.FindAll(a.Locks,n=>n >= a.Hp - saved.Damage).Length ||
            !symbols.TryGetValue(a.Type + " hp",out int hp) || hp != a.Hp - saved.Damage)
            throw new InvalidDataException("Corrupt Judgment opening");
        judgment = saved;
    }
}
