using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using Dnf100.Multiplayer.Raids;

namespace Dnf100.Multiplayer;

// ServerS5A9 b113652 RaidRegistry/Handler: bind membership to the selected
// session, publish the record before opening, consume an invitation once,
// and remove only the retired session. No inventory, quota or reward writes.
// All operations run under TownMirror.gate. Battle admission has a separate owner.
internal sealed partial class TownMirror
{
    private sealed class RaidLobby(uint key,MirrorPeer leader,RaidClient100Wire.Creation creation,RaidClient100Definition definition)
    {
        internal readonly uint Key=key;
        internal MirrorPeer Leader=leader;
        internal RaidClient100Wire.Creation Creation=creation;
        internal readonly List<MirrorPeer> Members=[leader];
        internal readonly RaidClient100Definition Definition=definition;
        internal readonly Guid Instance=Guid.NewGuid(),Battle=Guid.NewGuid();
        internal NativeRaidLaunch? Admission;
        internal (byte State,byte Phase) BoardStatus;
        internal NativePreyLaunch? PreyLaunch;
        internal OzmaAuction? Auction;
        internal readonly Dictionary<Guid,RaidRewardMovie> RaidRewardMovies=[];
        internal readonly Dictionary<int,RaidRewardPresentation100> RaidRewardPlans=[];
        internal readonly HashSet<int> PendingRewardCardReads=[];
        internal readonly HashSet<(Guid Member,int Phase)> PendingRewardScenes=[];
        internal Dictionary<Guid,ulong>? RaidSelections;
        internal CancellationTokenSource? LateCampStop;
        internal CancellationTokenSource? LatePhaseBreakStop;
        internal CancellationTokenSource? SiroccoGateStop;
        internal CancellationTokenSource? LateRaidBoardStop;
        internal readonly Dictionary<byte,LateRaidRoom> LateRooms=[];
        internal readonly Dictionary<byte,LateRaidResultReturn> LateResultReturns=[];
        internal SceneKeySpace? LateSceneKeys;
        internal CancellationTokenSource? PreyFlightStop;
        internal long PreyBoardingOrder;
        internal PreySharedEncounter100? PreyPendingLanding;
        internal readonly Dictionary<Guid,byte> Squads=[];
        internal readonly Dictionary<Guid,OzmaGauge100> OzmaGauges=[];
        internal Dictionary<ushort,RaidClient100LobbyPackets.OzmaEngraving> OzmaEngravings=[];
        internal long EngravingsReadAt;
        internal readonly Dictionary<Guid,(byte[] Snapshot,byte[] Status,(int Dungeon,byte Operation,ushort[] Actors)[] Rows)> ShownRaidRooms=[];
        internal readonly Dictionary<byte,int> MapOrders=[];
        internal readonly Dictionary<(byte Phase,Guid Run),ushort[]> StageClears=[];
        internal readonly Dictionary<Guid,byte> PreyPositions=[];
        internal readonly Dictionary<NativeTradeSelection,RaidDisconnectedSeat> Disconnected=[];
        internal readonly Dictionary<Guid,NativeTradeSelection> RecruitingOwners=[];
        internal readonly HashSet<byte> PendingRejoinedSquads=[];
        internal readonly RaidBoardSnapshot RestoredBoard=new();
        internal readonly Dictionary<ushort,Guid> KhazanNotice=[];
    }
    private sealed record RaidInvite(MirrorPeer Source,MirrorPeer Target,RaidLobby Lobby,MirrorPeer Leader,uint Token,long Created,byte[]? ApplicationRow=null);
    private readonly Dictionary<uint,RaidLobby> raidLobbies=[];
    private readonly Dictionary<(Guid Source,Guid Target),RaidInvite> raidInvites=[];
    private readonly Dictionary<Guid,MirrorPeer> raidWaiting=[];
    private ushort nextRaid;
    private long lastRaidInviteSweep;

    private bool RaidRecruitmentEnabled=>enableRaidLobbyDiagnostics||ordinaryRaidRecruitment;
    private static bool ReservedRaidIdentity(MirrorPeer peer)=>(peer.NativeRoutingKey,peer.Actor) is
        (1906110601,3) or (1906110602,5) or (1906110603,6) or (1906110604,7);
    private bool RaidIdentity(MirrorPeer peer)=>ordinaryRaidRecruitment?
        peer.RaidRecruitmentLogin is {Established:true,Mid:>0} login&&login.Mid==peer.NativeRoutingKey&&
        peer.SelectionSlot is not null&&peer.RaidSelectionConfirmed:
        ReservedRaidIdentity(peer);
    private static RaidClient100Definition? RaidDefinition(MirrorPeer p)=>p.RaidChannel is {} channel?RaidClient100Definition.ForChannel(channel.Channel):null;
    private static bool RaidTown(MirrorPeer p)=>RaidDefinition(p) is {} d&&d.Matches(p.RaidChannel,p.NativeChannelType)&&p.Town==d.Town&&
        (d.IsRecruitingArea(p.Area)||p.RaidCamp is not null);
    private bool RaidEligible(MirrorPeer p,bool allowAssetHandoff=false)=>RaidRecruitmentEnabled&&RaidIdentity(p)&&Current(p)&&p.Ready&&p.Reply is not null&&
        RaidTown(p)&&p.NativeRaidKey is null&&
        (PartyOf(p) is not {} party||party.Raid is {} scope&&scope.Battle==p.RaidCamp?.Battle&&scope.Area==p.Area)&&
        (allowAssetHandoff||p.AssetHandoff is null)&&!goldTrades.ContainsKey(p.Id)&&!dungeonSessions.ContainsKey(p.Id);
    private bool RaidHasRoom(RaidLobby lobby,MirrorPeer entrant)=>lobby.Admission is null&&lobby.Members.Count+lobby.Disconnected.Count<lobby.Definition.Capacity&&
        (!ordinaryRaidRecruitment||lobby.Members.All(member=>member.NativeRoutingKey!=entrant.NativeRoutingKey));
    private bool RaidChannelObserver(MirrorPeer observer,MirrorPeer member)=>!observer.Closed&&observer.RaidChannel==member.RaidChannel&&
        (!ordinaryRaidRecruitment||RaidIdentity(observer)&&Current(observer)&&RaidTown(observer));
    private RaidLobby? RaidOf(MirrorPeer p)=>raidLobbies.Values.FirstOrDefault(r=>r.Members.Contains(p));

