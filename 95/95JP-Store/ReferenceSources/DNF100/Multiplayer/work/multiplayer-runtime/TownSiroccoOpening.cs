using Dnf100.Multiplayer.Raids;

namespace Dnf100.Multiplayer;

internal sealed partial class TownMirror
{
    private async Task<bool> ObserveSiroccoGuardian(RaidLobby lobby,NativeRaidLaunch launch,SiroccoGateBattle100 sirocco,
        LateRaidRoom room,SharedDungeonWorld world,MirrorPeer sender,ushort actor,ushort original,bool confirmed=true,bool reply=true)
    {
        var door=sirocco.Plan.Doors.Single(row=>row.Dungeon==room.Layout.Dungeon);
        if(room.Current.Map!=door.BossMap||!room.Current.Canonical.Actors.Any(row=>row.NativeId==original&&row.Code==door.Template&&!row.Attached))
            return false;
        var defeat=new SiroccoOpeningBattle100.Defeat(door.Dungeon,room.Run,world.Id,actor,sender.Id);
        var outcome=sirocco.Observe(defeat,DateTimeOffset.UtcNow);
        if(outcome==SiroccoOpeningBattle100.DefeatResult.Rejected)return false;
        if(confirmed&&reply)await sender.Reply!(39,[1]);
        if(outcome==SiroccoOpeningBattle100.DefeatResult.Duplicate)return true;

        if(outcome==SiroccoOpeningBattle100.DefeatResult.Reset)
            await ResetSiroccoGuardians(lobby,launch,sirocco);
        else
        {
            var board=new List<(ushort Opcode,byte[] Body)>{(570,FiendwarClient100Packets.Symbols([(door.DefeatedSymbol,1)]))};
            if(sirocco.RevivalRaised)
            {
                board.Insert(0,(570,FiendwarClient100Packets.Symbols([(sirocco.Plan.RevivalSymbol,0)])));
                sirocco.RevivalRaised=false;
            }
            if(sirocco.AdvanceAt is {} advance)board.Add((LateRaidBoard100.TimerOpcode,LateRaidBoard100.Timer(sirocco.Plan.AdvanceTimer,advance)));
            await BroadcastLateRaidBoard(lobby,launch,board);
        }
        if(outcome==SiroccoOpeningBattle100.DefeatResult.Complete&&sirocco.AdvanceAt is {} scheduled)
            ScheduleSiroccoAdvance(lobby,launch,sirocco,scheduled);
        diagnostic(new{kind="sirocco-guardian-receipt",lobby.Key,dungeon=door.Dungeon,map=room.Current.Map,room=world.Id,
            source=sender.Actor,guardian=actor,outcome=outcome.ToString(),confirmed,count=sirocco.Defeats.Count,nextFloor=sirocco.AdvanceAt});
        return true;
    }

    private async Task ObserveSiroccoHint(RaidLobby lobby,NativeRaidLaunch launch,SiroccoGateBattle100 sirocco,
        LateRaidRoom room,SharedDungeonWorld world,MirrorPeer sender,byte[] body)
    {
        var door=sirocco.Plan.Doors.Single(row=>row.Dungeon==room.Layout.Dungeon);
        if(!RaidClient100Wire.MatchesGuardianHint(body,door.DefeatedSymbol)||room.Current.Map!=door.BossMap)return;
        var target=room.Current.Canonical.Actors.SingleOrDefault(row=>row.Code==door.Template&&!row.Attached);
        if(target is null||!room.RequiredActors.Contains(target.NativeId)||!world.TryPublishedActor(sender.Id,target.NativeId,out ushort actor))return;
        await ObserveSiroccoGuardian(lobby,launch,sirocco,room,world,sender,actor,target.NativeId,confirmed:false);
    }

