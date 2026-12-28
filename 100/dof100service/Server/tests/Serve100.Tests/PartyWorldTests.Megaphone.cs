using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static partial class PartyWorldTests
{
    private sealed class HornOwner:ICommandExecutor
    {
        public LocalGmGameTests.Fixture Source=null!;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand?ValueTask.FromResult(new CommandEffect("Boot",new Scene([Source.Account,Source.Assets,new LocalChannelState(LocalChannelKind.Town)])))
                :new LocalAssetsExecutor(Source.Store,new FoundationExecutor()).ExecuteAsync(command,context,token);
    }
    private static async Task ServerMegaphone()
    {
        byte[] body=Hex("3D00004200000014000000B2E2CAD4B7FECEF1C6F7C0AEB0C861626331323300");
        Check.True(LocalMegaphonePackets.TryRead(body,out var slot,out var message));
        Check.Equal((ushort)66,slot);
        Check.Bytes(Hex("3D0100220100090000006175746F66696E303114000000B2E2CAD4B7FECEF1C6F7C0AEB0C86162633132330A000000B1BEB5D8C3B0CFD5CDC5"),
            LocalMegaphonePackets.Notice(61,1,34,1,"autofin01",message,"本地冒险团"));
        foreach(var (index,value) in new (int,byte)[]{(1,1),(3,121),(7,30),(11,0),(11,10),(11,60),(31,1)})
        {
            byte[] invalid=body.ToArray();invalid[index]=value;
            Check.True(!LocalMegaphonePackets.TryRead(invalid,out _,out _));
        }
        await ExerciseHorn(490709218,body,body,false);
    }
    private static async Task OrdinaryMegaphones()
    {
        // Real mode-11 headers at slot 72 with synthetic chat of the same lengths.
        byte[] first=[..Hex("0B0000480000000C000000"),.."test horn 12"u8];
        byte[] last=[..Hex("0B00004800000009000000"),.."test horn"u8];
        foreach(var (mode,id,local) in new (byte,uint,bool)[]{(11,36,false),(12,898,false),(13,37,true),(13,490709219,true)})
        {
            first[0]=last[0]=mode;
            await ExerciseHorn(id,first,last,local);
        }
        foreach(var mode in new byte[]{14,15,62})
        {
            first[0]=mode;
            Check.True(!LocalMegaphonePackets.TryRead(first,out _,out _));
        }
    }
    private static async Task LinkedMegaphones()
    {
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        var gbk=System.Text.Encoding.GetEncoding(936);
        var ring=new LocalItemTemplate(500,LocalItemKind.Equipment,9,64,14,1,45,1,1,new('A',64)){WornSlotIsNative=true};
        var potion=new LocalItemTemplate(110,LocalItemKind.Stackable,65,120,ushort.MaxValue,99,0,1,1,new('B',64));
        byte[] Link(uint color,uint id,uint seed,byte reinforcement,ushort durability)=>new PacketWriter()
            .U32(color).U32(id).U32(seed).U8(reinforcement).U8(0).U16(durability)
            .Raw(new byte[181]).U32(uint.MaxValue).Raw(new byte[5]).Bytes();
        byte[] Request(string text,params byte[][] links)
        {
            var writer=new PacketWriter().U8(11).U16(0).U32(72).Block(gbk.GetBytes(text)).U8((byte)links.Length);
            foreach(var link in links)writer.Raw(link);
            return writer.Bytes();
        }
        var gear=Link(0xff66aaff,ring.TemplateId,123456,10,40);
        var stack=Link(0xffffffff,potion.TemplateId,1,0,0);
        var single=Request("\u007f\u007f[+10 戒指]\u007f",gear);
        var pair=Request("\u007f展示\u007f[+10 戒指[活动]]\u007f\u007f[药剂]\u007f",gear,stack);
        await ExerciseHorn(36,single,pair,false,
            new(Guid.Empty,ring,1,0,19,new(123456,40,10),[..new byte[10],10,..new byte[108]],[]),
            new(Guid.Empty,potion,7,0,71,new(0,0),[..new byte[119]],[]));
    }
    private static async Task ExerciseHorn(uint template,byte[] first,byte[] last,bool local,params LocalItemAsset[] links)
    {
        byte mode=first[0];ushort slot=first[3];
        bool linked=links.Length>0;
        ushort opcode=linked?(ushort)416:(ushort)17,notice=linked?(ushort)358:(ushort)118;
        var catalog=LocalChannelCatalog.Read(Path.Combine(Program.Root,"Data","channel_info.etc"),publishAll:true);
        await using var world=new LocalPartyWorld(Options(),Server(),NullLogger.Instance,catalog);
        var exec=new HornOwner();
        var sender=new Peer(1,"GmTest",38,1,executor:exec);
        var other=new Peer(2,"Test",39,0,executor:new PartyExecutor());
        await using var owner=sender.Session;await using var guest=other.Session;
        var f=exec.Source=await LocalGmGameTests.New("megaphone",owner.Id);
        var item=new LocalItemTemplate(template,LocalItemKind.Stackable,65,120,ushort.MaxValue,100,0,50,1,new('A',64));
        await f.Save(f.Account.Selected! with {Level=50},f.Assets with
            {Items=[new(Guid.Empty,item,2,0,slot,new(0,0),[..new byte[119]],[]),..links]});
        await owner.SubmitAsync(new ObserveFrameCommand("Boot"));await guest.SubmitAsync(new Select(2));
        await Register(world,sender,1,"local");await Register(world,other,2,"other");
        byte[] profile=new byte[180];profile[0]=0;profile[1]=1;profile[2]=1;profile[4]=19;profile[145]=1;profile[147]=6;
        "GmTest"u8.CopyTo(profile.AsSpan(151));
        await world.EnterTownAsync(owner,sender.View(),profile,default);
        await Enter(world,other);
        int channel=19;
        bool native=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            var handler=LocalPartyWorldModule.Routes([],world).ToArray().Single(r=>r.Key.Opcode==opcode).Value;
            var probe=BodyProbes.For(opcode)!;
            async Task Send(ushort sequence,byte[] request,bool malformed=false)
            {
                sender.Clear();other.Clear();
                // C416 uses four-byte blocks. Its zero-terminated item records must survive native trimming.
                byte[] padded=linked?[..request,..new byte[(-request.Length)&3]]:request;
                var raw=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,sequence,padded);
                var candidates=NativeGameCodec.LengthCandidates(raw)
                    .Select(bytes=>PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ClientToServer));
                WirePacket frame;
                if(malformed)
                {
                    Check.True(!candidates.Any(probe.Accepts));
                    frame=PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ClientToServer);
                }
                else
                {
                    frame=candidates.First(probe.Accepts);
                    if(linked)Check.Bytes(request,frame.Body);
                    else Check.Equal(11+request[7],frame.Body.Length);
                }
                await handler.HandleAsync(frame,new RouteContext(owner,sender.Send,(_,_)=>ValueTask.CompletedTask){ChannelId=channel},default);
            }
            if(linked)
            {
                async Task Reject(byte[] request,bool malformed)
                {
                    await Send(1,request,malformed);
                    Check.Equal(0,other.Out.Count);
                    var reply=sender.Frames().Single();
                    Check.True(reply is {Class:1,Opcode:416}&&reply.Body[0]==0);
                    await f.ColdUnchanged(f.Assets);
                }
                int count=11+first[7];
                // C416 除了喇叭还发送带物品的普通聊天、私聊与公会消息。
                // 原生 N356/N357 的链接紧跟正文，无喇叭扣费，保留物品末端的零。
                byte[] Display(byte kind)
                {
                    var w=new PacketWriter().U8(kind).U16(2).U32(0).Raw(first.AsSpan(7,count-7));
                    if(kind==38)w.Block("Test"u8).U8(7);
                    return w.Raw(first.AsSpan(count)).Bytes();
                }
                await Send(10,Display(3));
                Check.Bytes(new PacketWriter().U8(3).U16(1).U8(0).Raw(first.AsSpan(7)).U32(0).Bytes(),
                    sender.Frames().Single(f=>f.Opcode==356).Body);
                Check.True(sender.Frames().Single(f=>f.Class==1) is {Opcode:416,Body:[1]});
                Check.Equal(0,other.Out.Count);
                await Send(11,Display(38));
                Check.Bytes(new PacketWriter().U8(38).U8(0).Block("GmTest"u8).U8(7).Raw(first.AsSpan(7)).U32(0).Bytes(),
                    sender.Frames().Single(f=>f.Opcode==357).Body);
                Check.Bytes(new PacketWriter().U8(38).U8(0).Block("GmTest"u8).U8(1).Raw(first.AsSpan(7)).U32(0).Bytes(),
                    other.Frames().Single(f=>f.Opcode==357).Body);
                world.GuildMembersOf=_=>[1,2];
                await Send(12,Display(6));
                Check.Bytes(new PacketWriter().U8(6).U16(1).U8(0).Raw(first.AsSpan(7)).Block("GmTest"u8).Bytes(),
                    other.Frames().Single(f=>f.Opcode==356).Body);
                Check.True(sender.Frames().Single(f=>f.Class==1) is {Opcode:416,Body:[1]});
                world.GuildMembersOf=null;
                var wrongGear=Display(38);wrongGear[wrongGear.Length-206+12]++;
                await Reject(wrongGear,false);
                await Reject(Display(3)[..^8],true);
                await f.ColdUnchanged(f.Assets);
                await Reject(first[..^8],true);
                foreach(int index in new[]{11,count-1,count})
                {
                    var invalid=first.ToArray();invalid[index]=0;
                    await Reject(invalid,true);
                }
                // Unknown template, or a real template with a different roll, upgrade or durability.
                foreach(int offset in new[]{4,8,12,14})
                {
                    var invalid=first.ToArray();invalid[count+1+offset]++;
                    await Reject(invalid,false);
                }
            }
            byte[] wrong=first.ToArray();wrong[3]++;
            await Send(1,wrong);Check.Equal(0,other.Out.Count);Check.Equal((byte)0,sender.Frames().Single().Body[0]);
            foreach(byte mismatch in new byte[]{11,12,13,61}.Where(m=>m!=mode))
            {
                wrong=first.ToArray();wrong[0]=mismatch;
                await Send(1,wrong);
                Check.Equal(0,other.Out.Count);
                Check.Equal((byte)0,sender.Frames().Single().Body[0]);
            }
            foreach(ushort sequence in new ushort[]{2,3})
            {
                var body=sequence==2?first:last;
                if(sequence==3)
                {
                    await world.DisconnectAsync(owner,default);
                    foreach(var excluded in new[]{LocalChannelCatalog.WeiyangId,LocalChannelCatalog.EvildomWarId})
                    {
                        channel=excluded;
                        await world.RegisterAsync(owner,sender.Send,null,channel,"local",1,default);
                        await Send(sequence,body);
                        Check.Equal((byte)0,sender.Frames().Single().Body[0]);Check.Equal(0,other.Out.Count);
                        await world.DisconnectAsync(owner,default);
                    }
                    channel=34;
                    await world.RegisterAsync(owner,sender.Send,null,channel,"local",1,default);
                    Check.True(!(await world.OnlinePeersAsync(default)).Any(p=>p.Session==owner));
                    profile[4]=(byte)channel;
                    await world.EnterTownAsync(owner,sender.View() with {Channel=(byte)channel},profile,default);
                    Check.True((await world.OnlinePeersAsync(default)).Any(p=>p.Session==owner&&p.Channel==channel));
                }
                await Send(sequence,body);
                var frames=sender.Frames();
                Check.True(frames.Select(p=>(p.Class,p.Opcode)).SequenceEqual(new (byte,ushort)[]{(0,notice),(0,14),(1,opcode)}));
                Check.Equal(mode,frames[0].Body[0]);
                Check.Equal((byte)channel,frames[0].Body[3]);
                if(linked)
                    Check.Bytes(new PacketWriter().U8(mode).U16(LocalChannelInformationPackets.ServerGroup).U8((byte)channel)
                        .U16(1).Block("GmTest"u8).Raw(body.AsSpan(7)).Block(System.Text.Encoding.GetEncoding(936).GetBytes("本地冒险团")).Bytes(),
                        frames[0].Body);
                if(local&&channel!=19)Check.Equal(0,other.Out.Count);
                else
                {
                    var received=other.Frames().Single();
                    Check.True(received.Class==0&&received.Opcode==notice);
                    Check.Bytes(frames[0].Body,received.Body);
                }
                Check.Bytes(Hex("01000000000000000000000000000000"),frames[2].Body);
                Check.Bytes(new PacketWriter().U8(0).U16(1).U16(slot).U32(sequence==2?template:uint.MaxValue).Bytes(),frames[1].Body[..9]);
                if(sequence==2)Check.Bytes(Hex("01000000"),frames[1].Body[9..13]);
                var account=owner.Snapshot.Get<LocalAccountSnapshot>()!;
                var persisted=await f.Store.ReadAssetsAsync(account,default);
                Check.Equal(links.Length+3-(int)sequence,persisted.Items.Length);
                foreach(var original in f.Assets.Items.Where(row=>row.Slot!=slot))
                    Check.True(LocalItemRules.Same(original,persisted.Items.Single(row=>row.InstanceId==original.InstanceId)));
                await Send(sequence,body);Check.Equal(0,other.Out.Count);
                Check.Equal((byte)0,sender.Frames().Single().Body[0]);
                Check.True(LocalItemRules.SameAssets(persisted,await f.Store.ReadAssetsAsync(account,default)));
            }
        }
        finally{NativeGameCodec.Enabled=native;}
    }
}