    private bool CanReformRaidParty(MirrorPeer a,MirrorPeer b,out RaidPartyScope? scope)
    {
        scope=null;
        if(!RaidRosterPeers(a,b)||RaidOf(a) is not {Admission:{Late:{} phase} launch} lobby||
           a.InRaidDungeon||b.InRaidDungeon||a.Area!=phase.Camp.Area||b.Area!=a.Area||
           a.RaidCamp?.Battle!=launch.Receipt.Battle.Id||b.RaidCamp?.Battle!=a.RaidCamp.Battle||
           !CurrentRaidSeat(lobby,launch.Receipt,a)||!CurrentRaidSeat(lobby,launch.Receipt,b))return false;
        byte left=lobby.Squads.GetValueOrDefault(a.Id),right=lobby.Squads.GetValueOrDefault(b.Id);
        if(left!=0&&right!=0&&left!=right)return false;
        byte squad=left!=0?left:right;
        if(squad==0)
            squad=(byte)Enumerable.Range(1,lobby.Definition.Squads).FirstOrDefault(n=>!lobby.Squads.ContainsValue((byte)n));
        if(squad==0||lobby.LateRooms.ContainsKey(squad)||
           lobby.Members.Count(m=>m!=a&&m!=b&&lobby.Squads.GetValueOrDefault(m.Id)==squad)>2)return false;
        scope=new(launch.Receipt.Battle.Id,a.Area,squad);
        return true;
    }

    // A zero displayed squad is a private room owner. Its battle-seat ordinal
    // stays unique even if other members leave or subsequently form a party.
    private static byte RaidRoomKey(RaidLobby lobby,NativeRaidLaunch launch,MirrorPeer peer)
    {
        byte squad=lobby.Squads.GetValueOrDefault(peer.Id);
        if(squad!=0)return squad;
        int seat=Array.FindIndex(launch.Receipt.Battle.Seats,row=>row.Actor==peer.Actor);
        return seat<0?(byte)0:checked((byte)(5+seat));
    }

    private async Task<bool> MoveRaidSquad(RaidLobby lobby,NativeRaidLaunch launch,MirrorPeer target,byte squad)
    {
        byte old=RaidRoomKey(lobby,launch,target);
        if(lobby.Squads.GetValueOrDefault(target.Id)==squad&&!(squad==0&&target.InRaidDungeon))return true;
        if(squad!=0&&lobby.LateRooms.TryGetValue(squad,out var occupied)&&occupied.World is not null)return false;
        bool wasInside=target.InRaidDungeon;
        if(!await LeaveLateRaidRoom(lobby,target))return false;
        if(PartyOf(target)?.Raid is not null)await LeaveParty(target,preserveRaidAssignment:true);
        if(lobby.LateResultReturns.TryGetValue(old,out var result))
        {
            result.Members.Remove(target.Id);
            if(result.Members.Count==0)lobby.LateResultReturns.Remove(old);
        }
        lobby.Squads[target.Id]=squad;
        if(squad!=0)
        {
            if(lobby.LateRooms.Remove(squad,out var selection))selection.Retire();
            var members=lobby.Members.Where(m=>lobby.Squads.GetValueOrDefault(m.Id)==squad&&CurrentRaidSeat(lobby,launch.Receipt,m)).ToArray();
            await SyncRaidParty(lobby,new(launch.Receipt.Battle.Id,target.Area,squad),members);
            foreach(var member in members)await PublishRaidGauges(lobby,member);
        }
        if(wasInside)await PublishPersonalRaidReturn(lobby,target);
        return true;
    }

