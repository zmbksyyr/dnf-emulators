using System.Buffers.Binary;
using Dnf100.Multiplayer.Raids;

namespace Dnf100.Multiplayer;

internal sealed partial class TownMirror
{
    private sealed record RaidDisconnectedSeat(DateTimeOffset Expires,byte Squad,OzmaGauge100 Gauge,int PaidPhase,DateTimeOffset? PaidMovieShownAt);

    // Keep the latest authored values. Participation and sanity must be
    // reconstructed from the living members, never replayed from a dead socket.
    private sealed class RaidBoardSnapshot
    {
        private readonly Dictionary<uint,uint> symbols=[];
        private readonly Dictionary<int,byte[]> dungeons=[];
        private readonly Dictionary<(byte Kind,uint Owner),byte[]> timers=[];
        private DateTimeOffset? remainingUntil;
        internal bool ContainsDungeon(int node)=>dungeons.ContainsKey(node);

        internal void Observe(IReadOnlyList<(ushort Opcode,byte[] Body)> frames)
        {
            foreach(var (op,body) in frames)
            {
                switch(op)
                {
                    case 570:
                        for(int at=1;at+8<=body.Length;at+=8)symbols[U32(body,at)]=U32(body,at+4);
                        break;
                    case LateRaidBoard100.DungeonOpcode:
                        dungeons[(int)U32(body,0)]=body;
                        break;
                    case LateRaidBoard100.TimerOpcode:
                        var key=(body[0],U32(body,1));
                        if(U32(body,9)==0)timers.Remove(key);
                        else timers[key]=body;
                        break;
                    case LateRaidBoard100.RemainingOpcode:
                        remainingUntil=DateTimeOffset.UtcNow.AddSeconds(U32(body,1));
                        break;
                    case LateRaidBoard100.StateOpcode when body[0]==2:
                        timers.Clear();
                        break;
                }
            }
        }

        internal List<(ushort Opcode,byte[] Body)> Frames((byte State,byte Phase) status,DateTimeOffset now)
        {
            var frames=new List<(ushort,byte[])>{(LateRaidBoard100.StateOpcode,LateRaidBoard100.State(status.State,status.Phase))};
            foreach(var chunk in symbols.Select(pair=>(pair.Key,pair.Value)).Chunk(byte.MaxValue))
                frames.Add((570,FiendwarClient100Packets.Symbols(chunk)));
            frames.AddRange(dungeons.Values.Select(body=>(LateRaidBoard100.DungeonOpcode,body)));
            frames.AddRange(timers.Values.Where(body=>U32(body,5)>now.ToUnixTimeSeconds()).Select(body=>(LateRaidBoard100.TimerOpcode,body)));
            if(remainingUntil is {} end)frames.Add((LateRaidBoard100.RemainingOpcode,
                FiendwarClient100Packets.Remaining((uint)Math.Max(0,Math.Ceiling((end-now).TotalSeconds)))));
            return frames;
        }
    }

    private void RetireEmptyRaid(RaidLobby lobby)
    {
        if(lobby.Members.Count!=0||lobby.Disconnected.Count!=0||raidLobbies.GetValueOrDefault(lobby.Key)!=lobby)return;
        raidLobbies.Remove(lobby.Key);
        lobby.PreyFlightStop?.Cancel();
        lobby.LateCampStop?.Cancel();
        lobby.LatePhaseBreakStop?.Cancel();
        lobby.SiroccoGateStop?.Cancel();
        lobby.LateRaidBoardStop?.Cancel();
    }

    private void RememberRecruitingOwner(RaidLobby lobby,MirrorPeer peer)
    {
        if(lobby.Definition.Channel is not (67 or 76)||raidStartHandoff is not {} service)return;
        NativeTradeSelection owner;
        try{owner=service.Owners.SelectedOwner(peer);}catch(InvalidDataException){return;}
        lobby.RecruitingOwners[peer.Id]=owner;
        foreach(var former in raidLobbies.Values.Where(r=>r.Admission is null&&r.Disconnected.ContainsKey(owner)).ToArray())
        {
            former.Disconnected.Remove(owner);
            RetireEmptyRaid(former);
        }
    }

