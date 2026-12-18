using Dnf100.Multiplayer.Raids;

namespace Dnf100.Multiplayer;

internal sealed partial class TownMirror
{
    private sealed record LateRaidResultReturn(byte Option,Guid? DestinationWorld,HashSet<Guid> Members)
    {
        internal bool Matches(LateRaidRoom? room,MirrorPeer member)=>Members.Contains(member.Id)&&
            (DestinationWorld is Guid target?room?.World?.Id==target:room is null);
    }

    private async Task<bool> LateRaidResultCommand(RaidLobby lobby,NativeRaidLaunch launch,NativeLateRaidPreparation phase,
        byte squad,LateRaidRoom? room,MirrorPeer peer,byte[] body)
    {
        byte option=body.Length>1?body[1]:(byte)0;
        if(body.Length==16&&body[0] is 1 or 2&&option<=3&&body[2]==1&&body.AsSpan(3).IndexOfAnyExcept((byte)0)<0)
        {
            var receipt=lobby.LateResultReturns.GetValueOrDefault(squad);
            if(body[0]==1&&receipt is not null&&receipt.Matches(room,peer)&&(option==receipt.Option||option==3))
            {
                await peer.Reply!(72,[1,1,receipt.Option]);
                return true;
            }
            if(room is {World.CurrentPhase:SharedDungeonWorld.Phase.Active}&&room.Members.Contains(peer)&&
               LateRaidMembersPresent(lobby,launch,room))
            {
                bool previous=CanResumeOzmaHub(launch,phase,room);
                if(body[0]==2&&(option is 1 or 2||room.RouteCleared&&option==3||previous))
                {
                    await peer.Reply!(72,[1,2,option]);
                    return true;
                }
                if(body[0]==1&&room.Members[0]==peer)
                {
                    // A direct board entry has no enclosing dungeon. Its
                    // "other dungeon" selection starts at the raid camp.
                    if(option==2||option==1&&room.PreviousHub is null)
                    {
                        if(await ReturnLateRaidRoom(lobby,squad,room,requester:peer,resultOption:option))
                        {
                            lobby.LateResultReturns[squad]=new(option,null,room.Members.Select(member=>member.Id).ToHashSet());
                            diagnostic(new{kind="late-raid-result-camp",lobby.Key,squad,dungeon=room.Layout.Dungeon,option});
                        }
                        return true;
                    }
                    if(option is 0 or 1&&previous)
                    {
                        if(room.PendingPreviousOption is byte pending)
                        {
                            if(pending==option)await peer.Reply!(72,[1,1,option]);
                            else await peer.Reply!(72,[0,19,0,option]);
                            return true;
                        }
                        room.PendingPreviousOption=option;
                        foreach(var member in room.Members)await ReplyRaidMember(member,72,[1,1,option]);
                        _=FinishPreviousSelection(lobby,launch,phase,squad,room,peer);
                        return true;
                    }
                }
            }
        }
        // The native failure reader consumes the selected index after the error code.
        await peer.Reply!(72,[0,19,0,option]);
        diagnostic(new{kind="late-raid-result-refused",lobby.Key,squad,dungeon=room?.Layout.Dungeon,
            action=body.Length>0?(int?)body[0]:null,option,actor=peer.Actor,cleared=room?.RouteCleared});
        return true;
    }

    private static bool CanResumeOzmaHub(NativeRaidLaunch launch,NativeLateRaidPreparation phase,LateRaidRoom room)=>
        launch.OzmaFirstPhase is {SecondStarted:null}&&LateRaidPhaseActive(launch,phase,DateTimeOffset.UtcNow)&&
        room.PreviousHub is {World.CurrentPhase:SharedDungeonWorld.Phase.Active} hub&&
        hub.Current.OzmaPortals.Contains(room.Layout.Dungeon)&&room.Members.SequenceEqual(hub.Members);

