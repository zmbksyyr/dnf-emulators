using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

/// <summary>按未修改客户端的加密和补零方式发包的无头客户端，用来复现玩家反馈的“点一下就断线”。</summary>
internal sealed class HeadlessNativeClient(int port,byte[] material):IDisposable
{
    private readonly TcpClient _tcp=new();
    private readonly Cn115CipherDispatch _cipher=new(material);
    private ushort _sequence=1;
    public async Task ConnectAsync()
    {
        await _tcp.ConnectAsync(IPAddress.Loopback,port);
        await _tcp.GetStream().WriteAsync(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,1,_sequence,[0]));
        Check.Equal(((byte)0,(ushort)1),(await ReadAsync(plain:true)) is var first?(first.Class,first.Opcode):default);
    }
    public async Task<ushort> SendAsync(ushort op,byte[] body)
    {
        int block=Cn115CipherDispatch.Slots[Cn115CipherDispatch.SelectAlgo(op)].BlockSize;
        byte[] padded=new byte[(body.Length+block-1)/block*block];body.CopyTo(padded,0);
        byte[] raw=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,op,++_sequence,padded);
        _cipher.Encrypt(op,padded).CopyTo(raw,13);
        await _tcp.GetStream().WriteAsync(raw);return _sequence;
    }
    public async Task<(byte Class,ushort Opcode,byte[] Body)> ReadAsync(bool plain=false)
    {
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(8));
        byte[] head=new byte[16];await _tcp.GetStream().ReadExactlyAsync(head,stop.Token);
        byte[] body=new byte[BinaryPrimitives.ReadInt32LittleEndian(head.AsSpan(3))-16];await _tcp.GetStream().ReadExactlyAsync(body,stop.Token);
        ushort op=BinaryPrimitives.ReadUInt16LittleEndian(head.AsSpan(1));
        return(head[0],op,plain?body:_cipher.Decrypt(op,body));
    }
    public async Task<byte[]> ExpectAsync(byte kind,ushort op)
    {
        while(true){var frame=await ReadAsync();if(frame.Class==kind&&frame.Opcode==op)return frame.Body;}
    }
    public void Dispose(){_tcp.Dispose();_cipher.Dispose();}
}

internal static class PlayerReportedDisconnectTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Headless native client party search, character information and unreadable requests keep the connection",Tcp);
        yield return("Native Mode3 character information follows every field of the client reader",Layout);
        yield return("Native Mode3 CH35 inspection resolves actor 1 before reading the 14 worn rows",InspectTownPeer);
        yield return("Ignored request budget refills by window and stops a flood",Budget);
    }
    private static Task Budget()
    {
        long now=0;var budget=new IgnoredRequestBudget(3,1000,()=>now);
        for(int i=0;i<3;i++)Check.True(budget.Allow());
        Check.True(!budget.Allow());now=999;Check.True(!budget.Allow());now=1000;Check.True(budget.Allow());
        Check.True(IgnoredRequestBudget.Recoverable("Party-search request differs from the native query"));
        foreach(string fatal in new[]{"Battle Pass account owner is retired","GM account lease lost"})Check.True(!IgnoredRequestBudget.Recoverable(fatal));
        return Task.CompletedTask;
    }
    private sealed class LoginHandler(byte[] material):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,1,packet.Sequence,
                LocalChannelInformationPackets.Create(19,1_700_000_000,material)),token);
            return new("Ready");
        }
    }
    private sealed class Unreadable:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            // 外层包装常先提交一条不改状态的命令，快照对象因此换新；仍算没有副作用。
            var before=context.Session.Snapshot;
            await context.Session.SubmitAsync(new LocalInventoryExpiryCommand(),token);
            Check.True(!ReferenceEquals(before,context.Session.Snapshot)&&before.SameState(context.Session.Snapshot));
            throw new ProtocolException("not understood");
        }
    }
    private sealed class SearchClock:TimeProvider
    {
        public long Milliseconds;
        public override long TimestampFrequency=>1000;
        public override long GetTimestamp()=>Milliseconds;
    }
    private static async Task Tcp()
    {
        bool previous=NativeGameCodec.Enabled;NativeGameCodec.Enabled=true;
        try
        {
            string path=Path.Combine(Program.Work,"headless-"+Guid.NewGuid().ToString("N"));
            var (store,viewer)=await EpicWishTests.Ready(path+"-a.sqlite",1);var (_,other)=await EpicWishTests.Ready(path+"-b.sqlite",2);
            await using var viewerSession=viewer;await using var otherSession=other;
            ushort self=Selected(viewer).Id,target=Selected(other).Id;Check.True(self!=target);
            var clock=new SearchClock();
            await using var world=new LocalPartyWorld(new(){Enabled=true,EnableUdp=false,RelayBindAddress="127.0.0.1",RelayAdvertisedAddress="127.0.0.1"},
                new(){Address="127.0.0.1",AdvertisedAddress="127.0.0.1"},NullLogger.Instance,clock:clock);
            var pushed=new System.Collections.Concurrent.ConcurrentQueue<byte[]>();
            foreach(var (session,name,key) in new[]{(viewer,"a",101u),(other,"b",102u)})
            {
                await world.RegisterAsync(session,(raw,_)=>{if(session==viewer)pushed.Enqueue(raw);return ValueTask.CompletedTask;},new(IPAddress.Loopback,40000+(int)key),19,name,key,default);
                var view=LocalEntryModule.View(Selected(session)) with {Town=38,Area=1};
                await world.EnterTownAsync(session,view,LocalEntryPackets.Mode0(view),default);
            }
            byte[] material=System.Security.Cryptography.RandomNumberGenerator.GetBytes(LocalChannelInformationPackets.CodecMaterialLength);
            using var module=new LocalEntryModule(store,[],()=>10019,world:world);
            const ushort broken=60001;
            RouteKey Key(ushort op)=>new(TransportKind.Game,PacketDirection.ClientToServer,1,op);
            var routes=LocalSocialModule.Routes(module.Routes().Where(r=>r.Key.Opcode==8),world).Where(r=>r.Key.Opcode is 8 or 1396)
                .Append(new(Key(1),new LoginHandler(material))).Append(new(Key(broken),new Unreadable()));
            routes=LocalEpicWishModule.Routes(routes);
            var sink=new MemorySink();
            await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},new RouteRegistry(routes),sink,NullLogger.Instance,()=>viewer);
            await server.StartAsync();
            using var client=new HeadlessNativeClient(server.GamePort,material);await client.ConnectAsync();

            int Directories()=>pushed.Count(raw=>raw[0]==0&&BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(1))==9);
            // 寻找队伍：编号是玩家自己的，不是抓包里的 1。
            byte[] search=new byte[62];BinaryPrimitives.WriteUInt16LittleEndian(search,0x1234);search[2]=1;search[29]=7;
            pushed.Clear();await client.SendAsync(1396,search);
            Check.Equal((byte)1,(await client.ExpectAsync(1,1396))[0]);await Check.Eventually(()=>Directories()==1);
            // 收到目录后客户端自动追发的类型 2，只应答，不再回目录。
            await client.SendAsync(1396,search[..2].Concat(new byte[]{2}).Concat(new byte[19]).ToArray());
            var second=await client.ReadAsync();Check.Equal(((byte)1,(ushort)1396),(second.Class,second.Opcode));Check.Equal(1,Directories());

            // CH19 “推荐队伍”：一次点击连续收到 816 个相同类型 1；N9 会让窗口再次查询。
            byte[] recommended=new byte[62];
            Convert.FromHexString("0100010000000000000000FFFFFFFF0000130001000D0000010000010007").CopyTo(recommended,0);
            pushed.Clear();
            for(int i=0;i<816;i++)
            {
                clock.Milliseconds=i*470/816;
                await client.SendAsync(1396,recommended);
                var ack=await client.ReadAsync();
                Check.Equal(((byte)1,(ushort)1396,(byte)1),(ack.Class,ack.Opcode,ack.Body[0]));
            }
            // 第二个玩家不共享抑制窗口；同一玩家稍后可正常刷新。
            Check.True(await world.SendDirectoryAsync(other,default,search:recommended));
            Check.Equal(1,Directories());
            clock.Milliseconds+=1000;
            await client.SendAsync(1396,recommended);await client.ExpectAsync(1,1396);
            await Check.Eventually(()=>Directories()==2);
            await client.SendAsync(1396,search);await client.ExpectAsync(1,1396);
            await Check.Eventually(()=>Directories()==3);

            // 隔着私人房间查看：首次只登记对方资料，重复打开与查看自己都不重复注册，不落地。
            pushed.Clear();
            foreach(ushort actor in new[]{target,target,self})
            {
                await client.SendAsync(8,[(byte)actor,(byte)(actor>>8),3]);
                byte[] info=await client.ExpectAsync(0,2);
                Check.Equal((byte)3,info[0]);Check.Equal(actor,BinaryPrimitives.ReadUInt16LittleEndian(info.AsSpan(18)));
                Check.Equal(92u,BinaryPrimitives.ReadUInt32LittleEndian(info.AsSpan(28)));
            }
            var profile=pushed.Single(raw=>BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(1))==2);
            Check.Equal((byte)0,profile[16]);Check.Equal(target,BinaryPrimitives.ReadUInt16LittleEndian(profile.AsSpan(16+145)));
            Check.True(!pushed.Any(raw=>BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(1))==23));
            // 对方不在：提示一句，不断线。其余模式、完全看不懂的请求：不回包，也不断线。
            await client.SendAsync(8,[0x99,0x77,3]);await client.ExpectAsync(0,LocalServerNoticePackets.Opcode);
            foreach(byte[] body in new[]{new byte[]{1,0,7,1,0,0,0},[1,0,16],[1,0,5,9]})await client.SendAsync(8,body);
            for(int i=0;i<5;i++)await client.SendAsync(broken,[1,2,3]);

            // 祈愿：先收到新清单，再收到成功应答。
            await client.SendAsync(1346,LocalUpdate(0,[100050001,7]));
            Check.Bytes(LocalEpicWishPackets.List([100050001,7],[]),(await client.ExpectAsync(0,1280))[..13]);
            Check.Equal((byte)1,(await client.ExpectAsync(1,1346))[0]);
            Check.Equal(1,server.ActiveConnections);
            Check.True(sink.Count("RejectedProtocol")>=5);
            Check.Equal(LocalEntryPhase.TownReady,viewer.Snapshot.Get<LocalAccountSnapshot>()!.Phase);

            // 一直刷看不懂的包仍然会被断开。
            for(int i=0;i<70;i++){try{await client.SendAsync(broken,[1]);}catch(IOException){break;}}
            await Check.Eventually(()=>server.ActiveConnections==0);
        }
        finally{NativeGameCodec.Enabled=previous;}
    }
    internal static byte[] LocalUpdate(byte list,uint[] items)
    {
        var writer=new PacketWriter(64).U8(list).U8((byte)items.Length);foreach(uint item in items)writer.U32(item);return writer.Bytes();
    }
    private static LocalCharacter Selected(GameSession session)=>session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!;

    private static Task InspectTownPeer()
    {
        bool previous=NativeGameCodec.Enabled;NativeGameCodec.Enabled=true;
        try
        {
            var (actor,mode)=LocalEntryPackets.ReadUserInfoRequest([1,0,3]);
            var view=new LocalCharacterView(actor,"TEST",0,100,49,1,new byte[92],true,38,0,450,234,5,3)
            {
                Channel=35,AdventureLevel=14,EquipmentSlotMask=59,Experience=5_317_313_722UL,
                Worn=Enumerable.Range(12,12).Select(i=>new LocalEquipmentView((byte)i,(uint)(10000+i),1,1,new byte[119])).ToArray(),
                Pet=new(400990449,11,"",1,0,90,0,0,0,0),NameTag=new(2747694,1900000000),
                Skills=Skills(60),SecondSkills=Skills(27)
            };
            var body=LocalEntryPackets.Mode3(view);
            Check.Bytes([mode,1,0,0,35,14,0,0,0],body[..9]);
            Check.Equal((ushort)1,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(5+13)));
            Check.Equal(view.Experience,BinaryPrimitives.ReadUInt64LittleEndian(body.AsSpan(20)));
            Check.Equal(92u,BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(28)));
            Check.Bytes([59,14,12],body[124..127]);
            Check.Equal((byte)26,body[126+12*103]);
            Check.Equal((byte)30,body[126+12*103+107]);
            Check.Equal((byte)60,body[1595]);Check.Equal((byte)27,body[1596+60*3]);
            Check.Equal(1898,body.Length);
            return Task.CompletedTask;
        }
        finally{NativeGameCodec.Enabled=previous;}
        static LocalActorSkillView[] Skills(int n)=>Enumerable.Range(1,n)
            .Select(i=>new LocalActorSkillView((ushort)i,(ushort)i,1)).ToArray();
    }

    // 37.9.13：0376ED10 复制 13 字节后立即按 U16 查找场景角色，查找发生在解析装备之前。
    private static Task Layout()
    {
        bool previous=NativeGameCodec.Enabled;NativeGameCodec.Enabled=true;
        try
        {
            var plain=new LocalCharacterView(0x1234,"测试",0,100,0,1,new byte[92],true,38,1,450,234,5,3){AdventureLevel=17,ServerGroup=0,Channel=19,
                Skills=[new(0,5,1),new(1,169,3)]};
            plain.Stats[91]=42;
            byte[] raw=new byte[119];raw[60]=2;raw[0x47]=1;raw[0x52]=255;
            var equipped=plain with {EquipmentSlotMask=0x13,SkillStyle=1,SecondSkills=[new(2,8,2)],
                Worn=[new(9,10001,1,0,new byte[119]){LinkedTemplateId=4001,LinkedRaw=[5,6],AvatarColors=[1,2,3,4],AvatarSockets=new byte[12]},
                    new(12,10002,2,30,raw)],NameTag=new(1234,1900000000),Pet=new(20001,11,"小宠",23,0,90,0,0,0,0),
                PetSkin=new(20002,12,"",1,0,90,0,0,0,0),Talismans=[new(34,30001,new byte[LocalTalismanPackets.SocketBytes])],
                SocketedRunes=[1,0,3,0,0,0,0,0,0]};
            foreach(var view in new[]{plain,equipped,plain with {Skills=[]}})
            {
                byte[] body=LocalEntryPackets.Mode3(view);int at=0;
                byte U8()=>body[at++];
                ushort U16(){at+=2;return BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(at-2));}
                uint U32(){at+=4;return BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(at-4));}
                Check.Equal((byte)3,U8());Check.Equal((ushort)1,U16());Check.Equal((byte)0,U8());Check.Equal((byte)19,U8());
                Check.Equal(17u,U32());at+=9;Check.Equal(18,at);Check.Equal((ushort)0x1234,U16());at+=8;Check.Equal(92u,U32());
                Check.Bytes(view.Stats,body[at..(at+92)]);at+=92;Check.Equal(view.EquipmentSlotMask,U8());
                Check.Equal(view.Worn.Count==0?0:6,(int)U8());
                if(view.Worn.Count!=0)
                {
                    // 变长光环、染色徽章、开孔装备、宠物/名称/宠物皮肤、护石。与进城包逐字节对比。
                    int rowsStart=at;
                    foreach(var (slot,width) in new[]{(9,133),(12,116),(26,107),(30,103),(33,107),(34,103)})
                    {Check.Equal(slot,(int)U8());at+=width-1;}
                    var login=LocalEntryPackets.Mode1(view);
                    Check.Bytes(login[131..(131+at-rowsStart)],body[rowsStart..at]);
                }
                Check.Equal(0u,U32());int runes=U8();Check.Equal(view.SocketedRunes.Count==0?0:3,runes);
                for(int i=0;i<runes;i++)Check.Equal(view.SocketedRunes[i],U32());
                Check.Equal((byte)0,U8());Check.Equal(view.NameTag?.TemplateId??0,U32());Check.Equal(view.NameTag?.ExpiresAt??0,U32());at+=8;
                Check.Equal(view.SkillStyle==255?(byte)0:view.SkillStyle,U8());
                foreach(var tree in new[]{view.Skills,view.SecondSkills??view.Skills})
                {
                    Check.Equal(tree.Count,(int)U8());
                    foreach(var skill in tree){Check.Equal(skill.Id,U16());Check.Equal(skill.Level,U8());}
                }
                Check.Equal(40,body.Length-at);
                Check.Equal(view.Pet?.Level??(byte)0,U8());at+=16;Check.Equal((byte)0,U8());U32();
                U16();U32();Check.Equal(0u,U32());U8();U8();
                Check.Equal(0u,U32());Check.Equal((byte)0,U8());Check.Equal((byte)0,U8());
                Check.Equal(body.Length,at);
            }
        }
        finally{NativeGameCodec.Enabled=previous;}
        return Task.CompletedTask;
    }
}