    private void ReserveRaidSeat(RaidLobby lobby,MirrorPeer peer)
    {
        if(lobby.Definition.Channel is not (67 or 76))return;
        var launch=lobby.Admission;
        int seconds=launch?.OzmaFirstPhase?.RejoinSeconds??raidStartHandoff?.RejoinSeconds??0;
        if(seconds<=0)return;
        NativeTradeSelection owner;
        if(launch is null)
        {
            if(!lobby.RecruitingOwners.TryGetValue(peer.Id,out owner)||owner.Mid!=peer.NativeRoutingKey||
               owner.Slot!=peer.SelectionSlot||owner.Actor!=peer.Actor)return;
        }
        else
        {
            if(lobby.RaidSelections?.GetValueOrDefault(peer.Id)!=peer.SelectionGeneration||
               launch.Receipt.Roster.SingleOrDefault(row=>row.Mid==peer.NativeRoutingKey&&row.Actor==peer.Actor&&row.Slot==peer.SelectionSlot)
                   is not {Valid:true} paidOwner)return;
            owner=paidOwner;
        }
        var movie=lobby.RaidRewardMovies.GetValueOrDefault(peer.Id);
        int paid=movie is null?0:movie.Settled?movie.Phase:movie.Phase-1;
        var gauge=launch?.OzmaFirstPhase is {} phase?lobby.OzmaGauges.GetValueOrDefault(peer.Id,new OzmaGauge100(phase.SanityStart)):default;
        var seat=new RaidDisconnectedSeat(DateTimeOffset.UtcNow.AddSeconds(seconds),lobby.Squads.GetValueOrDefault(peer.Id),
            gauge,paid,movie?.Settled==true?movie.ShownAt:null);
        lobby.Disconnected[owner]=seat;
        diagnostic(new{kind=lobby.Definition.Channel==76?"ozma-rejoin-reserved":"sirocco-rejoin-reserved",lobby.Key,peer.Actor,seat.Expires,seat.Squad,paid});
        _=Expire();
        async Task Expire()
        {
            await WaitUntil(seat.Expires);
            await gate.WaitAsync();
            try
            {
                if(lobby.Disconnected.GetValueOrDefault(owner)!=seat)return;
                lobby.Disconnected.Remove(owner);
                RetireEmptyRaid(lobby);
            }
            finally{gate.Release();}
        }
    }

    private RaidLobby? FindRaidSeat(MirrorPeer peer,out NativeTradeSelection owner)
    {
        owner=default;
        if(!RaidEligible(peer)||peer.RaidChannel?.Channel is not (67 or 76)||peer.Profile is null||!peer.TradeInventory.Ready||
           raidStartHandoff is not {} service)return null;
        try{owner=service.Owners.SelectedOwner(peer);}catch(InvalidDataException){return null;}
        var selected=owner;
        return raidLobbies.Values.FirstOrDefault(lobby=>lobby.Definition.Channel==peer.RaidChannel.Channel&&
            lobby.Disconnected.TryGetValue(selected,out var seat)&&seat.Expires>DateTimeOffset.UtcNow);
    }

    private async Task ObserveRaidRejoin(MirrorPeer peer)
    {
        if(RaidOf(peer) is not null||FindRaidSeat(peer,out var owner) is not {} lobby)return;
        if(peer.RaidRejoinRequest==lobby.Key&&peer.Area==raidStartHandoff!.Camp.To)
        {
            await InstallRaidRejoin(lobby,peer,owner);
            return;
        }
        if(peer.RaidRejoinOffer==lobby.Key)return;
        if(await Send(peer,RaidClient100Wire.RejoinNotice(lobby.Key,lobby.Definition.Type,peer.RaidChannel!)))
        {
            peer.RaidRejoinOffer=lobby.Key;
            diagnostic(new{kind=lobby.Definition.Channel==76?"ozma-rejoin-offered":"sirocco-rejoin-offered",lobby.Key,peer.Actor});
        }
    }

    private async Task<bool> HandleRaidRejoin(MirrorPeer peer,byte[] body)
    {
        uint key=body.Length is >=4 and <=19&&body.AsSpan(4).IndexOfAnyExcept((byte)0)<0?U32(body,0):0;
        if(RaidOf(peer) is {} existing&&key==existing.Key)
        {await peer.Reply!(RaidClient100Wire.Rejoin,[1]);return true;}
        if(FindRaidSeat(peer,out var owner) is not {} lobby||key!=lobby.Key||peer.RaidRejoinOffer!=key||
           raidStartHandoff is not {} service||peer.NativeCommand is not {} command)
        {await RaidFailure(peer,RaidClient100Wire.Rejoin);return true;}
        if(lobby.Admission is null||peer.Area==service.Camp.To)
        {await InstallRaidRejoin(lobby,peer,owner);return true;}
        if(peer.Area!=service.Camp.From){await RaidFailure(peer,RaidClient100Wire.Rejoin);return true;}
        if(peer.RaidRejoinRequest!=key)
        {
            peer.RaidRejoinRequest=key;
            await command(36,NativeAssetHandoff.TownTravel(peer.Town,peer.Area,peer.Town,service.Camp.To,service.Camp.X,service.Camp.Y,5,0));
        }
        return true;
    }

