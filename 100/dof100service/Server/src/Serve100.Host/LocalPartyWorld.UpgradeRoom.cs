using Serve100.Game;
using Serve100.Protocol;
using Live=Serve100.Protocol.LocalUpgradeRoomPackets;

namespace Serve100.Host;

public sealed partial class LocalPartyWorld
{
    // 房间随城镇角色存活。C581 只同步动画，结算始终归原有 C80 事务。
    private sealed class UpgradeRoom(Peer master,ushort x,ushort y)
    {
        // event/upgraderoom/upgraderoom.info [max spectator]。窗口只画 23 个头像，人数按全表统计。
        public const int MaxSpectators=100;
        public Peer Master {get;}=master;
        public HashSet<Peer> Spectators {get;}=[];
        public IEnumerable<Peer> Members=>Spectators.Prepend(Master);
        public byte[] Message {get;set;}=[];
        public ushort Slot {get;set;}
        public Guid Instance {get;set;}
        public uint Item {get;set;}
        public bool HasItem=>Item is not (0 or uint.MaxValue);
        public byte Level {get;set;}
        // N506 将状态清零但保留上架装备。N498 结算后的状态也是 2，不能据此重播 N505。
        public byte State {get;set;}
        public bool Started {get;set;}
        public bool Settling {get;set;}
        public LocalUpgradeFunds Funds {get;set;}
        public byte[] Balance()=>Live.Balance(Master.Actor,Funds.Gold,Funds.Cubes);
        public Live.Room View=>new(Master.Actor,Master.Town,Master.Area,x,y,State,Item,Level);
    }

    private static LocalItemAsset? DisplayItem(Peer host,ushort slot,uint template)
        =>host.Session.Snapshot.Get<LocalAssetsSnapshot>() is {} assets&&assets.CharacterId==host.Actor
            ?LocalItemRules.All(assets).FirstOrDefault(i=>i.Location==0&&i.Slot==slot
                &&i.Template.TemplateId==template&&i.Template.Kind!=LocalItemKind.Stackable):null;

    private async ValueTask SendRoomListAsync(Peer viewer,CancellationToken token)
    {
        var rooms=_peers.Values.Where(p=>p!=viewer&&p.LiveRoom?.Master==p&&SameScene(p,viewer))
            .Select(p=>p.LiveRoom!.View).ToArray();
        if(rooms.Length!=0)await SendFramesAsync(viewer,0,[(0,507,Live.List(rooms))],token);
    }

    private async ValueTask RoomNoticeAsync(UpgradeRoom room,ushort opcode,byte[] body,CancellationToken token)
    {
        foreach(var member in room.Members)
            await SendFramesAsync(member,0,[(0,opcode,body)],token);
    }

    private async ValueTask RoomInfoAsync(Peer peer,UpgradeRoom room,CancellationToken token)
    {
        var info=Live.Info(room.View,room.Message,room.Spectators.Select(p=>p.Actor).ToArray());
        var frames=new List<(byte,ushort,byte[])>{(0,497,info),(0,502,room.Balance())};
        if(room.HasItem)
        {
            frames.Add((0,504,Live.Displayed(room.View)));
            if(peer!=room.Master&&DisplayItem(room.Master,room.Slot,room.Item) is {} gear&&gear.InstanceId==room.Instance)
                frames.Add((0,14,Live.Preview(LocalAssetsModule.ItemView(gear) with {Reinforcement=room.Level})));
        }
        if(room.Started)frames.Add((0,505,[]));
        await SendFramesAsync(peer,0,frames,token);
    }

    private async ValueTask LeaveUpgradeRoomAsync(Peer peer,CancellationToken token)
    {
        if(peer.LiveRoom is not {} room)return;
        peer.LiveRoom=null;
        if(room.Master==peer)
        {
            // N502 写入客户端全局余额，散房必须在仍有成员列表时清空。
            if(room.Funds!=default)await RoomNoticeAsync(room,502,Live.Balance(peer.Actor,0,0),token);
            foreach(var viewer in room.Spectators)viewer.LiveRoom=null;
            await BroadcastStallAsync(peer,511,Live.Closed(room.View),token);
        }
        else
        {
            room.Spectators.Remove(peer);
            if(!peer.Closed&&room.Funds!=default)
                await SendFramesAsync(peer,0,[(0,502,Live.Balance(room.Master.Actor,0,0))],token);
            await RoomNoticeAsync(room,509,ActorBody(peer.Actor),token);
        }
    }