    private async Task ResetSiroccoGuardians(RaidLobby lobby,NativeRaidLaunch launch,SiroccoGateBattle100 sirocco)
    {
        // The guardian's Proc.act restores HP and returns the existing actor to standing
        // when the revival symbol rises. The clients stay in their loaded combat rooms.
        var reset=sirocco.Plan.Doors.Select(door=>(door.DefeatedSymbol,0u)).ToList();
        if(sirocco.RevivalRaised)reset.Add((sirocco.Plan.RevivalSymbol,0));
        sirocco.RevivalRaised=true;
        await BroadcastLateRaidBoard(lobby,launch,[(570,FiendwarClient100Packets.Symbols(reset)),
            (570,FiendwarClient100Packets.Symbols([(sirocco.Plan.RevivalSymbol,1)]))]);
    }

    private async Task RetireSiroccoGate(RaidLobby lobby,NativeRaidLaunch launch,SiroccoGateBattle100 sirocco,LateRaidRoom room)
    {
        var previous=sirocco.Deadline;
        bool cancelAdvance=sirocco.AdvanceAt is not null;
        bool restored=sirocco.Leave(room.Layout.Dungeon,room.Run);
        if(previous is not null&&sirocco.Deadline is null)
        {
            lobby.SiroccoGateStop?.Cancel();
            await BroadcastLateRaidBoard(lobby,launch,[(570,FiendwarClient100Packets.Symbols([(sirocco.Plan.EnteredSymbol,0)]))]);
        }
        if(!restored)return;
        await ResetSiroccoGuardians(lobby,launch,sirocco);
        if(cancelAdvance&&sirocco.Deadline is {} deadline)ScheduleSiroccoGateExpiry(lobby,launch,sirocco,deadline);
    }

    private void ScheduleSiroccoGateExpiry(RaidLobby lobby,NativeRaidLaunch launch,SiroccoGateBattle100 sirocco,DateTimeOffset at)
    {
        lobby.SiroccoGateStop?.Cancel();
        var stop=new CancellationTokenSource();
        lobby.SiroccoGateStop=stop;
        _=Run();

        async Task Run()
        {
            try
            {
                await WaitForSiroccoClock(at,stop.Token);
                await gate.WaitAsync(stop.Token);
                try
                {
                    if(!SiroccoCurrent(lobby,launch)||!sirocco.Expire(at,DateTimeOffset.UtcNow))return;
                    if(launch.SiroccoHard is {} hard)_=hard.Battle.Tick(DateTimeOffset.UtcNow);
                    var flags=sirocco.Plan.Doors.Select(door=>(door.DefeatedSymbol,0u))
                        .Concat(new[]{(sirocco.Plan.FailureSymbol,1u),(sirocco.Plan.EnteredSymbol,0u)}).ToArray();
                    await BroadcastLateRaidBoard(lobby,launch,[(570,FiendwarClient100Packets.Symbols(flags))]);
                    foreach(var (squad,room) in lobby.LateRooms.Where(row=>sirocco.IsGate(row.Value.Layout.Dungeon)).ToArray())
                        await ReturnLateRaidRoom(lobby,squad,room);
                    await BroadcastLateRaidBoard(lobby,launch,[(570,FiendwarClient100Packets.Symbols([(sirocco.Plan.FailureSymbol,0)]))]);
                    diagnostic(new{kind="sirocco-gate-clock-expired",lobby.Key});
                }
                finally{gate.Release();}
            }
            catch(OperationCanceledException)when(stop.IsCancellationRequested){}
            catch(Exception error){diagnostic(new{kind="sirocco-gate-expiry-failed",lobby.Key,error=error.GetType().Name});}
            finally
            {
                await gate.WaitAsync();
                try{if(lobby.SiroccoGateStop==stop)lobby.SiroccoGateStop=null;stop.Dispose();}
                finally{gate.Release();}
            }
        }
    }