    private async Task<bool> HandlePreviousHubEntry(RaidLobby lobby,NativeRaidLaunch launch,NativeLateRaidPreparation phase,
        byte squad,LateRaidRoom? room,MirrorPeer peer,ushort opcode,byte[] body)
    {
        bool selector=opcode==15&&body.Length is >=4 and <=16&&body.AsSpan(4).IndexOfAnyExcept((byte)0)<0;
        if(room is null||room.Members[0]!=peer||!LateRaidMembersPresent(lobby,launch,room))return false;
        if(room.PreviousHub is {} hub&&CanResumeOzmaHub(launch,phase,room))
        {
            if(selector&&(U32(body,0)==0||U32(body,0)==hub.Layout.Dungeon))
            {
                if(!room.PreviousSelectorSent)
                {
                    room.PreviousSelectorSent=true;
                    await PublishLateRaidSelector(room.Members);
                }
                else await peer.Reply!(15,[1]);
                return true;
            }
            if(opcode==16&&LateRaidBoard100.MatchesEnter(body,hub.Layout))
            {
                await ResumeOzmaHub(lobby,launch,squad,room,peer);
                return true;
            }
        }
        // Some original clients also send C15/C16 after their C72. They refer to
        // the scene already published to the squad; re-entering would lose its state.
        if(lobby.LateResultReturns.GetValueOrDefault(squad) is {} receipt&&receipt.Matches(room,peer)&&
           (selector&&(U32(body,0)==room.Layout.Dungeon||U32(body,0)==0&&room.World?.CurrentPhase==SharedDungeonWorld.Phase.Loading)||
            opcode==16&&LateRaidBoard100.MatchesEnter(body,room.Layout)))
        {
            await peer.Reply!(opcode,[1]);
            return true;
        }
        return false;
    }

    // The raid overview submits C15/C16 with the choice. The result window
    // can submit C72 alone. Give the overview requests their normal ACK order,
    // then finish a standalone choice if that same room still owns the squad.
    private async Task FinishPreviousSelection(RaidLobby lobby,NativeRaidLaunch launch,NativeLateRaidPreparation phase,
        byte squad,LateRaidRoom branch,MirrorPeer leader)
    {
        await Task.Delay(TimeSpan.FromMilliseconds(650));
        await gate.WaitAsync();
        try
        {
            if(raidLobbies.GetValueOrDefault(lobby.Key)!=lobby||lobby.Admission!=launch||
               lobby.LateRooms.GetValueOrDefault(squad)!=branch||branch.PendingPreviousOption is null)return;
            if(branch.Members[0]!=leader||!LateRaidMembersPresent(lobby,launch,branch)||!CanResumeOzmaHub(launch,phase,branch))
            {
                branch.PendingPreviousOption=null;
                branch.PreviousSelectorSent=false;
                return;
            }
            await ResumeOzmaHub(lobby,launch,squad,branch,leader);
        }
        catch(Exception error){diagnostic(new{kind="ozma-branch-return-failed",lobby.Key,squad,error=error.GetType().Name});}
        finally{gate.Release();}
    }

    private async Task ResumeOzmaHub(RaidLobby lobby,NativeRaidLaunch launch,byte squad,LateRaidRoom branch,MirrorPeer leader)
    {
        var hub=branch.PreviousHub!;
        byte? option=branch.PendingPreviousOption;
        branch.PendingPreviousOption=null;
        var changes=await LeaveOzmaRoute(lobby,launch.OzmaFirstPhase!,branch);
        if(changes is null)
        {
            branch.PreviousSelectorSent=false;
            await RaidFailure(leader,16);
            return;
        }
        branch.PreviousHub=null;
        branch.Retire();
        await RetireUnclearedOzmaBoss(lobby,branch);
        hub.NeedsFullMap.UnionWith(hub.Maps.Keys);
        hub.NeedsFullMap.Remove(hub.Current.Cell);
        var (world,_)=OpenLateRaidRoom(hub,hub.Current);
        lobby.LateRooms[squad]=hub;
        lobby.LateResultReturns[squad]=new(option??1,world.Id,hub.Members.Select(member=>member.Id).ToHashSet());
        if(!branch.PreviousSelectorSent)
            await PublishLateRaidSelector(hub.Members);
        await PublishLateRaidPositions(lobby);
        await PublishLateRaidEntry(hub,world,restored:true);
        await PublishLateRaidBoardChanges(lobby,launch,changes);
        diagnostic(new{kind="ozma-branch-returned",lobby.Key,squad,source=branch.Layout.Dungeon,dungeon=hub.Layout.Dungeon,
            map=hub.Current.Map,room=world.Id,option});
    }

