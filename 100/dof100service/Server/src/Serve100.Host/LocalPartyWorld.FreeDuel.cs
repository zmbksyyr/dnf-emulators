using System.Buffers.Binary;
using Microsoft.Extensions.Logging;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed partial class LocalPartyWorld
{
    // 房间和玩家关系只在 _gate 内变更。房号与普通队伍编号分开使用中继端口。
    private enum DuelPhase { Waiting,Fighting,Reports,Results }
    private sealed class DuelSeat(byte slot)
    {
        public readonly byte Slot=slot;
        public Peer? Player;
        public byte Team=slot<4?(byte)255:(byte)254;
        public bool Fighter=>Team<=2;
        public bool Ready,Alive,Reported;
        public uint Kills;
        public FreeDuelSeat Wire()=>new(Slot,Team,Player?.Actor??ushort.MaxValue,Ready,Kills);
    }
    private sealed class DuelRoom(ushort id,FreeDuelCreate request)
    {
        public readonly ushort Id=id;
        public int RelayId=>0x10000+Id;
        public readonly FreeDuelCreate Request=request;
        public readonly DuelSeat[] Seats=Enumerable.Range(0,8).Select(i=>new DuelSeat((byte)i)).ToArray();
        public IEnumerable<DuelSeat> Members=>Seats.Where(s=>s.Player!=null);
        public IEnumerable<DuelSeat> Fighters=>Members.Where(s=>s.Fighter);
        public IEnumerable<Peer> Players=>Members.Select(s=>s.Player!);
        public byte Owner,Mode=2,Winner=255;
        public (byte Slot,byte Team,LocalAccountSnapshot Account)[] Starters=[];
        public ushort Map=request.Map==ushort.MaxValue?(ushort)0:request.Map;
        public DuelPhase Phase;
        public long Deadline;
        public FreeDuelRoom Wire()=>new(Id,Request.Preset,Request.Title,Map,Request.Password.Length>0,
            Phase==DuelPhase.Waiting?(byte)1:(byte)2,Owner,Mode,Seats.Select(s=>s.Wire()).ToArray());
    }
    private readonly Dictionary<ushort,DuelRoom> _duelRooms=[];
    public ILocalDuelRecordStore? DuelRecords {get;init;}
    private Task _duelWrites=Task.CompletedTask;
    public Task FlushDuelRecordsAsync(CancellationToken token)=>Volatile.Read(ref _duelWrites).WaitAsync(token);
    private ushort _nextDuelRoom=1000;
    private static bool DuelChannel(int id)=>id is LocalChannelCatalog.FreeDuelId or LocalChannelCatalog.RankedDuelId;
    private static bool DuelViewer(Peer peer)=>peer.ChannelId==LocalChannelCatalog.FreeDuelId
        &&Online(peer)&&LocalDuelLobby.InLobby(peer.Session);
    private IEnumerable<Peer> DuelViewers()=>_peers.Values.Where(DuelViewer);
    private static bool ValidMap(ushort map)=>map<=7||map==ushort.MaxValue;

    private async ValueTask DuelNotice(IEnumerable<Peer> peers,ushort op,byte[] body,CancellationToken token)
    {
        var frames=new (byte Class,ushort Opcode,byte[] Body)[]{(0,op,body)};
        await Task.WhenAll(peers.Select(p=>SendFramesAsync(p,0,frames,token).AsTask()));
    }
    private ValueTask PublishDuel(ushort op,byte[] body,CancellationToken token)=>DuelNotice(DuelViewers(),op,body,token);
    private async ValueTask SendDuelSkills(Peer peer,ushort sequence,CancellationToken token)
    {
        if(peer.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is {Gameplay.DuelSkills:not null} actor&&actor.Id==peer.Actor)
            await SendFramesAsync(peer,sequence,[(0,19,LocalSkillsModule.SkillsBody(LocalSkillBuilds.Display(actor,true)))],token);
    }
    private async ValueTask DuelList(Peer peer,CancellationToken token,ushort sequence=0)
    {
        var rooms=DuelViewer(peer)?_duelRooms.Values.Select(r=>r.Wire()).ToArray():[];
        await SendFramesAsync(peer,sequence,[(0,41,LocalFreeDuelPackets.Rooms(rooms))],token);
    }

    // 自由频道和无双频道共用在线状态，不构造普通队伍。练习房出入时更新可见范围。
    internal async ValueTask DuelSceneAsync(GameSession session,bool returning,CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            if(!_peers.TryGetValue(session.Id,out var peer)||!DuelChannel(peer.ChannelId)||!Online(peer))return;
            if(!returning)RetireDuelInvitations(peer);
            peer.Located=returning;
            await ReconcileAroundAsync(peer,token);
            if(returning)await DuelList(peer,token);
        }
        finally{_gate.Release();}
    }

    // C1715 驱动阶段超时，连接退出由 RemoveFromSceneCoreAsync 同步回收。
    internal async ValueTask<bool> InDuelRoomAsync(GameSession session,CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            if(!_peers.TryGetValue(session.Id,out var peer)||peer.Duel is not {} room)return false;
            if(room.Phase!=DuelPhase.Waiting&&Environment.TickCount64>=room.Deadline)
                await NextDuelPhase(room,token);
            return true;
        }
        finally{_gate.Release();}
    }

    internal async ValueTask<bool> DuelAsync(GameSession session,ushort opcode,byte[] body,ushort sequence,CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            if(!_peers.TryGetValue(session.Id,out var peer)||!DuelViewer(peer))return false;
            var room=peer.Duel;
            if(opcode==52&&room==null)return false;
            async ValueTask<bool> Reject(ushort reason=19)
            {
                if(opcode is 50 or 51 or 53)await ReplyAsync(peer,opcode,sequence,new PacketWriter(3).U8(0).U16(reason).Bytes(),token);
                return true;
            }
            if(!LocalFreeDuelPackets.Valid(opcode,body))return await Reject();
            if(opcode==50)
            {
                var create=LocalFreeDuelPackets.Create(body);
                if(create.Kind!=0&&room==null)return false;
                if(room!=null||create.Kind!=0||create.Difficulty!=0||create.Title.Length>29||create.Title.Contains((byte)0)
                    ||!ValidMap(create.Map)||_duelRooms.Count>=128)return await Reject();
                do{_nextDuelRoom=_nextDuelRoom==1128?(ushort)1001:(ushort)(_nextDuelRoom+1);}
                while(_duelRooms.ContainsKey(_nextDuelRoom));
                room=new(_nextDuelRoom,create);
                room.Seats[0].Player=peer;room.Seats[0].Team=1;
                RetireDuelInvitations(peer);
                _duelRooms.Add(room.Id,room);peer.Duel=room;
                await SendDuelSkills(peer,sequence,token);
                await ReplyAsync(peer,50,sequence,LocalArcadePackets.Created(),token);
                await PublishDuel(41,LocalFreeDuelPackets.Rooms([room.Wire()]),token);
                await ShowDuelArea(peer,true,token);
                return true;
            }
            if(opcode==51)
            {
                var join=LocalFreeDuelPackets.Join(body);
                if(room!=null||!_duelRooms.TryGetValue(join.Id,out room)||room.Phase!=DuelPhase.Waiting
                    ||room.Seats.FirstOrDefault(s=>s.Team==255) is not {} empty)return await Reject();
                if(!join.Password.AsSpan().SequenceEqual(room.Request.Password))return await Reject(20);
                if(!await JoinDuelCore(peer,room,empty,null,sequence,token))return await Reject();
                return true;
            }
            if(room==null)return await Reject();
            var seat=room.Members.Single(s=>s.Player==peer);
            bool owner=room.Owner==seat.Slot;
            switch(opcode)
            {
                case 52 when body[0]==seat.Slot&&body[1]==254:
                    await LeaveDuel(peer,true,token);break;
                case 52 when room.Phase==DuelPhase.Waiting&&body[0]<4:
                    var target=room.Seats[body[0]];
                    bool allowed=room.Mode==2?body[1] is 1 or 2||!owner&&body[1]==3:body[1]==0||!owner&&body[1]==4;
                    if(target==seat&&allowed)
                    {
                        target.Team=body[1];
                        await ResetReady(room,token);
                    }
                    else if(owner&&target!=seat&&body[1] is 254 or 255)
                    {
                        if(target.Player!=null)
                        {
                            if(body[1]==254)await LeaveDuel(target.Player,true,token);
                            break;
                        }
                        target.Team=body[1];
                        if(!room.Seats.Any(s=>s.Team==255))RetireDuelInvitations(room);
                    }
                    else break;
                    await PublishDuel(43,LocalFreeDuelPackets.Seats(room.Wire(),target.Slot),token);
                    break;
                case 54 when owner&&room.Phase==DuelPhase.Waiting&&body[0] is 1 or 2&&room.Mode!=body[0]:
                    room.Mode=body[0];
                    byte team=1;
                    foreach(var s in room.Members)
                    {
                        if(!s.Fighter){s.Team=room.Mode==1?(byte)4:(byte)3;continue;}
                        s.Team=room.Mode==1?(byte)0:team;team=(byte)(3-team);
                    }
                    await ResetReady(room,token);
                    await PublishDuel(43,LocalFreeDuelPackets.Seats(room.Wire(),0,1,2,3,4,5,6,7),token);
                    await PublishDuel(42,LocalFreeDuelPackets.Changed(room.Wire()),token);
                    break;
                case 59 when owner&&room.Phase==DuelPhase.Waiting:
                    ushort map=BinaryPrimitives.ReadUInt16LittleEndian(body);
                    if(!ValidMap(map))break;
                    room.Map=map==ushort.MaxValue?(ushort)0:map;
                    await ResetReady(room,token);
                    await PublishDuel(42,LocalFreeDuelPackets.Changed(room.Wire()),token);
                    break;
                case 53 when room.Phase==DuelPhase.Waiting&&seat.Fighter&&body[0]<=1:
                    if(!owner)
                    {
                        seat.Ready=body[0]==1;
                        await DuelNotice(room.Players,44,[seat.Slot,body[0]],token);
                        break;
                    }
                    if(body[0]==0)break;
                    if(room.Fighters.Count()<2||room.Fighters.Any(s=>s!=seat&&!s.Ready)||room.Members.Any(s=>!DuelViewer(s.Player!))
                        ||room.Mode==2&&room.Members.Count(s=>s.Team==1)!=room.Members.Count(s=>s.Team==2))
                        return await Reject(14);
                    RetireDuelInvitations(room);
                    room.Phase=DuelPhase.Fighting;room.Deadline=Environment.TickCount64+300000;
                    room.Winner=255;seat.Ready=true;
                    room.Starters=room.Fighters.Select(s=>(s.Slot,s.Team,s.Player!.Session.Snapshot.Get<LocalAccountSnapshot>()!)).ToArray();
                    foreach(var s in room.Members){s.Alive=s.Fighter;s.Reported=false;s.Kills=0;}
                    await SendDuelRoutes(room,token);
                    await DuelNotice(room.Players,44,[seat.Slot,1],token);
                    await DuelNotice(room.Players,45,[room.Map==0?(byte)Random.Shared.Next(1,8):(byte)room.Map,room.Mode],token);
                    await PublishDuel(42,LocalFreeDuelPackets.Changed(room.Wire()),token);
                    break;
                case 55 when room.Phase==DuelPhase.Fighting&&seat.Alive&&BinaryPrimitives.ReadUInt16LittleEndian(body)==peer.Actor:
                    var opponents=room.Fighters.Where(s=>s!=seat&&(room.Mode==1||s.Team!=seat.Team));
                    DuelSeat? killer;
                    if(body.Length is 2 or 5)
                    {
                        // 短报告只确定阵亡者，只有唯一存活对手时才能归属击杀。
                        var alive=opponents.Where(s=>s.Alive).Take(2).ToArray();
                        killer=alive.Length==1?alive[0]:null;
                    }
                    else
                    {
                        ushort killerId=BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(2));
                        killer=opponents.FirstOrDefault(s=>s.Player!.Actor==killerId);
                        if(killer==null&&killerId!=ushort.MaxValue)break;
                    }
                    if(killer!=null)killer.Kills++;
                    seat.Alive=false;
                    await DuelNotice(room.Players,46,[seat.Slot,killer?.Slot??255],token);
                    await CheckDuelWinner(room,token);
                    break;
                case 56 when room.Phase==DuelPhase.Fighting&&seat.Fighter:
                    await NextDuelPhase(room,token);break;
                case 58 when room.Phase==DuelPhase.Reports:
                case 57 when room.Phase==DuelPhase.Results:
                    seat.Reported=true;
                    if(room.Fighters.All(s=>s.Reported))await NextDuelPhase(room,token);
                    break;
            }
            return true;
        }
        finally{_gate.Release();}
    }

    // C51 joins and accepted type-2 C11 invitations share seat selection and relay setup.
    // Only the initiating command receives an ACK. N43 binds the new local seat.
    private async ValueTask<bool> JoinDuelCore(Peer peer,DuelRoom room,DuelSeat empty,ushort? inviter,
        ushort sequence,CancellationToken token)
    {
        var members=room.Players.Append(peer).ToArray();
        if(_relay==null||members.Any(p=>p.RoutingKey is 0 or LocalEntryPackets.DefaultRoutingKey)
            ||members.Select(p=>p.RoutingKey).Distinct().Count()!=members.Length)return false;
        try{_relay.Sync(room.RelayId,members.Select(p=>new LocalRelayMember(p.Id,p.Actor,p.RemoteAddress)).ToArray());}
        catch(IOException ex)
        {
            _log.LogWarning(ex,"DuelRelayUnavailable Room={Room}",room.Id);
            return false;
        }
        empty.Team=room.Mode==1?(byte)0:room.Members.Count(s=>s.Team==1)>room.Members.Count(s=>s.Team==2)?(byte)2:(byte)1;
        RetireDuelInvitations(peer);
        empty.Player=peer;peer.Duel=room;
        await SendDuelSkills(peer,sequence,token);
        if(!room.Seats.Any(s=>s.Team==255))RetireDuelInvitations(room);
        foreach(var other in members.Where(p=>p!=peer))
        {
            await SendFramesAsync(peer,0,Projection(other,false),token);
            await SendFramesAsync(other,0,Projection(peer,false),token);
        }
        await SendDuelRoutes(room,token);
        if(inviter is {} actor)
            await ReplyAsync(peer,11,sequence,LocalPartyWorldPackets.DuelInvitationAnswered(actor),token);
        else await ReplyAsync(peer,51,sequence,LocalFreeDuelPackets.Joined(room.Wire()),token);
        await PublishDuel(43,LocalFreeDuelPackets.Seats(room.Wire(),empty.Slot),token);
        await ShowDuelArea(peer,true,token);
        return true;
    }

    // 0/26 只属于普通队伍：客户端收到会提示“被任命为队长”。房主由 0/42、0/43 表示。
    private async ValueTask SendDuelRoutes(DuelRoom room,CancellationToken token)
    {
        var players=room.Players.ToArray();
        RelayDirectory?.Team(players.Select(p=>p.RoutingKey).ToArray());
        if(players.Length<2)return;
        foreach(var p in players)
        {
            _relay!.SeedFromProbe(room.RelayId,p.Id,p.ReportedUdpPort);
            var rows=players.Where(other=>other!=p).Select(other=>new LocalPartyEndpointRow(other.Actor,_relay.Advertise,
                checked((ushort)_relay.Endpoint(room.RelayId,p.Id,other.Id)),other.RoutingKey,other.PathMtu,100)).ToArray();
            await SendFramesAsync(p,0,[(0,11,LocalPartyWorldPackets.Endpoints(rows))],token);
        }
    }

    private async ValueTask ShowDuelArea(Peer peer,bool inside,CancellationToken token)
    {
        var view=peer.View! with {X=peer.X,Y=peer.Y,Area=inside?(byte)254:peer.Area,Direction=peer.Direction};
        await DuelNotice(DuelViewers(),23,LocalEntryPackets.Area(view),token);
        if(!inside)await SendFramesAsync(peer,0,[(0,24,LocalEntryPackets.Town(view))],token);
    }

    private async ValueTask ResetReady(DuelRoom room,CancellationToken token)
    {
        foreach(var s in room.Members.Where(s=>s.Ready))
        {
            s.Ready=false;
            await DuelNotice(room.Players,44,[s.Slot,0],token);
        }
    }

    private async ValueTask CheckDuelWinner(DuelRoom room,CancellationToken token)
    {
        var alive=room.Members.Where(s=>s.Alive).ToArray();
        if(alive.Length>1&&(room.Mode==1||alive.Any(s=>s.Team!=alive[0].Team)))return;
        room.Winner=alive.FirstOrDefault()?.Slot??255;
        await NextDuelPhase(room,token);
    }

    // 只在 Fighting → Reports 判胜一次。按开局座位/阵营统计，旁观者和无胜者的超时局不计。
    private void RecordDuel(DuelRoom room)
    {
        var starters=room.Starters;
        room.Starters=[];
        if(DuelRecords is not {} store||room.Winner==255)return;
        byte team=room.Seats[room.Winner].Team;
        var results=starters.Select(s=>new LocalDuelResult(s.Account,
            room.Mode==1?s.Slot==room.Winner:s.Team==team)).ToArray();
        // 世界锁只保护入队。落库与网络会话解耦，C375 和关服等待已入队的结算。
        var previous=_duelWrites;
        Volatile.Write(ref _duelWrites,Task.Run(async()=>
        {
            await previous;
            try{await store.RecordDuelAsync(results,CancellationToken.None);}
            catch(Exception e){_log.LogError(e,"Free duel record write failed for room {Room}",room.Id);}
        }));
    }

    private async ValueTask NextDuelPhase(DuelRoom room,CancellationToken token)
    {
        foreach(var s in room.Members)s.Reported=false;
        switch(room.Phase)
        {
            case DuelPhase.Fighting:
                room.Phase=DuelPhase.Reports;room.Deadline=Environment.TickCount64+5000;
                RecordDuel(room);
                await DuelNotice(room.Players,49,[],token);
                break;
            case DuelPhase.Reports:
                room.Phase=DuelPhase.Results;room.Deadline=Environment.TickCount64+10000;
                await DuelNotice(room.Players,47,LocalFreeDuelPackets.Results(room.Wire(),room.Winner),token);
                break;
            case DuelPhase.Results:
                room.Phase=DuelPhase.Waiting;
                await ResetReady(room,token);
                await PublishDuel(42,LocalFreeDuelPackets.Changed(room.Wire()),token);
                break;
        }
    }

    private async ValueTask LeaveDuel(Peer peer,bool returning,CancellationToken token)
    {
        if(peer.Duel is not {} room)return;
        var seat=room.Members.Single(s=>s.Player==peer);
        RetireDuelInvitations(peer);
        peer.Duel=null;
        RelayDirectory?.Leave(peer.RoutingKey);
        var remaining=room.Players.Where(p=>p!=peer).ToArray();
        if(remaining.Length<2)_relay?.Remove(room.RelayId);
        else _relay!.Sync(room.RelayId,remaining.Select(p=>new LocalRelayMember(p.Id,p.Actor,p.RemoteAddress)).ToArray());
        bool fighting=room.Phase==DuelPhase.Fighting;
        if(returning)
        {
            if(room.Phase!=DuelPhase.Waiting)
                await SendFramesAsync(peer,0,[(0,42,LocalFreeDuelPackets.Changed(room.Wire() with {State=1}))],token);
            await ShowDuelArea(peer,false,token);
            await SendDuelSkills(peer,0,token);
        }
        if(fighting&&seat.Alive&&remaining.Length>0)await DuelNotice(remaining,46,[seat.Slot,255],token);
        room.Seats[seat.Slot]=new(seat.Slot);
        if(room.Winner==seat.Slot)room.Winner=255;
        if(room.Owner==seat.Slot&&remaining.Length>0)room.Owner=(room.Fighters.FirstOrDefault()??room.Members.First()).Slot;
        await PublishDuel(43,LocalFreeDuelPackets.Seats(room.Wire(),seat.Slot),token);
        if(remaining.Length==0)
        {
            _duelRooms.Remove(room.Id);
            await PublishDuel(42,LocalFreeDuelPackets.Changed(room.Wire() with {State=0}),token);
            return;
        }
        if(room.Phase==DuelPhase.Waiting)await ResetReady(room,token);
        await PublishDuel(42,LocalFreeDuelPackets.Changed(room.Wire()),token);
        await SendDuelRoutes(room,token);
        if(fighting)await CheckDuelWinner(room,token);
        else if(room.Phase!=DuelPhase.Waiting&&room.Fighters.All(s=>s.Reported))await NextDuelPhase(room,token);
    }
}
