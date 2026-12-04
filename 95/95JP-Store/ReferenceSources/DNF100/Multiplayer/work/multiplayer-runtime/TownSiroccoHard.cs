using Dnf100.Multiplayer.Raids;

namespace Dnf100.Multiplayer;

internal sealed partial class TownMirror
{
    private async Task PublishSiroccoHard(RaidLobby lobby,NativeRaidLaunch launch,NativeSiroccoHardRaid100 hard,
        SiroccoHardChanges100 changes)
    {
        if(changes.Terminal is {} terminal)
        {
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(6));
            try
            {
                if(!await hard.SaveFinal(terminal,deadline.Token))
                    throw new InvalidDataException("Sirocco hard final source was refused");
            }
            catch(Exception error)when(error is IOException or OperationCanceledException)
            {
                diagnostic(new{kind="sirocco-hard-final-pending",lobby.Key,error=error.GetType().Name});
                return;
            }
            foreach(var coffin in lobby.LateRooms.Values.Where(room=>!room.RouteCleared&&room.World is {} live&&
                changes.FinishedCoffinWorlds.Contains(live.Id)).ToArray())
            {
                await MarkLateRaidClear(lobby,launch,coffin);
                foreach(var member in coffin.Members.Where(Current))await Send(member,[(31,[])]);
            }
        }
        var board=new List<(ushort Opcode,byte[] Body)>();
        if(changes.Symbols.Count>0)board.Add((570,FiendwarClient100Packets.Symbols(changes.Symbols)));
        board.AddRange(changes.Board.Select(row=>(LateRaidBoard100.DungeonOpcode,LateRaidBoard100.Dungeon(row.Dungeon,row.State))));
        board.AddRange(changes.Timers.Select(row=>(LateRaidBoard100.TimerOpcode,row.Ends is {} ends?
            LateRaidBoard100.Timer(row.Timer,ends):LateRaidBoard100.Timer(row.Timer with{Seconds=0},DateTimeOffset.UnixEpoch))));
        if(board.Count>0)await BroadcastLateRaidBoard(lobby,launch,board);

        foreach(var (dungeon,penalized) in changes.Returns)
        {
            var exits=lobby.LateRooms.Where(pair=>pair.Value.Layout.Dungeon==dungeon).ToArray();
            foreach(var (squad,room) in exits)
                await ReturnLateRaidRoom(lobby,squad,room);
            if(exits.Length>0)diagnostic(new{kind="sirocco-hard-authored-return",lobby.Key,dungeon,penalized});
        }
        if(changes.Terminal is {} completed)
        {
            foreach(var (squad,room) in lobby.LateRooms.ToArray())await ReturnLateRaidRoom(lobby,squad,room);
            await ShowRaidRewardMovies(lobby,launch,2,lobby.Members);
            diagnostic(new{kind="sirocco-hard-final-cleared",lobby.Key,completed.Resonance,coffins=completed.Coffins.Length});
        }
        if(hard.GateOrder.Advanced)
            ScheduleLateRaidBoardClock(lobby,launch,hard.Battle.NextDeadline,
                () => PublishSiroccoHard(lobby,launch,hard,hard.Battle.Tick(DateTimeOffset.UtcNow)));
    }

    private async Task<bool> CompleteSiroccoHardRoute(RaidLobby lobby,NativeRaidLaunch launch,NativeSiroccoHardRaid100 hard,
        byte squad,LateRaidRoom room,SharedDungeonWorld world,MirrorPeer sender,bool reply)
    {
        var now=DateTimeOffset.UtcNow;
        var change=TryHardCoffinController(room,world,hard,out ushort controller)
            ?hard.Battle.ConfirmCoffinClear(room.Layout.Dungeon,room.Run,world.Id,controller,now)
            :hard.Battle.ConfirmDungeonClear(room.Layout.Dungeon,room.Run,now);
        if(change is null)return false;
        await MarkLateRaidClear(lobby,launch,room);
        hard.Credit(room.Layout.Dungeon,room.Current.Map,world.Id,squad,room.Actors);
        foreach(var member in room.Members.Where(Current))await Send(member,[(31,[])]);
        if(reply)await sender.Reply!(39,[1]);
        await PublishSiroccoHard(lobby,launch,hard,change);
        if(change.PhaseCleared&&hard.SecondStarted is null)
        {
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(6));
            try{hard.FirstClearSaved=await hard.SaveFirstClear(now,deadline.Token);}
            catch(Exception error)when(error is IOException or OperationCanceledException)
            {diagnostic(new{kind="sirocco-hard-first-clear-pending",lobby.Key,error=error.GetType().Name});}
            if(hard.FirstClearSaved&&hard.SecondStarted is null)
            {
                await ShowRaidRewardMovies(lobby,launch,1,lobby.Members);
                BeginLateRaidPhaseBreak(lobby,launch,now,hard.MovieSeconds,hard.BreakSeconds,
                    hard.PrepareSecond,()=>StartSiroccoHardSecond(lobby,launch,null),campReturnSeconds:0);
            }
        }
        diagnostic(new{kind="sirocco-hard-route-cleared",lobby.Key,squad,dungeon=room.Layout.Dungeon,world=world.Id,
            phaseCleared=hard.FirstClearSaved});
        return true;
    }

    private async Task<bool> StartSiroccoHardSecond(RaidLobby lobby,NativeRaidLaunch launch,MirrorPeer? leader)
    {
        if(launch is not {SiroccoHard:{SecondReady:true,SecondStarted:null} hard,Late:{} preparation}||
           lobby.LateRooms.Count!=0||lobby.Members.Any(member=>member.AssetHandoff is not null)||
           !lobby.Members.Any(member=>CurrentRaidSeat(lobby,launch.Receipt,member)))return false;
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(6));
        SiroccoHardChanges100? change;
        try{change=await hard.StartSecond(deadline.Token);}
        catch(Exception error)when(error is IOException or OperationCanceledException)
        {diagnostic(new{kind="sirocco-hard-second-pending",lobby.Key,error=error.GetType().Name});return false;}
        if(change is null)return false;
        var phase=hard.CurrentPhase;
        await SendLateRaidSecondBoard(lobby,launch,preparation,leader,change.Symbols,
            phase.Dungeons.Select(dungeon=>(dungeon,phase.InitialStates[dungeon])),hard.SecondStarted!.Value,hard.SecondPhaseSeconds);
        diagnostic(new{kind="sirocco-hard-second-entered",lobby.Key,hard.SecondStarted,opened=phase.InitiallyOpen});
        return true;
    }
}
