using System.Buffers.Binary;
using Dnf100.Multiplayer.Raids;

namespace Dnf100.Multiplayer;

internal sealed record PreyWingEntry(long Order,DateTimeOffset EnteredAt);

internal sealed partial class TownMirror
{
    // The native character stays at 59/2 with its selected inventory lease.
    // A paid team alone owns the transient deck and wings.
    private async Task<bool> PreyTravel(MirrorPeer peer,ushort opcode,byte[] body)
    {
        var lobby=RaidOf(peer);
        if(lobby?.PreyLaunch is not {} launch)return false;
        if(opcode==35&&peer.RaidCamp is null)return false;
        if(opcode==36&&peer.RaidCamp is null&&(body.Length<5||U32(body,0)!=PreyBoardingMap100.Town||body[4]!=PreyBoardingMap100.Deck))
            return false;
        var now=launch.Now;
        var start=launch.Preparation.ReadyAt;
        bool first=peer.RaidCamp is null;
        bool selected=CurrentPreySeat(lobby,launch,peer)&&now<start.AddSeconds(launch.Definition.Phases[0].Seconds);
        bool ready=now>=start;
        if(opcode==35)
        {
            if(!selected||body.Length!=8||body[7]!=0||body[4] is <1 or >9)return true;
            var move=new PreyBoardingMap100.Point(U16(body,0),U16(body,2));
            if(!launch.Ship.CanWalk(peer.Area,move))return true;
            peer.X=move.X;
            peer.Y=move.Y;
            var notice=new byte[9];
            BinaryPrimitives.WriteUInt16LittleEndian(notice,peer.Actor);
            body.AsSpan(0,7).CopyTo(notice.AsSpan(2));
            foreach(var target in lobby.Members.Where(p=>p!=peer&&Same(peer,p)&&p.Known.ContainsKey(peer.Id)).ToArray())
                await Send(target,[(22,notice)]);
            return true;
        }

        // Match the 95 transition: preparation admits the deck but the wings
        // only open after the shared countdown.
        if(!selected||!first&&!ready||peer.RaidClock is not {} clock||
           !launch.Ship.TryTravel(peer.Area,new(peer.X,peer.Y),body,out byte area,out var arrival)||
           area is 4 or 5&&lobby.Members.Count(member=>member.Area==area&&CurrentPreySeat(lobby,launch,member))>=4)
        {
            var rejection=new byte[8];
            rejection[1]=21;
            if(body.Length>=5)body.AsSpan(0,5).CopyTo(rejection.AsSpan(3));
            await peer.Reply!(opcode,rejection);
            return true;
        }

        byte[]? frame=ready?PreyRoute(launch,now,clock):null;
        if(first)
            StoreRaidCamp(peer,launch.Receipt.Battle.Id);
        RetirePreyLanding(lobby,peer);
        peer.PreyWing=area is 4 or 5?new(++lobby.PreyBoardingOrder,now):null;
        peer.Area=area;
        peer.X=arrival.X;
        peer.Y=arrival.Y;
        peer.Direction=5;
        peer.State=0;
        await peer.Reply!(opcode,[1]);
        await Send(peer,frame is null?[(23,Placement(peer)),(24,RaidTownRoster(peer))]:
            [(23,Placement(peer)),(24,RaidTownRoster(peer)),(PreyFlightProjection100.Opcode,frame)]);
        if(PartyOf(peer)?.Raid is {} previous&&previous.Area!=peer.Area)await LeaveParty(peer);
        else await Reconcile();
        if(peer.PreyWing is not null)await SyncPreyWing(lobby,launch,peer.Area);
        diagnostic(new{kind=first?"prey-team-boarded":"prey-team-deck-travel",lobby.Key,peer.Actor,peer.Area,battle=launch.Receipt.Battle.Id});
        return true;
    }

    private async Task SyncPreyWing(RaidLobby lobby,NativePreyLaunch launch,byte area)
    {
        var members=lobby.Members.Where(member=>member.Area==area&&member.PreyWing is not null&&CurrentPreySeat(lobby,launch,member))
            .OrderBy(member=>member.PreyWing!.Order).ToArray();
        await SyncRaidParty(lobby,new(launch.Receipt.Battle.Id,area),members);
    }

    private async Task SyncRaidParty(RaidLobby lobby,RaidPartyScope scope,MirrorPeer[] members)
    {
        if(transport is null||members.Length==1&&(scope.Squad==0||lobby.Definition.Channel is not (67 or 76)))return;
        if(members.Length is <1 or >4||members.Any(member=>member.NativeRoutingKey==0||member.RemoteAddress is null||
            PartyOf(member) is {} group&&group.Raid!=scope))return;
        var party=members.Select(PartyOf).FirstOrDefault(group=>group?.Raid==scope)??AllocateParty(members[0],scope);
        try
        {
            if(members.Length>1)transport.Sync(party.Id,members.Select(member=>member.RelayMember()).ToArray());
        }
        catch(IOException error)
        {
            diagnostic(new{kind="raid-party-relay-unavailable",lobby.Key,scope.Area,scope.Squad,error=error.GetType().Name});
            return;
        }
        foreach(var member in members.Where(member=>PartyOf(member) is null))
        {
            int slot=Array.IndexOf(party.Slots,null);
            party.Slots[slot]=member;
            memberParties.Add(member.Id,party);
        }
        await PublishParty(party);
        diagnostic(new{kind="raid-squad-party",lobby.Key,scope.Area,scope.Squad,party=party.Id,actors=members.Select(member=>member.Actor).ToArray()});
    }

