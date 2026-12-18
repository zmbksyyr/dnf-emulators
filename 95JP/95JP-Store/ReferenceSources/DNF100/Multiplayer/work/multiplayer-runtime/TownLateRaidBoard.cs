using Dnf100.Multiplayer.Raids;

namespace Dnf100.Multiplayer;

internal sealed partial class TownMirror
{
    private async Task<bool> HandleLateRaidMapOrder(MirrorPeer sender,byte[] body)
    {
        if(RaidOf(sender) is not {Admission:{Late:not null} launch} lobby||lobby.Leader!=sender||
           !CurrentRaidSeat(lobby,launch.Receipt,sender)||lobby.BoardStatus.State!=2||
           LateRaidBoard100.ReadMapOrder(lobby.Definition.Type,body) is not {} order)return true;
        // The menus use a board-local node index. Some board resources identify
        // the node by its dungeon id instead. Both are display-only targets.
        if(order.Node>255&&!lobby.RestoredBoard.ContainsDungeon(order.Node))return true;
        if(order.Remove)
        {
            if(!lobby.MapOrders.TryGetValue(order.Marker,out int current)||current!=order.Node)return true;
            lobby.MapOrders.Remove(order.Marker);
        }
        else lobby.MapOrders[order.Marker]=order.Node;
        await BroadcastLateRaidBoard(lobby,launch,[(LateRaidBoard100.MapOrderNotice,order.Notice(lobby.Definition.Type))]);
        diagnostic(new{kind="raid-map-order-published",lobby.Key,sender.Actor,order.Marker,order.Node,order.Remove});
        return true;
    }

    private async Task PublishLateRaidPositions(RaidLobby lobby,IReadOnlyCollection<MirrorPeer>? reloaded=null,bool onlyReloaded=false)
    {
        if(lobby.Admission is not {Late:not null} launch)return;
        // Each entry is a whole squad. Two squads can occupy the same dungeon.
        // Removing a single actor would not match the previously published group.
        var rooms=lobby.LateRooms.OrderBy(row=>row.Key).Where(row=>row.Value.World is not null)
            .Select(row=>(Dungeon:row.Value.Layout.Dungeon,Squad:row.Key<=lobby.Definition.Squads?row.Key:(byte)0,
                Coins:row.Value.CoinsUsed,Actors:row.Value.Members
                .Where(m=>m.InRaidDungeon&&Current(m)&&lobby.Members.Contains(m))
                .OrderBy(m=>row.Value.Slots[m.Id]).Select(m=>m.Actor).ToArray()))
            .Where(row=>row.Actors.Length!=0).ToArray();
        var rows=rooms.Select(room=>(room.Dungeon,Operation:(byte)2,room.Actors)).ToArray();
        var snapshot=LateRaidBoard100.Participation(rows);
        var status=LateRaidBoard100.SquadStatus(rooms.Select(room=>(room.Squad,room.Coins,room.Actors)));
        foreach(var viewer in lobby.Members.Where(m=>CurrentRaidSeat(lobby,launch.Receipt,m)))
        {
            bool restore=reloaded?.Contains(viewer)==true;
            if(onlyReloaded&&!restore)continue;
            bool had=lobby.ShownRaidRooms.TryGetValue(viewer.Id,out var previous);
            var updates=new List<(ushort Opcode,byte[] Body)>();
            if(restore)
                updates.AddRange(lobby.MapOrders.Select(pair=>(LateRaidBoard100.MapOrderNotice,
                    new LateRaidBoard100.MapOrder(false,pair.Key,pair.Value).Notice(lobby.Definition.Type))));
            bool positionsChanged=had?!snapshot.AsSpan().SequenceEqual(previous.Snapshot):rows.Length!=0;
            if(restore||positionsChanged)
            {
                var removed=had?previous.Rows.Where(old=>restore||!rows.Any(row=>SameRoom(row,old))).ToArray():[];
                var arrived=rows.Where(row=>restore||!had||!previous.Rows.Any(old=>SameRoom(row,old))).ToArray();
                var anchors=rows.Select(row=>row.Actors[0]).ToHashSet();
                foreach(var member in lobby.Members.Where(m=>!viewer.InRaidDungeon&&m!=viewer&&!PartyPeer(m,viewer)&&
                    !viewer.Known.ContainsKey(m.Id)&&anchors.Contains(m.Actor)&&m.Profile is not null))
                    updates.Add((2,member.Profile!));
                if(restore)
                    updates.Add((RaidClient100LobbyPackets.Modify,RaidClient100LobbyPackets.Members(lobby.Key,
                        lobby.Members.Select(m=>RaidMember(lobby,m)).ToArray())));
                var changes=removed.Select(row=>(row.Dungeon,(byte)0,row.Actors))
                    .Concat(arrived.Select(row=>(row.Dungeon,restore?(byte)2:(byte)1,row.Actors))).ToArray();
                updates.Add((LateRaidBoard100.ParticipationOpcode,LateRaidBoard100.Participation(changes)));
            }
            if(restore||(had?!status.AsSpan().SequenceEqual(previous.Status):rooms.Length!=0))
                updates.Add((LateRaidBoard100.SquadStatusOpcode,status));
            if(updates.Count>0&&!await Send(viewer,updates))continue;
            if(rows.Length==0)lobby.ShownRaidRooms.Remove(viewer.Id);
            else lobby.ShownRaidRooms[viewer.Id]=(snapshot,status,rows);
        }

        static bool SameRoom((int Dungeon,byte Operation,ushort[] Actors) a,(int Dungeon,byte Operation,ushort[] Actors) b)=>
            a.Dungeon==b.Dungeon&&a.Actors.AsSpan().SequenceEqual(b.Actors);
    }

