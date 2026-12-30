#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.Frozen;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/// <summary>Compiled normal opening. A dummy is a preset marker, never a playable location.</summary>
public sealed record MichaelaPhaseData(
    FrozenDictionary<int, IReadOnlyList<MichaelaPhaseData.Placement>> Presets,
    int ChainLimit, string ObjectsSha256, string BuffsSha256)
{
    public sealed record Placement(int Index, string Type, string State, int Location, int? Dungeon, int? StaticHp);
}

public sealed partial class PvfMichaelaRaid
{
    private static MichaelaPhaseData Opening(Func<string, PvfCompiledTable> read, PvfModernRaidCatalog.Location[] locations,
        PvfModernRaidCatalog.Dungeon[] dungeons, HashSet<int> dummySlots)
    {
        var table = Owned(read, PvfMichaelaCatalog.ObjectsPath);
        var buff = new PvfMichaelaNormalBuffCatalog(read);
        string Text(PvfCompiledTable t, int parent, string name) =>
            OptText(Child(t, parent, name)) ?? throw Bad("Missing Michaela text " + name);
        var chain = buff.BuffInfo.Single(b => Text(buff.Table, b.Index, "[TYPE]") == "chains_of_precepts");
        int limit = Positive(Scalar(buff.Table, chain.Index, "[MAX STACK]"));
        var family = Child(table, -1, "[OBJECTS]");
        var definitions = Children(table, family.Index, "[OBJECT]")
            .Where(o => Text(table, o.Index, "[TYPE]").StartsWith("1P_", StringComparison.Ordinal))
            .ToDictionary(o => Text(table, o.Index, "[TYPE]"), StringComparer.Ordinal);
        var root = Child(table, -1, "[OBJECT PRESETS WITH LOCATION]");
        var rows = new Dictionary<int, IReadOnlyList<MichaelaPhaseData.Placement>>();
        foreach (var preset in Children(table, root.Index, "[OBJECT PRESET]"))
        {
            int key = Scalar(table, preset.Index, "[INDEX]");
            if (key is < 11 or > 14) continue;
            var cells = Child(table, preset.Index, "[OBJECT LOCATION]").Cells;
            if (cells.Length != 24) throw Bad("Invalid Michaela opening placement count");
            var placed = new List<MichaelaPhaseData.Placement>();
            for (int i = 0; i < cells.Length; i += 2)
            {
                if (cells[i].Text is not {} type || !definitions.TryGetValue(type, out var def))
                    throw Bad("Unknown Michaela preset object");
                int location = NonNegative(Integer(cells[i+1]));
                int id = Positive(Scalar(table, def.Index, "[INDEX]"));
                string state = Label(Text(table, def.Index, "[STATE SYMBOL]"));
                int? dungeon = OptScalar(table, def.Index, "[DUNGEON INDEX]");
                int? hp = OptScalar(table, def.Index, "[STATIC HP]");
                bool dummy = type == "1P_DUMMY_DEFAULT";
                if (dummy ? (id != 901 || !dummySlots.Contains(location) || dungeon != null || hp != null)
                          : (!locations.Any(l => l.Index == location) || !dungeons.Any(d => d.Index == dungeon) || hp is not > 0))
                    throw Bad("Michaela object/slot mismatch: " + type);
                placed.Add(new(id, type.ToLowerInvariant(), state, location, dungeon, hp));
            }
            if (placed.Count(x => x.Dungeon == null) != 1 || placed.DistinctBy(x => x.Location).Count() != placed.Count ||
                placed.DistinctBy(x => x.Index).Count() != placed.Count || placed.DistinctBy(x => x.State).Count() != placed.Count ||
                !rows.TryAdd(key, placed.AsReadOnly())) throw Bad("Duplicate Michaela opening entry");
        }
        if (rows.Count != 4 || rows.Values.Any(p => !p.Select(x => x.Index).ToHashSet().SetEquals(rows[11].Select(x => x.Index))))
            throw Bad("Michaela opening preset coverage mismatch");
        return new(rows.ToFrozenDictionary(), limit, table.Sha256, buff.Table.Sha256);
    }
}