    private bool CurrentPreySeat(RaidLobby lobby,NativePreyLaunch launch,MirrorPeer peer)=>
        CurrentRaidSeat(lobby,launch.Receipt,peer);

    private static byte[] PreyRoute(NativePreyLaunch launch,DateTimeOffset now,NativeChannelClock clock)
    {
        var clientNow=clock.UtcNow;
        return launch.Flight.Build(launch.Definition,launch.Preparation.Plan,0,launch.Preparation.ReadyAt,now,
            deadline=>NativeChannelClock.ToWire(clientNow+(deadline-now)));
    }

    private void BeginPreyFlight(RaidLobby lobby,NativePreyLaunch launch)
    {
        var stop=new CancellationTokenSource();
        lobby.PreyFlightStop=stop;
        _=Run();

        async Task Run()
        {
            var phase=launch.Definition.Phases[0];
            var start=launch.Preparation.ReadyAt;
            var end=start.AddSeconds(phase.Seconds);
            var interval=TimeSpan.FromSeconds(phase.FlightSeconds);
            var next=start;
            try
            {
                while(next<end)
                {
                    var delay=next-launch.Now;
                    if(delay>TimeSpan.Zero)await Task.Delay(delay,stop.Token);
                    await gate.WaitAsync(stop.Token);
                    try
                    {
                        var now=launch.Now;
                        if(raidLobbies.GetValueOrDefault(lobby.Key)!=lobby||now>=end)return;
                        if(now<next)continue;
                        PreparePreyLanding(lobby,launch,now);
                        foreach(var member in lobby.Members.Where(peer=>peer.RaidCamp?.Battle==launch.Receipt.Battle.Id&&
                            CurrentPreySeat(lobby,launch,peer)).ToArray())
                        {
                            if(member.RaidClock is {} clock)
                                await Send(member,[(PreyFlightProjection100.Opcode,PreyRoute(launch,now,clock))]);
                        }
                        long flight=(now-start).Ticks/interval.Ticks;
                        next=start.AddTicks((flight+1)*interval.Ticks);
                    }
                    finally{gate.Release();}
                }
            }
            catch(OperationCanceledException)when(stop.IsCancellationRequested){}
            catch(Exception error){diagnostic(new{kind="prey-flight-failed",lobby.Key,error=error.GetType().Name});}
            finally
            {
                await gate.WaitAsync();
                try
                {
                    lobby.PreyFlightStop=null;
                    stop.Dispose();
                }
                finally{gate.Release();}
            }
        }
    }

    private void PreparePreyLanding(RaidLobby lobby,NativePreyLaunch launch,DateTimeOffset now)
    {
        var start=launch.Preparation.ReadyAt;
        if(launch.Preparation.Plan.ArrivalAt(0,start,now,0) is not {} at)return;
        var previous=lobby.PreyPendingLanding;
        if(previous?.Landing.Arrival.Flight==at.Flight)return;
        previous?.Retire();
        lobby.PreyPendingLanding=null;

        var target=launch.Definition.Phases[0].Dungeons.SingleOrDefault(dungeon=>dungeon.Id==at.Dungeon);
        if(target is not {InitialState:RaidDungeonState.Open})return;
        bool right=target.Kind=="slenikon defence";
        var waiting=lobby.Members.Where(member=>member.PreyWing is {} wing&&wing.EnteredAt<at.ArrivedAt&&
            member.Area==(right?5:4)&&CurrentPreySeat(lobby,launch,member)).OrderBy(member=>member.PreyWing!.Order).ToArray();
        if(waiting.Length==0)return;
        if(waiting.Length==1?PartyOf(waiting[0]) is not null:
           PartyOf(waiting[0]) is not {Raid:{} wingParty} party||wingParty.Battle!=launch.Receipt.Battle.Id||
           !party.Members.ToHashSet().SetEquals(waiting))return;

        var connections=waiting.Select(member=>new PreyConnectedSeat100(new(member.Actor,checked((long)member.SelectionGeneration),
            lobby.Squads[member.Id]),member.Id)).ToArray();
        var stamps=connections.Zip(waiting,(connection,member)=>new PreyBoarding100(launch.Receipt.Battle.Id,0,
            connection.Seat,right,member.PreyWing!.Order)).ToArray();
        var arrival=at with{BoardingCutoff=stamps[^1].Sequence};
        var encounter=launch.Encounters.Reserve(arrival,start,now,RaidDungeonState.Open,right,connections[0].Seat,connections,
            stamps,connections.Select(connection=>connection.Seat).ToArray());
        if(encounter is null)return;
        lobby.PreyPendingLanding=encounter;
        var (room,world)=encounter.Current;
        diagnostic(new{kind="prey-landing-prepared",lobby.Key,battle=arrival.Run,arrival.Flight,arrival.Stop,arrival.Dungeon,
            map=room.Map,room=world.Id,actors=connections.Select(connection=>connection.Seat.Actor).ToArray()});
    }

    private static void RetirePreyLanding(RaidLobby lobby,MirrorPeer peer)
    {
        if(lobby.PreyPendingLanding is not {} pending||!pending.Connections.Any(connection=>connection.Session==peer.Id))return;
        pending.Retire();
        lobby.PreyPendingLanding=null;
    }

}