    private async Task MarkLateRaidClear(RaidLobby lobby,NativeRaidLaunch launch,LateRaidRoom room)
    {
        room.RouteCleared=true;
        var actors=room.Members.Where(m=>m.InRaidDungeon&&CurrentRaidSeat(lobby,launch.Receipt,m)).Select(m=>m.Actor).Order().ToArray();
        if(actors.Length==0||!lobby.StageClears.TryAdd((lobby.BoardStatus.Phase,room.Run),actors))return;
        var roster=RaidClient100LobbyPackets.Members(lobby.Key,lobby.Members.Select(m=>RaidMember(lobby,m)).ToArray());
        await BroadcastLateRaidBoard(lobby,launch,[(LateRaidBoard100.ParticipationOpcode,LateRaidBoard100.Participation((room.Layout.Dungeon,4,actors))),
            (RaidClient100LobbyPackets.Modify,roster)]);
        diagnostic(new{kind="late-raid-member-clears",lobby.Key,phase=lobby.BoardStatus.Phase,dungeon=room.Layout.Dungeon,room.Run,actors});
    }

    private async Task PublishSiroccoIntelligence(RaidLobby lobby,NativeRaidLaunch launch,SiroccoIntelligenceBattle100 battle,
        LateRaidBoardChanges100 effects)
    {
        await PublishLateRaidBoardChanges(lobby,launch,effects);
        ScheduleLateRaidBoardClock(lobby,launch,battle.NextDeadline,
            () => PublishSiroccoIntelligence(lobby,launch,battle,battle.Tick(DateTimeOffset.UtcNow)));
    }

    private async Task PublishSiroccoTrials(RaidLobby lobby,NativeRaidLaunch launch,SiroccoTrialsBattle100 battle,
        LateRaidBoardChanges100 effects)
    {
        await PublishLateRaidBoardChanges(lobby,launch,effects);
        ScheduleLateRaidBoardClock(lobby,launch,battle.NextDeadline,
            () => PublishSiroccoTrials(lobby,launch,battle,battle.Tick(DateTimeOffset.UtcNow)));
    }