    internal async ValueTask<RouteResult> UpgradeRoomAsync(WirePacket packet,RouteContext context,CancellationToken token)
    {
        Peer? recipient=null;
        async ValueTask<RouteResult> Fail(ushort error)
        {
            var body=new PacketWriter().U8(0).U16(error).Bytes();
            if(recipient!=null)await ReplyAsync(recipient,packet.Opcode,packet.Sequence,body,token);
            else await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,packet.Opcode,packet.Sequence,body),token);
            return new("LocalUpgradeRoomRejected",$"op={packet.Opcode} error={error}");
        }
        Live.Request request;
        try{request=Live.Read(packet.Opcode,packet.Body);}
        catch(ProtocolException){return await Fail(4);}
        await _gate.WaitAsync(token);
        if(!_peers.TryGetValue(context.Session.Id,out var peer))
        {
            _gate.Release();
            return await Fail(4);
        }
        try
        {
            recipient=peer;
            if(!Usable(peer)||peer.Dungeon is not null)return await Fail(4);
            ValueTask Accept()=>ReplyAsync(peer,packet.Opcode,packet.Sequence,[1],token);
            var room=peer.LiveRoom;
            switch(packet.Opcode)
            {
                case Live.Create:
                    if(room!=null||peer.Stall!=null||_trades.ContainsKey(peer.Id))return await Fail(4);
                    room=peer.LiveRoom=new(peer,request.First,request.Second);
                    await Accept();
                    await BroadcastStallAsync(peer,510,Live.Created(room.View),token);
                    await RoomInfoAsync(peer,room,token);
                    break;
                case Live.Join:
                    if(room!=null||request.First!=request.Second||FindActor(request.Second) is not {} host
                        ||host.LiveRoom is not {} active||active.Master!=host||!SameScene(peer,host)
                        ||active.Spectators.Count>=UpgradeRoom.MaxSpectators)return await Fail(3);
                    await Accept();
                    await RoomNoticeAsync(active,508,ActorBody(peer.Actor),token);
                    active.Spectators.Add(peer);
                    peer.LiveRoom=active;
                    await RoomInfoAsync(peer,active,token);
                    break;
                case Live.Close when room?.Master==peer:
                case Live.Leave when room!=null&&room.Master!=peer:
                    await Accept();
                    await LeaveUpgradeRoomAsync(peer,token);
                    break;
                case Live.Display when room?.Master==peer&&!room.Started:
                    var item=DisplayItem(peer,request.First,request.Item);
                    if(item==null&&request.Item is not (0 or uint.MaxValue))return await Fail(3);
                    var previous=room.View;
                    // C580 的 0 和 FFFFFFFF 均表示撤下。原样转发空标记，房内不再绑定原装备槽。
                    room.Item=request.Item;
                    room.State=item==null?(byte)0:(byte)1;
                    room.Slot=item==null?(ushort)0:request.First;
                    room.Instance=item?.InstanceId??Guid.Empty;
                    room.Level=item?.Attributes.Reinforcement??0;
                    await Accept();
                    await BroadcastStallAsync(peer,504,Live.Displayed(room.View),token);
                    // N14 列表 30 没有房号，不能发给同区旁观者或主播。空行不会移除旧图标，
                    // N498 结果 3 才会清除观众窗口的展示对象（0x1420D6400）。
                    if(room.Spectators.Count!=0&&(item!=null||previous.Item is not (0 or uint.MaxValue)))
                    {
                        ushort opcode=item==null?(ushort)498:(ushort)14;
                        var update=item==null?Live.Result(previous,3,0):Live.Preview(LocalAssetsModule.ItemView(item));
                        foreach(var viewer in room.Spectators)
                            await SendFramesAsync(viewer,0,[(0,opcode,update)],token);
                    }
                    break;
                case Live.Start when room?.Master==peer&&!room.Started&&room.HasItem:
                    if(DisplayItem(peer,room.Slot,room.Item)?.InstanceId!=room.Instance)return await Fail(3);
                    room.Started=true;
                    room.State=2;
                    await Accept();
                    await RoomNoticeAsync(room,505,[],token);
                    break;
                case Live.Cancel when room?.Master==peer:
                    room.Started=false;
                    room.State=0;
                    await Accept();
                    await RoomNoticeAsync(room,506,[],token);
                    break;
                case Live.Message when room?.Master==peer:
                    room.Message=request.Text!;
                    await Accept();
                    await RoomNoticeAsync(room,512,new PacketWriter().Block(room.Message).Bytes(),token);
                    break;
                case Live.Gift:
                    if(room==null||!room.Spectators.Contains(peer)||room.Master.LiveRoom!=room
                        ||!Usable(room.Master)||!SameScene(peer,room.Master))return await Fail(3);
                    var gift=new LocalUpgradeFunds(request.Gold,request.Cubes);
                    if(!gift.ValidGift||peer.Stall!=null||_trades.ContainsKey(peer.Id))return await Fail(21);
                    if(peer.LastUpgradeGift is {} last&&last.Sequence==packet.Sequence)
                    {
                        if(last.Amount!=gift)return await Fail(21);
                        await Accept();
                        return new("LocalUpgradeRoomGiftReplay");
                    }
                    if(gift.Gold>int.MaxValue-room.Funds.Gold||gift.Cubes>int.MaxValue-room.Funds.Cubes)return await Fail(21);
                    if(!await DonateAsync(peer,room,gift,packet.Sequence))return await Fail(7);
                    return new("LocalUpgradeRoomGift",$"actor={peer.Actor} room={room.Master.Actor} gold={gift.Gold} cubes={gift.Cubes}");
                default:return await Fail(3);
            }
            return new("LocalUpgradeRoom",$"op={packet.Opcode} actor={peer.Actor}");
        }
        finally{_gate.Release();}
    }

    // 与关房、离开串行。收到持久化结果后先更新房内余额，再发送通知。
    private async ValueTask<bool> DonateAsync(Peer peer,UpgradeRoom room,LocalUpgradeFunds gift,ushort sequence)
    {
        var name=EncodeName(peer.Name);
        var result=await peer.Session.SubmitAsync(new LocalUpgradeGiftCommand(peer.Actor,gift),CancellationToken.None);
        if(result.Outcome is not LocalAssetsOutcome {Apply:true,Assets:{} after})return false;
        peer.LastUpgradeGift=(sequence,gift);
        room.Funds=new(room.Funds.Gold+gift.Gold,room.Funds.Cubes+gift.Cubes);
        var crystal=gift.Cubes==0?null:LocalUpgradeFunds.Crystal(after);
        var delta=LocalAssetsPackets.OrdinaryBagDelta(gift.Gold==0?null:(uint)after.Gold,
            crystal==null?[]:[LocalAssetsModule.ItemView(crystal)],gift.Cubes!=0&&crystal==null?[367]:[]);
        await SendFramesAsync(peer,sequence,[(1,Live.Gift,new byte[]{1}),(0,14,delta)],CancellationToken.None);
        if(gift.Gold!=0)await RoomNoticeAsync(room,501,Live.Donated(room.Master.Actor,name,0,gift.Gold),CancellationToken.None);
        if(gift.Cubes!=0)await RoomNoticeAsync(room,501,Live.Donated(room.Master.Actor,name,3037,gift.Cubes),CancellationToken.None);
        await RoomNoticeAsync(room,502,room.Balance(),CancellationToken.None);
        return true;
    }

    internal async Task<SessionResult> SubmitUpgradeAsync(GameSession session,LocalEquipmentCraftCommand command,CancellationToken token)
    {
        UpgradeRoom? active=null;
        await _gate.WaitAsync(token);
        try
        {
            if(_peers.TryGetValue(session.Id,out var peer)&&peer.LiveRoom is {Started:true} room&&room.Master==peer
                &&room.Funds!=default&&command.List==0&&command.Slot==room.Slot&&command.TemplateId==room.Item)
            {
                if(room.Settling)throw new ProtocolException("Upgrade already in progress");
                active=room;
                room.Settling=true;
                command=command with {RoomFunds=room.Funds,RoomInstance=room.Instance};
            }
        }
        finally{_gate.Release();}
        if(active==null)return await session.SubmitAsync(command,token);

        // 打造会读取公会加成，不能占用世界锁。期间新捐款仍留在房间，结算只扣本次实际使用量。
        LocalUpgradeFunds spent=default;
        try
        {
            var effect=await session.SubmitAsync(command,CancellationToken.None);
            if(effect.Outcome is LocalEquipmentCraftOutcome {Replayed:false,Result:{} result})spent=result.RoomSpent;
            return effect;
        }
        finally
        {
            await _gate.WaitAsync(CancellationToken.None);
            try
            {
                active.Funds=new(active.Funds.Gold-spent.Gold,active.Funds.Cubes-spent.Cubes);
                active.Settling=false;
            }
            finally{_gate.Release();}
        }
    }

    internal async ValueTask FinishUpgradeRoomAsync(GameSession session,LocalEquipmentCraftCommand command,
        LocalEquipmentCraftResult? result,CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            if(!_peers.TryGetValue(session.Id,out var peer)||peer.LiveRoom is not {Started:true} room||room.Master!=peer)return;
            room.Started=false;
            if(result==null||command.List!=0||command.Slot!=room.Slot||command.TemplateId!=room.Item
                ||command.Method is not (LocalEquipmentCraftMethod.Reinforce or LocalEquipmentCraftMethod.Amplify))
            {
                room.State=0;
                await RoomNoticeAsync(room,506,[],token);
                return;
            }
            byte code=result.Succeeded?(byte)0:result.ResultCode==3?(byte)2:(byte)1;
            var notice=Live.Result(room.View,code,result.NewLevel);
            room.State=2;
            room.Level=result.NewLevel;
            if(code==2)
            {
                // N498 0x143516260 将破碎装备置为 -1，迟到者的 N507 使用相同标记。
                room.Item=uint.MaxValue;
                room.Level=0;
                room.Instance=Guid.Empty;
                room.Slot=0;
            }
            await BroadcastStallAsync(peer,498,notice,token);
            if(result.RoomSpent!=default)await RoomNoticeAsync(room,502,room.Balance(),token);
        }
        finally{_gate.Release();}
    }
}
