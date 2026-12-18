using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Dnf100.Multiplayer.Raids;

internal readonly record struct PreyConnectedSeat100(PreyRaidSeat100 Seat,Guid Session);
internal sealed record PreySharedClear100(Guid Battle,int Phase,long Flight,int Dungeon,Guid Room,int BossMap,
    ImmutableArray<PreyConnectedSeat100> Members);

// One instance belongs to a single paid battle. Callers capture the current
// selections, phase clock and boarding records under the battle owner's gate.
internal sealed class PreySharedEncounters100(NativeRaidEntryReceipt receipt,NativePreyPreparation preparation,
    PreyRaidDefinition100 definition,ImmutableDictionary<int,NativeRaidLayout> layouts)
{
    private readonly object gate=new();
    private readonly Dictionary<(int Phase,long Flight,bool Right),PreySharedEncounter100> reservations=[];

    internal PreySharedEncounter100? Reserve(PreyArrival100 arrival,DateTimeOffset phaseStarted,DateTimeOffset now,
        RaidDungeonState dungeonState,bool right,PreyRaidSeat100 captain,IReadOnlyCollection<PreyConnectedSeat100> connections,
        IReadOnlyCollection<PreyBoarding100> boarding,IReadOnlyCollection<PreyRaidSeat100> offered)
    {
        if(receipt.Channel!=50||receipt.Instance!=preparation.Raid||receipt.Battle.Id!=preparation.Plan.BattleId||
           phaseStarted<preparation.ReadyAt||now>=preparation.ReadyAt.AddSeconds(definition.TotalSeconds)||
           arrival.Phase<0||arrival.Phase>=definition.Phases.Length||now>=phaseStarted.AddSeconds(definition.Phases[arrival.Phase].Seconds)||
           preparation.Plan.ArrivalAt(arrival.Phase,phaseStarted,now,arrival.BoardingCutoff) is not {} current||
           connections.Any(connection=>connection.Session==Guid.Empty)||
           connections.Select(connection=>connection.Seat.Actor).Distinct().Count()!=connections.Count||
           connections.Select(connection=>connection.Session).Distinct().Count()!=connections.Count||
           connections.Any(connection=>!receipt.Battle.Seats.Any(seat=>seat.Actor==connection.Seat.Actor&&seat.Squad==connection.Seat.Squad)))
            return null;
        var selected=connections.Select(connection=>connection.Seat).ToArray();
        if(PreyLandingGate100.Prepare(definition,arrival,current,now,dungeonState,right,captain,selected,boarding,offered) is not {} landing||
           !layouts.TryGetValue(landing.Arrival.Dungeon,out var layout))return null;
        var group=landing.Members.Select(seat=>connections.Single(connection=>connection.Seat==seat)).ToImmutableArray();
        lock(gate)
        {
            var key=(arrival.Phase,arrival.Flight,right);
            if(reservations.TryGetValue(key,out var existing))
                return !existing.Retired&&existing.Landing.Arrival==arrival&&existing.Connections.SequenceEqual(group)?existing:null;
            if(reservations.Values.Any(run=>!run.Retired&&run.Connections.Any(other=>group.Any(member=>member.Seat.Actor==other.Seat.Actor))))
                return null;
            var encounter=new PreySharedEncounter100(landing,layout,group,captain);
            reservations.Add(key,encounter);
            return encounter;
        }
    }
}

internal sealed class PreySharedEncounter100
{
    private readonly object gate=new();
    private readonly SceneKeySpace keys;
    private readonly SharedDungeonWorld.Member[] roster;
    private NativeRaidRoomSource current;
    private SharedDungeonWorld world;
    private bool retired;
    internal PreyLanding100 Landing {get;}
    internal NativeRaidLayout Layout {get;}
    internal ImmutableArray<PreyConnectedSeat100> Connections {get;}
    internal bool Retired {get{lock(gate)return retired;}}
    internal (NativeRaidRoomSource Room,SharedDungeonWorld World) Current {get{lock(gate)return(current,world);}}

    internal PreySharedEncounter100(PreyLanding100 landing,NativeRaidLayout layout,ImmutableArray<PreyConnectedSeat100> connections,
        PreyRaidSeat100 captain)
    {
        Landing=landing;Layout=layout;Connections=connections;
        roster=connections.OrderBy(member=>member.Seat==captain?0:1).ThenBy(member=>member.Seat.Actor)
            .Select((member,slot)=>new SharedDungeonWorld.Member(member.Session,member.Seat.Actor,(byte)slot)).ToArray();
        keys=new SceneKeySpace(roster.Select(member=>(uint)member.Actor));
        current=layout.Rooms.Single(room=>room.Cell==layout.Entrance);
        world=Open(current);
    }

    // Advance only after the previous room's full group load and clear receipts
    // have passed SharedDungeonWorld.BeginSettlement.
    internal bool Advance(Guid currentRoom,NativeRaidCell destination,bool nativeWarp)
    {
        lock(gate)
        {
            if(retired||current.Boss||world.Id!=currentRoom||!Cleared()||
               Layout.Rooms.SingleOrDefault(room=>room.Cell==destination) is not {} next)return false;
            bool linked=nativeWarp?Layout.Warps.Contains(new(current.Cell,destination)):
                Layout.Warps.IsEmpty&&NativeRaidRoomSource.Adjacent(current,next);
            if(!linked)return false;
            var opened=Open(next);
            world.Retire();world=opened;current=next;
            return true;
        }
    }

    internal PreySharedClear100? CaptureClear(Guid expectedRoom)
    {
        lock(gate)
            return !retired&&current.Boss&&world.Id==expectedRoom&&Cleared()?
                new(Landing.Arrival.Run,Landing.Arrival.Phase,Landing.Arrival.Flight,Layout.Dungeon,world.Id,current.Map,Connections):null;
    }

    internal void Retire()
    {
        lock(gate){retired=true;world.Retire();}
    }

    private SharedDungeonWorld Open(NativeRaidRoomSource room)
    {
        var candidate=new SharedDungeonWorld(roster,keys,allowSolo:true);
        var canonical=room.Canonical.WithSeed((uint)RandomNumberGenerator.GetInt32(1,int.MaxValue));
        foreach(var member in roster)candidate.Prepare(member.Session,canonical);
        return candidate;
    }

    private bool Cleared()
    {
        var required=current.Canonical.Actors.Take(current.Actors.Length).Zip(current.Actors)
            .Where(actor=>actor.Second.CountsForClear).Select(actor=>actor.First.NativeId).ToArray();
        return world.HasSettledDefeats(roster[0].Session,required);
    }

}