    private async Task PublishOzmaThrone(RaidLobby lobby,NativeRaidLaunch launch,OzmaThrone100 throne,LateRaidBoardChanges100 effects)
    {
        throne.ObserveSymbols(effects.Symbols);
        await PublishLateRaidBoardChanges(lobby,launch,effects);
        ScheduleLateRaidBoardClock(lobby,launch,throne.NextDeadline,
            () => PublishOzmaThrone(lobby,launch,throne,throne.Tick(DateTimeOffset.UtcNow)));
    }

    private async Task PublishSiroccoConsciousness(RaidLobby lobby,NativeRaidLaunch launch,SiroccoConsciousnessBattle100 battle,
        LateRaidBoardChanges100 effects)
    {
        await PublishLateRaidBoardChanges(lobby,launch,effects);
        ScheduleLateRaidBoardClock(lobby,launch,battle.NextDeadline,
            () => PublishSiroccoConsciousness(lobby,launch,battle,battle.Tick(DateTimeOffset.UtcNow)));
    }

    private async Task PublishSiroccoFinal(RaidLobby lobby,NativeRaidLaunch launch,SiroccoFinalBattle100 battle,LateRaidBoardChanges100 effects)
    {
        await PublishLateRaidBoardChanges(lobby,launch,effects);
        ScheduleLateRaidBoardClock(lobby,launch,battle.NextDeadline,
            () => PublishSiroccoFinal(lobby,launch,battle,battle.Tick(DateTimeOffset.UtcNow)));
    }

    private async Task PublishLateRaidBoardChanges(RaidLobby lobby,NativeRaidLaunch launch,LateRaidBoardChanges100 effects)
    {
        var board=new List<(ushort Opcode,byte[] Body)>();
        if(effects.Symbols.Count>0)board.Add((570,FiendwarClient100Packets.Symbols(effects.Symbols)));
        board.AddRange(effects.Board.Select(row=>(LateRaidBoard100.DungeonOpcode,LateRaidBoard100.Dungeon(row.Dungeon,row.State))));
        board.AddRange(effects.Timers.Select(row=>(LateRaidBoard100.TimerOpcode,row.Ends is {} ends?
            LateRaidBoard100.Timer(row.Timer,ends):LateRaidBoard100.Timer(row.Timer with{Seconds=0},DateTimeOffset.UnixEpoch))));
        if(effects.PhaseCleared&&launch.Receipt.Channel!=67)board.Add((LateRaidBoard100.StateOpcode,LateRaidBoard100.State(3,0)));
        if(board.Count>0)await BroadcastLateRaidBoard(lobby,launch,board);
        foreach(var (squad,room) in lobby.LateRooms.Where(row=>effects.EjectDungeons.Contains(row.Value.Layout.Dungeon)).ToArray())
            await ReturnLateRaidRoom(lobby,squad,room);
    }

    private void ScheduleLateRaidBoardClock(RaidLobby lobby,NativeRaidLaunch launch,DateTimeOffset? deadline,Func<Task> tick)
    {
        lobby.LateRaidBoardStop?.Cancel();
        if(deadline is not {} due)return;
        var stop=new CancellationTokenSource();
        lobby.LateRaidBoardStop=stop;
        _=Run();

        async Task Run()
        {
            try
            {
                await WaitForSiroccoClock(due,stop.Token);
                await gate.WaitAsync(stop.Token);
                try
                {
                    if(raidLobbies.GetValueOrDefault(lobby.Key)!=lobby||lobby.Admission!=launch||
                       launch.Late is not {} phase||!LateRaidPhaseActive(launch,phase,DateTimeOffset.UtcNow))return;
                    await tick();
                }
                finally{gate.Release();}
            }
            catch(OperationCanceledException)when(stop.IsCancellationRequested){}
            catch(Exception error){diagnostic(new{kind="late-raid-board-clock-failed",lobby.Key,error=error.GetType().Name});}
            finally
            {
                await gate.WaitAsync();
                try{if(lobby.LateRaidBoardStop==stop)lobby.LateRaidBoardStop=null;stop.Dispose();}
                finally{gate.Release();}
            }
        }
    }
}