    private bool TryPrepareRaidStart(MirrorPeer leader,RaidLobby lobby)
    {
        if(raidStartHandoff is not {} service||!service.Supports(lobby.Definition))return Refuse("combat-provider");
        if(lobby.Leader!=leader)return Refuse("not-leader");
        if(lobby.Admission is not null)return Refuse("already-started");
        var members=lobby.Members.ToArray();
        int minimum=service.MinimumMembers(lobby.Definition);
        if(members.Length<minimum)return Refuse("minimum-members",minimum:minimum);
        foreach(var member in members)
        {
            if(!RaidEligible(member)||!member.TradeInventory.Ready)return Refuse("member-not-ready",member);
            if(member.Area!=service.Camp.To&&!(member.RaidCamp?.Battle==lobby.Battle&&member.Area==service.WaitingRoom?.Room.Area))
                return Refuse("member-outside-staging",member);
            if(lobby.Definition.Prey&&lobby.PreyPositions.GetValueOrDefault(member.Id)==0)return Refuse("prey-seat-unassigned",member);
        }

        var squads=PrepareRaidSquads(members.Select(member=>lobby.Squads.GetValueOrDefault(member.Id)).ToArray(),
            lobby.Definition.Squads,lobby.Definition.Type is 6 or 7);
        if(squads is null)return Refuse("squad-unassigned");

        NativeRaidPreparedSeat[] seats;
        try
        {
            seats=members.Select((member,index)=>new NativeRaidPreparedSeat(new(member.Id,service.Owners.SelectedOwner(member)),
                squads[index],lobby.PreyPositions.GetValueOrDefault(member.Id))).ToArray();
        }
        catch(InvalidDataException){return Refuse("native-owner");}

        var inventory=members.Select(member=>member.TradeInventory.Copy()).ToArray();
        var selections=members.ToDictionary(member=>member.Id,member=>member.SelectionGeneration);
        NativeRaidLaunch? launch=null;
        var released=members.Select(_=>new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        var resume=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handoffs=new NativeAssetHandoff[members.Length];
        for(int i=0;i<members.Length;i++)
        {
            int index=i;var member=members[i];
            handoffs[i]=new NativeAssetHandoff(member,async token=>{
                released[index].SetResult();await resume.Task.WaitAsync(token);
            },(binding,bag)=>Install(member,index,binding,bag),diagnostic,holdPublication:true,raidCamp:service.Camp,
                expectedCampBattle:member.RaidCamp?.Battle==lobby.Battle?lobby.Battle:null,
                verifyRaidReselectBeforeCommit:lobby.Definition.Type is 6 or 7);
        }
        for(int i=0;i<members.Length;i++)members[i].AssetHandoff=handoffs[i];
        foreach(var handoff in handoffs)handoff.Start();
        _=Run();
        return true;

        bool Refuse(string reason,MirrorPeer? member=null,int? minimum=null)
        {
            diagnostic(new{kind="raid-start-refused",key=lobby.Key,channel=lobby.Definition.Channel,actor=leader.Actor,reason,
                member=member?.Actor,area=member?.Area,minimum,members=lobby.Members.Count});
            return false;
        }

        bool CurrentRaid()=>raidLobbies.GetValueOrDefault(lobby.Key)==lobby&&lobby.Leader==leader&&lobby.Members.SequenceEqual(members)&&
            members.All(member=>Current(member)&&member.Ready&&RaidTown(member));

        async Task Install(MirrorPeer member,int index,byte[] binding,byte[] bag)
        {
            var snapshot=new NativeTradeInventorySnapshot();
            snapshot.Observe(13,bag);
            await gate.WaitAsync();
            try
            {
                var debit=launch?.Receipt.Debits.Single(row=>row.Actor==member.Actor);
                if(!CurrentRaid()||member.AssetHandoff!=handoffs[index])
                    throw new InvalidDataException("Raid start member or selection changed during reload");
                var before=handoffs[index].RaidPreflightInventory??inventory[index];
                if(!NativeRaidStartHandoff.MatchesReload(before,snapshot,debit,lobby.Definition.EntryTicket))
                    throw new InvalidDataException("Raid start inventory differs from the native snapshot and ticket receipt");
                member.Binding=binding.ToArray();
                if(CanInspect(member))
                {
                    member.InspectEquipment=new(member.Actor,member.Binding,member.CreatureLevels);
                    member.InspectEquipment.ObserveBag(13,bag);
                }
                member.TradeInventory.Observe(13,bag);
            }
            finally{gate.Release();}
        }

        async Task Run()
        {
            using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(lobby.Definition.Type is 6 or 7?140:12));
            try
            {
                await Task.WhenAll(released.Select(release=>release.Task)).WaitAsync(stop.Token);
                bool confirmed=await service.ConfirmReleased(seats,stop.Token);
                await gate.WaitAsync(stop.Token);
                try{confirmed=confirmed&&CurrentRaid();}
                finally{gate.Release();}
                if(confirmed)launch=await service.Commit(lobby.Definition,lobby.Instance,lobby.Battle,seats,stop.Token);
                resume.SetResult();
                await Task.WhenAll(handoffs.Select(handoff=>handoff.Completion)).WaitAsync(stop.Token);
                await gate.WaitAsync(stop.Token);
                try
                {
                    if(!CurrentRaid())throw new InvalidDataException("Raid recruitment changed during native handoff");
                    if(launch is not null)
                    {
                        lobby.Admission=launch;
                        lobby.RaidSelections=selections;
                        lobby.Disconnected.Clear();
                        lobby.RecruitingOwners.Clear();
                        for(int i=0;i<members.Length;i++)lobby.Squads[members[i].Id]=squads[i];
                        var roster=RaidClient100LobbyPackets.Members(lobby.Key,members.Select(member=>RaidMember(lobby,member)).ToArray());
                        foreach(var member in members)
                            if(!await Send(member,[(578,roster),(13,member.TradeInventory.Body())]))throw new IOException("Raid roster or inventory publication failed");
                        await leader.Reply!(RaidClient100Wire.Start,[1]);
                        foreach(var member in members)
                            if(!await Send(member,[(581,[])]))throw new IOException("Raid preparation publication failed");
                        if(launch.Prey is {} prey)
                        {
                            lobby.PreyLaunch=prey;
                            BeginPreyFlight(lobby,prey);
                        }
                    }
                    for(int i=0;i<members.Length;i++)
                    {
                        handoffs[i].ReleasePublication();
                        if(members[i].AssetHandoff==handoffs[i])members[i].AssetHandoff=null;
                    }
                    if(launch is null)await RaidFailure(leader,RaidClient100Wire.Start);
                    if(launch?.Late is {} late&&launch.PhaseStarted is {} clock)
                        BeginLateRaidCamp(lobby,launch,late,clock);
                    diagnostic(new{kind=launch is null?"raid-start-restored":"raid-start-prepared",key=lobby.Key,channel=lobby.Definition.Channel,
                        actors=members.Select(member=>member.Actor),
                        nativeReleasesConfirmed=confirmed,retainedRoster=true,ticketsDebited=launch is not null,
                        battle=launch?.Receipt.Battle.Id,initialRooms=launch?.Late?.InitialRooms.Select(room=>room.Dungeon)});
                }
                finally{gate.Release();}
            }
            catch(Exception error)
            {
                foreach(var handoff in handoffs)handoff.Abort("Raid start handoff failed");
                diagnostic(new{kind="raid-start-handoff-failed",key=lobby.Key,error=error.GetType().Name,
                    stages=handoffs.Select(handoff=>handoff.Stage),debitCommitted=launch is not null,
                    battle=lobby.Battle,actors=members.Select(member=>member.Actor),utc=DateTimeOffset.UtcNow});
            }
        }
    }

    internal static byte[]? PrepareRaidSquads(byte[] assigned,int capacity,bool allowFill)
    {
        if(capacity is <1 or >4||assigned.Length>capacity*4)return null;
        var counts=new int[capacity+1];
        foreach(byte squad in assigned)
            if(squad>capacity||squad!=0&&++counts[squad]>4)return null;

        var result=assigned.ToArray();
        for(int i=0;i<result.Length;i++)
        {
            if(result[i]!=0)continue;
            if(!allowFill)return null;
            int next=Array.FindIndex(counts,1,value=>value<4);
            if(next<1)return null;
            counts[next]++;
            result[i]=(byte)next;
        }
        return result;
    }

