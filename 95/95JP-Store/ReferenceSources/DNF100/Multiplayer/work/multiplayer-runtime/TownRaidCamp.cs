using System.Buffers.Binary;
using Dnf100.Multiplayer.Raids;

namespace Dnf100.Multiplayer;

internal sealed record RaidCampReturn(Guid Battle,byte Area,ushort X,ushort Y,byte Direction,byte State);

internal sealed partial class TownMirror
{
    private bool CurrentRaidSeat(RaidLobby lobby,NativeRaidEntryReceipt receipt,MirrorPeer peer,bool allowAssetHandoff=false)=>
        RaidEligible(peer,allowAssetHandoff)&&lobby.RaidSelections?.TryGetValue(peer.Id,out ulong selection)==true&&
        selection==peer.SelectionGeneration&&receipt.Roster.Any(row=>row.Actor==peer.Actor&&
            row.Mid==peer.NativeRoutingKey&&row.Slot==peer.SelectionSlot);

    private static void StoreRaidCamp(MirrorPeer peer,Guid battle)
    {
        if(peer.RaidCamp?.Battle!=battle)
            Volatile.Write(ref peer.RaidCamp,new(battle,peer.Area,peer.X,peer.Y,peer.Direction,peer.State));
    }

    private async Task PublishRaidGauges(RaidLobby lobby,MirrorPeer viewer)
    {
        var rows=RaidGauges(lobby);
        if(rows.Length!=0)await Send(viewer,[(LateRaidBoard100.OzmaSanityOpcode,LateRaidBoard100.OzmaSanity(rows))]);
    }

    private (ushort Actor,OzmaGauge100 Gauge)[] RaidGauges(RaidLobby lobby)=>lobby.Members
        .Where(m=>Current(m)&&lobby.OzmaGauges.ContainsKey(m.Id)).Select(m=>(m.Actor,lobby.OzmaGauges[m.Id])).ToArray();

    private async Task<bool> WaitingRoomCommand(MirrorPeer peer,ushort opcode,byte[] body)
    {
        if(opcode is not (35 or 36)||raidStartHandoff?.WaitingRoom is not {} room||
           RaidOf(peer) is not {Admission:null} lobby||!RaidEligible(peer))return false;
        var anchor=peer.RaidCamp;
        if(opcode==35)
        {
            if(anchor?.Battle!=lobby.Battle)return false;
            if(body.Length==8&&body[7]==0&&body[4] is >=1 and <=9&&room.Contains(U16(body,0),U16(body,2)))
                await MoveInRaidCamp(lobby,peer,body);
            return true;
        }
        bool valid=body.Length is 21 or 24&&U32(body,0)==peer.Town&&U32(body,10)==peer.Town&&
            body[15]==0&&body.AsSpan(20).IndexOfAnyExcept((byte)0)<0;
        if(anchor?.Battle==lobby.Battle)
        {
            if(valid&&body[14]==peer.Area&&body[4]==anchor.Area)
            {await peer.Reply!(36,[1]);await RestoreRaidCamp(peer,true);return true;}
            if(valid&&body[14]==anchor.Area&&body[4]==peer.Area)
            {
                await peer.Reply!(36,[1]);return true;
            }
            await RejectRaidTravel(peer,body);return true;
        }
        if(!valid||body[14]!=peer.Area||peer.Area!=raidStartHandoff.Camp.To||body[4]!=room.Room.Area||anchor is not null)return false;
        uint npc=U32(body,16);
        if(npc!=0&&!room.HasNpc((int)npc))return false;
        StoreRaidCamp(peer,lobby.Battle);
        peer.Ready=false;await Reconcile();
        peer.Area=checked((byte)room.Room.Area);peer.X=room.X;peer.Y=room.Y;peer.Direction=5;peer.State=0;
        await peer.Reply!(36,[1]);
        peer.Ready=await Send(peer,[(23,Placement(peer)),(24,RaidTownRoster(peer))]);
        await Reconcile(peer);await PublishRaidEntryCosts(lobby);
        diagnostic(new{kind="raid-waiting-entered",key=lobby.Key,actor=peer.Actor,town=peer.Town,area=peer.Area,npc,ticketsDebited=false});
        return true;
    }

