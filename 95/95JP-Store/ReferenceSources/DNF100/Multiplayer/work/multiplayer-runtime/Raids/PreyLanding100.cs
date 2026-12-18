using System.Collections.Immutable;

namespace Dnf100.Multiplayer.Raids;

internal readonly record struct PreyRaidSeat100(ushort Actor, long Selection, byte Squad);
internal readonly record struct PreyBoarding100(Guid Run, int Phase, PreyRaidSeat100 Seat, bool Right, long Sequence);
internal readonly record struct PreyArrival100(Guid Run, int Phase, long Flight, int Stop, int Dungeon,
    long BoardingCutoff, DateTimeOffset ArrivedAt, DateTimeOffset Departure);
internal sealed record PreyLanding100(PreyArrival100 Arrival, bool Right, ImmutableArray<PreyRaidSeat100> Members);

internal static class PreyLandingGate100
{
    // Run, arrival, seats and boarding stamps come from the current battle owner under its lock.
    // A previous stop's request must remain invalid even if the next flight visits the same dungeon.
    internal static PreyLanding100? Prepare(PreyRaidDefinition100 definition, PreyArrival100 arrival,
        PreyArrival100 current, DateTimeOffset now, RaidDungeonState currentDungeonState, bool right,
        PreyRaidSeat100 captain, IReadOnlyCollection<PreyRaidSeat100> currentSeats,
        IReadOnlyCollection<PreyBoarding100> boarding, IReadOnlyCollection<PreyRaidSeat100> offered)
    {
        if (arrival != current || current.Run == Guid.Empty || current.Flight <= 0 || current.BoardingCutoff <= 0 ||
            current.Phase < 0 || current.Phase >= definition.Phases.Length || now < current.ArrivedAt || now >= current.Departure ||
            currentDungeonState != RaidDungeonState.Open || captain is { Actor: 0 or ushort.MaxValue } ||
            captain.Selection <= 0 || captain.Squad == 0 || captain.Squad > definition.Capacity / 4 || !currentSeats.Contains(captain))
            return null;

        var phase = definition.Phases[current.Phase];
        var dungeon = phase.Dungeons.FirstOrDefault(row => row.Id == current.Dungeon);
        if (dungeon is null || !phase.PermitsLanding(current.Stop, dungeon, right)) return null;
        var expected = boarding.Where(entry => entry.Run == current.Run && entry.Phase == current.Phase && entry.Right == right &&
                entry.Sequence > 0 && entry.Sequence <= current.BoardingCutoff && currentSeats.Contains(entry.Seat))
            .Select(entry => entry.Seat).OrderBy(seat => seat.Actor).ToImmutableArray();
        if (expected.Length is < 1 or > 4 || !expected.Contains(captain) ||
            expected.Select(seat => seat.Actor).Distinct().Count() != expected.Length ||
            !expected.SequenceEqual(offered.OrderBy(seat => seat.Actor)))
            return null;
        return new(current, right, expected);
    }
}