    private async Task<bool> RaidCommand(MirrorPeer peer,ushort opcode,byte[] body)
    {
        if(!RaidRecruitmentEnabled)return false;
        if(opcode==35&&body.Length==8&&peer is {Area:2,InRaidDungeon:false,RaidCamp:not null})
            peer.RewardCampLoad?.Loaded.TrySetResult();
        if(opcode==1270)CheckUnclaimedTownRaidAwards(peer);
        if(opcode==LateRaidBoard100.MapOrderRequest&&peer.RaidChannel?.Channel is 67 or 76)
            return await HandleLateRaidMapOrder(peer,body);
        if(peer.RaidChannel?.Channel is 67 or 76&&opcode==17&&body.Length>0&&body[0] is 57 or 58)
        {
            // CN100 C17 uses 57 for raid members and 58 for the captain's channel.
            if(RaidOf(peer) is not {} lobby||!Current(peer)||body[0]==58&&peer!=lobby.Leader)return true;
            if(ChatLine(peer,body) is not {} line)return true;
            int delivered=0;
            foreach(var member in lobby.Members.Where(member=>Current(member)&&member.RaidChannel==peer.RaidChannel))
                if(await Send(member,[(12,line)]))delivered++;
            diagnostic(new{kind="raid-chat-delivered",lobby.Key,peer.Actor,mode=body[0],delivered});
            return true;
        }
        if(peer.RaidChannel?.Channel is 67 or 76&&RaidOf(peer) is {} observed&&Current(peer))
        {
            if(opcode==17&&body.Length>=11&&body[0] is not (0 or 2 or 3)&&!NativeNamedChat.IsNamed(body[0]))
                diagnostic(new{kind="raid-chat-mode",observed.Key,peer.Actor,captain=observed.Leader==peer,mode=body[0]});
        }
        if(opcode==1270&&raidInvites.Count>0&&Stopwatch.GetElapsedTime(lastRaidInviteSweep)>=TimeSpan.FromSeconds(1))
        {
            lastRaidInviteSweep=Stopwatch.GetTimestamp();
            await RemoveExpiredRaidInvites();
        }
        if(opcode==RaidApplication100.Apply){await ApplyToRaidList(peer,body);return true;}
        if(opcode==825&&RaidIdentity(peer)&&peer.NativeRaidKey is null)
        {
            RaidClient100Wire.SearchRequest? query;
            try{query=RaidClient100Wire.ParseSearch(body);}
            catch(Exception e)when(e is InvalidDataException or DecoderFallbackException)
            {await RaidFailure(peer,opcode);return true;}
            if(query is null)return true;
            if(!RaidEligible(peer))return false;
            var matches=raidLobbies.Values.Where(lobby=>lobby.Admission is null&&lobby.Leader.RaidChannel==peer.RaidChannel&&
                lobby.Members.Count>0&&(lobby.Creation.RecruitRoles&query.RecruitRoles)!=0&&
                lobby.Creation.Title.Contains(query.Title,StringComparison.OrdinalIgnoreCase))
                .OrderBy(lobby=>lobby.Key).ToArray();
            uint offset=Math.Min(query.Offset,(uint)matches.Length);
            var page=matches.Skip((int)offset).Take(33).Select(lobby=>(RaidRecord(lobby),lobby.Members.Count)).ToArray();
            await Send(peer,[(743,RaidClient100LobbyPackets.SearchResults((uint)matches.Length,offset,page))]);
            diagnostic(new{kind="raid-search-results",actor=peer.Actor,channel=peer.RaidChannel!.Channel,
                type=RaidDefinition(peer)!.Type,roles=query.RecruitRoles,total=matches.Length,offset,returned=page.Length});
            return true;
        }
        if(opcode==13&&peer.PendingRaidPartyLeave is {} cleanup)
        {
            peer.PendingRaidPartyLeave=null;
            if(cleanup.Selection==peer.SelectionGeneration&&Stopwatch.GetElapsedTime(cleanup.Timestamp)<TimeSpan.FromSeconds(5)&&
               body.Length<=16&&body.AsSpan().IndexOfAnyExcept((byte)0)<0&&RaidEligible(peer)&&RaidOf(peer) is null&&PartyOf(peer) is null)
            {
                // The original client sends this immediately after a self-leave.
                // Its native solo session has no corresponding party to leave.
                await peer.Reply!(13,[1]);
                await PublishRaidDirectory(peer);
                return true;
            }
        }
        if(raidStartHandoff?.Raid.Prey==true&&opcode is 35 or 36&&await PreyTravel(peer,opcode,body))return true;
        if(raidStartHandoff?.Raid.Prey==true&&peer.RaidCamp is not null&&opcode is 12 or 13 or 14 or 15 or 16 or 121 or 335)
        {
            // Raid boarders use the flight's admission on arrival. The
            // backend is still in the preflight camp on these connections.
            await RaidFailure(peer,opcode);
            return true;
        }
        if(opcode==21&&await RaidPotionShopCommand(peer,body))return true;
        if(opcode==RaidClient100Wire.Rejoin&&peer.RaidChannel?.Channel is 67 or 76)
            return await HandleRaidRejoin(peer,body);
        if(await WaitingRoomCommand(peer,opcode,body))return true;
        if(raidStartHandoff is {Raid.Channel:67 or 76}&&await LateRaidCampCommand(peer,opcode,body))return true;
        if(opcode==RaidBiddingClient100Wire.BidOpcode&&RaidOf(peer) is {Definition.Type:7} ozma)
        {
            if(!TryOzmaBid(ozma,peer,body))await RefuseOzmaBid(peer);
            return true;
        }
        if(opcode==RaidClient100Wire.EntryCost&&RaidOf(peer) is {} costLobby)
        {
            if(!RaidEligible(peer)||!RaidClient100Wire.IsEntryCostQuery(body))
            {await RaidFailure(peer,opcode);return true;}
            await peer.Reply!(opcode,[1]);
            await PublishRaidEntryCosts(costLobby);
            return true;
        }
        if(opcode==RaidClient100Wire.Create)
        {
            RaidClient100Wire.Creation creation;
            try{creation=RaidClient100Wire.ParseCreate(body);}catch(Exception e)when(e is InvalidDataException or DecoderFallbackException){await RaidFailure(peer,opcode);return true;}
            // The isolated hard provider uses the client dialog's ordinal-2
            // flag pattern. Other independent fields remain native-owned.
            bool hard=creation is {Type:6,Mode:0,Field3B5:1,Field3B8:0}&&RaidDefinition(peer)==RaidClient100Definition.Sirocco&&
                raidStartHandoff?.Supports(RaidClient100Definition.SiroccoHard)==true;
            if(!hard&&(creation.Mode!=0||creation.Field3B5!=0||creation.Field3B8!=0))
            {if(RaidOf(peer) is null)return false;await RaidFailure(peer,opcode);return true;}
            if(!RaidEligible(peer)||RaidOf(peer) is not null||creation.Type!=RaidDefinition(peer)?.Type||creation.RecruitRoles is <1 or >7)
            {
                diagnostic(new{kind="raid-lobby-create-refused",actor=peer.Actor,ready=peer.Ready,current=Current(peer),peer.Town,peer.Area,peer.NativeChannelType,peer.RaidChannel,nativeRaid=peer.NativeRaidKey is not null,existing=RaidOf(peer) is not null});
                await RaidFailure(peer,opcode);return true;
            }
            uint key=0;
            for(int n=0;n<ushort.MaxValue;n++)
            {
                nextRaid=nextRaid==ushort.MaxValue?(ushort)1:(ushort)(nextRaid+1);
                uint candidate=peer.RaidChannel!.Key(nextRaid);
                if(!raidLobbies.ContainsKey(candidate)){key=candidate;break;}
            }
            if(key==0){await RaidFailure(peer,opcode);return true;}
            var definition=hard?RaidClient100Definition.SiroccoHard:RaidDefinition(peer)!;
            var lobby=new RaidLobby(key,peer,creation,definition);
            RememberRecruitingOwner(lobby,peer);
            if(definition.Prey){lobby.Squads[peer.Id]=1;lobby.PreyPositions[peer.Id]=11;}
            raidLobbies.Add(key,lobby);
            await RemoveRaidWaiting(peer);
            await PublishRaid(lobby);
            if(Current(peer)&&!peer.Closed)await peer.Reply!(opcode,RaidClient100LobbyPackets.CreateSuccess(key));
            diagnostic(new{kind="raid-lobby-created",actor=peer.Actor,key,type=creation.Type,reserved=!ordinaryRaidRecruitment,battleStarted=false});
            return true;
        }
        if(opcode==RaidClient100Wire.Leave&&RaidOf(peer) is {} leaving)
        {
            ushort target;
            try{target=RaidClient100Wire.ParseLeave(body);}catch(InvalidDataException){await RaidFailure(peer,opcode);return true;}
            var removed=leaving.Members.FirstOrDefault(p=>p.Actor==target);
            if(!RaidEligible(peer)||removed is null||target!=peer.Actor&&leaving.Leader!=peer){await RaidFailure(peer,opcode);return true;}
            await RemoveRaidMember(removed,sendLeave:true,kicked:removed!=peer);
            if(removed==peer)peer.PendingRaidPartyLeave=(peer.SelectionGeneration,Stopwatch.GetTimestamp());
            return true;
        }
        if(opcode==RaidClient100Wire.Start&&RaidOf(peer) is {} starting)
        {
            if(starting.Admission is {SiroccoHard.FirstClearSaved:true} hardLaunch)
            {
                if(body.Length!=0||starting.Leader!=peer||!CurrentRaidSeat(starting,hardLaunch.Receipt,peer)||
                   !await StartSiroccoHardSecond(starting,hardLaunch,peer))await RaidFailure(peer,opcode);
                return true;
            }
            if(starting.Admission is {Sirocco.Trials.PhaseCleared:true} sirocco)
            {
                if(body.Length!=0||starting.Leader!=peer||!CurrentRaidSeat(starting,sirocco.Receipt,peer)||
                   !await StartSiroccoSecondPhase(starting,sirocco,peer))await RaidFailure(peer,opcode);
                return true;
            }
            if(starting.Admission is {OzmaFirstPhase:{Result:not null}} launch)
            {
                if(body.Length!=0||starting.Leader!=peer||!CurrentRaidSeat(starting,launch.Receipt,peer)||
                   !await StartOzmaSecondPhase(starting,launch,peer))await RaidFailure(peer,opcode);
                return true;
            }
            if(body.Length==0&&raidStartHandoff?.Supports(starting.Definition)==true&&starting.Leader==peer&&
               starting.Admission is null&&starting.Definition.Type is 6 or 7&&
               starting.Members.All(member=>member.TradeInventory.Ready))
            {
                long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                var missing=starting.Members.Where(member=>CountEntryTickets(member,starting.Definition.EntryTicket,now)==0).ToArray();
                if(missing.Length>0)
                {
                    await PublishRaidEntryCosts(starting);
                    await peer.Reply!(opcode,RaidClient100Wire.MissingEntryCosts(missing.Select(member=>member.Actor).ToArray()));
                    diagnostic(new{kind="raid-start-refused",key=starting.Key,channel=starting.Definition.Channel,actor=peer.Actor,
                        reason="insufficient-tickets",actors=missing.Select(member=>member.Actor),utc=DateTimeOffset.UtcNow});
                    return true;
                }
            }
            if(body.Length==0&&TryPrepareRaidStart(peer,starting))return true;
            await RaidFailure(peer,opcode);return true;
        }
        if(opcode==RaidClient100Wire.Waiting)
        {
            byte type;
            try{type=RaidClient100Wire.ParseWaiting(body);}catch(InvalidDataException){await RaidFailure(peer,opcode);return true;}
            if(type!=RaidDefinition(peer)?.Type||!RaidEligible(peer)){await RaidFailure(peer,opcode);return true;}
            bool registered=RaidOf(peer) is null&&raidWaiting.TryAdd(peer.Id,peer);
            await peer.Reply!(opcode,[1]);
            await PublishRaidDirectory(peer,includeWaiting:!registered);
            if(registered)await PublishRaidWaitingChange(peer,type,true);
            diagnostic(new{kind="raid-directory-opened",actor=peer.Actor,type,registered,key=RaidOf(peer)?.Key});
            return true;
        }
        if(opcode==RaidClient100Wire.Manage&&RaidOf(peer) is {} managed)
        {
            RaidClient100Wire.Management request;
            try{request=RaidClient100Wire.ParseManagement(body);}catch(InvalidDataException){await RaidFailure(peer,opcode);return true;}
            var target=managed.Members.FirstOrDefault(p=>p.Actor==request.Actor&&RaidEligible(p));
            bool assign=request.Operation==0&&!managed.Definition.Prey&&request.Argument<=managed.Definition.Squads;
            bool transfer=request.Operation==1&&request.Argument==0;
            bool prey=request.Operation==2&&managed.Definition.ValidPreyPosition(request.Argument);
            bool activeAssign=assign&&managed.Admission is {Late:not null} active&&managed.BoardStatus.State==2&&target is not null&&
                CurrentRaidSeat(managed,active.Receipt,peer)&&CurrentRaidSeat(managed,active.Receipt,target);
            if(!RaidEligible(peer)||managed.Admission is not null&&!activeAssign||managed.Leader!=peer&&!(activeAssign&&target==peer)||target is null||!assign&&!transfer&&!prey||
                prey&&request.Argument!=0&&managed.PreyPositions.Any(p=>p.Key!=target.Id&&p.Value==request.Argument)||
                assign&&request.Argument!=0&&managed.Members.Count(p=>p!=target&&managed.Squads.GetValueOrDefault(p.Id)==request.Argument)>=4)
            {await RaidFailure(peer,opcode);return true;}
            if(activeAssign)
            {
                if(!await MoveRaidSquad(managed,managed.Admission!,target,(byte)request.Argument)){await RaidFailure(peer,opcode);return true;}
            }
            else if(assign)managed.Squads[target.Id]=(byte)request.Argument;
            else if(prey){managed.Squads[target.Id]=(byte)(request.Argument/10);managed.PreyPositions[target.Id]=(byte)request.Argument;}
            else
            {
                managed.Leader=target;
                foreach(var pair in raidInvites.Where(r=>r.Value.Lobby==managed).Select(r=>r.Key).ToArray())await RetireRaidInvite(pair);
            }
            await PublishRaid(managed);await peer.Reply!(opcode,[1]);
            diagnostic(new{kind="raid-lobby-managed",actor=peer.Actor,target=target.Actor,request.Operation,request.Argument,key=managed.Key});return true;
        }
        if(opcode==RaidClient100Wire.Modify&&RaidOf(peer) is {} modified)
        {
            RaidClient100Wire.Modification request;
            try{request=RaidClient100Wire.ParseModification(body);}catch(Exception e)when(e is InvalidDataException or DecoderFallbackException){await RaidFailure(peer,opcode);return true;}
            if(!RaidEligible(peer)||modified.PreyLaunch is not null||modified.Leader!=peer||request.Type!=modified.Creation.Type||request.RecruitRoles is <1 or >7)
            {await RaidFailure(peer,opcode);return true;}
            modified.Creation=modified.Creation with{Title=request.Title,RecruitRoles=request.RecruitRoles};
            await PublishRaid(modified);await peer.Reply!(opcode,[1]);return true;
        }
        if(opcode==RaidClient100Wire.Information&&peer.NativeRaidKey is null&&RaidIdentity(peer))
        {
            RaidClient100Wire.InformationRequest request;
            try{request=RaidClient100Wire.ParseInformation(body);}catch(InvalidDataException){await peer.Reply!(opcode,RaidClient100LobbyPackets.InformationFailure(0,0));return true;}
            byte[] bodyOut;
            if(RaidEligible(peer)&&raidLobbies.TryGetValue(request.Key,out var record)&&record.Members.Count>0&&record.Leader.RaidChannel==peer.RaidChannel)
            {
                await RefreshOzmaEngravings(record);
                var profiles=record.Members.Where(member=>!peer.InRaidDungeon&&member!=peer&&!PartyPeer(member,peer)&&
                    !peer.Known.ContainsKey(member.Id)&&Current(member)&&member.Profile is not null)
                    .Select(member=>((ushort)2,member.Profile!)).ToArray();
                if(profiles.Length>0)await Send(peer,profiles);
                bodyOut=RaidClient100LobbyPackets.Information(request.Mode,RaidRecord(record),record.Members.Select(p=>RaidMember(record,p)).ToArray());
            }
            else bodyOut=RaidClient100LobbyPackets.InformationFailure(request.Mode,request.Key);
            await peer.Reply!(opcode,bodyOut);
            if(bodyOut[0]==1&&RaidOf(peer) is {Admission.Late:not null} own&&own.Key==request.Key)
                await PublishLateRaidPositions(own,[peer],onlyReloaded:true);
            return true;
        }
        if(opcode==10&&body.Length>=3&&body[2]==10)
        {
            if(!PeerSelection.TryRead(body,out var selection)||!RaidEligible(peer))
            {await RaidFailure(peer,10,10);return true;}
            var other=peers.Values.FirstOrDefault(p=>p.Actor==selection.Target&&RaidEligible(p));
            var mine=RaidOf(peer);var theirs=other is null?null:RaidOf(other);var lobby=mine??theirs;
            if(other is null||other==peer||lobby is null||mine is not null&&theirs is not null||!RaidHasRoom(lobby,mine is null?peer:other)||
                mine is not null&&lobby.Leader!=peer||peer.RaidChannel!=other.RaidChannel||!RaidEligible(lobby.Leader))
            {await RaidFailure(peer,10,10);return true;}
            var responder=mine is null?lobby.Leader:other;
            await RemoveExpiredRaidInvites();
            var pair=(peer.Id,responder.Id);
            if(raidInvites.TryGetValue(pair,out var existing))
            {
                if(existing.ApplicationRow is not null||existing.Token!=selection.Value0||existing.Lobby!=lobby){await RaidFailure(peer,10,10);return true;}
                await peer.Reply!(10,[1]);return true;
            }
            raidInvites.Add(pair,new(peer,responder,lobby,lobby.Leader,selection.Value0,Stopwatch.GetTimestamp()));
            if(await SendRaidPeerNotice(responder,peer,selection.Value0,true))
            {
                await peer.Reply!(10,[1]);
                diagnostic(new{kind="raid-peer-request-delivered",source=peer.Actor,target=responder.Actor,selected=other.Actor,key=lobby.Key,
                    application=mine is null,peerReference=selection.Value0});
            }
            else{raidInvites.Remove(pair);await RaidFailure(peer,10,10);}
            return true;
        }
        if(opcode==11&&body.Length>=3&&body[2]==10)
        {
            if(body.Length<7){await RaidFailure(peer,11,10);return true;}
            ushort actor=U16(body,0);uint token=U32(body,3);
            await RemoveExpiredRaidInvites();
            bool declined=body.Length>=9&&U16(body,7)==0x85&&body.Length-9<=15&&body.AsSpan(9).IndexOfAnyExcept((byte)0)<0;
            bool accepted=body.Length-7<=15&&body.AsSpan(7).IndexOfAnyExcept((byte)0)<0;
            var source=peers.Values.FirstOrDefault(p=>p.Actor==actor&&RaidEligible(p));
            if(source is null||!RaidEligible(peer)||source.RaidChannel!=peer.RaidChannel||(!declined&&!accepted)||
                !raidInvites.TryGetValue((source.Id,peer.Id),out var invite)||
                Stopwatch.GetElapsedTime(invite.Created)>TimeSpan.FromSeconds(30)||
                !raidLobbies.TryGetValue(invite.Lobby.Key,out var current)||current!=invite.Lobby||current.Leader!=invite.Leader)
            {await RaidFailure(peer,11,10);return true;}
            bool application=invite.Leader==peer&&RaidOf(source) is null;
            bool leaderInvitation=invite.Leader==source&&RaidOf(peer) is null;
            // The CN100 direct popup sends zero on acceptance, including a leader's
            // invitation with reference 201. The pending session pair owns the decision.
            if(invite.ApplicationRow is not null)
            {
                if(!application||!accepted||token>1){await RaidFailure(peer,11,10);return true;}
                declined=token==1;
            }
            else if((!application&&!leaderInvitation)||token!=0&&invite.Token!=token)
            {await RaidFailure(peer,11,10);return true;}
            await RetireRaidInvite((source.Id,peer.Id));
            if(declined)
            {
                if(invite.ApplicationRow is not null)await peer.Reply!(11,ResponseAck(actor,10));
                else await Send(source,[(8,RaidPeerNotice(peer.Actor,invite.Token,false))]);
                return true;
            }
            var entrant=application?source:peer;
            if(!RaidHasRoom(current,entrant))
            {await RaidFailure(peer,11,10);return true;}
            current.Members.Add(entrant);
            RememberRecruitingOwner(current,entrant);
            await ClearRaidInvites(entrant);
            await RemoveRaidWaiting(entrant);
            await PublishRaid(current);
            if(current.Members.All(member=>member.TradeInventory.Ready))await PublishRaidEntryCosts(current);
            await SendRaidPeerNotice(source,peer,invite.Token,false);
            if(Current(peer))await peer.Reply!(11,ResponseAck(actor,10));
            diagnostic(new{kind="raid-lobby-joined",actor=entrant.Actor,key=current.Key,members=current.Members.Count,
                decisionBy=peer.Actor,requestedBy=source.Actor,viaApplicantList=invite.ApplicationRow is not null});
            return true;
        }
        // An ordinary group is installed by battle admission only. Do not
        // let the native single-player selector enter an unrelated instance.
        if(RaidOf(peer) is not null&&(opcode is 12 or 15 or 16||opcode==10&&body.Length>=3&&body[2]==0&&
           (!owners.TryGetValue(U16(body,0),out var id)||!peers.TryGetValue(id,out var invitee)||!CanReformRaidParty(peer,invitee,out _))))
        {await RaidFailure(peer,opcode,opcode==10?(byte)0:null);return true;}
        return false;
    }

