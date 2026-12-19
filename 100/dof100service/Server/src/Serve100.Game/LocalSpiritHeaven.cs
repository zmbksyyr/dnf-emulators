using System.Collections.Immutable;
using System.Diagnostics;

namespace Serve100.Game;

/// <summary>One cell of the 5x5 Spirit Heaven board. Kind is the native
/// soul-point category: 0 ordinary, 1 named, 2 boss.</summary>
public sealed record LocalSpiritHeavenCell(byte X, byte Y, uint Monster, byte Kind, uint Passive);

/// <summary>Frozen PVF boss-rush resource for dungeon 337. Monster placement
/// is seeded at admission time; this snapshot keeps the source lists.</summary>
public sealed record LocalSpiritHeaven(
    uint DurationSeconds,
    ImmutableArray<uint> Monsters,
    int BossCount,
    int NamedCount,
    ImmutableArray<uint> PassiveNormal,
    ImmutableArray<uint> PassiveHard,
    ImmutableArray<int> SoulPoints,
    ImmutableArray<int> RankThresholds);

public static class LocalSpiritHeavenRules
{
    public const uint Dungeon = 337;
    public const int Gate = 100;
    public const int GridWidth = 5;
    public const int GridHeight = 5;
    public const int CellCount = GridWidth * GridHeight;

    public static bool Supported(uint id) => id == Dungeon;
    public static bool Allowed(LocalCharacter character) => character.Level >= 95;

    public static uint Passive(LocalSpiritHeaven rules, byte kind, byte difficulty)
        => (difficulty == 1 ? rules.PassiveHard : rules.PassiveNormal)[kind == 0 ? 0 : 1];

    /// <summary>Native 100cn sends a 13-byte cell list in row-major order and
    /// derives the board's monster categories from the same layout.</summary>
    public static ImmutableArray<LocalSpiritHeavenCell> Cells(LocalDungeonDefinition definition)
    {
        if (definition.SpiritHeaven is not { } rules || definition.Rooms.IsDefaultOrEmpty)
            return [];
        if (definition.Rooms.Length != CellCount)
            throw new InvalidDataException("Spirit Heaven layout must contain 25 cells");
        var cells = new LocalSpiritHeavenCell[CellCount];
        var seen = new bool[CellCount];
        foreach (var room in definition.Rooms)
        {
            int index = room.Y * GridWidth + room.X;
            if (room.X >= GridWidth || room.Y >= GridHeight || seen[index])
                throw new InvalidDataException("Spirit Heaven cell coordinate is invalid");
            seen[index] = true;
            if (room.Monsters.IsEmpty)
            {
                cells[index] = new(room.X, room.Y, 0, 0, 0);
                continue;
            }
            if (room.Monsters.Length != 1 || room.Monsters[0] is not { BlocksRoom: true, Dummy: false })
                throw new InvalidDataException("Spirit Heaven cell must hold one blocking monster");
            var monster = room.Monsters[0];
            byte kind = monster.Type switch { 3 => (byte)2, 2 => (byte)1, 0 => (byte)0, _ => throw new InvalidDataException("Spirit Heaven monster category is invalid") };
            cells[index] = new(room.X, room.Y, monster.Code, kind, Passive(rules, kind, definition.Difficulty));
        }
        if (seen.Any(value => !value))
            throw new InvalidDataException("Spirit Heaven layout is incomplete");
        return cells.ToImmutableArray();
    }

    /// <summary>Binds the seeded monster/category shuffle to a template board.
    /// The sequence matches the 100cn re-implementation observed from its
    /// 5x5 battle-rush board: start cell first, then remaining cells by Y/X,
    /// with both arrays shuffled by consecutive Random.Next draws.</summary>
    public static LocalDungeonDefinition Bind(LocalDungeonDefinition template, uint seed)
    {
        if (template.SpiritHeaven is not { } rules) return template;
        if (template.Rooms.Length != CellCount || rules.Monsters.Length != CellCount - 1)
            throw new InvalidDataException("Spirit Heaven template is incomplete");
        var ordered = LocalDungeonNavigation.OrderedRooms(template);
        if (ordered.Length != CellCount || ordered[0].X != template.Start.X || ordered[0].Y != template.Start.Y)
            throw new InvalidDataException("Spirit Heaven start cell is invalid");
        var monsters = rules.Monsters.ToArray();
        var kinds = new byte[monsters.Length];
        for (int index = 0; index < kinds.Length; index++)
            kinds[index] = (byte)(index < rules.BossCount ? 2 : index < rules.BossCount + rules.NamedCount ? 1 : 0);
        var random = new Random(unchecked((int)seed));
        for (int index = monsters.Length - 1; index > 0; index--)
        {
            int other = random.Next(index + 1);
            (monsters[index], monsters[other]) = (monsters[other], monsters[index]);
            other = random.Next(index + 1);
            (kinds[index], kinds[other]) = (kinds[other], kinds[index]);
        }
        var bound = ImmutableArray.CreateBuilder<LocalDungeonRoom>(ordered.Length);
        bound.Add(ordered[0] with { Monsters = ImmutableArray<LocalDungeonMonster>.Empty });
        for (int index = 1; index < ordered.Length; index++)
        {
            byte type = kinds[index - 1] switch { 2 => (byte)3, 1 => (byte)2, _ => (byte)0 };
            bound.Add(ordered[index] with { Monsters = [new LocalDungeonMonster(monsters[index - 1], template.BasisLevel, type)] });
        }
        var rooms = bound.MoveToImmutable();
        return template with { Start = rooms[0], Rooms = rooms };
    }

    public static uint RemainingSeconds(LocalDungeonState run, long now, long frequency)
    {
        var rules = run.Definition?.SpiritHeaven;
        if (rules is null || run.SpiritLoadedAtTimestamp <= 0) return rules?.DurationSeconds ?? 0;
        if (frequency <= 0) throw new InvalidDataException("Spirit Heaven clock frequency is invalid");
        long elapsed = now - run.SpiritLoadedAtTimestamp;
        if (elapsed <= 0) return rules.DurationSeconds;
        double remaining = rules.DurationSeconds - elapsed / (double)frequency;
        if (remaining <= 0) return 0;
        return (uint)Math.Min(rules.DurationSeconds, Math.Ceiling(remaining));
    }

    public static LocalDungeonState OnLoaded(LocalDungeonState run, long now, long frequency)
    {
        if (run.Definition?.SpiritHeaven is not { } rules) return run;
        if (run.SpiritLoadedAtTimestamp <= 0)
            return run with { SpiritLoadedAtTimestamp = now, SpiritRemainingSeconds = rules.DurationSeconds, SpiritTimedOut = false };
        uint remaining = RemainingSeconds(run, now, frequency);
        return run with { SpiritRemainingSeconds = remaining, SpiritTimedOut = run.SpiritTimedOut || remaining == 0 };
    }

    /// <summary>Returns the next projected second, or zero when the attempt has
    /// reached its timeout. Null means the second has not changed yet.</summary>
    public static uint? Advance(LocalDungeonState run, long now, long frequency)
    {
        if (run.Definition?.SpiritHeaven is null || run.SpiritLoadedAtTimestamp <= 0 || run.SpiritTimedOut) return null;
        uint remaining = RemainingSeconds(run, now, frequency);
        return remaining < run.SpiritRemainingSeconds ? remaining : null;
    }
}

public sealed record LocalSpiritHeavenClockCommand(Guid RunId) : SessionCommand;
