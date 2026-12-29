using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

// Which dungeon levels does a street lead to? Everything comes from the PVF:
// town area -> dungeon gate -> world map -> dungeon levels.
internal sealed class TownBotLevels(PvfGameContent game)
{
    private const int Top = 115;
    private const int First = 5; // no ordinary weapon exists below this level
    private readonly IReadOnlyDictionary<int, string> worlds = game.Documents.Index("worldmap");
    private readonly IReadOnlyDictionary<int, string> dungeons = game.Documents.Index("dungeon");
    private readonly HashSet<int> known = game.Documents.Index("dungeon").Keys.ToHashSet();
    private readonly HashSet<int> quests = game.Documents.Index("quest").Keys.ToHashSet();
    private readonly PvfDungeonTownGates gates = new(game.Documents.Index("town").ToDictionary(
        p => p.Key, p => game.Documents.Resolve("town", p.Value)), game.Source.Read);
    private readonly ConcurrentDictionary<(uint Town, uint Area), (int Low, int High)?> ranges = new();

    internal PvfGameContent Game => game;

    // An area with a gate uses that gate. Other streets use all gates of the town.
    // A town without dungeons has no range of its own.
    internal (int Low, int High)? Range(uint town, uint area) => ranges.GetOrAdd((town, area), key =>
    {
        var own = gates.Gates.Where(g => g.Town == key.Town && g.Area == key.Area).ToArray();
        return Range(own) ?? Range(gates.Gates.Where(g => g.Town == key.Town));
    });

    private (int Low, int High)? Range(IEnumerable<PvfDungeonTownGates.Gate> streets)
    {
        var levels = streets.Select(g => g.World).Distinct().SelectMany(Dungeons).Distinct()
            .Select(Levels).OfType<(int Minimum, int Basis)>().ToArray();
        if (levels.Length == 0) return null;
        // Story maps have (almost) the same entry and monster level. Raids and events do not.
        // One map also lists much later events: keep the first unbroken run, 1-15 in Grandflores.
        var story = levels.Where(l => Math.Abs(l.Basis - l.Minimum) <= 3 && l.Basis <= Top)
            .Select(l => l.Basis).Order().ToArray();
        if (story.Length == 0)
        {
            var other = levels.Select(l => Math.Min(l.Basis, Top)).Order().ToArray();
            return (other[other.Length / 2], other[other.Length / 2]);
        }
        int low = story[0], high = low;
        foreach (int level in story)
        {
            if (level > high + 3) break;
            high = level;
        }
        if (low >= 85 && levels.Any(l => l.Basis > Top)) high = Top;
        return (low, high);
    }

    private IEnumerable<int> Dungeons(int world)
    {
        if (!worlds.TryGetValue(world, out var path)) return [];
        try
        {
            return PvfGmWorldmap.Entries(game.Source.Read(game.Documents.Resolve("worldmap", path)), known, quests)
                .Select(e => e.Dungeon).ToArray();
        }
        catch (InvalidDataException) { return []; }
    }

    private (int Minimum, int Basis)? Levels(int dungeon)
    {
        try
        {
            var tokens = game.Source.Read(game.Documents.Resolve("dungeon", dungeons[dungeon]));
            int? minimum = PvfSpecialFields.OptionalInteger(tokens, "minimum required level");
            int? basis = PvfSpecialFields.OptionalInteger(tokens, "basis level");
            return minimum is > 0 && basis is > 0 ? (minimum.Value, basis.Value) : null;
        }
        catch (InvalidDataException) { return null; } // a few special maps have several conditional levels
    }

    // Stay near the player inside the range, never above what the street's dungeons need.
    internal byte Pick(uint town, uint area, byte leader, Random random)
    {
        int level = Math.Clamp((int)leader, First, Top);
        if (Range(town, area) is not { } range) return (byte)level;
        int low = Math.Max(range.Low, First), high = Math.Max(range.High, First);
        return (byte)Math.Clamp(Math.Clamp(level, low, high) + random.Next(-2, 2), low, high);
    }
}
