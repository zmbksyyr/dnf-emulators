using System.Buffers.Binary;
using System.Security.Cryptography;
using Dnf100.Multiplayer.Raids;

namespace Dnf100.Multiplayer;

internal sealed partial class TownMirror
{
    private sealed class LateRaidRoom(NativeRaidLayout layout,MirrorPeer[] members,SceneKeySpace keys,IReadOnlyDictionary<Guid,byte>? assigned=null)
    {
        internal readonly NativeRaidLayout SourceLayout=layout;
        internal NativeRaidLayout Layout {get;private set;}=layout;
        internal readonly Guid Run=Guid.NewGuid();
        internal MirrorPeer[] Members=members;
        internal readonly Dictionary<Guid,byte> Slots=members.Select((member,slot)=>(member.Id,Slot:assigned?[member.Id]??checked((byte)slot))).ToDictionary(m=>m.Id,m=>m.Slot);
        internal readonly HashSet<ushort> Actors=members.Select(member=>member.Actor).ToHashSet();
        internal NativeRaidRoomSource Current=layout.Rooms.Single(room=>room.Cell==layout.Entrance);
        internal readonly SceneKeySpace Keys=keys;
        internal readonly Dictionary<NativeRaidCell,SharedDungeonWorld> Maps=[];
        internal HashSet<ushort> RequiredActors=[];
        internal SharedDungeonWorld? World;
        internal long LoadGeneration;
        internal byte? DoorMode;
        internal readonly HashSet<Guid> LoadReceipts=[];
        internal readonly HashSet<string> RefusedDeaths=[];
        internal (Guid World,ushort Actor,ushort Native)? PendingCoffinDeath;
        internal readonly SharedPassiveObjects PassiveDeaths=new();
        internal NativeOzmaBossRun? OzmaBoss;
        internal bool RouteCleared;
        internal DateTimeOffset? ChariotFinishesAt;
        internal readonly HashSet<Guid> Dead=[];
        internal readonly HashSet<Guid> Reviving=[];
        internal int CoinsUsed;
        internal LateRaidRoom? PreviousHub;
        internal byte? PendingPreviousOption;
        internal bool PreviousSelectorSent;
        internal readonly HashSet<NativeRaidCell> NeedsFullMap=[];

        internal void RemoveMember(MirrorPeer peer)
        {
            Members=Members.Where(member=>member!=peer).ToArray();
            Actors.Remove(peer.Actor);
            Slots.Remove(peer.Id);
            LoadReceipts.Remove(peer.Id);
            Dead.Remove(peer.Id);
            Reviving.Remove(peer.Id);
            foreach(var map in Maps.Values)map.RemoveMember(peer.Id);
            PreviousHub?.RemoveMember(peer);
        }

        internal void Retire()
        {
            foreach(var map in Maps.Values)map.Retire();
            PreviousHub?.Retire();
            PreviousHub=null;
        }

        internal void SelectBoss()
        {
            Layout=Layout.SelectRandomBoss(RandomNumberGenerator.GetInt32);
            Current=Layout.Rooms.Single(row=>row.Cell==Layout.Entrance);
        }
    }

    private async Task<bool> LateRaidDungeonCommand(RaidLobby lobby,NativeRaidLaunch launch,NativeLateRaidPreparation phase,
        MirrorPeer peer,ushort opcode,byte[] body)
    {
        if(opcode is not (15 or 16 or 37 or 42 or 72)&&!peer.InRaidDungeon&&
           (opcode!=39||peer.RaidCamp?.Battle!=launch.Receipt.Battle.Id))return false;
        if(opcode is not (15 or 16 or 37 or 42 or 39 or 40 or 41 or 43 or 45 or 46 or 66 or 69 or 70 or 71 or 72 or 117 or 335 or
            RaidClient100Wire.SetSymbolOpcode or >=664 and <=670))
            return false;

        byte squadId=RaidRoomKey(lobby,launch,peer);
        bool seated=CurrentRaidSeat(lobby,launch.Receipt,peer)&&peer.RaidCamp?.Battle==launch.Receipt.Battle.Id&&squadId!=0;
        if(!seated)
        {
            if(opcode==72)await peer.Reply!(72,[0,19,0,body.Length>1?body[1]:(byte)0]);
            else await RaidFailure(peer,opcode);
            return true;
        }
        var room=lobby.LateRooms.GetValueOrDefault(squadId);
        if(opcode==72)return await LateRaidResultCommand(lobby,launch,phase,squadId,room,peer,body);
        if(opcode is 15 or 16&&await HandlePreviousHubEntry(lobby,launch,phase,squadId,room,peer,opcode,body))return true;
        if(opcode==42&&room?.Members.Contains(peer)==true&&body.AsSpan().IndexOfAnyExcept((byte)0)<0)
        {
            if(!await LeaveLateRaidRoom(lobby,peer)){await RaidFailure(peer,opcode);return true;}
            await peer.Reply!(42,[1]);
            if(PartyOf(peer)?.Raid is not null)await LeaveParty(peer,preserveRaidAssignment:true);
            lobby.Squads[peer.Id]=0;
            await PublishPersonalRaidReturn(lobby,peer);
            await PublishRaid(lobby);
            return true;
        }

        var now=DateTimeOffset.UtcNow;
        bool phaseActive=LateRaidPhaseActive(launch,phase,now);
        bool setSymbol=opcode==RaidClient100Wire.SetSymbolOpcode;
        if(setSymbol&&launch.SiroccoGates is null&&launch.OzmaFirstPhase?.SecondStarted is null)return false;
        if(!phaseActive)
        {
            if(!setSymbol)await RaidFailure(peer,opcode);
            return true;
        }
        var trials=launch.Sirocco?.Trials;
        if(trials?.NextDeadline is {} due&&due<=now)
        {
            await PublishSiroccoTrials(lobby,launch,trials,trials.Tick(now));
            room=lobby.LateRooms.GetValueOrDefault(squadId);
        }
        var throne=launch.OzmaFirstPhase is {SecondStarted:not null} second?second.Throne:null;
        if(opcode is 40 or 41&&launch.Receipt.Channel is 67 or 76&&room?.World is {CurrentPhase:SharedDungeonWorld.Phase.Active}&&
           room.Members.Contains(peer)&&CurrentRaidSeat(lobby,launch.Receipt,peer))
            return await RaidLifeCommand(lobby,room,peer,opcode,body);
        if(throne?.NextDeadline is {} armisDue&&armisDue<=now)
            await PublishOzmaThrone(lobby,launch,throne,throne.Tick(now));
        var consciousness=launch.SiroccoSecond?.Consciousness;
        if(consciousness?.NextDeadline is {} supportDue&&supportDue<=now)
            await PublishSiroccoConsciousness(lobby,launch,consciousness,consciousness.Tick(now));
        var finalSirocco=launch.SiroccoSecond?.Final;
        if(finalSirocco?.NextDeadline is {} finalDue&&finalDue<=now)
        {
            await PublishSiroccoFinal(lobby,launch,finalSirocco,finalSirocco.Tick(now));
            room=lobby.LateRooms.GetValueOrDefault(squadId);
        }

        if(setSymbol)
        {
            if(room?.World is {CurrentPhase:SharedDungeonWorld.Phase.Active} world&&room.Current.Boss&&
               room.Members.Contains(peer)&&LateRaidMembersPresent(lobby,launch,room))
            {
                if(launch.SiroccoGates is {} gates&&gates.IsGate(room.Layout.Dungeon))
                    await ObserveSiroccoHint(lobby,launch,gates,room,world,peer,body);
                else if(RaidClient100Wire.ReadSymbolAssignment(body) is {} damage)
                {
                    if(room.Members[0]==peer&&finalSirocco is not null&&TrySiroccoController(room,world,finalSirocco.Plan,out ushort controller)&&
                       finalSirocco.RecordDamage(room.Layout.Dungeon,room.Run,world.Id,controller,damage.Symbol,damage.Value) is {} update)
                    {
                        await BroadcastLateRaidBoard(lobby,launch,[(570,FiendwarClient100Packets.Symbols(update.Symbols))]);
                        await ResolvePendingCoffinDeath(lobby,launch);
                        diagnostic(new{kind="sirocco-final-damage-recorded",lobby.Key,squad=squadId,dungeon=room.Layout.Dungeon,
                            world=world.Id,controller,damage.Symbol,damage.Value});
                    }
                    else if(throne is not null&&TryOzmaThroneBoss(room,world,throne,out ushort boss)&&
                            throne.RecordDamage(room.Layout.Dungeon,room.Run,room.Current.Map,world.Id,boss,damage.Symbol,damage.Value) is {} shared)
                    {
                        await PublishOzmaThrone(lobby,launch,throne,shared);
                        diagnostic(new{kind="ozma-throne-damage-recorded",lobby.Key,squad=squadId,dungeon=room.Layout.Dungeon,
                            world=world.Id,boss,damage.Symbol,damage.Value});
                    }
                    else if(room.Members[0]==peer&&launch.SiroccoHard is {} hard&&TryHardCoffinController(room,world,hard,out ushort hardController)&&
                            hard.Battle.RecordCoffinDamage(room.Layout.Dungeon,room.Run,world.Id,hardController,damage.Symbol,damage.Value,now) is {} hit)
                    {
                        await PublishSiroccoHard(lobby,launch,hard,hit);
                        await ResolvePendingCoffinDeath(lobby,launch);
                    }
                }
            }
            return true;
        }

        if(opcode==15&&body.Length is >=4 and <=16&&body.AsSpan(4).IndexOfAnyExcept((byte)0)<0&&U32(body,0)<=int.MaxValue)
        {
            int dungeon=checked((int)U32(body,0));
            if(room?.World is not null&&throne?.IsThroneDungeon(room.Layout.Dungeon)==true)
            {
                if(ResolveOzmaThroneTransfer(lobby,launch,room,peer,squadId,dungeon) is null)
                    await RaidFailure(peer,15);
                else
                {
                    await PublishLateRaidSelector(room.Members);
                }
                return true;
            }
            if(room?.World is not null&&room.Layout.IsOzmaHub)
            {
                if(dungeon==0&&room.Current.OzmaPortals is [var onlyPortal])dungeon=onlyPortal;
                if(ResolveOzmaHubPortal(lobby,launch,room,peer,squadId,dungeon) is not null)
                {
                    await PublishLateRaidSelector(room.Members);
                }
                else
                {
                    await RaidFailure(peer,15);
                    diagnostic(new{kind="ozma-hub-portal-selector-refused",lobby.Key,map=room.Current.Map,dungeon,actor=peer.Actor});
                }
                return true;
            }
            var entry=phase.InitialStates.SingleOrDefault(row=>row.Dungeon==dungeon);
            var layout=entry.State==RaidDungeonState.Open?phase.InitialRooms.FirstOrDefault(candidate=>candidate.Dungeon==dungeon):null;
            int limit=entry.Squads;
            if(launch.OzmaFirstPhase is {} routes)routes.TrySelect(dungeon,out layout,out limit);
            if(launch.SiroccoHard is {} hard)hard.TrySelect(dungeon,out layout,out limit);
            if(launch.SiroccoSecond is {StartedAt:not null} next)
                next.TrySelect(dungeon,out layout,out limit);
            else if(launch.Sirocco is {Advanced:true,Intelligence:{} intelligence})
                layout=intelligence.Advanced?
                    (trials!.CanSelect(dungeon)?phase.SiroccoTrialRooms.FirstOrDefault(candidate=>candidate.Dungeon==dungeon):null):
                    (intelligence.CanSelect(dungeon)?phase.SiroccoNextRooms.FirstOrDefault(candidate=>candidate.Dungeon==dungeon):null);
            if(launch.SiroccoGates is {AdvanceAt:not null})layout=null;
            if(layout is not null&&TryLateRaidSquad(lobby,launch,peer,squadId,out var members)&&
               (room is null||room.World is null&&room.Members.SequenceEqual(members))&&
               lobby.LateRooms.Count(row=>row.Key!=squadId&&row.Value.Layout.Dungeon==dungeon)<limit)
            {
                var keys=lobby.LateSceneKeys??=new(launch.Receipt.Battle.Seats.Select(seat=>(uint)seat.Actor));
                if(room?.SourceLayout!=layout)
                {
                    var slots=PartyOf(peer) is {} party?members.ToDictionary(member=>member.Id,member=>checked((byte)Array.IndexOf(party.Slots,member))):null;
                    lobby.LateRooms[squadId]=new(layout,members,keys,slots);
                }
                await PublishLateRaidSelector(members);
                diagnostic(new{kind="late-raid-selector",lobby.Key,squad=squadId,dungeon,actors=members.Select(member=>member.Actor)});
                return true;
            }
        }

        LateRaidRoom? hub=null,throneSource=null;
        if(opcode==16&&body.Length is 25 or 32&&U32(body,0)<=int.MaxValue&&
           room is {World:not null}&&ResolveOzmaHubPortal(lobby,launch,room,peer,squadId,(int)U32(body,0)) is {} portal&&
           LateRaidBoard100.MatchesEnter(body,portal))
        {
            hub=room;
            room=new(portal,hub.Members,hub.Keys,hub.Slots){PreviousHub=hub};
        }
        else if(opcode==16&&room?.World is not null&&body.Length is 25 or 32&&U32(body,0)<=int.MaxValue&&
                ResolveOzmaThroneTransfer(lobby,launch,room,peer,squadId,(int)U32(body,0)) is {} support&&
                LateRaidBoard100.MatchesEnter(body,support))
        {
            throneSource=room;
            room=new(support,throneSource.Members,throneSource.Keys,throneSource.Slots);
        }
        if(opcode==16&&room is {World:null}&&
           (hub is not null||throneSource is not null||TryLateRaidSquad(lobby,launch,peer,squadId,out var seatedMembers)&&room.Members.SequenceEqual(seatedMembers))&&
           LateRaidBoard100.MatchesEnter(body,room.Layout))
        {
            var entering=room.Members;
            if(launch.OzmaFirstPhase is {} routes)
            {
                if(routes.EnterFirstRoute(room.Layout.Dungeon,room.Run) is not {} entered)
                {
                    if(hub is null)lobby.LateRooms.Remove(squadId);
                    await RaidFailure(peer,opcode);
                    return true;
                }
                await PublishLateRaidBoardChanges(lobby,launch,entered);
            }
            room.SelectBoss();
            SiroccoHardChanges100? hardEntered=null;
            if(launch.SiroccoHard is {} hard&&(hardEntered=hard.Battle.Enter(room.Layout.Dungeon,room.Run,now)) is null)
            {
                lobby.LateRooms.Remove(squadId);
                await RaidFailure(peer,opcode);
                return true;
            }
            if(launch.SiroccoGates is {} sirocco&&sirocco.IsGate(room.Layout.Dungeon))
            {
                if(!sirocco.Enter(room.Layout.Dungeon,room.Run,now,out bool startClock))
                {
                    _=launch.SiroccoHard?.Battle.Retreat(room.Layout.Dungeon,room.Run,now);
                    await RaidFailure(peer,opcode);
                    return true;
                }
                if(startClock)
                {
                    var expires=sirocco.Deadline!.Value;
                    ScheduleSiroccoGateExpiry(lobby,launch,sirocco,expires);
                    await BroadcastLateRaidBoard(lobby,launch,[(570,FiendwarClient100Packets.Symbols([(sirocco.Plan.EnteredSymbol,1)])),
                        (LateRaidBoard100.TimerOpcode,LateRaidBoard100.Timer(sirocco.Plan.EntryTimer,expires))]);
                }
            }
            else if(launch.SiroccoHard is {} hardRun&&hardEntered is not null)
                await PublishSiroccoHard(lobby,launch,hardRun,hardEntered);
            else if(launch.Sirocco is {Advanced:true,Intelligence:{Advanced:false} intelligence}&&intelligence.Controls(room.Layout.Dungeon))
            {
                if(intelligence.Enter(room.Layout.Dungeon,room.Run,now) is not {} effects)
                {
                    await RaidFailure(peer,opcode);
                    return true;
                }
                await PublishSiroccoIntelligence(lobby,launch,intelligence,effects);
            }
            else if(launch.SiroccoSecond?.StartedAt is null&&trials is {Floor:>0}&&!trials.Enter(room.Layout.Dungeon,room.Run))
            {
                await RaidFailure(peer,opcode);
                return true;
            }
            if(finalSirocco is {Active:true})
            {
                if(finalSirocco.Enter(room.Layout.Dungeon,room.Run,now) is not {} finalEntry)
                {
                    await RaidFailure(peer,opcode);
                    return true;
                }
                await PublishSiroccoFinal(lobby,launch,finalSirocco,finalEntry);
            }
            else if(launch.SiroccoSecond is {StartedAt:not null} siroccoSecond&&!siroccoSecond.Enter(room.Layout.Dungeon,room.Run))
            {
                await RaidFailure(peer,opcode);
                return true;
            }
            if(throne?.OwnsSupportDungeon(room.Layout.Dungeon)==true&&!throne.EnterSupport(room.Layout.Dungeon,room.Run))
            {
                await RaidFailure(peer,opcode);
                return true;
            }
            if(throneSource is not null)
            {
                bool retired=throneSource.OzmaBoss is null;
                if(throneSource.OzmaBoss is {} priorBoss)
                {
                    using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(6));
                    try{retired=await launch.OzmaFirstPhase!.Retire(priorBoss,timeout.Token);}
                    catch(Exception error)when(error is IOException or OperationCanceledException)
                    {diagnostic(new{kind="ozma-throne-transfer-refused",squad=squadId,source=priorBoss.Source,error=error.GetType().Name});}
                }
                if(!retired)
                {
                    throne!.Leave(room.Layout.Dungeon,room.Run,now);
                    await RaidFailure(peer,16);
                    return true;
                }
                lobby.LateRooms[squadId]=room;
                throneSource.Retire();
                if(throne!.Leave(throneSource.Layout.Dungeon,throneSource.Run,now) is {} changes)
                    await PublishOzmaThrone(lobby,launch,throne,changes);
                diagnostic(new{kind="ozma-throne-direct-transfer",squad=squadId,from=throneSource.Layout.Dungeon,to=room.Layout.Dungeon});
            }
            var (world,_)=OpenLateRaidRoom(room,room.Current);
            lobby.LateResultReturns.Remove(squadId);
            if(hub is not null)
            {
                lobby.LateRooms[squadId]=room;
                diagnostic(new{kind="ozma-hub-portal-entered",lobby.Key,squad=squadId,from=hub.Current.Map,dungeon=room.Layout.Dungeon});
            }
            foreach(var member in entering)member.InRaidDungeon=true;
            await Reconcile();
            await PublishLateRaidPositions(lobby);
            await PublishLateRaidEntry(room,world,restored:false);
            diagnostic(new{kind="late-raid-room-published",lobby.Key,squad=squadId,dungeon=room.Layout.Dungeon,map=room.Current.Map,
                room=world.Id,actors=entering.Select(member=>member.Actor)});
            return true;
        }

