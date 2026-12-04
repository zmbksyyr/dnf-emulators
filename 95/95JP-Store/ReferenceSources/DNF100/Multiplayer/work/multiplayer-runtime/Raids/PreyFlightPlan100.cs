using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Dnf100.Multiplayer.Raids;

internal sealed record PreyFlightPhase100(int FlightSeconds, ImmutableArray<int> Stops, ImmutableDictionary<int, int> Targets);
internal sealed record PreyFlightPlan100(Guid BattleId, int PreparationSeconds, ImmutableArray<PreyFlightPhase100> Phases)
{
    // Preserve the 95 ordinary raid distribution, with dungeon ids and weights from CN100.
    // The battle id comes from a server allocation. Retries before commit use exactly the same draw.
    internal static PreyFlightPlan100 Prepare(PreyRaidDefinition100 definition, Guid battleId)
    {
        if (battleId == Guid.Empty) throw new ArgumentException("A Prey battle id is required", nameof(battleId));
        var random = new Random(BinaryPrimitives.ReadInt32LittleEndian(SHA256.HashData(battleId.ToByteArray())));
        var first = definition.Phases[0];
        var firstStops = Enumerable.Range(first.FirstStop, first.LastStop - first.FirstStop + 1).ToArray();
        var sanctuaries = firstStops.Where((_, index) => index % 4 == 0).ToArray();
        var otherStops = firstStops.Except(sanctuaries).ToArray();
        var defences = first.Dungeons.Where(row => row.LandingWeight > 0 && row.InitialState == RaidDungeonState.Open).ToList();
        if (sanctuaries.Length != first.ProgressDungeons.Length || defences.Count < 2)
            throw new InvalidDataException("Prey cannot allocate its ordinary phase-one stops");
        random.Shuffle(sanctuaries);
        random.Shuffle(otherStops);

        var startDefences = new List<int>(2);
        for (int count = 0; count < 2; count++)
        {
            int roll = random.Next(defences.Sum(row => row.LandingWeight));
            var selected = defences.First(row => (roll -= row.LandingWeight) < 0);
            startDefences.Add(selected.Id);
            defences.Remove(selected);
        }
        var regular = first.Dungeons.Where(row => row.Kind is not ("sanctuary" or "slenikon defence")).Select(row => row.Id).Concat(startDefences).ToArray();
        if (regular.Length > otherStops.Length) throw new InvalidDataException("Prey has more dungeons than phase-one stops");
        var targets = sanctuaries.Zip(first.ProgressDungeons).Concat(otherStops.Zip(regular))
            .ToImmutableDictionary(row => row.First, row => row.Second);

        var second = definition.Phases[1];
        int boss = second.FixedStops.Single(row => row.Value == second.ProgressDungeons.Single()).Key;
        var secondStops = second.FixedStops.Keys.Where(stop => stop != boss).Order().SelectMany(stop => new[] { stop, boss }).ToImmutableArray();
        if (secondStops.IsEmpty || secondStops[0] != second.FirstStop)
            throw new InvalidDataException("Prey phase two must begin at an outer stop");
        return new(battleId, definition.StartDelaySeconds,
            [new(first.FlightSeconds, firstStops.ToImmutableArray(), targets), new(second.FlightSeconds, secondStops, second.FixedStops)]);
    }

    // A phase begins with a flight to its first stop. No landing candidate exists during that flight.
    // Boarding cutoff is supplied as of the actual arrival by the battle owner, never by the requesting player.
    internal PreyArrival100? ArrivalAt(int phase, DateTimeOffset phaseStarted, DateTimeOffset now, long boardingCutoff)
    {
        if (phase < 0 || phase >= Phases.Length || boardingCutoff < 0 || now < phaseStarted) return null;
        var route = Phases[phase];
        long travel = TimeSpan.FromSeconds(route.FlightSeconds).Ticks;
        long flight = (now - phaseStarted).Ticks / travel;
        if (flight == 0) return null;
        int stop = route.Stops[(int)((flight - 1) % route.Stops.Length)];
        var arrived = phaseStarted.AddTicks(checked(flight * travel));
        return new(BattleId, phase, flight, stop, route.Targets.GetValueOrDefault(stop), boardingCutoff, arrived, arrived.AddTicks(travel));
    }
}
