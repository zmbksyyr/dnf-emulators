using System.Buffers.Binary;

namespace Dnf100.Multiplayer.Raids;

internal static class PreyLandingChecks
{
    internal static void CheckFlightProjection(PreyRaidDefinition100 definition,PreyFlightProjection100 navigator,
        PreyFlightPlan100 plan,DateTimeOffset at)
    {
        var start=Read(navigator.Build(definition,plan,0,at,at,NativeChannelClock.ToWire));
        var second=Read(navigator.Build(definition,plan,1,at,at.AddSeconds(10),NativeChannelClock.ToWire));
        if(start[202]!=15||start[203]!=0||start[204]!=301||start[205]!=NativeChannelClock.ToWire(at.AddSeconds(15))||
           start[301]!=plan.Phases[0].Targets[301]||start[401]!=4||start[317]!=0||start[417]!=7||
           second[202]!=10||second[203]!=317||second[204]!=320||second[205]!=NativeChannelClock.ToWire(at.AddSeconds(20))||
           second[301]!=0||second[401]!=7||second[320]!=5003||second[420]!=6)
            throw new InvalidDataException("CN100 Prey navigation row meanings or phase reset differ");

        static Dictionary<uint,uint> Read(byte[] body)
        {
            if(body.Length!=353||body[0]!=44)throw new InvalidDataException("CN100 raid symbol row width differs");
            var result=new Dictionary<uint,uint>();
            for(int offset=1;offset<body.Length;offset+=8)
                result.Add(BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(offset)),
                    BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(offset+4)));
            return result;
        }
    }

    internal static void CheckFlightPlan(PreyRaidDefinition100 raid, PreyFlightPlan100 plan, DateTimeOffset firstStart)
    {
        var preparedAgain = PreyFlightPlan100.Prepare(raid, plan.BattleId);
        if (plan.PreparationSeconds != raid.StartDelaySeconds || plan.Phases.Length != 2 ||
            !plan.Phases.Zip(preparedAgain.Phases).All(row => row.First.FlightSeconds == row.Second.FlightSeconds &&
                row.First.Stops.SequenceEqual(row.Second.Stops) && row.First.Targets.OrderBy(target => target.Key)
                    .SequenceEqual(row.Second.Targets.OrderBy(target => target.Key))))
            throw new InvalidDataException("Prey reload changed the existing battle's route");

        var map = plan.Phases[0];
        var first = raid.Phases[0];
        var sanctuaries = map.Targets.Where(row => first.ProgressDungeons.Contains(row.Value)).ToArray();
        if (!sanctuaries.Select(row => row.Key).Order().SequenceEqual(new[] { 301, 305, 309, 313 }) ||
            !sanctuaries.Select(row => row.Value).Order().SequenceEqual(first.ProgressDungeons) ||
            map.Targets.Values.Count(id => first.Dungeons.Any(row => row.Id == id && row.Kind == "slenikon defence")) != 2 ||
            map.Targets.Values.Distinct().Count() != map.Targets.Count ||
            plan.ArrivalAt(0, firstStart, firstStart.AddSeconds(first.FlightSeconds).AddTicks(-1), 3) is not null ||
            plan.ArrivalAt(0, firstStart, firstStart.AddSeconds(first.FlightSeconds), 3) is not
                { Flight: 1, Stop: 301, BoardingCutoff: 3 } arrival || arrival.Dungeon != map.Targets[301] ||
            plan.ArrivalAt(0, firstStart, arrival.Departure, 4) is not { Flight: 2, Stop: 302, BoardingCutoff: 4 })
            throw new InvalidDataException("Prey first-phase plan invented a stop, duplicated a target or landed early");

        var stage = plan.Phases[1];
        if (!stage.Stops.SequenceEqual(new[] { 317, 320, 318, 320, 319, 320 }) ||
            plan.ArrivalAt(1, firstStart, firstStart.AddSeconds(2 * stage.FlightSeconds), 9) is not
                { Flight: 2, Stop: 320, Dungeon: 5003, BoardingCutoff: 9 })
            throw new InvalidDataException("Prey second-phase flight skipped the authored boss return");
    }

    internal static void Run(PreyRaidDefinition100 raid)
    {
        var definition = RaidClient100Definition.PreyRaid;
        if (raid.Camp.Town != definition.Town || raid.Camp.Area == definition.Area ||
            raid.Fee != new RaidCost(definition.EntryTicket, 1) || raid.Capacity != definition.Capacity)
            throw new InvalidDataException("The Prey resource and the authenticated recruitment route disagree");

        var captain = new PreyRaidSeat100(2, 10, 1);
        var teammate = new PreyRaidSeat100(3, 20, 1);
        var late = new PreyRaidSeat100(4, 30, 2);
        var early = DateTimeOffset.UnixEpoch;
        CheckFlightPlan(raid, PreyFlightPlan100.Prepare(raid, Guid.NewGuid()), early);
        var now = early.AddSeconds(1);
        var phase = raid.Phases[0];
        var arrival = new PreyArrival100(Guid.NewGuid(), 0, 7, phase.FirstStop,
            phase.Dungeons.First(row => row.Kind == "sanctuary").Id, 12, early, early.AddSeconds(8));
        PreyRaidSeat100[] seats = [captain, teammate, late];
        PreyBoarding100[] board = [new(arrival.Run, 0, captain, false, 10), new(arrival.Run, 0, teammate, false, 12),
            new(arrival.Run, 0, late, false, 13)];
        var prepared = PreyLandingGate100.Prepare(raid, arrival, arrival, now, RaidDungeonState.Open, false, captain, seats, board, [teammate,captain]);
        if (prepared is null || !prepared.Members.SequenceEqual(new[] { captain, teammate }))
            throw new InvalidDataException("A complete Prey party could not land together");
        Reject("incomplete party", arrival, arrival, now, false, [captain]);
        Reject("late boarding", arrival, arrival, now, false, seats);
        Reject("opposite side", arrival, arrival, now, true, [captain, teammate]);
        Reject("flight already departed", arrival, arrival, arrival.Departure, false, [captain, teammate]);
        Reject("superseded arrival", arrival, arrival with { Flight = 8 }, now, false, [captain, teammate]);
        if (PreyLandingGate100.Prepare(raid, arrival, arrival, now, RaidDungeonState.Open, false, captain,
            [captain, teammate with { Selection = teammate.Selection + 1 }, late], board, [captain, teammate]) is not null)
            throw new InvalidDataException("Prey boarding survived character reselection");

        var defence = arrival with { Dungeon = phase.Dungeons.First(row => row.Kind == "slenikon defence").Id };
        var defenders = board.Take(2).Select(entry => entry with { Right = true }).ToArray();
        if (PreyLandingGate100.Prepare(raid, defence, defence, now, RaidDungeonState.Open, true, captain, seats, defenders, [captain, teammate]) is null)
            throw new InvalidDataException("A complete Prey party could not enter phase-one defence from the right");

        var boss = raid.Phases[1].Dungeons.Single(row => row.Kind == "boss");
        var bossStop = raid.Phases[1].FixedStops.Single(row => row.Value == boss.Id).Key;
        var final = arrival with { Phase = 1, Flight = 8, Stop = bossStop, Dungeon = boss.Id, BoardingCutoff = 15 };
        var boardedRight = board.Take(2).Select(entry => entry with { Phase = 1, Right = true }).ToArray();
        if (PreyLandingGate100.Prepare(raid, final, final, now, RaidDungeonState.Open, true, captain, seats, boardedRight, [captain, teammate]) is null)
            throw new InvalidDataException("A complete Prey party could not land at the phase-two boss");
        Reject("previous phase's boarding", final, final, now, true, [captain, teammate]);
        var wrongStop = final with { Stop = raid.Phases[1].FirstStop };
        if (PreyLandingGate100.Prepare(raid, wrongStop, wrongStop, now, RaidDungeonState.Open, true, captain, seats, boardedRight, [captain, teammate]) is not null ||
            PreyLandingGate100.Prepare(raid, final, final, now, RaidDungeonState.Close, true, captain, seats, boardedRight, [captain, teammate]) is not null)
            throw new InvalidDataException("The Prey party bypassed its authored stop or the dungeon's actual state");
        if (phase.AllowsCompletion(phase.ProgressDungeons.SkipLast(1).ToHashSet(), null) ||
            !phase.AllowsCompletion(phase.ProgressDungeons.ToHashSet(), null) ||
            raid.Phases[1].AllowsCompletion(new HashSet<int>(), 0) ||
            raid.Phases[1].AllowsCompletion(new HashSet<int> { boss.Id }, 1) ||
            !raid.Phases[1].AllowsCompletion(new HashSet<int> { boss.Id }, 0))
            throw new InvalidDataException("Prey progress ignored its authored combat requirements");

        void Reject(string name, PreyArrival100 request, PreyArrival100 current, DateTimeOffset time, bool right, PreyRaidSeat100[] offered)
        {
            if (PreyLandingGate100.Prepare(raid, request, current, time, RaidDungeonState.Open, right, captain, seats, board, offered) is not null)
                throw new InvalidDataException($"Prey landing accepted {name}");
        }
    }
}