        if(opcode==39&&room?.World is {CurrentPhase:SharedDungeonWorld.Phase.Active} active&&
           room.Members.Contains(peer)&&LateRaidMembersPresent(lobby,launch,room)&&AcceptsLateRaidDefeat(launch,room,active))
        {
            if(await ObserveLateRaidDeath(lobby,squadId,room,active,peer,body))return true;
        }

        bool doorAlreadyAcknowledged=room is not null&&(lobby.Definition.Channel==67&&room.Members.Length>1||
            launch.OzmaFirstPhase is {SecondStarted:null}&&!room.Layout.IsOzmaHub);
        if(opcode==45&&room?.World is {} doorWorld&&
           (doorWorld.CurrentPhase==SharedDungeonWorld.Phase.Loading||doorAlreadyAcknowledged&&doorWorld.CurrentPhase==SharedDungeonWorld.Phase.Active)&&
           room.Members.Contains(peer)&&room.DoorMode is byte mode&&body.Length==112&&
           body.AsSpan(100).IndexOfAnyExcept((byte)0)<0&&body[10]==mode&&
           room.Current.Cell==new NativeRaidCell(body[0],body[1]))
        {
            // Every member already received the door ACK before its N29. A late
            // report must not re-open the transition in a newly created scene.
            if(!doorAlreadyAcknowledged)await peer.Reply!(45,[1]);
            return true;
        }

        if(opcode==45&&room?.World is {CurrentPhase:SharedDungeonWorld.Phase.Active} current&&
           room.Members[0]==peer&&LateRaidMembersPresent(lobby,launch,room)&&
           body.Length==112&&body.AsSpan(100).IndexOfAnyExcept((byte)0)<0&&
           (!room.Current.Boss||room.Layout.IsOzmaHub)&&
           room.Layout.Rooms.SingleOrDefault(candidate=>candidate.Cell==new NativeRaidCell(body[0],body[1])) is {} destination&&
           (NativeRaidRoomSource.Adjacent(room.Current,destination)||(room.Layout.IsOzmaHub||throne?.IsEntrance(room.Layout,room.Current)==true)&&
            room.Layout.Warps.Any(warp=>warp.From==room.Current.Cell&&warp.To==destination.Cell))&&
           (room.ChariotFinishesAt is {} finish
              ? body[10]<=1&&now>=finish&&destination.Boss&&destination.Cell==room.Layout.Boss
              : (throne?.IsEntrance(room.Layout,room.Current)==true
                   ? throne.EntranceState.Value==1&&destination.Boss&&body[10]<=1
                   : body[10]==0)&&current.HasActiveDefeats(peer.Id,room.RequiredActors)))
        {
            if(room.ChariotFinishesAt is not null)
                diagnostic(new{kind="ozma-chariot-finished",lobby.Key,squad=squadId,from=room.Current.Map,to=destination.Map});
            room.ChariotFinishesAt=null;
            var (world,revisit)=OpenLateRaidRoom(room,destination);
            room.DoorMode=body[10];
            bool full=room.NeedsFullMap.Remove(destination.Cell);
            // All clients leave the old scene before any is handed the new one.
            var acknowledged=new List<MirrorPeer>(room.Members.Length);
            foreach(var member in room.Members)
                if(await ReplyRaidMember(member,45,[1]))acknowledged.Add(member);
            foreach(var member in acknowledged)
            {
                byte[] projection=full?world.RestoredProjection(member.Id):
                    revisit?world.CachedProjection(member.Id):world.Projection(member.Id);
                // The original move keeps the combat actors installed by N28. Replaying
                // cached town profiles or recreating party slots here replaces those actors.
                await Send(member,[(LateRaidBoard100.RoomEntryOpcode,LateRaidBoard100.RoomEntry()),(29,projection)]);
            }
            diagnostic(new{kind="late-raid-room-transition",lobby.Key,squad=squadId,dungeon=room.Layout.Dungeon,
                map=destination.Map,room=world.Id,actors=room.Members.Select(member=>member.Actor)});
            return true;
        }