    private void ScheduleSiroccoAdvance(RaidLobby lobby,NativeRaidLaunch launch,SiroccoGateBattle100 sirocco,DateTimeOffset at)
    {
        var expected=sirocco.Defeats.ToArray();
        _=Run();

        async Task Run()
        {
            try
            {
                await WaitForSiroccoClock(at,CancellationToken.None);
                await gate.WaitAsync();
                try
                {
                    if(!SiroccoCurrent(lobby,launch)||sirocco.AdvanceAt!=at||!sirocco.Defeats.SequenceEqual(expected))return;
                    var loaded=new List<(SiroccoOpeningBattle100.Defeat Receipt,LateRaidRoom Room,SharedDungeonWorld World,MirrorPeer Reporter)>();
                    foreach(var receipt in expected)
                    {
                        var room=lobby.LateRooms.Values.SingleOrDefault(row=>row.Run==receipt.Run);
                        var reporter=room?.Members.FirstOrDefault(member=>member.Id==receipt.Reporter)??room?.Members.FirstOrDefault();
                        if(room is null||reporter is null||room.World is not {} world||world.Id!=receipt.Room||
                           !world.TryNativeActor(reporter.Id,receipt.Actor,out _)||!LateRaidMembersPresent(lobby,launch,room))
                        {
                            sirocco.ResetDefeats();
                            await ResetSiroccoGuardians(lobby,launch,sirocco);
                            if(sirocco.Deadline is {} deadline)ScheduleSiroccoGateExpiry(lobby,launch,sirocco,deadline);
                            return;
                        }
                        loaded.Add((receipt,room,world,reporter));
                    }
                    var now=DateTimeOffset.UtcNow;
                    if(launch.SiroccoHard is {} hard&&hard.Battle.ConfirmOpeningGuardians(
                        expected.ToDictionary(receipt=>receipt.Dungeon,receipt=>receipt.Run),at.AddSeconds(-sirocco.Plan.AdvanceDelaySeconds)) is null)
                        throw new InvalidDataException("Sirocco hard gate completion did not own all four loaded maps");
                    if(!sirocco.Finish(at,now))return;
                    lobby.SiroccoGateStop?.Cancel();
                    foreach(var (receipt,room,world,reporter) in loaded)
                    {
                        await MarkLateRaidClear(lobby,launch,room);
                        var squad=RaidRoomKey(lobby,launch,reporter);
                        CreditSiroccoClear(launch,room,world,squad);
                        launch.SiroccoHard?.Credit(room.Layout.Dungeon,room.Current.Map,world.Id,squad,room.Actors);
                        await PublishLateMonsterDeath(lobby,room,world,reporter,receipt.Actor);
                        foreach(var member in room.Members.Where(Current))await Send(member,[(31,[])]);
                    }
                    if(launch.SiroccoHard is {} hardBattle)
                        await PublishSiroccoHard(lobby,launch,hardBattle,hardBattle.Battle.Tick(now));
                    else
                    {
                        var board=new List<(ushort Opcode,byte[] Body)>{(570,FiendwarClient100Packets.Symbols([(sirocco.Plan.FloorSymbol,1)]))};
                        board.AddRange(sirocco.Plan.FloorOneBoard.Select(row=>(LateRaidBoard100.DungeonOpcode,LateRaidBoard100.Dungeon(row.Dungeon,row.State))));
                        await BroadcastLateRaidBoard(lobby,launch,board);
                    }
                    diagnostic(new{kind="sirocco-gate-floor-advanced",lobby.Key,doors=expected.Select(row=>row.Dungeon),nextFloor=1});
                }
                finally{gate.Release();}
            }
            catch(Exception error){diagnostic(new{kind="sirocco-gate-advance-failed",lobby.Key,error=error.GetType().Name});}
        }
    }

    private bool SiroccoCurrent(RaidLobby lobby,NativeRaidLaunch launch)=>raidLobbies.GetValueOrDefault(lobby.Key)==lobby&&lobby.Admission==launch;

    private static async Task WaitForSiroccoClock(DateTimeOffset at,CancellationToken token)
    {
        while(at-DateTimeOffset.UtcNow is {Ticks:>0} remaining)
            await Task.Delay(TimeSpan.FromMilliseconds(Math.Ceiling(remaining.TotalMilliseconds)),token);
    }
}
