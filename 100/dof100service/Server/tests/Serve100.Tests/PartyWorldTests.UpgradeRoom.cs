using System.Buffers.Binary;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class PartyWorldTests
{
    private sealed class UpgradeRoomExecutor:ICommandExecutor
    {
        public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            var effect=await new PartyExecutor().ExecuteAsync(command,context,token);
            if(command is not Select select||effect.Outcome is not Scene scene)return effect;
            var template=new LocalItemTemplate(0x12345678,LocalItemKind.Weapon,9,64,12,1,50,1,1,new('A',64));
            var raw=LocalAssetsPackets.ItemRow(new(12,template.TemplateId,1234,50,new byte[119],true,11,5));
            var gear=new LocalItemAsset(Guid.NewGuid(),template,1,0,12,new(1234,50,11,5),[..raw],[]);
            var assets=new LocalAssetsSnapshot(context.SessionId,1,select.Actor,0,[]){Items=[gear]};
            return new("UpgradeRoom",new Scene(scene.StateChanges.Add(assets)));
        }
    }

    private static async Task UpgradeRoom()
    {
        await using var world=new LocalPartyWorld(Options(),Server(),NullLogger.Instance);
        var handlers=LocalPartyWorldModule.Routes([],world).ToDictionary(r=>r.Key.Opcode,r=>r.Value);
        var master=new Peer(1,"ALPHA",38,0,executor:new UpgradeRoomExecutor());
        var watcher=new Peer(2,"BETA",38,0,executor:new PartyExecutor());
        var elsewhere=new Peer(3,"GAMMA",38,2,executor:new PartyExecutor());
        var bystander=new Peer(104,"DELTA",38,0,executor:new PartyExecutor());
        await using var owner=master.Session;
        await using var guest=watcher.Session;
        await using var remote=elsewhere.Session;
        await using var nearby=bystander.Session;
        foreach(var peer in new[]{master,watcher,elsewhere,bystander})
        {
            await peer.Session.SubmitAsync(new Select(peer.Actor));
            await Register(world,peer,peer.Actor,"acc"+peer.Actor);
            await Enter(world,peer);
        }
        static byte[] Notice(Peer peer,ushort op)=>peer.Frames().Single(p=>p.Class==0&&p.Opcode==op).Body;
        static byte[][] PreviewRows(Peer peer)=>peer.Frames()
            .Where(p=>p.Class==0&&p.Opcode==14&&p.Body is [30,..]).Select(p=>p.Body).ToArray();
        void Preview(byte? level)
        {
            foreach(var peer in new[]{master,bystander,elsewhere})Check.Equal(0,PreviewRows(peer).Length);
            var rows=PreviewRows(watcher);
            if(level==null){Check.Equal(0,rows.Length);return;}
            var body=rows.Single();
            Check.Equal(3+ItemCore.Width,body.Length);
            // N14 装备预览只占 list 30 槽 0，不能沿用房主背包槽 12。
            Check.Bytes(Hex("1E 0100 0000"),body[..5]);
            Check.Bytes(Hex("78563412 D2040000"),body[5..13]);
            Check.Equal(level.Value,body[13]);
            Check.Equal((ushort)50,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(14)));
            Check.Equal((byte)5,body[3+0x57]);
        }
        static void RoomInfo(Peer peer,byte[] spectators,byte state=0)
        {
            var body=Notice(peer,497);
            Check.Bytes([1,0,state,1,0],body[..5]);
            int messageLength=BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(5));
            Check.Bytes([0,..spectators],body[(9+messageLength)..]);
            Check.Bytes(Hex("0100 02 00000000 00000000 DD0B0000 00000000"),Notice(peer,502));
        }
        Task Send(Peer peer,ushort op,byte[] payload)=>Dispatch(handlers[op],peer,op,payload);
        async Task Rejoin(byte state,byte? level,bool playing=false)
        {
            master.Clear();watcher.Clear();
            await Send(watcher,571,[]);
            Check.Bytes(Hex("0200"),Notice(master,509));
            await Enter(world,watcher);
            var list=Notice(watcher,507);
            Check.Equal(state,list[^6]);
            Check.Equal(level??(byte)0,list[^1]);
            Preview(null);
            watcher.Clear();
            await Send(watcher,570,Hex("0100 0100"));
            RoomInfo(watcher,Hex("0100 0200"),state);
            if(level.HasValue)Check.Bytes([1,0,1,0,0x78,0x56,0x34,0x12,level.Value],Notice(watcher,504));
            else Check.True(watcher.Frames().All(p=>p.Opcode!=504));
            Preview(level);
            Check.Equal(playing,watcher.Frames().Any(p=>p.Opcode==505));
            master.Clear();watcher.Clear();
        }
        master.Clear();watcher.Clear();elsewhere.Clear();
        await Send(master,568,Hex("C201 EA00 00"));
        Check.Bytes([1],master.Frames().Single(p=>p.Class==1&&p.Opcode==568).Body);
        var booth=Hex("0100 0100 26000000 00 C201 EA00 00");
        Check.Bytes(booth,Notice(master,510));
        Check.Bytes(booth,Notice(watcher,510));
        RoomInfo(master,Hex("0000"));
        Check.Equal(0,elsewhere.Frames().Count);
        await Send(elsewhere,570,Hex("0100 0100"));
        Check.Bytes([0,3,0],elsewhere.Frames().Single().Body);
        elsewhere.Clear();
        static byte[] Chat(uint room)=>new PacketWriter().U8(53).U16(0).U32(room)
            .Block("hi"u8).Block("fake"u8).U8(1).Bytes();
        await Send(master,17,Chat(1));
        Check.True(watcher.Frames().All(p=>p.Opcode!=12));
        await Send(watcher,17,Chat(1));
        Check.Bytes(LocalPartyWorldPackets.ChatUnavailable(),watcher.Frames().Single(p=>p.Opcode==17).Body);
        master.Clear();watcher.Clear();
        await Send(watcher,570,Hex("0100 0100"));
        Check.Bytes([1],watcher.Frames().Single(p=>p.Class==1&&p.Opcode==570).Body);
        Check.Bytes(Hex("0200"),Notice(master,508));
        RoomInfo(watcher,Hex("0100 0200"));
        Preview(null);
        await Send(watcher,17,Chat(2));
        Check.Bytes(LocalPartyWorldPackets.ChatUnavailable(),watcher.Frames().Single(p=>p.Opcode==17).Body);
        Check.True(master.Frames().All(p=>p.Opcode!=12));
        watcher.Clear();
        await Send(watcher,17,Chat(1));
        Check.Bytes(new PacketWriter().U8(53).U16(2).U8(LocalChannelInformationPackets.ServerGroup)
            .Block("hi"u8).Block("BETA"u8).Bytes(),Notice(master,12));
        Check.Bytes(Notice(master,12),Notice(watcher,12));
        master.Clear();watcher.Clear();
        world.BlockedBy=(id,_)=>Task.FromResult<IReadOnlyList<ushort>>(id==1?[2]:[]);
        await Send(master,17,Chat(1));
        Check.Equal((byte)53,Notice(master,12)[0]);
        Check.Equal(0,watcher.Frames().Count);
        world.BlockedBy=null;
        await Send(master,580,Hex("78563412 0D00"));
        Check.Bytes([0,3,0],master.Frames().Single(p=>p.Opcode==580).Body);
        Check.True(watcher.Frames().All(p=>p.Opcode!=504));
        Preview(null);
        await Send(master,580,Hex("78563412 0C00"));
        Check.Bytes(Hex("0100 0100 78563412 0B"),Notice(watcher,504));
        Preview(11);
        await Rejoin(1,11);
        foreach(uint empty in new[]{0u,uint.MaxValue})
        {
            await Send(master,580,new PacketWriter().U32(empty).U16(65535).Bytes());
            Check.Bytes(new PacketWriter().U16(1).U16(1).U32(empty).U8(0).Bytes(),Notice(watcher,504));
            // 收回先更新房间，再向房内观众发送原装备的清屏结果，不发空 N14。
            Preview(null);
            Check.Bytes(Hex("0100 03 78563412 00 00 00"),Notice(watcher,498));
            var notices=watcher.Frames().Where(p=>p.Class==0).Select(p=>p.Opcode).ToArray();
            Check.True(Array.IndexOf(notices,(ushort)504)<Array.IndexOf(notices,(ushort)498));
            foreach(var peer in new[]{master,bystander,elsewhere})Check.True(peer.Frames().All(p=>p.Opcode!=498));
            await Send(master,581,[]);
            Check.Bytes([0,3,0],master.Frames().Single(p=>p.Opcode==581).Body);
            await Rejoin(0,null);
            await Send(master,580,Hex("78563412 0C00"));
            Preview(11);
            master.Clear();watcher.Clear();
        }
        await Send(master,581,[]);
        Check.Bytes([],Notice(watcher,505));
        await Rejoin(2,11,true);
        await Send(master,582,[]);
        Check.Bytes([],Notice(watcher,506));
        await Rejoin(0,11);
        await Send(master,581,[]);
        var command=new LocalEquipmentCraftCommand(1,LocalEquipmentCraftMethod.Reinforce,0,12,0x12345678);
        await world.FinishUpgradeRoomAsync(owner,command,new(true,11,12,0,-1,0,0),default);
        Check.Bytes(Hex("0100 00 78563412 0C 00 00"),Notice(watcher,498));
        Preview(null);
        // 模拟背包快照暂留 +11，晚入预览必须使用房间已结算的 +12。
        await Rejoin(2,12);
        watcher.Clear();
        await world.FinishUpgradeRoomAsync(owner,command,new(true,11,12,0,-1,0,0),default);
        Check.Equal(0,watcher.Frames().Count);
        await Send(master,581,[]);
        await world.FinishUpgradeRoomAsync(owner,command,new(false,12,0,2,-1,0,0),default);
        Check.Bytes(Hex("0100 01 78563412 00 00 00"),Notice(watcher,498));
        watcher.Clear();
        await Send(master,581,[]);
        await world.FinishUpgradeRoomAsync(owner,command,new(false,12,0,3,-1,0,0),default);
        Check.Bytes(Hex("0100 02 78563412 00 00 00"),Notice(watcher,498));
        await Rejoin(2,null);
        await Send(master,581,[]);
        Check.Bytes([0,3,0],master.Frames().Single(p=>p.Opcode==581).Body);
        await UpgradeRoomCapacity(world,Send);
        await Send(master,569,[]);
        Check.Bytes(Hex("0100 0100"),Notice(watcher,511));
        Check.Equal(0,elsewhere.Frames().Count);
    }

    private static async Task UpgradeRoomCapacity(LocalPartyWorld world,Func<Peer,ushort,byte[],Task> send)
    {
        // 已有一个观众。补齐到 100 名后验证第 101 名被拒，空出一位后可再加入。
        var peers=new List<Peer>();
        try
        {
            for(ushort actor=4;actor<=103;actor++)
            {
                var peer=new Peer(actor,"W"+actor,38,0,executor:new PartyExecutor());
                peers.Add(peer);
                await peer.Session.SubmitAsync(new Select(actor));
                await Register(world,peer,actor,"acc"+actor);
                await Enter(world,peer);
                peer.Clear();
                await send(peer,570,Hex("0100 0100"));
                var frames=peer.Frames();
                Check.Equal(actor==103?(byte)0:(byte)1,frames.Single(f=>f.Opcode==570).Body[0]);
                if(actor==102)
                {
                    var info=frames.Single(f=>f.Opcode==497).Body;
                    Check.Equal((ushort)100,BinaryPrimitives.ReadUInt16LittleEndian(info.AsSpan(10)));
                    Check.Equal(212,info.Length);
                }
            }
            await send(peers[0],571,[]);
            peers[^1].Clear();
            await send(peers[^1],570,Hex("0100 0100"));
            Check.Bytes([1],peers[^1].Frames().Single(f=>f.Opcode==570).Body);
        }
        finally
        {
            foreach(var peer in peers)
            {
                await world.DisconnectAsync(peer.Session,default);
                await peer.Session.DisposeAsync();
            }
        }
    }
}