    private async Task PublishRaidEntryCosts(RaidLobby lobby)
    {
        var members=lobby.Members.Where(member=>RaidEligible(member)).ToArray();
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var costs=members.Select(member=>(member.Actor,CountEntryTickets(member,lobby.Definition.EntryTicket,now))).ToArray();
        var notice=RaidClient100LobbyPackets.EntryCosts(costs);
        foreach(var member in members)await Send(member,[(RaidClient100LobbyPackets.EntryCostOpcode,notice)]);
    }

    private static short CountEntryTickets(MirrorPeer member,int item,long now)
    {
        if(!member.TradeInventory.Ready)return 0;
        long count=0;
        foreach(var row in member.TradeInventory.Rows)
        {
            var body=row.Value.AsSpan();
            if(row.Key<3||BinaryPrimitives.ReadInt32LittleEndian(body[2..])!=item)continue;
            // Native N13/N14 show this expiry and the sort lock. Final
            // admission still needs a transactional recheck of the item row.
            int expiry=BinaryPrimitives.ReadInt32LittleEndian(body[56..]);
            int quantity=BinaryPrimitives.ReadInt32LittleEndian(body[6..]);
            if(body[96]==0&&quantity>0&&(expiry is 0 or -1||expiry>now))count+=quantity;
        }
        return (short)Math.Min(count,short.MaxValue);
    }