    private async Task RestoreRaidCamp(MirrorPeer peer,bool publish)
    {
        if(peer.RaidCamp is not {} previous)return;
        peer.Area=previous.Area;
        peer.X=previous.X;
        peer.Y=previous.Y;
        peer.Direction=previous.Direction;
        peer.State=previous.State;
        peer.PreyWing=null;
        Volatile.Write(ref peer.RaidCamp,null);
        if(publish&&!peer.Closed)
        {
            await Send(peer,[(23,Placement(peer)),(24,RaidTownRoster(peer))]);
            await Reconcile(peer);
        }
    }

    private static byte[] RaidTownRoster(MirrorPeer peer)
    {
        var body=new byte[16];
        BinaryPrimitives.WriteUInt32LittleEndian(body,peer.Town);
        body[4]=peer.Area;
        body[5]=1;
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(7),peer.Actor);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(9),peer.X);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(11),peer.Y);
        body[13]=peer.Direction;
        body[14]=peer.State;
        return body;
    }

    private void BeginLateRaidCamp(RaidLobby lobby,NativeRaidLaunch launch,NativeLateRaidPreparation phase,DateTimeOffset admitted)
    {
        var stop=new CancellationTokenSource();
        lobby.LateCampStop=stop;
        _=Run();

        async Task Run()
        {
            try
            {
                var ready=admitted.AddSeconds(phase.StartDelay);
                var delay=ready-DateTimeOffset.UtcNow;
                if(delay>TimeSpan.Zero)await Task.Delay(delay,stop.Token);
                await gate.WaitAsync(stop.Token);
                try
                {
                    if(raidLobbies.GetValueOrDefault(lobby.Key)!=lobby||lobby.Admission!=launch)return;
                    var members=lobby.Members.Where(member=>CurrentRaidSeat(lobby,launch.Receipt,member)).ToArray();
                    int remaining=(int)Math.Ceiling((admitted.AddSeconds(phase.PhaseSeconds)-DateTimeOffset.UtcNow).TotalSeconds);
                    if(remaining<=0||members.Length==0&&lobby.Disconnected.Count==0)return;
                    lobby.BoardStatus=(2,0);
                    foreach(var member in members)member.Ready=false;
                    await Reconcile();
                    var board=new List<(ushort Opcode,byte[] Body)>{(LateRaidBoard100.StateOpcode,LateRaidBoard100.FirstPhase()),
                        (570,FiendwarClient100Packets.Symbols(phase.InitialSymbols))};
                    if(launch.SiroccoHard is {} hard)_=hard.Battle.Initialize(admitted);
                    if(launch.SiroccoGates is {} sirocco)board.Add((570,FiendwarClient100Packets.Symbols(sirocco.Ranks)));
                    foreach(var (dungeon,state,_) in phase.InitialStates)
                        board.Add((LateRaidBoard100.DungeonOpcode,LateRaidBoard100.Dungeon(dungeon,state)));
                    board.Add((LateRaidBoard100.RemainingOpcode,FiendwarClient100Packets.Remaining((uint)remaining)));
                    lobby.RestoredBoard.Observe(board);
                    var admittedActors=new List<ushort>();
                    foreach(var member in members.Where(Current))
                    {
                        StoreRaidCamp(member,launch.Receipt.Battle.Id);
                        member.Area=checked((byte)phase.Camp.Area);
                        member.X=phase.Scene.X;
                        member.Y=phase.Scene.Y;
                        member.Direction=5;
                        member.State=0;
                        var frames=new List<(ushort Opcode,byte[] Body)>(board);
                        if(launch.OzmaFirstPhase is {} ozma)
                        {
                            var gauge=new OzmaGauge100(ozma.SanityStart);
                            lobby.OzmaGauges[member.Id]=gauge;
                            frames.Add((LateRaidBoard100.OzmaSanityOpcode,LateRaidBoard100.OzmaSanity((member.Actor,gauge))));
                        }
                        frames.Add((23,Placement(member)));
                        frames.Add((24,RaidTownRoster(member)));
                        member.Ready=await Send(member,frames);
                        if(member.Ready)admittedActors.Add(member.Actor);
                    }
                    await Reconcile(reloaded:members.Select(member=>member.Id).ToHashSet());
                    foreach(var squad in members.Where(member=>member.Ready).GroupBy(member=>lobby.Squads[member.Id]))
                        await SyncRaidParty(lobby,new(launch.Receipt.Battle.Id,checked((byte)phase.Camp.Area),squad.Key),squad.ToArray());
                    if(launch.OzmaFirstPhase is not null)
                        foreach(var viewer in members.Where(member=>member.Ready&&Current(member)))await PublishRaidGauges(lobby,viewer);
                    diagnostic(new{kind="late-raid-camp-entered",lobby.Key,channel=lobby.Definition.Channel,
                        battle=launch.Receipt.Battle.Id,town=phase.Camp.Town,area=phase.Camp.Area,
                        actors=admittedActors,initialBoardRows=phase.InitialStates.Length});
                }
                finally{gate.Release();}
            }
            catch(OperationCanceledException)when(stop.IsCancellationRequested){}
            catch(Exception error){diagnostic(new{kind="late-raid-camp-failed",lobby.Key,error=error.GetType().Name});}
            finally
            {
                await gate.WaitAsync();
                try{lobby.LateCampStop=null;stop.Dispose();}
                finally{gate.Release();}
            }
        }
    }

    private async Task<bool> LateRaidCampCommand(MirrorPeer peer,ushort opcode,byte[] body)
    {
        if(RaidOf(peer) is not {Admission:{Late:{} phase} launch} lobby)return false;
        if(opcode==13&&PartyOf(peer) is null&&CurrentRaidSeat(lobby,launch.Receipt,peer)&&
           peer.RaidCamp?.Battle==launch.Receipt.Battle.Id)
        {
            if(body.Length>16||body.AsSpan().IndexOfAnyExcept((byte)0)>=0){await RaidFailure(peer,13);return true;}
            if(!await MoveRaidSquad(lobby,launch,peer,0)){await RaidFailure(peer,13);return true;}
            await peer.Reply!(13,[1]);
            await PublishRaid(lobby);
            return true;
        }
        if(opcode==RaidRewardCards100Wire.MovieReport&&raidStartHandoff?.RaidRewardSettlement is not null)
        {
            await CompleteRaidRewardMovie(lobby,launch,peer,body);
            return true;
        }
        if(await LateRaidDungeonCommand(lobby,launch,phase,peer,opcode,body))return true;
        if(opcode is not (35 or 36))return false;

        if(opcode==36)
        {
            await RejectRaidTravel(peer,body);
            return true;
        }

        if(peer.RaidCamp?.Battle!=launch.Receipt.Battle.Id)return false;
        if(body.Length!=8||body[7]!=0||body[4] is <1 or >9||peer.InRaidDungeon||!CurrentRaidSeat(lobby,launch.Receipt,peer))return true;
        ushort x=U16(body,0),y=U16(body,2);
        if(!phase.Scene.Contains(x,y))return true;
        await MoveInRaidCamp(lobby,peer,body);
        return true;
    }

    private async Task MoveInRaidCamp(RaidLobby lobby,MirrorPeer peer,byte[] body)
    {
        peer.X=U16(body,0);peer.Y=U16(body,2);
        var notice=new byte[9];
        BinaryPrimitives.WriteUInt16LittleEndian(notice,peer.Actor);
        body.AsSpan(0,7).CopyTo(notice.AsSpan(2));
        foreach(var target in lobby.Members.Where(member=>member!=peer&&Same(member,peer)&&member.Known.ContainsKey(peer.Id)).ToArray())
            await Send(target,[(22,notice)]);
    }

    private static Task RejectRaidTravel(MirrorPeer peer,byte[] body)
    {
        var rejection=new byte[8];
        rejection[1]=21;
        if(body.Length>=5)body.AsSpan(0,5).CopyTo(rejection.AsSpan(3));
        return peer.Reply!(36,rejection);
    }
}