    private async Task InstallRaidRejoin(RaidLobby lobby,MirrorPeer peer,NativeTradeSelection owner)
    {
        var launch=lobby.Admission;
        if(!lobby.Disconnected.TryGetValue(owner,out var seat)||seat.Expires<=DateTimeOffset.UtcNow||
           (launch is not null&&(launch.Late is null||lobby.RaidSelections is null||!launch.Receipt.Roster.Contains(owner)))||
           RaidOf(peer) is not null||lobby.Members.Count>=lobby.Definition.Capacity)
        {await RaidFailure(peer,RaidClient100Wire.Rejoin);return;}
        lobby.Disconnected.Remove(owner);
        if(lobby.Members.Count==0)lobby.Leader=peer;
        lobby.Members.Add(peer);
        byte squad=seat.Squad;
        if(squad!=0&&lobby.Members.Count(m=>lobby.Squads.GetValueOrDefault(m.Id)==squad)>=4)squad=0;
        lobby.Squads[peer.Id]=squad;
        if(launch is null)lobby.RecruitingOwners[peer.Id]=owner;
        else lobby.RaidSelections![peer.Id]=peer.SelectionGeneration;
        if(launch?.OzmaFirstPhase is not null)lobby.OzmaGauges[peer.Id]=seat.Gauge;
        peer.RaidRejoinOffer=peer.RaidRejoinRequest=null;
        await peer.Reply!(RaidClient100Wire.Rejoin,[1]);
        await PublishRaid(lobby);
        if(launch?.Late is not {} phase)return;
        if(lobby.BoardStatus.State!=0)
        {
            StoreRaidCamp(peer,launch.Receipt.Battle.Id);
            peer.Area=(byte)phase.Camp.Area;peer.X=phase.Scene.X;peer.Y=phase.Scene.Y;peer.Direction=5;peer.State=0;
            var frames=lobby.RestoredBoard.Frames(lobby.BoardStatus,DateTimeOffset.UtcNow);
            frames.Add((23,Placement(peer)));frames.Add((24,RaidTownRoster(peer)));
            peer.Ready=await Send(peer,frames);
            if(!peer.Ready)return;
            await Reconcile(peer);
            if(squad!=0)
            {
                // A loaded combat room keeps its own actor roster until it returns to camp.
                if(lobby.LateRooms.ContainsKey(squad))lobby.PendingRejoinedSquads.Add(squad);
                else await RestoreRejoinedSquad(lobby,launch,squad);
            }
            await PublishRaidGauges(lobby,peer);
            await PublishLateRaidPositions(lobby,[peer],onlyReloaded:true);
        }
        if(seat.PaidPhase>0)
        {
            var paid=new RaidRewardMovie(seat.PaidPhase,seat.PaidMovieShownAt);paid.Completed.TrySetResult();
            lobby.RaidRewardMovies[peer.Id]=paid;
        }
        if(seat.PaidPhase<2&&(launch.OzmaFirstPhase?.FinalResult is not null||launch.SiroccoSecond?.Final.Finished==true||
            launch.SiroccoHard is {SecondStarted:not null,Battle.Cleared:true}))await ShowRaidRewardMovies(lobby,launch,2,[peer]);
        else if(seat.PaidPhase==0&&(launch is {OzmaFirstPhase:{Result:not null,SecondStarted:null}} or
            {Sirocco.Trials.PhaseCleared:true,SiroccoSecond.StartedAt:null} or {SiroccoHard:{FirstClearSaved:true,SecondStarted:null}}))
            await ShowRaidRewardMovies(lobby,launch,1,[peer]);
        else if(lobby.Auction is {} auction)await SyncOzmaAuction(lobby,auction,peer);
        diagnostic(new{kind=lobby.Definition.Channel==76?"ozma-rejoin-installed":"sirocco-rejoin-installed",lobby.Key,peer.Actor,squad,phase=lobby.BoardStatus.Phase,battle=launch.Receipt.Battle.Id});
    }

    private async Task RestoreRejoinedSquad(RaidLobby lobby,NativeRaidLaunch launch,byte squad,MirrorPeer? departing=null)
    {
        var members=lobby.Members.Where(m=>m!=departing&&lobby.Squads.GetValueOrDefault(m.Id)==squad&&
            CurrentRaidSeat(lobby,launch.Receipt,m)&&m.RaidCamp?.Battle==launch.Receipt.Battle.Id&&!m.InRaidDungeon).ToArray();
        if(members.Length>0)await SyncRaidParty(lobby,new(launch.Receipt.Battle.Id,members[0].Area,squad),members);
    }
}