    private async Task RaidFailure(MirrorPeer peer,ushort opcode,byte? mode=null)
    {if(peer.Reply is not null)await peer.Reply(opcode,mode is {} m?[0,19,0,m]:[0,19,0]);}
    private Task<bool> SendRaidPeerNotice(MirrorPeer target,MirrorPeer source,uint token,bool invite)
    {
        // The recruitment window resolves the actor separately from the town scene.
        // Publish its native public identity in the same batch as the notification.
        return Send(target,[(2,source.Profile!),((ushort)(invite?7:8),RaidPeerNotice(source.Actor,token,invite))]);
    }
    private static byte[] RaidPeerNotice(ushort actor,uint token,bool invite)
    {
        // 342fe10 mode10 reads u16/u8/u32, then three u16 outside PVP.
        var body=new byte[invite?13:7];BinaryPrimitives.WriteUInt16LittleEndian(body,actor);body[2]=10;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(3),token);return body;
    }
    private async Task ClearRaidInvites(MirrorPeer peer)
    {foreach(var key in raidInvites.Where(r=>r.Value.Source==peer||r.Value.Target==peer).Select(r=>r.Key).ToArray())await RetireRaidInvite(key);}
    private RaidClient100LobbyPackets.Member RaidMember(RaidLobby lobby,MirrorPeer p)
    {
        int count=checked((int)U32(p.Profile!,147));
        int job=151+count;
        byte squad=lobby.Squads.GetValueOrDefault(p.Id);
        var party=PartyOf(p);
        byte slot=party?.Raid?.Squad==squad?checked((byte)Array.IndexOf(party.Slots,p)):squad==0?(byte)0:checked((byte)lobby.Members.TakeWhile(member=>member!=p)
            .Count(member=>lobby.Squads.GetValueOrDefault(member.Id)==squad));
        int clears=lobby.StageClears.Count(row=>row.Key.Phase==lobby.BoardStatus.Phase&&row.Value.Contains(p.Actor));
        return new(p.Actor,Encoding.GetEncoding(936).GetString(p.Profile!,151,count),lobby.Squads.GetValueOrDefault(p.Id),
            lobby.PreyPositions.GetValueOrDefault(p.Id),(byte)Math.Min(clears,byte.MaxValue),lobby.OzmaGauges.GetValueOrDefault(p.Id),
            lobby.OzmaEngravings.GetValueOrDefault(p.Actor),p.Profile![job],p.Profile[job+1],slot,
            squad!=0&&(party?.Raid?.Squad==squad?party.Leader==p:slot==0));
    }
    private RaidClient100LobbyPackets.Record RaidRecord(RaidLobby lobby)
    {
        var flags=new byte[12];flags[8]=lobby.Creation.RecruitRoles;
        if(lobby.Definition.IsHardSirocco)flags[1]=lobby.Creation.Field3B5;
        return new(lobby.Key,lobby.Creation.Title,lobby.Creation.Type,lobby.BoardStatus.State,lobby.BoardStatus.Phase,
            0,flags,RaidMember(lobby,lobby.Leader));
    }
    private async Task RefreshOzmaEngravings(RaidLobby lobby)
    {
        if(lobby.Definition.Channel!=76||raidStartHandoff?.RaidRewardSettlement is not {} store)return;
        var seats=lobby.Members.Where(m=>m.SelectionSlot.HasValue&&m.Actor!=0)
            .Select(m=>(m.NativeRoutingKey,m.Actor,m.SelectionSlot!.Value)).ToArray();
        if(seats.Length==0||lobby.EngravingsReadAt!=0&&Stopwatch.GetElapsedTime(lobby.EngravingsReadAt)<TimeSpan.FromSeconds(3)&&
           seats.All(s=>lobby.OzmaEngravings.ContainsKey(s.Actor)))return;
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try
        {
            lobby.OzmaEngravings=await store.ReadOzmaEngravings(seats,deadline.Token);
            lobby.EngravingsReadAt=Stopwatch.GetTimestamp();
        }
        catch(Exception error)when(error is IOException or OperationCanceledException or System.Text.Json.JsonException)
        {diagnostic(new{kind="ozma-roster-engraving-read-deferred",lobby.Key,error=error.GetType().Name});}
    }

    private async Task PublishRaid(RaidLobby lobby)
    {
        await RefreshOzmaEngravings(lobby);
        var record=RaidRecord(lobby);
        var listing=RaidClient100LobbyPackets.Records([record]);
        var update=RaidClient100LobbyPackets.Updated(record);
        var roster=RaidClient100LobbyPackets.Members(lobby.Key,lobby.Members.Select(p=>RaidMember(lobby,p)).ToArray());
        foreach(var target in peers.Values.Where(p=>RaidEligible(p)&&p.RaidChannel==lobby.Leader.RaidChannel).ToArray())
        {
            var batch=new List<(ushort,byte[])>{(577,listing),(578,update)};
            if(lobby.Members.Contains(target))batch.Add((578,roster));
            await Send(target,batch);
        }
    }
    private byte[] RaidWaitingSnapshot(MirrorPeer peer,byte type)=>RaidClient100LobbyPackets.Waiting(
        raidWaiting.Values.Where(p=>p.RaidChannel==peer.RaidChannel&&RaidEligible(p))
            .OrderBy(p=>p.Actor).Select(p=>(p.Actor,type)).ToArray());

    private async Task PublishRaidWaitingChange(MirrorPeer peer,byte type,bool added)
    {
        var update=RaidClient100LobbyPackets.WaitingChanged(peer.Actor,type,added);
        var snapshot=RaidWaitingSnapshot(peer,type);
        var observers=peers.Values.Where(p=>added?RaidEligible(p)&&p.RaidChannel==peer.RaidChannel:
            RaidChannelObserver(p,peer)&&(ordinaryRaidRecruitment||ReservedRaidIdentity(p))).ToArray();
        foreach(var target in observers)
            await Send(target,[(580,update),(579,snapshot)]);
    }

    private async Task PublishRaidDirectory(MirrorPeer peer,bool includeWaiting=true)
    {
        if(!RaidEligible(peer))return;
        var records=raidLobbies.Values.Where(r=>r.Members.Count>0&&r.Leader.RaidChannel==peer.RaidChannel).Select(RaidRecord).ToArray();
        var packets=new List<(ushort,byte[])>{(577,RaidClient100LobbyPackets.Records(records))};
        if(RaidOf(peer) is {} own)
            packets.Add((578,RaidClient100LobbyPackets.Members(own.Key,own.Members.Select(member=>RaidMember(own,member)).ToArray())));
        if(includeWaiting)packets.Add((579,RaidWaitingSnapshot(peer,RaidDefinition(peer)!.Type)));
        await Send(peer,packets);
    }
    private async Task RemoveRaidMember(MirrorPeer peer,bool sendLeave=false,bool kicked=false,bool disconnected=false)
    {
        await ClearRaidInvites(peer);
        await RemoveRaidWaiting(peer);
        if(RaidOf(peer) is not {} lobby)return;
        if(disconnected)ReserveRaidSeat(lobby,peer);
        lobby.RecruitingOwners.Remove(peer.Id);
        RetirePreyLanding(lobby,peer);
        await LeaveLateRaidRoom(lobby,peer);
        if(PartyOf(peer)?.Raid is not null)await LeaveParty(peer,preserveRaidAssignment:true);
        await RestoreRaidCamp(peer,sendLeave);
        lobby.Members.Remove(peer);
        lobby.RaidRewardMovies.Remove(peer.Id);
        lobby.Auction?.Views.Remove(peer.Id);
        lobby.RaidSelections?.Remove(peer.Id);
        lobby.Squads.Remove(peer.Id);
        lobby.OzmaGauges.Remove(peer.Id);
        lobby.ShownRaidRooms.Remove(peer.Id);
        lobby.PreyPositions.Remove(peer.Id);
        if(lobby.Leader==peer)
        {
            foreach(var key in raidInvites.Where(r=>r.Value.Lobby==lobby).Select(r=>r.Key).ToArray())await RetireRaidInvite(key);
        }
        if(lobby.Members.Count==0)
        {
            if(lobby.Disconnected.Count==0)RetireEmptyRaid(lobby);
        }
        else{if(lobby.Leader==peer)lobby.Leader=lobby.Members[0];await PublishRaid(lobby);}
        var removed=RaidClient100LobbyPackets.Removed(lobby.Key);
        if(lobby.Members.Count==0)
        {foreach(var target in peers.Values.Where(p=>RaidChannelObserver(p,peer)).ToArray())await Send(target,[(578,removed)]);}
        else if(!peer.Closed)await Send(peer,[(578,removed)]);
        if(sendLeave&&!peer.Closed&&peer.Reply is not null)await peer.Reply(657,RaidClient100LobbyPackets.LeaveSuccess(kicked));
        diagnostic(new{kind="raid-lobby-left",actor=peer.Actor,key=lobby.Key,kicked,members=lobby.Members.Count});
    }
    private async Task RemoveRaidWaiting(MirrorPeer peer)
    {
        if(!raidWaiting.Remove(peer.Id))return;
        await PublishRaidWaitingChange(peer,RaidDefinition(peer)!.Type,false);
    }
}