    private async Task<LateRaidBoardChanges100?> LeaveOzmaRoute(RaidLobby lobby,NativeOzmaFirstPhase routes,LateRaidRoom room)
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(6));
        try{return await routes.LeaveFirstRoute(room.Layout.Dungeon,room.Run,room.RouteCleared,deadline.Token);}
        catch(Exception error)when(error is IOException or OperationCanceledException)
        {
            diagnostic(new{kind="ozma-chaos-rollback-pending",lobby.Key,room.Run,error=error.GetType().Name});
            return null;
        }
    }

    private async Task<bool> ReplyRaidMember(MirrorPeer member,ushort opcode,byte[] body)
    {
        if(member.Closed)return false;
        try{await member.Reply!(opcode,body);return true;}
        catch(Exception error)when(error is IOException or OperationCanceledException or ObjectDisposedException or System.Net.Sockets.SocketException)
        {
            member.Closed=true;member.Ready=false;member.Disconnect?.Invoke();
            diagnostic(new{kind="raid-member-reply-failed",member.Actor,opcode,error=error.GetType().Name});
            return false;
        }
    }

    private async Task PublishLateRaidSelector(MirrorPeer[] members)
    {
        // Stock raid selection creates its party controller before opening the selector.
        var frames=new List<(ushort Opcode,byte[] Body)>();
        if(members.Length>1&&PartyOf(members[0]) is {Raid:not null} party&&party.Members.ToHashSet().SetEquals(members))
        {
            byte host=checked((byte)Array.IndexOf(party.Slots,party.Leader));
            var slots=members.Select(member=>(checked((byte)Array.IndexOf(party.Slots,member)),member.Actor)).ToArray();
            frames.Add((9,TownPartyWire.Snapshot(party.Id,host,slots,party.Channel,party.Group)));
            foreach(var actor in members)frames.Add((3,[1,(byte)actor.Actor,(byte)(actor.Actor>>8),1]));
            frames.Add((26,[host]));
        }
        frames.Add((27,LateRaidBoard100.Selector()));
        foreach(var member in members)
            if(await ReplyRaidMember(member,15,[1]))await Send(member,frames);
    }

    private Dictionary<Guid,(ushort Opcode,byte[] Body)[]>? LateRaidPartyViews(LateRaidRoom room,bool advertiseEndpoints)
    {
        var party=PartyOf(room.Members[0]);
        return room.Members.Length>1&&party is {Raid:{} scope}&&scope.Battle==room.Members[0].RaidCamp?.Battle&&
            room.Members.All(member=>PartyOf(member)==party)&&party.Members.ToHashSet().SetEquals(room.Members)
            ?DungeonPartyViews(party,party.Leader,room.Members.Select(member=>(member,checked((byte)Array.IndexOf(party.Slots,member)))).ToArray(),advertiseEndpoints)
            :null;
    }

    private async Task PublishLateRaidEntry(LateRaidRoom room,SharedDungeonWorld world,bool restored)
    {
        var lobby=RaidOf(room.Members[0]);
        // A hub transfer keeps the squad's relay sockets. Advertising existing
        // routes again resets the game's peer link while changing scenes.
        var party=PartyOf(room.Members[0]);
        bool existingRoutes=lobby?.Admission?.OzmaFirstPhase is {SecondStarted:null}&&(room.PreviousHub is not null||restored)&&
            party is not null&&room.Members.All(target=>room.Members.All(source=>source==target||party.PublishedRoutes.Contains((target.Id,source.Id))));
        var views=LateRaidPartyViews(room,advertiseEndpoints:!existingRoutes);
        foreach(var member in room.Members)
        {
            if(!await ReplyRaidMember(member,16,[1]))continue;
            var frames=new List<(ushort Opcode,byte[] Body)>();
            foreach(var other in room.Members)
                frames.Add((3,[1,(byte)other.Actor,(byte)(other.Actor>>8),1]));
            frames.Add((28,room.Layout.Information.ToArray()));
            if(views is not null)
            {
                frames.AddRange(views[member.Id]);
                foreach(var other in room.Members.Where(other=>other!=member))
                    frames.Add((3,[1,(byte)other.Actor,(byte)(other.Actor>>8),1]));
            }
            if(lobby is not null&&RaidGauges(lobby) is {Length:>0} gauges)
                frames.Add((LateRaidBoard100.OzmaSanityOpcode,LateRaidBoard100.OzmaSanity(gauges)));
            if(await Send(member,frames)&&views is not null)
                foreach(var remote in room.Members.Where(p=>p!=member))member.Known[remote.Id]=remote.Actor;
        }
        foreach(var member in room.Members)
            await Send(member,[(LateRaidBoard100.RoomEntryOpcode,LateRaidBoard100.RoomEntry()),
                (29,restored?world.RestoredProjection(member.Id):world.Projection(member.Id))]);
    }
}