        if(opcode==37&&room?.World is {CurrentPhase:SharedDungeonWorld.Phase.Active}&&room.LoadReceipts.Contains(peer.Id)&&
           room.Members.Contains(peer)&&body.Length is 8 or 16&&body.AsSpan().IndexOfAnyExcept((byte)0)<0)
        {
            await peer.Reply!(37,[1]);
            return true;
        }
        if(opcode==37&&room?.World is {CurrentPhase:SharedDungeonWorld.Phase.Loading} loading&&room.Members.Contains(peer)&&
           room.Members.All(member=>CurrentRaidSeat(lobby,launch.Receipt,member)&&member.InRaidDungeon)&&
           body.Length is 8 or 16&&body.AsSpan().IndexOfAnyExcept((byte)0)<0)
        {
            room.LoadReceipts.Add(peer.Id);
            if(loading.Loaded(peer.Id))await FinishLateRaidLoading(lobby,launch,room,squadId,loading,now);
            return true;
        }

        if(opcode==16&&room?.World is not null&&room.Layout.IsOzmaHub)
            diagnostic(new{kind="ozma-hub-portal-entry-refused",lobby.Key,map=room.Current.Map,
                dungeon=body.Length>=4?U32(body,0):0,actor=peer.Actor});
        await RaidFailure(peer,opcode);
        return true;
    }

    private NativeRaidLayout? ResolveOzmaThroneTransfer(RaidLobby lobby,NativeRaidLaunch launch,LateRaidRoom room,
        MirrorPeer leader,byte squad,int dungeon)
    {
        if(launch.OzmaFirstPhase is not {SecondStarted:not null} routes||
           !routes.Throne.IsThroneDungeon(room.Layout.Dungeon)||!routes.Throne.SupportOpen(dungeon)||
           room.World is not {CurrentPhase:SharedDungeonWorld.Phase.Active}||room.Members[0]!=leader||
           !LateRaidMembersPresent(lobby,launch,room)||!routes.TrySelect(dungeon,out var target,out int limit)||
           lobby.LateRooms.Count(pair=>pair.Key!=squad&&pair.Value.Layout.Dungeon==dungeon)>=limit)return null;
        return target;
    }

    private NativeRaidLayout? ResolveOzmaHubPortal(RaidLobby lobby,NativeRaidLaunch launch,LateRaidRoom room,
        MirrorPeer leader,byte squad,int dungeon)
    {
        if(launch.OzmaFirstPhase is not {SecondStarted:null} routes||room.Members[0]!=leader||
           !room.Current.OzmaPortals.Contains(dungeon)||!LateRaidMembersPresent(lobby,launch,room)||
           room.World is not {CurrentPhase:SharedDungeonWorld.Phase.Active} world||
           !world.HasActiveDefeats(leader.Id,room.RequiredActors)||
           !routes.TrySelect(dungeon,out var target,out int limit)||
           lobby.LateRooms.Count(pair=>pair.Key!=squad&&pair.Value.Layout.Dungeon==dungeon)>=limit)
            return null;
        return target;
    }

    private async Task FinishLateRaidLoading(RaidLobby lobby,NativeRaidLaunch launch,LateRaidRoom room,byte squadId,
        SharedDungeonWorld loading,DateTimeOffset now)
    {
        var peer=room.Members[0];
        if(room.Layout.Chariot is {} ride&&room.Current.Map==ride.Map)
            room.ChariotFinishesAt=now+ride.Duration;
        var trials=launch.Sirocco?.Trials;
        var throne=launch.OzmaFirstPhase is {SecondStarted:not null} second?second.Throne:null;
        var finalSirocco=launch.SiroccoSecond?.Final;
        if(room.Current.Boss&&launch.OzmaFirstPhase is {} routes&&routes.SupportsRouteBoss(room.Layout.Dungeon))
        {
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(6));
            try
            {
                room.OzmaBoss=await routes.BindBoss(room.Layout,loading.Id,
                    new(room.Maps[room.Layout.Entrance].Projection(peer.Id)),new(loading.Projection(peer.Id)),
                    room.Members.Select(member=>member.Actor).ToArray(),deadline.Token,
                    lobby.Members.Where(m=>m.InRaidDungeon&&RaidRoomKey(lobby,launch,m)==squadId&&CurrentRaidSeat(lobby,launch.Receipt,m)).Select(m=>m.Actor).ToArray());
            }
            catch(Exception error)when(error is IOException or OperationCanceledException)
            {
                diagnostic(new{kind="ozma-boss-bind-failed",lobby.Key,source=loading.Id,error=error.GetType().Name});
            }
            if(room.OzmaBoss is null)
            {
                foreach(var member in room.Members)await RaidFailure(member,37);
                await ReturnLateRaidRoom(lobby,squadId,room);
                return;
            }
        }
        bool branchDoor=room.DoorMode.HasValue&&launch.OzmaFirstPhase is {SecondStarted:null}&&!room.Layout.IsOzmaHub;
        var party=branchDoor?PartyOf(peer):null;
        foreach(var member in room.Members)
        {
            if(!await ReplyRaidMember(member,37,[1]))continue;
            var ready=new List<(ushort Opcode,byte[] Body)>();
            ready.Add((30,new byte[5]));
            foreach(var actor in room.Members)
                ready.Add((3,[1,(byte)actor.Actor,(byte)(actor.Actor>>8),1]));
            if(room.Layout.IndividualMapMovement)
                foreach(var actor in room.Members.Where(actor=>actor!=member))
                    ready.Add((29,loading.MemberLocation(member.Id,actor.Id)));
            if(throne?.IsEntrance(room.Layout,room.Current)==true)
                ready.Add((570,FiendwarClient100Packets.Symbols([throne.EntranceState])));
            if(launch.OzmaFirstPhase is {CurrentRelief:{} relief} first&&room.Layout.Dungeon==first.Khazan.BossDungeon)
            {
                ready.Add((570,FiendwarClient100Packets.Symbols([(first.Khazan.ShieldSymbol,relief.AllowsDefeat(now)?0u:1u),
                    (first.Khazan.GuardSymbol,1u)])));
                foreach(var timer in first.Khazan.ReliefTimers.Where(t=>relief.OpenedAt.AddSeconds(t.Seconds)>now))
                    ready.Add((LateRaidBoard100.TimerOpcode,LateRaidBoard100.Timer(timer,relief.OpenedAt.AddSeconds(timer.Seconds))));
            }
            await Send(member,ready);
            await PublishRaidGauges(lobby,member);
        }
        await PublishLateRaidPositions(lobby,room.Members,onlyReloaded:true);
        if(launch.OzmaFirstPhase is {CurrentRelief:{} window} khazan&&room.Layout.Dungeon==khazan.Khazan.BossDungeon)
            await AnnounceKhazanRelief(lobby,launch,window);
        if(branchDoor&&room.Members.Length>1)
        {
            var relay=party is null?null:transport?.ReadTraffic(party.Id);
            diagnostic(new{kind="ozma-branch-party-release",lobby.Key,squad=squadId,map=room.Current.Map,room=loading.Id,
                host=party?.Leader.Actor,actors=room.Members.Select(m=>m.Actor).ToArray(),relay});
            if(party!=null&&relay!=null)_=ObserveBranchTraffic(lobby,squadId,room,loading,party,relay);
        }
        if(launch.SiroccoHard is {} hard)
        {
            var hardLoad=TryHardCoffinController(room,loading,hard,out ushort hardController)
                ?hard.Battle.LoadCoffin(room.Layout.Dungeon,room.Run,room.Current.Map,loading.Id,hardController,hard.Plan.Controller,now)
                :hard.Battle.LoadMap(room.Layout.Dungeon,room.Run,room.Current.Map,now);
            if(hardLoad is not null)await PublishSiroccoHard(lobby,launch,hard,hardLoad);
        }
        if(trials?.Loaded(room.Layout.Dungeon,room.Run,room.Current.Map) is {} triggered)
            await PublishSiroccoTrials(lobby,launch,trials,triggered);
        if(throne is not null&&TryOzmaThroneBoss(room,loading,throne,out ushort throneActor)&&
           throne.ThroneLoaded(room.Layout.Dungeon,room.Run,room.Current.Map,loading.Id,throneActor) is {} enteredThrone)
            await PublishOzmaThrone(lobby,launch,throne,enteredThrone);
        if(finalSirocco is not null&&TrySiroccoController(room,loading,finalSirocco.Plan,out ushort controller)&&
           finalSirocco.Loaded(room.Layout.Dungeon,room.Run,room.Current.Map,loading.Id,controller) is {} finalRoom)
        {
            await PublishSiroccoFinal(lobby,launch,finalSirocco,finalRoom.Effects);
            diagnostic(new{kind="sirocco-final-form-selected",lobby.Key,squad=squadId,dungeon=room.Layout.Dungeon,
                map=room.Current.Map,world=loading.Id,controller,finalRoom.Form});
        }
        if(room.Layout.SelectedBoss is {} boss&&boss.Room==room.Current.Cell)
            diagnostic(new{kind="sirocco-random-boss-room-loaded",lobby.Key,squad=squadId,dungeon=room.Layout.Dungeon,
                run=room.Run,room=loading.Id,boss,actors=room.Members.Select(member=>member.Actor)});
        diagnostic(new{kind="late-raid-room-loaded",lobby.Key,squad=squadId,dungeon=room.Layout.Dungeon,
            room=loading.Id,actors=room.Members.Select(member=>member.Actor)});
    }

    private static bool TryOzmaThroneBoss(LateRaidRoom room,SharedDungeonWorld world,OzmaThrone100 throne,out ushort actor)
    {
        actor=0;
        if(throne.Seat(room.Layout.Dungeon,room.Current.Map) is not {} seat)return false;
        var boss=room.Current.Canonical.Actors.SingleOrDefault(row=>row.Code==seat.BossTemplate&&!row.Attached);
        return boss is not null&&room.RequiredActors.Contains(boss.NativeId)&&
            world.TryPublishedActor(room.Members[0].Id,boss.NativeId,out actor);
    }

    private bool LateRaidMembersPresent(RaidLobby lobby,NativeRaidLaunch launch,LateRaidRoom room)=>
        room.Members.All(member=>member.InRaidDungeon&&CurrentRaidSeat(lobby,launch.Receipt,member));

    private static bool TrySiroccoController(LateRaidRoom room,SharedDungeonWorld world,SiroccoFinalPlan100 plan,out ushort actor)
    {
        actor=0;
        if(!plan.Coffins.Any(coffin=>coffin.Dungeon==room.Layout.Dungeon&&coffin.Map==room.Current.Map))return false;
        return TryProjectedRaidController(room,world,plan.ControllerTemplate,out actor);
    }

    private static bool TryHardCoffinController(LateRaidRoom room,SharedDungeonWorld world,NativeSiroccoHardRaid100 hard,out ushort actor)
    {
        actor=0;
        return hard.SecondStarted is not null&&hard.Plan.Coffins.Any(coffin=>coffin.Dungeon==room.Layout.Dungeon&&coffin.Map==room.Current.Map)&&
            TryProjectedRaidController(room,world,hard.Plan.Controller,out actor);
    }

    private static bool TryProjectedRaidController(LateRaidRoom room,SharedDungeonWorld world,uint template,out ushort actor)
    {
        actor=0;
        // The native guide binds this symbol report to its projected summoning controller.
        var controller=room.Current.Canonical.Actors.SingleOrDefault(row=>row.Code==template&&row.Type==3&&!row.Attached);
        return controller is not null&&room.RequiredActors.Contains(controller.NativeId)&&
            world.TryPublishedActor(room.Members[0].Id,controller.NativeId,out actor);
    }

    private async Task ResolvePendingCoffinDeath(RaidLobby lobby,NativeRaidLaunch launch)
    {
        foreach(var (squad,room) in lobby.LateRooms.ToArray())
        {
            if(room.PendingCoffinDeath is not {} pending||room.World is not {CurrentPhase:SharedDungeonWorld.Phase.Active} world||
               pending.World!=world.Id||!LateRaidMembersPresent(lobby,launch,room))continue;
            bool lethal=launch.SiroccoSecond?.Final.IsLethalController(room.Layout.Dungeon,room.Run,room.Current.Map,world.Id,pending.Actor)==true||
                launch.SiroccoHard?.Battle.IsLethalController(room.Layout.Dungeon,room.Run,world.Id,pending.Actor)==true;
            if(lethal&&await ApplyLateRaidDefeat(lobby,squad,room,world,room.Members[0],pending.Actor,pending.Native,false))
            {room.PendingCoffinDeath=null;return;}
        }
    }

    private static bool LateRaidPhaseActive(NativeRaidLaunch launch,NativeLateRaidPreparation phase,DateTimeOffset now)=>
        launch.PhaseStarted is {} started&&(launch.OzmaFirstPhase?.ActiveAt(started,now)??
            (launch.SiroccoSecond is {StartedAt:{} next} second?!second.Final.Finished&&now<next.AddSeconds(second.Plan.Seconds):
             launch.SiroccoHard is {SecondStarted:{} hardStart} hard?!hard.Battle.Cleared&&now<hardStart.AddSeconds(hard.SecondPhaseSeconds):
                launch.Sirocco?.Trials.PhaseCleared!=true&&launch.SiroccoHard?.Battle.Cleared!=true&&now<started.AddSeconds(phase.PhaseSeconds)));

    private static bool AcceptsLateRaidDefeat(NativeRaidLaunch launch,LateRaidRoom room,SharedDungeonWorld world)
    {
        int dungeon=room.Layout.Dungeon,map=room.Current.Map;
        var final=launch.SiroccoSecond?.Final;
        return !room.Current.Boss||room.OzmaBoss is not null||launch.SiroccoGates?.IsGate(dungeon)==true||
            launch.SiroccoHard?.Battle.Owns(dungeon,room.Run)==true||
            launch.Sirocco is {Advanced:true,Intelligence:{Advanced:false} support}&&support.Controls(dungeon)||
            launch.SiroccoSecond?.OwnsCombat(dungeon,room.Run)==true||
            final is not null&&TrySiroccoController(room,world,final.Plan,out ushort controller)&&final.OwnsBoss(dungeon,room.Run,map,world.Id,controller)||
            final?.OwnsSupport(dungeon,room.Run,map)==true||launch.Sirocco?.Trials?.Owns(dungeon,room.Run)==true||
            launch.OzmaFirstPhase is {SecondStarted:not null,Throne:{} throne}&&throne.OwnsSupport(dungeon,room.Run,map);
    }

    private async Task<bool> ObserveLateRaidDeath(RaidLobby lobby,byte squad,LateRaidRoom room,SharedDungeonWorld world,
        MirrorPeer sender,byte[] body)
    {
        NativeDeathReport report;
        bool Refuse(string reason)
        {
            if(room.RefusedDeaths.Add(reason))diagnostic(new{kind="raid-death-refused",lobby.Key,squad,map=room.Current.Map,
                room=world.Id,source=sender.Actor,reason,reportedActor=body.Length>=4?U32(body,0):0,killer=body.Length>=6?U16(body,4):0,
                contributors=body.Length>30?(int)body[30]:-1});
            return false;
        }
        if(NativePassiveDeathReport.IsCandidate(body))
        {
            NativePassiveDeathReport passive;
            try{passive=new(body);}catch(InvalidDataException){return Refuse("invalid-static-object");}
            int capacity=room.Current.PassiveCodes.Count(code=>code==passive.Code);
            if(room.PassiveDeaths.Report(world.Id,(uint)room.Current.Map,passive,room.Members.Contains(sender),out bool fresh,capacity) is null)
                return Refuse("unknown-or-exhausted-static-object");
            await sender.Reply!(39,[1]);
            if(fresh)diagnostic(new{kind="raid-static-object-removed",lobby.Key,squad,map=room.Current.Map,room=world.Id,code=passive.Code});
            return true;
        }
        try{report=new(body);}catch(InvalidDataException){return Refuse("unrecognized-death-record");}
        ushort actor=checked((ushort)report.Entity);
        if(!world.TryNativeActor(sender.Id,actor,out ushort original))return Refuse("not-a-current-combat-target");
        var target=room.Current.Canonical.Actors.Zip(room.Current.Actors).FirstOrDefault(pair=>pair.First.NativeId==original).Second;
        var currentThrone=lobby.Admission?.OzmaFirstPhase?.SecondStarted is not null?lobby.Admission.OzmaFirstPhase.Throne:null;
        var seat=currentThrone?.Seat(room.Layout.Dungeon,room.Current.Map);
        bool core=seat is not null&&target is {Attached:false}&&target.Template==seat.CoreTemplate;
        if(!core&&!room.RequiredActors.Contains(original))return Refuse("not-a-current-combat-target");
        // After the four gate symbols are set, Proc.act destroys the guardian.
        // Its late cleanup can carry no damage credit. It only acknowledges a
        // result already recorded for this actor in this loaded room.
        var gates=lobby.Admission?.SiroccoGates;
        if(gates is not null&&(gates.AdvanceAt is not null||gates.Advanced)&&
           gates.Defeats.Any(gate=>gate.Dungeon==room.Layout.Dungeon&&gate.Run==room.Run&&gate.Room==world.Id&&gate.Actor==actor))
        {
            await sender.Reply!(39,[1]);
            return true;
        }
        bool partyKiller=report.Killer==ushort.MaxValue||room.Actors.Contains(report.Killer);
        bool cannonDoor=lobby.Admission?.Receipt.Channel==67&&!room.Current.Boss&&
            room.Current.Map is 100000711 or 100000770 or 100000771 or 100000772&&target?.Template==109011179;
        bool cannonSource(ushort id)=>cannonDoor&&(id==actor||id==ushort.MaxValue||!owners.ContainsKey(id)&&!world.TryNativeActor(sender.Id,id,out _));
        if(lobby.Admission is {} combat&&report.Contributors.IsEmpty&&(report.Killer==ushort.MaxValue||report.Killer==actor)&&
           (combat.SiroccoSecond is {} last&&TrySiroccoController(room,world,last.Final.Plan,out ushort c)&&c==actor||
            combat.SiroccoHard is {} hard&&TryHardCoffinController(room,world,hard,out ushort h)&&h==actor))
        {
            room.PendingCoffinDeath=(world.Id,actor,original);
            await sender.Reply!(39,[1]);
            await ResolvePendingCoffinDeath(lobby,combat);
            return true;
        }
        // Eltfell spawns Lucille from a passive-object action. Her runtime actor is
        // absent from the N29 actor table. An environmental removal carries no player credit.
        bool lucilleRoom=room.Layout.Dungeon==100000599&&!room.Current.Boss&&room.Current.PassiveCodes.Contains(109074040u)&&
            room.Current.Canonical.Actors.Zip(room.Current.Actors).Any(row=>row.First.NativeId==original&&
                row.Second is {Type:0,Team:100,Attached:false,CountsForClear:true});
        bool EnvironmentalSource(ushort id)=>lucilleRoom&&!owners.ContainsKey(id)&&!world.TryNativeActor(sender.Id,id,out _);
        // Ellerinon's friendly APCs are authored as team-zero monster rows.
        // Resolve the attacker's published room ID before accepting its credit.
        bool allyRoom=lobby.Admission?.OzmaFirstPhase?.Throne.AstarosDungeon==room.Layout.Dungeon&&!room.Current.Boss&&
            target is {Type:0,Team:100,Attached:false,CountsForClear:true};
        bool AlliedNpc(ushort id)=>allyRoom&&world.TryNativeActor(sender.Id,id,out ushort native)&&
            room.Current.Canonical.Actors.Zip(room.Current.Actors).Any(row=>row.First.NativeId==native&&row.Second is {Team:0,Attached:false});
        bool ScriptActor(ushort id)=>room.Layout.IsOzmaHub&&!room.Current.Boss&&world.TryNativeActor(sender.Id,id,out ushort source)&&
            room.Current.Canonical.Actors.Skip(room.Current.Actors.Length).Any(candidate=>candidate.NativeId==source);
        bool hubScriptKill=room.Layout.IsOzmaHub&&!room.Current.Boss&&(report.Contributors.IsEmpty||ScriptActor(report.Killer));
        bool gateController=lobby.Admission?.OzmaFirstPhase is {SecondStarted:not null,Throne:{} throne}&&
            throne.IsEntrance(room.Layout,room.Current)&&room.Current.Canonical.Actors.Zip(room.Current.Actors)
                .Any(row=>row.First.NativeId==original&&row.Second.Template==109012566u);
        if(gateController&&lobby.Admission!.OzmaFirstPhase!.Throne.EntranceState.Value!=1)return Refuse("throne-entrance-closed");
        if(!partyKiller&&!cannonSource(report.Killer)&&!ScriptActor(report.Killer)&&!EnvironmentalSource(report.Killer)&&!AlliedNpc(report.Killer)&&!(gateController&&report.Killer==actor))
            return Refuse("unrecognized-killer");
        if(report.Contributors.IsEmpty&&!cannonDoor&&!hubScriptKill&&!lucilleRoom&&!gateController&&!AlliedNpc(report.Killer)&&
           !(core&&room.Actors.Contains(report.Killer)))
        {
            // The original client also reports cleanup deaths without a damage row. Accept these for regular
            // enemies only after this room already recorded combat. A boss or controller still requires its mechanic.
            bool ordinary=lobby.Admission?.OzmaFirstPhase is not null&&!room.Current.Boss&&room.Current.Canonical.Actors.Zip(room.Current.Actors)
                .Any(row=>row.First.NativeId==original&&row.Second is {Type:0,Team:100,Attached:false,CountsForClear:true});
            if(!ordinary||!world.HasRecordedDeath)return Refuse("missing-combat-credit");
        }
        if(report.Contributors.Any(row=>!cannonSource(row.EntityId)&&!EnvironmentalSource(row.EntityId)&&!AlliedNpc(row.EntityId)&&(!room.Actors.Contains(row.EntityId)&&!ScriptActor(row.EntityId)||
           row.Amount==0&&row.Hits==0))||report.Contributors.Select(row=>row.EntityId).Distinct().Count()!=report.Contributors.Length)
            return Refuse("unrecognized-combat-credit");
        if(seat is not null&&(core||target?.Template==seat.BossTemplate))
        {
            if(lobby.Admission is not {OzmaFirstPhase:{} routes} launch||room.OzmaBoss is not {Phase:2} bound||
               !TryOzmaThroneBoss(room,world,currentThrone!,out ushort boss)||
               currentThrone!.LethalHit(room.Layout.Dungeon,room.Run,room.Current.Map,world.Id,boss,out bool finish) is not {} hp)
                return Refuse("inactive-throne-target");
            if(finish)return await CompleteOzmaThrone(lobby,launch,routes,bound,sender,true);
            // N38 permanently removes the shared-HP actor in the original
            // client. While protected, publish the live HP and keep it present.
            if(hp.Symbols.Count!=0)await PublishOzmaThrone(lobby,launch,currentThrone,hp);
            await sender.Reply!(39,[1]);
            diagnostic(new{kind="ozma-throne-lethal-held",lobby.Key,squad,dungeon=room.Layout.Dungeon,map=room.Current.Map,core,source=sender.Actor});
            return true;
        }
        bool applied=await ApplyLateRaidDefeat(lobby,squad,room,world,sender,actor,original,true);
        if(applied&&allyRoom&&(AlliedNpc(report.Killer)||report.Contributors.Any(row=>AlliedNpc(row.EntityId))))
            diagnostic(new{kind="ozma-allied-npc-defeat",lobby.Key,map=room.Current.Map,room=world.Id,actor,killer=report.Killer});
        if(hubScriptKill&&applied)
            diagnostic(new{kind="ozma-hub-scripted-defeat",lobby.Key,map=room.Current.Map,actor});
        if(gateController&&applied)
            diagnostic(new{kind="ozma-throne-entrance-released",lobby.Key,map=room.Current.Map,actor});
        return applied;
    }

    private async Task<bool> ApplyLateRaidDefeat(RaidLobby lobby,byte squad,LateRaidRoom room,SharedDungeonWorld world,
        MirrorPeer sender,ushort actor,ushort original,bool reply)
    {
        var launch=lobby.Admission;
        if(launch is {SiroccoGates:{} sirocco}&&room.Current.Boss&&sirocco.IsGate(room.Layout.Dungeon))
            return await ObserveSiroccoGuardian(lobby,launch,sirocco,room,world,sender,actor,original,reply:reply);
        if(room.OzmaBoss is {} protectedBoss&&!room.RouteCleared&&launch?.OzmaFirstPhase is {} phase&&
           protectedBoss.BossTargets.Any(target=>target.Id==actor)&&!phase.CanDefeat(protectedBoss,DateTimeOffset.UtcNow))
            return false;

        if(!await PublishLateMonsterDeath(lobby,room,world,sender,actor))
        {
            foreach(var departed in room.Members.Where(member=>member.Closed).ToArray())
                await LeaveLateRaidRoom(lobby,departed);
            if(room.World!=world||world.CurrentPhase!=SharedDungeonWorld.Phase.Active||room.Members.All(member=>member.Closed))return true;
            if(sender.Closed){sender=room.Members.First(member=>!member.Closed);reply=false;}
        }
        bool bossDefeated=room.Current.Boss&&!room.RouteCleared&&room.RequiredActors.Count>0&&world.HasActiveDefeats(sender.Id,room.RequiredActors);
        if(bossDefeated&&launch is {SiroccoHard:{} hard})
            return await CompleteSiroccoHardRoute(lobby,launch,hard,squad,room,world,sender,reply);
        if(bossDefeated&&launch is {Sirocco:{Advanced:true,Intelligence:{Advanced:false} intelligence} opening}&&
           intelligence.Controls(room.Layout.Dungeon)&&intelligence.Complete(room.Layout.Dungeon,room.Run,DateTimeOffset.UtcNow) is {} supportClear)
        {
            await MarkLateRaidClear(lobby,launch,room);
            CreditSiroccoClear(launch,room,world,squad);
            foreach(var member in room.Members)await Send(member,[(31,[])]);
            if(intelligence.Advanced)
            {
                opening.Trials.Begin(DateTimeOffset.UtcNow,supportClear);
                await PublishSiroccoTrials(lobby,launch,opening.Trials,supportClear);
            }
            else await PublishSiroccoIntelligence(lobby,launch,intelligence,supportClear);
            diagnostic(new{kind="sirocco-intelligence-cleared",lobby.Key,squad,dungeon=room.Layout.Dungeon,map=room.Current.Map,
                advanced=intelligence.Advanced});
        }
        else if(bossDefeated&&launch is {Sirocco.Trials:{} trials}&&
                trials.Complete(room.Layout.Dungeon,room.Run,DateTimeOffset.UtcNow,world.Id) is {} trialClear)
        {
            await MarkLateRaidClear(lobby,launch,room);
            CreditSiroccoClear(launch,room,world,squad);
            if(trialClear.PhaseCleared&&trials.PhaseClear is {} firstClear&&launch.SiroccoSecond is {} secondPhase)
                await RecordSiroccoFirstClear(lobby,secondPhase,firstClear);
            foreach(var member in room.Members)await Send(member,[(31,[])]);
            await PublishSiroccoTrials(lobby,launch,trials,trialClear);
            if(trialClear.PhaseCleared&&trials.PhaseClear is {} clear&&launch.SiroccoSecond is {} next)
            {
                await ShowRaidRewardMovies(lobby,launch,1,lobby.Members);
                BeginLateRaidPhaseBreak(lobby,launch,clear.At,next.Plan.MovieSeconds,next.Plan.BreakSeconds,next.Prepare,
                    () => StartSiroccoSecondPhase(lobby,launch,null),campReturnSeconds:0);
            }
            diagnostic(new{kind="sirocco-trial-cleared",lobby.Key,squad,dungeon=room.Layout.Dungeon,map=room.Current.Map,
                floor=trials.Floor,phaseCleared=trials.PhaseCleared});
        }
        else if(bossDefeated&&launch is {SiroccoSecond:{} nextOpening}&&
                nextOpening.CompleteOpening(room.Layout.Dungeon,room.Run) is {} openingClear)
        {
            await MarkLateRaidClear(lobby,launch,room);
            CreditSiroccoClear(launch,room,world,squad);
            foreach(var member in room.Members)await Send(member,[(31,[])]);
            await PublishLateRaidBoardChanges(lobby,launch,openingClear);
            diagnostic(new{kind="sirocco-second-opening-cleared",lobby.Key,squad,dungeon=room.Layout.Dungeon,map=room.Current.Map,
                advanced=openingClear.Symbols.Count>0,world=world.Id});
        }
        else if(bossDefeated&&launch is {SiroccoSecond:{} second}&&
                second.Consciousness.Complete(room.Layout.Dungeon,room.Run,DateTimeOffset.UtcNow) is {} consciousnessClear)
        {
            await MarkLateRaidClear(lobby,launch,room);
            CreditSiroccoClear(launch,room,world,squad);
            foreach(var member in room.Members)await Send(member,[(31,[])]);
            if(second.Consciousness.Advanced)
            {
                second.Final.Begin(consciousnessClear);
                await PublishSiroccoFinal(lobby,launch,second.Final,consciousnessClear);
            }
            else await PublishSiroccoConsciousness(lobby,launch,second.Consciousness,consciousnessClear);
            diagnostic(new{kind="sirocco-consciousness-cleared",lobby.Key,squad,dungeon=room.Layout.Dungeon,map=room.Current.Map,
                advanced=second.Consciousness.Advanced,world=world.Id});
        }
        else if(bossDefeated&&launch is {SiroccoSecond:{} finishing}&&
                TrySiroccoController(room,world,finishing.Final.Plan,out ushort controller)&&
                finishing.Final.OwnsBoss(room.Layout.Dungeon,room.Run,room.Current.Map,world.Id,controller))
        {
            CreditSiroccoClear(launch,room,world,squad);
            return await CompleteSiroccoFinal(lobby,launch,finishing,room,world,sender,controller,reply);
        }
        else if(bossDefeated&&launch is {SiroccoSecond.Final:{} finalSirocco}&&
                finalSirocco.CompleteSupport(room.Layout.Dungeon,room.Run,room.Current.Map,DateTimeOffset.UtcNow) is {} finalSupportClear)
        {
            await MarkLateRaidClear(lobby,launch,room);
            CreditSiroccoClear(launch,room,world,squad);
            foreach(var member in room.Members)await Send(member,[(31,[])]);
            await PublishSiroccoFinal(lobby,launch,finalSirocco,finalSupportClear);
            diagnostic(new{kind="sirocco-final-support-cleared",lobby.Key,squad,dungeon=room.Layout.Dungeon,map=room.Current.Map,world=world.Id});
        }
        else if(bossDefeated&&room.OzmaBoss is {Phase:2} supportBoss&&
                launch is {OzmaFirstPhase:{SecondStarted:not null,Throne:{} throne} ozma}&&
                throne.OwnsSupport(room.Layout.Dungeon,room.Run,room.Current.Map))
        {
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(6));
            try{if(!await ozma.CommitSupport(supportBoss,deadline.Token))return false;}
            catch(Exception error)when(error is IOException or OperationCanceledException)
            {
                diagnostic(new{kind="ozma-support-clear-pending",lobby.Key,source=world.Id,error=error.GetType().Name});
                return false;
            }
            var throneSupportClear=throne.ClearSupport(room.Layout.Dungeon,room.Run,room.Current.Map,DateTimeOffset.UtcNow)!;
            await MarkLateRaidClear(lobby,launch,room);
            foreach(var member in room.Members)await Send(member,[(31,[])]);
            await PublishOzmaThrone(lobby,launch,throne,throneSupportClear);
            diagnostic(new{kind=room.Layout.Dungeon==throne.ArmisDungeon?"ozma-armis-cleared":"ozma-astaros-cleared",
                lobby.Key,squad,dungeon=room.Layout.Dungeon,map=room.Current.Map});
        }
        if(room.OzmaBoss is {} boss&&!room.RouteCleared&&launch is {OzmaFirstPhase:{} routes}&&
            world.HasActiveDefeats(sender.Id,boss.BossTargets.Select(target=>world.NativeActor(sender.Id,target.Id)).ToArray()))
        {
            if(boss.Phase==2)return await CompleteOzmaThrone(lobby,launch,routes,boss,sender,reply);
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(6));
            NativeOzmaClearEffects? result;
            try{result=await routes.CommitClear(boss,room.Run,deadline.Token);}
            catch(Exception error)when(error is IOException or OperationCanceledException)
            {
                diagnostic(new{kind="ozma-route-clear-pending",lobby.Key,source=world.Id,error=error.GetType().Name});
                return false;
            }
            if(result is null)return false;
            await MarkLateRaidClear(lobby,launch,room);
            var board=new List<(ushort Opcode,byte[] Body)>{(LateRaidBoard100.DungeonOpcode,
                LateRaidBoard100.Dungeon(room.Layout.Dungeon,result.State))};
            foreach(int dungeon in result.Opened)board.Add((LateRaidBoard100.DungeonOpcode,LateRaidBoard100.Dungeon(dungeon,RaidDungeonState.Open)));
            if(result.Symbols is {} updated)board.Add((570,FiendwarClient100Packets.Symbols(updated)));
            if(result.Buff is {} buff)
            {
                foreach(var timer in new[]{buff.Rule.Reopen,buff.Rule.Expires})
                    board.Add((LateRaidBoard100.TimerOpcode,LateRaidBoard100.Timer(timer,buff.Started.AddSeconds(timer.Seconds))));
                AddOzmaAreaSanity(lobby,launch,buff.Rule,board,heal:false);
                _=RunOzmaAreaBuff(lobby,launch,routes,buff);
            }
            if(result.Relief is {} relief)
            {
                board.Add((570,FiendwarClient100Packets.Symbols([(routes.Khazan.ShieldSymbol,0),(routes.Khazan.GuardSymbol,1)])));
                foreach(var timer in routes.Khazan.ReliefTimers)
                    board.Add((LateRaidBoard100.TimerOpcode,LateRaidBoard100.Timer(timer,relief.OpenedAt.AddSeconds(timer.Seconds))));
                BeginOzmaReliefTimers(lobby,launch,routes,relief);
            }
            if(result.Phase is {} phaseClear)
            {
                board.Add((570,FiendwarClient100Packets.Symbols([(routes.Khazan.HealthSymbol,0),(routes.Khazan.DefeatedSymbol,1),
                    (routes.Khazan.PhaseSuccessSymbol,1),(routes.ChaosSymbol,phaseClear.Chaos)])));
                BeginLateRaidPhaseBreak(lobby,launch,DateTimeOffset.UtcNow,routes.FirstMovieSeconds,routes.PhaseBreakSeconds,
                    routes.PrepareSecondPhase,() => StartOzmaSecondPhase(lobby,launch,null),routes.Khazan.CampReturnSeconds);
            }
            await BroadcastLateRaidBoard(lobby,launch,board);
            if(result.Relief is {} removed&&lobby.LateRooms.Values.Any(r=>r.Layout.Dungeon==routes.Khazan.BossDungeon&&r.World is not null))
                await AnnounceKhazanRelief(lobby,launch,removed);
            if(result.Phase is not null)await ShowRaidRewardMovies(lobby,launch,1,lobby.Members);
            foreach(var member in room.Members)await Send(member,[(31,[])]);
            diagnostic(new{kind="ozma-route-cleared",lobby.Key,squad,dungeon=room.Layout.Dungeon,boss=world.Id,
                opened=result.Opened,relief=result.Relief?.Source,phase=result.Phase?.Phase});
        }
        if(reply)await sender.Reply!(39,[1]);
        return true;
    }

    private static void CreditSiroccoClear(NativeRaidLaunch launch,LateRaidRoom room,SharedDungeonWorld world,byte squad)=>
        launch.SiroccoSecond?.CreditClear(room.Layout.Dungeon,room.Current.Map,world.Id,squad,room.Actors);

    private async Task<bool> CompleteSiroccoFinal(RaidLobby lobby,NativeRaidLaunch launch,NativeSiroccoSecondPhase second,
        LateRaidRoom source,SharedDungeonWorld world,MirrorPeer sender,ushort controller,bool reply)
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(6));
        try
        {
            if(!await second.RecordFinalClear(source.Layout.Dungeon,source.Current.Map,world.Id,controller,deadline.Token))return false;
        }
        catch(Exception error)when(error is IOException or OperationCanceledException)
        {
            diagnostic(new{kind="sirocco-final-clear-pending",lobby.Key,world=world.Id,error=error.GetType().Name});
            return false;
        }
        var coffins=lobby.LateRooms.Values.Where(room=>room.World is {CurrentPhase:SharedDungeonWorld.Phase.Active} live&&
            LateRaidMembersPresent(lobby,launch,room)&&TrySiroccoController(room,live,second.Final.Plan,out ushort boss)&&
            second.Final.OwnsBoss(room.Layout.Dungeon,room.Run,room.Current.Map,live.Id,boss)).ToArray();
        if(reply)await sender.Reply!(39,[1]);
        foreach(var coffin in coffins)
        {
            await MarkLateRaidClear(lobby,launch,coffin);
            foreach(var member in coffin.Members)await Send(member,[(31,[])]);
        }
        await PublishSiroccoFinal(lobby,launch,second.Final,second.Final.Finish(source.Layout.Dungeon));
        foreach(var (squad,room) in lobby.LateRooms.ToArray())await ReturnLateRaidRoom(lobby,squad,room);
        await ShowRaidRewardMovies(lobby,launch,2,lobby.Members);
        diagnostic(new{kind="sirocco-final-cleared",lobby.Key,dungeon=source.Layout.Dungeon,map=source.Current.Map,
            world=world.Id,controller,coffins=coffins.Length});
        return true;
    }

    private async Task RecordSiroccoFirstClear(RaidLobby lobby,NativeSiroccoSecondPhase second,SiroccoPhaseOneClear100 clear)
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(6));
        try
        {
            if(await second.RecordFirstClear(clear,deadline.Token))return;
            diagnostic(new{kind="sirocco-first-clear-receipt-refused",lobby.Key});
        }
        catch(Exception error)when(error is IOException or OperationCanceledException)
        {
            // Phase two also retries the same immutable receipt. The first
            // clear's pair of worlds and timestamp must match on every retry.
            diagnostic(new{kind="sirocco-first-clear-receipt-pending",lobby.Key,error=error.GetType().Name});
        }
    }

    private async Task<bool> CompleteOzmaThrone(RaidLobby lobby,NativeRaidLaunch launch,
        NativeOzmaFirstPhase routes,NativeOzmaBossRun boss,MirrorPeer sender,bool reply)
    {
        var thrones=lobby.LateRooms.Values.Where(room=>room.OzmaBoss is {Phase:2} bound&&
            routes.Second.CompletionDungeons.Contains(bound.Dungeon)&&
            room.World is {CurrentPhase:SharedDungeonWorld.Phase.Active} live&&live.Id==bound.Source&&
            LateRaidMembersPresent(lobby,launch,room)).ToArray();
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(6));
        NativeOzmaFinalClear? final;
        try{final=await routes.CommitFinal(boss,thrones.Select(room=>room.OzmaBoss!.Source).ToArray(),deadline.Token);}
        catch(Exception error)when(error is IOException or OperationCanceledException)
        {
            diagnostic(new{kind="ozma-final-clear-pending",lobby.Key,source=boss.Source,error=error.GetType().Name});
            return false;
        }
        if(final is null)return false;

        foreach(var throne in thrones)
        {
            foreach(var target in throne.OzmaBoss!.BossTargets)
                await PublishLateMonsterDeath(lobby,throne,throne.World!,throne.Members[0],target.Id);
        }
        if(reply)await sender.Reply!(39,[1]);
        foreach(var throne in thrones)
        {
            await MarkLateRaidClear(lobby,launch,throne);
            foreach(var member in throne.Members)await Send(member,[(31,[])]);
        }
        await PublishOzmaThrone(lobby,launch,routes.Throne,routes.Throne.Finish(boss.Dungeon));
        foreach(var (squad,room) in lobby.LateRooms.ToArray())await ReturnLateRaidRoom(lobby,squad,room);
        await BeginOzmaAuction(lobby,launch,final);
        await ShowRaidRewardMovies(lobby,launch,2,lobby.Members);
        diagnostic(new{kind="ozma-final-cleared",lobby.Key,source=boss.Source,boss.Dungeon,boss.BossMap,
            final.Clear.Chaos,eligible=final.Eligible.Select(seat=>seat.Actor),thrones=thrones.Length});
        return true;
    }

    private async Task<bool> PublishLateMonsterDeath(RaidLobby lobby,LateRaidRoom room,SharedDungeonWorld world,MirrorPeer sender,ushort actor)
    {
        var death=world.Defeat(sender.Id,actor);
        if(death is null)return true;
        byte[] notice=[0,0,0,0,0,0,255,0,0];
        BinaryPrimitives.WriteUInt16LittleEndian(notice,actor);
        bool delivered=true;
        foreach(var member in room.Members)
        {
            world.Claim(member.Id,death.Id);
            if(await Send(member,[(38,notice)]))world.Applied(member.Id,death.Id);
            else delivered=false;
        }
        diagnostic(new{kind="late-raid-monster-defeated",lobby.Key,squad=lobby.Squads[sender.Id],dungeon=room.Layout.Dungeon,map=room.Current.Map,
            room=world.Id,actor,source=sender.Actor,revision=death.Revision});
        return delivered;
    }

    private async Task BroadcastLateRaidBoard(RaidLobby lobby,NativeRaidLaunch launch,IReadOnlyList<(ushort Opcode,byte[] Body)> board)
    {
        lobby.RestoredBoard.Observe(board);
        var packets=new List<(ushort Opcode,byte[] Body)>();
        foreach(var (opcode,body) in board)
            if(opcode==LateRaidBoard100.StateOpcode&&body.Length==2)
            {
                if(lobby.MapOrders.Count!=0&&(body[0]!=2||body[1]!=lobby.BoardStatus.Phase))
                {
                    packets.AddRange(lobby.MapOrders.Select(pair=>(LateRaidBoard100.MapOrderNotice,
                        new LateRaidBoard100.MapOrder(true,pair.Key,pair.Value).Notice(lobby.Definition.Type))));
                    lobby.MapOrders.Clear();
                }
                lobby.BoardStatus=(body[0],body[1]);
            }
        packets.AddRange(board);
        if(board.Any(row=>row.Opcode==LateRaidBoard100.StateOpcode))
        {
            packets.Add((RaidClient100LobbyPackets.Modify,RaidClient100LobbyPackets.Updated(RaidRecord(lobby))));
            packets.Add((RaidClient100LobbyPackets.Modify,RaidClient100LobbyPackets.Members(lobby.Key,
                lobby.Members.Select(member=>RaidMember(lobby,member)).ToArray())));
        }
        foreach(var member in lobby.Members.Where(member=>CurrentRaidSeat(lobby,launch.Receipt,member)))
            await Send(member,packets);
    }

    private void AddOzmaAreaSanity(RaidLobby lobby,NativeRaidLaunch launch,OzmaAreaBuff rule,List<(ushort Opcode,byte[] Body)> board,bool heal)
    {
        if(rule.SanityMaximum==0)return;
        var changed=new List<(ushort Actor,OzmaGauge100 Gauge)>();
        foreach(var member in lobby.Members.Where(m=>CurrentRaidSeat(lobby,launch.Receipt,m)))
        {
            if(!lobby.OzmaGauges.TryGetValue(member.Id,out var previous))continue;
            int current=(int)Math.Min(previous.Current,(uint)rule.SanityMaximum);
            if(heal)current=Math.Min(rule.SanityMaximum,current+rule.HealAmount);
            var gauge=previous with{Current=(uint)current,Maximum=(uint)rule.SanityMaximum};
            if(previous==gauge)continue;
            lobby.OzmaGauges[member.Id]=gauge;
            changed.Add((member.Actor,gauge));
        }
        if(changed.Count>0)board.Add((LateRaidBoard100.OzmaSanityOpcode,LateRaidBoard100.OzmaSanity(changed.ToArray())));
    }

    private async Task RunOzmaAreaBuff(RaidLobby lobby,NativeRaidLaunch launch,NativeOzmaFirstPhase routes,OzmaAreaBuffWindow window)
    {
        var rule=window.Rule;
        var times=new SortedSet<int>{rule.Reopen.Seconds,rule.Expires.Seconds};
        if(rule.SanityMaximum>0)
            for(int t=rule.HealInterval;t<=rule.Expires.Seconds;t+=rule.HealInterval)times.Add(t);
        try
        {
            foreach(int t in times)
            {
                var remaining=window.Started.AddSeconds(t)-DateTimeOffset.UtcNow;
                if(remaining>TimeSpan.Zero)await Task.Delay(remaining);
                await gate.WaitAsync();
                try
                {
                    if(raidLobbies.GetValueOrDefault(lobby.Key)!=lobby||lobby.Admission!=launch||!routes.CurrentBuff(window)||
                       launch.Late is not {} first||!LateRaidPhaseActive(launch,first,DateTimeOffset.UtcNow))return;
                    var board=new List<(ushort Opcode,byte[] Body)>();
                    if(rule.SanityMaximum>0&&t%rule.HealInterval==0)AddOzmaAreaSanity(lobby,launch,rule,board,heal:true);
                    if(t==rule.Reopen.Seconds)board.Add((LateRaidBoard100.DungeonOpcode,LateRaidBoard100.Dungeon(rule.Dungeon,RaidDungeonState.Open)));
                    if(t==rule.Expires.Seconds)board.Add((570,FiendwarClient100Packets.Symbols([(rule.Symbol,0)])));
                    if(board.Count!=0)await BroadcastLateRaidBoard(lobby,launch,board);
                }
                finally{gate.Release();}
            }
        }
        catch(Exception error){diagnostic(new{kind="ozma-area-buff-timer-failed",lobby.Key,rule.Dungeon,error=error.GetType().Name});}
    }

    private async Task AnnounceKhazanRelief(RaidLobby lobby,NativeRaidLaunch launch,NativeOzmaRelief relief)
    {
        if(!relief.AllowsDefeat(DateTimeOffset.UtcNow))return;
        var message=RaidClient100LobbyPackets.RaidMessage("卡赞的无敌已经消失。");
        foreach(var member in lobby.Members.Where(m=>CurrentRaidSeat(lobby,launch.Receipt,m)&&lobby.KhazanNotice.GetValueOrDefault(m.Actor)!=relief.Source))
            if(await Send(member,[(575,message)]))lobby.KhazanNotice[member.Actor]=relief.Source;
    }

    private void BeginOzmaReliefTimers(RaidLobby lobby,NativeRaidLaunch launch,NativeOzmaFirstPhase routes,NativeOzmaRelief window)
    {
        _=Run();

        async Task Run()
        {
            try
            {
                if(!await PublishAt(window.ShieldReturnsAt,570,FiendwarClient100Packets.Symbols([(routes.Khazan.ShieldSymbol,1)])))return;
                if(!await PublishAt(window.GuardAt,570,FiendwarClient100Packets.Symbols([(routes.Khazan.GuardSymbol,1)])))return;
                await PublishAt(window.ReopensAt,LateRaidBoard100.DungeonOpcode,LateRaidBoard100.Dungeon(routes.Khazan.ReliefDungeon,RaidDungeonState.Open));
            }
            catch(Exception error){diagnostic(new{kind="ozma-relief-projection-failed",lobby.Key,source=window.Source,error=error.GetType().Name});}
        }

        async Task<bool> PublishAt(DateTimeOffset at,ushort opcode,byte[] body)
        {
            var remaining=at-DateTimeOffset.UtcNow;
            if(remaining>TimeSpan.Zero)await Task.Delay(remaining);
            await gate.WaitAsync();
            try
            {
                if(raidLobbies.GetValueOrDefault(lobby.Key)!=lobby||lobby.Admission!=launch||!routes.HasCurrentRelief(window)||
                   launch.PhaseStarted is not {} start||launch.Late is not {} phase||DateTimeOffset.UtcNow>=start.AddSeconds(phase.PhaseSeconds))return false;
                await BroadcastLateRaidBoard(lobby,launch,[(opcode,body)]);
                return true;
            }
            finally{gate.Release();}
        }
    }

    private void BeginLateRaidPhaseBreak(RaidLobby lobby,NativeRaidLaunch launch,DateTimeOffset clearedAt,int movieSeconds,
        int breakSeconds,Action prepare,Func<Task<bool>> start,int? campReturnSeconds=null)
    {
        var stop=new CancellationTokenSource();
        lobby.LatePhaseBreakStop=stop;
        var finishAt=clearedAt.AddSeconds(breakSeconds);
        _=Run();

        async Task Run()
        {
            try
            {
                await WaitForSiroccoClock(clearedAt.AddSeconds(campReturnSeconds??movieSeconds),stop.Token);
                await gate.WaitAsync(stop.Token);
                try
                {
                    if(raidLobbies.GetValueOrDefault(lobby.Key)!=lobby||lobby.Admission!=launch)return;
                    foreach(var (squad,room) in lobby.LateRooms.ToArray())await ReturnLateRaidRoom(lobby,squad,room);
                    await ShowRaidRewardMovies(lobby,launch,1,lobby.Members);
                }
                finally{gate.Release();}
                await WaitForSiroccoClock(clearedAt.AddSeconds(movieSeconds),stop.Token);
                await gate.WaitAsync(stop.Token);
                try
                {
                    if(raidLobbies.GetValueOrDefault(lobby.Key)!=lobby||lobby.Admission!=launch)return;
                    prepare();
                    uint remaining=checked((uint)Math.Max(0,Math.Ceiling((finishAt-DateTimeOffset.UtcNow).TotalSeconds)));
                    await BroadcastLateRaidBoard(lobby,launch,[(LateRaidBoard100.StateOpcode,LateRaidBoard100.State(5,0)),
                        (LateRaidBoard100.RemainingOpcode,FiendwarClient100Packets.Remaining(remaining))]);
                }
                finally{gate.Release();}
                var delay=finishAt-DateTimeOffset.UtcNow;
                if(delay>TimeSpan.Zero)await Task.Delay(delay,stop.Token);
                while(!stop.IsCancellationRequested)
                {
                    await gate.WaitAsync(stop.Token);
                    try
                    {
                        if(raidLobbies.GetValueOrDefault(lobby.Key)!=lobby||lobby.Admission!=launch||
                           lobby.BoardStatus!=(5,0)||await start())return;
                    }
                    finally{gate.Release();}
                    await Task.Delay(TimeSpan.FromSeconds(2),stop.Token);
                }
            }
            catch(OperationCanceledException)when(stop.IsCancellationRequested){}
            catch(Exception error){diagnostic(new{kind="late-raid-phase-break-failed",lobby.Key,error=error.GetType().Name});}
            finally
            {
                await gate.WaitAsync();
                try{if(lobby.LatePhaseBreakStop==stop)lobby.LatePhaseBreakStop=null;stop.Dispose();}
                finally{gate.Release();}
            }
        }
    }

    private async Task<bool> StartOzmaSecondPhase(RaidLobby lobby,NativeRaidLaunch launch,MirrorPeer? leader)
    {
        if(launch.OzmaFirstPhase is not {SecondReady:true,SecondStarted:null} routes||launch.Late is not {} first||
           first.SecondSymbols.IsDefaultOrEmpty||lobby.LateRooms.Count!=0||lobby.Members.Any(member=>member.AssetHandoff is not null)||
           !lobby.Members.Any(member=>CurrentRaidSeat(lobby,launch.Receipt,member)))
            return false;
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(6));
        try{if(!await routes.StartSecondPhase(stop.Token))return false;}
        catch(Exception error)when(error is IOException or OperationCanceledException)
        {diagnostic(new{kind="ozma-second-phase-start-pending",lobby.Key,error=error.GetType().Name});return false;}
        routes.Throne.ObserveSymbols(first.SecondSymbols);
        await SendLateRaidSecondBoard(lobby,launch,first,leader,first.SecondSymbols,
            routes.Second.Dungeons.Select(room=>(room.Id,room.InitialState)),routes.SecondStarted!.Value,routes.Second.Seconds);
        diagnostic(new{kind="ozma-second-phase-entered",lobby.Key,battle=launch.Receipt.Battle.Id,time=routes.SecondStarted,
            opened=routes.Second.Dungeons.Where(row=>row.InitialState==RaidDungeonState.Open).Select(row=>row.Id)});
        return true;
    }

    private async Task<bool> StartSiroccoSecondPhase(RaidLobby lobby,NativeRaidLaunch launch,MirrorPeer? leader)
    {
        if(launch.SiroccoSecond is not {Ready:true,StartedAt:null} second||launch.Sirocco?.Trials.PhaseClear is not {} clear||
           launch.Late is not {} first||lobby.LateRooms.Count!=0||!lobby.Members.Any(member=>CurrentRaidSeat(lobby,launch.Receipt,member)))
            return false;
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(6));
        try{if(!await second.Start(clear,stop.Token))return false;}
        catch(Exception error)when(error is IOException or OperationCanceledException)
        {diagnostic(new{kind="sirocco-second-phase-start-pending",lobby.Key,error=error.GetType().Name});return false;}
        await SendLateRaidSecondBoard(lobby,launch,first,leader,second.Plan.Symbols,
            second.Plan.States.Select(row=>(row.Dungeon,row.State)),second.StartedAt!.Value,second.Plan.Seconds);
        diagnostic(new{kind="sirocco-second-phase-entered",lobby.Key,battle=launch.Receipt.Battle.Id,time=second.StartedAt,
            opened=second.Plan.OpenRooms.Select(row=>row.Dungeon)});
        return true;
    }

    private async Task SendLateRaidSecondBoard(RaidLobby lobby,NativeRaidLaunch launch,NativeLateRaidPreparation first,
        MirrorPeer? leader,IReadOnlyList<(uint Symbol,uint Value)> symbols,IEnumerable<(int Dungeon,RaidDungeonState State)> states,
        DateTimeOffset started,int seconds)
    {
        lobby.LatePhaseBreakStop?.Cancel();
        if(leader is not null)await leader.Reply!(RaidClient100Wire.Start,[1]);
        var board=new List<(ushort Opcode,byte[] Body)>{(LateRaidBoard100.StateOpcode,LateRaidBoard100.State(2,1)),
            (570,FiendwarClient100Packets.Symbols(symbols))};
        foreach(var (dungeon,_,_) in first.InitialStates)
            board.Add((LateRaidBoard100.DungeonOpcode,LateRaidBoard100.Dungeon(dungeon,RaidDungeonState.Hide)));
        foreach(var (dungeon,state) in states)
            board.Add((LateRaidBoard100.DungeonOpcode,LateRaidBoard100.Dungeon(dungeon,state)));
        uint remaining=checked((uint)Math.Max(0,Math.Ceiling((started.AddSeconds(seconds)-DateTimeOffset.UtcNow).TotalSeconds)));
        board.Add((LateRaidBoard100.RemainingOpcode,FiendwarClient100Packets.Remaining(remaining)));
        await BroadcastLateRaidBoard(lobby,launch,board);
    }

    private (SharedDungeonWorld World,bool Revisit) OpenLateRaidRoom(LateRaidRoom room,NativeRaidRoomSource map)
    {
        bool revisit=room.Maps.TryGetValue(map.Cell,out var cached);
        var world=cached??new SharedDungeonWorld(room.Members.Select(member=>
            new SharedDungeonWorld.Member(member.Id,member.Actor,room.Slots[member.Id])),room.Keys,allowSolo:true,bindAllPartyMembers:true);
        if(revisit)world.BeginReload();
        else
        {
            var canonical=map.Canonical.WithSeed((uint)RandomNumberGenerator.GetInt32(1,int.MaxValue));
            foreach(var member in room.Members)world.Prepare(member.Id,canonical);
            room.Maps.Add(map.Cell,world);
        }
        room.World=world;
        room.DoorMode=null;
        room.LoadReceipts.Clear();
        room.RefusedDeaths.Clear();
        room.PendingCoffinDeath=null;
        long generation=++room.LoadGeneration;
        if(room.Members.Length>1&&RaidOf(room.Members[0]) is {} lobby&&lobby.Squads.TryGetValue(room.Members[0].Id,out byte squad))
            _=RecoverUnloadedRaidRoom(lobby,squad,room,world,generation);
        room.Current=map;
        room.RequiredActors=map.Canonical.Actors.Zip(map.Actors).Where(pair=>pair.Second.CountsForClear)
            .Select(pair=>pair.First.NativeId).ToHashSet();
        return (world,revisit);
    }

    private async Task RecoverUnloadedRaidRoom(RaidLobby lobby,byte squad,LateRaidRoom room,SharedDungeonWorld world,long generation)
    {
        await Task.Delay(TimeSpan.FromSeconds(45));
        await gate.WaitAsync();
        try
        {
            if(lobby.LateRooms.GetValueOrDefault(squad)!=room||room.LoadGeneration!=generation||
               room.World!=world||world.CurrentPhase!=SharedDungeonWorld.Phase.Loading)return;
            diagnostic(new{kind="raid-room-load-timeout",lobby.Key,squad,map=room.Current.Map,room=world.Id,
                missing=room.Members.Where(member=>!room.LoadReceipts.Contains(member.Id)).Select(member=>member.Actor).ToArray()});
            await ReturnLateRaidRoom(lobby,squad,room);
        }
        catch(Exception error){diagnostic(new{kind="raid-room-load-recovery-failed",lobby.Key,squad,error=error.GetType().Name});}
        finally{gate.Release();}
    }

    private async Task ObserveBranchTraffic(RaidLobby lobby,byte squad,LateRaidRoom room,SharedDungeonWorld world,
        TownParty party,PartyTransport.Traffic[] start)
    {
        long generation=room.LoadGeneration;
        await Task.Delay(TimeSpan.FromSeconds(3));
        await gate.WaitAsync();
        try
        {
            if(lobby.LateRooms.GetValueOrDefault(squad)!=room||room.World!=world||room.LoadGeneration!=generation||
               room.Members.Length<2||PartyOf(room.Members[0])!=party)return;
            var delta=from end in transport!.ReadTraffic(party.Id)
                      join begin in start on (end.From,end.To) equals (begin.From,begin.To)
                      select new {end.From,end.To,forwarded=end.Forwarded-begin.Forwarded,
                          dropped=end.Dropped-begin.Dropped,rejected=end.Rejected-begin.Rejected};
            diagnostic(new{kind="ozma-branch-active-traffic",lobby.Key,squad,room=world.Id,map=room.Current.Map,relay=delta.ToArray()});
        }
        finally{gate.Release();}
    }

    private bool TryLateRaidSquad(RaidLobby lobby,NativeRaidLaunch launch,MirrorPeer leader,byte squad,out MirrorPeer[] members)
    {
        members=lobby.Members.Where(member=>RaidRoomKey(lobby,launch,member)==squad).ToArray();
        if(!members.Contains(leader)||members.Any(member=>!CurrentRaidSeat(lobby,launch.Receipt,member)||
           member.RaidCamp?.Battle!=launch.Receipt.Battle.Id||member.InRaidDungeon))return false;
        if(members.Length==1)return true;
        if(PartyOf(leader) is not {Raid:{} scope} party||party.Leader!=leader||scope.Battle!=launch.Receipt.Battle.Id||
           scope.Squad!=squad||!party.Members.ToHashSet().SetEquals(members)||members.Any(member=>member.Binding is null))return false;
        members=[leader,..party.Members.Where(member=>member!=leader)];
        return true;
    }

    private async Task<bool> LeaveLateRaidRoom(RaidLobby lobby,MirrorPeer peer)
    {
        if(lobby.Admission is not {} launch)return true;
        byte squad=RaidRoomKey(lobby,launch,peer);
        if(!lobby.LateRooms.TryGetValue(squad,out var room)||!room.Members.Contains(peer))return true;
        if(room.World is null)
        {
            lobby.LateRooms.Remove(squad);room.Retire();
            if(lobby.PendingRejoinedSquads.Remove(squad))await RestoreRejoinedSquad(lobby,launch,squad,peer);
            return true;
        }
        if(room.Members.Length==1)return await ReturnLateRaidRoom(lobby,squad,room,peer);
        room.RemoveMember(peer);
        peer.InRaidDungeon=false;
        await PublishLateRaidPositions(lobby);
        // The actor still belongs to the same raid. N6 deletes the client's
        // global identity, including the portrait and its Ozma sanity gauge.
        foreach(var other in room.Members.Where(Current))
            await Send(other,[(3,[1,(byte)peer.Actor,(byte)(peer.Actor>>8),0])]);
        if(room.World is {} active&&active.FinishLoadingAfterDeparture())
            await FinishLateRaidLoading(lobby,launch,room,squad,active,DateTimeOffset.UtcNow);
        diagnostic(new{kind="late-raid-member-departed",lobby.Key,squad,actor=peer.Actor,remaining=room.Members.Select(member=>member.Actor).ToArray()});
        return true;
    }

    private async Task PublishPersonalRaidReturn(RaidLobby lobby,MirrorPeer peer)
    {
        if(!Current(peer))return;
        await Send(peer,[(3,[1,(byte)peer.Actor,(byte)(peer.Actor>>8),0]),(23,Placement(peer)),(24,RaidTownRoster(peer)),
            (578,RaidClient100LobbyPackets.Updated(RaidRecord(lobby)))]);
        await Reconcile(peer);
        await PublishRaidGauges(lobby,peer);
        await PublishLateRaidPositions(lobby,[peer],onlyReloaded:true);
    }

    private async Task<bool> ReturnLateRaidRoom(RaidLobby lobby,byte squad,LateRaidRoom room,MirrorPeer? departing=null,
        MirrorPeer? requester=null,byte? resultOption=null)
    {
        LateRaidBoardChanges100? ozmaDeparture=null;
        if(lobby.Admission is {OzmaFirstPhase:{SecondStarted:null} routes})
        {
            ozmaDeparture=await LeaveOzmaRoute(lobby,routes,room);
            if(ozmaDeparture is null)
            {
                if(requester is not null)
                {
                    if(resultOption is byte option)await requester.Reply!(72,[0,19,0,option]);
                    else await RaidFailure(requester,42);
                }
                return false;
            }
        }
        if(resultOption is byte exit)
            foreach(var member in room.Members)await ReplyRaidMember(member,72,[1,1,exit]);
        else if(requester is not null)await requester.Reply!(42,[1]);
        lobby.LateResultReturns.Remove(squad);
        lobby.LateRooms.Remove(squad);
        lobby.Admission?.SiroccoSecond?.RetireOpening(room.Layout.Dungeon,room.Run);
        room.Retire();
        await RetireUnclearedOzmaBoss(lobby,room);
        foreach(var member in room.Members)member.InRaidDungeon=false;
        var returned=room.Members.Where(member=>member!=departing&&Current(member)).ToArray();
        foreach(var member in returned)
        {
            member.RewardCampLoad=(DateTimeOffset.UtcNow,new(TaskCreationOptions.RunContinuationsAsynchronously));
            await Send(member,[(3,[1,(byte)member.Actor,(byte)(member.Actor>>8),0]),
                    (23,Placement(member)),(24,RaidTownRoster(member))]);
        }
        if(lobby.Admission is {SiroccoHard:{} hard} hardLaunch&&
           hard.Battle.Retreat(room.Layout.Dungeon,room.Run,DateTimeOffset.UtcNow) is {} changed)
            await PublishSiroccoHard(lobby,hardLaunch,hard,changed);
        if(lobby.Admission is {SiroccoGates:{} sirocco} launch&&sirocco.IsGate(room.Layout.Dungeon))
            await RetireSiroccoGate(lobby,launch,sirocco,room);
        else if(lobby.Admission is {Sirocco:{Advanced:true,Intelligence:{Advanced:false} intelligence}} active&&
           intelligence.Leave(room.Layout.Dungeon,room.Run) is {} retreat)
            await PublishSiroccoIntelligence(lobby,active,intelligence,retreat);
        else if(lobby.Admission is {Sirocco.Trials:{} trials} stage&&trials.Leave(room.Layout.Dungeon,room.Run) is {} trialRetreat)
            await PublishSiroccoTrials(lobby,stage,trials,trialRetreat);
        else if(lobby.Admission is {SiroccoSecond.Consciousness:{} consciousness} next&&
                consciousness.Leave(room.Layout.Dungeon,room.Run) is {} consciousnessRetreat)
            await PublishSiroccoConsciousness(lobby,next,consciousness,consciousnessRetreat);
        else if(lobby.Admission is {SiroccoSecond.Final:{} finalStage} finalLaunch&&
                finalStage.Leave(room.Layout.Dungeon,room.Run) is {} finalRetreat)
            await PublishSiroccoFinal(lobby,finalLaunch,finalStage,finalRetreat);
        else if(lobby.Admission is {OzmaFirstPhase:{SecondStarted:not null,Throne:{} throne}} final&&
                throne.Leave(room.Layout.Dungeon,room.Run,DateTimeOffset.UtcNow) is {} throneRetreat)
            await PublishOzmaThrone(lobby,final,throne,throneRetreat);
        if(ozmaDeparture is not null&&lobby.Admission is {} ozma)
            await PublishLateRaidBoardChanges(lobby,ozma,ozmaDeparture);
        await Reconcile(reloaded:returned.Select(member=>member.Id).ToHashSet());
        if(lobby.Admission is {} squadLaunch&&lobby.PendingRejoinedSquads.Remove(squad))
            await RestoreRejoinedSquad(lobby,squadLaunch,squad,departing);
        foreach(var member in returned)
        {
            var frames=new List<(ushort Opcode,byte[] Body)>();
            if(lobby.BoardStatus.State!=0)
            {
                frames.Add((RaidClient100LobbyPackets.Modify,RaidClient100LobbyPackets.Updated(RaidRecord(lobby))));
                frames.Add((RaidClient100LobbyPackets.Modify,RaidClient100LobbyPackets.Members(lobby.Key,
                    lobby.Members.Select(p=>RaidMember(lobby,p)).ToArray())));
            }
            foreach(var other in returned.Where(other=>other!=member&&Same(member,other)))
                frames.Add((3,[1,(byte)other.Actor,(byte)(other.Actor>>8),0]));
            if(PartyOf(member) is {} party)frames.Add((153,PartyVitalsBody(party)));
            if(frames.Count>0)await Send(member,frames);
            await PublishRaidGauges(lobby,member);
        }
        await PublishLateRaidPositions(lobby,returned);
        if(lobby.Admission is {} reward&&
           (reward is {Sirocco.Trials.PhaseCleared:true,SiroccoSecond.StartedAt:null} or
               {SiroccoHard:{FirstClearSaved:true,SecondStarted:null}} or {OzmaFirstPhase:{Result:not null,SecondStarted:null}}))
            await ShowRaidRewardMovies(lobby,reward,1,returned);
        return true;
    }

    private async Task RetireUnclearedOzmaBoss(RaidLobby lobby,LateRaidRoom room)
    {
        if(room.RouteCleared||room.OzmaBoss is not {} boss||lobby.Admission?.OzmaFirstPhase is not {} phase)return;
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(6));
        try{await phase.Retire(boss,deadline.Token);}
        catch(Exception error)when(error is IOException or OperationCanceledException)
        {diagnostic(new{kind="ozma-boss-retirement-pending",lobby.Key,source=boss.Source,error=error.GetType().Name});}
    }
}
