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
        Check.True(LocalMegaphonePackets.TryServer(body,out var slot,out var message));
        Check.Equal((ushort)66,slot);
        Check.Bytes(Hex("3D0100220100090000006175746F66696E303114000000B2E2CAD4B7FECEF1C6F7C0AEB0C86162633132330A000000B1BEB5D8C3B0CFD5CDC5"),
            LocalMegaphonePackets.Notice(1,34,1,"autofin01",message,"本地冒险团"));
        foreach(var (index,value) in new (int,byte)[]{(1,1),(3,121),(7,30),(11,0),(11,10),(11,60),(31,1)})
        {
            byte[] invalid=body.ToArray();invalid[index]=value;
            Check.True(!LocalMegaphonePackets.TryServer(invalid,out _,out _));
        }
        await using var world=new LocalPartyWorld(Options(),Server(),NullLogger.Instance);
        var exec=new HornOwner();
        var sender=new Peer(1,"GmTest",38,1,executor:exec);
        var other=new Peer(2,"Test",39,0,executor:new PartyExecutor());
        await using var owner=sender.Session;await using var guest=other.Session;
        var f=exec.Source=await LocalGmGameTests.New("megaphone",owner.Id);
        var item=new LocalItemTemplate(490709218,LocalItemKind.Stackable,65,120,ushort.MaxValue,100,0,50,1,new('A',64));
        await f.Save(f.Account.Selected! with {Level=50},f.Assets with
            {Items=[new(Guid.Empty,item,2,0,66,new(0,0),[..new byte[119]],[])]});
        await owner.SubmitAsync(new ObserveFrameCommand("Boot"));await guest.SubmitAsync(new Select(2));
        await Register(world,sender,1,"local");await Register(world,other,2,"other");
        byte[] profile=new byte[180];profile[0]=0;profile[1]=1;profile[2]=1;profile[4]=19;profile[145]=1;profile[147]=6;
        "GmTest"u8.CopyTo(profile.AsSpan(151));
        await world.EnterTownAsync(owner,sender.View(),profile,default);
        await Enter(world,other);
        var handler=new LocalPartyWorldModule(world);
        int channel=19;
        async Task Send(ushort sequence,byte[] request)
        {
            sender.Clear();other.Clear();
            var raw=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,17,sequence,request);
            var frame=NativeGameCodec.LengthCandidates(raw)
                .Select(bytes=>PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ClientToServer)).First(handler.Accepts);
            Check.Equal(31,frame.Body.Length);
            await handler.HandleAsync(frame,new RouteContext(owner,sender.Send,(_,_)=>ValueTask.CompletedTask){ChannelId=channel},default);
        }
        bool native=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            byte[] wrong=body.ToArray();wrong[3]=67;
            await Send(1,wrong);Check.Equal(0,other.Out.Count);Check.Equal((byte)0,sender.Frames().Single().Body[0]);
            foreach(ushort sequence in new ushort[]{2,3})
            {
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
                }
                await Send(sequence,body);
                var frames=sender.Frames();
                Check.True(frames.Select(p=>p.Opcode).SequenceEqual(new ushort[]{118,14,17}));
                Check.Equal((byte)channel,frames[0].Body[3]);
                Check.Bytes(frames[0].Body,other.Frames().Single().Body);
                Check.Bytes(Hex("01000000000000000000000000000000"),frames[2].Body);
                Check.Bytes(Hex(sequence==2?"0001004200E2A03F1D01000000":"0001004200FFFFFFFF"),
                    frames[1].Body[..(sequence==2?13:9)]);
                var account=owner.Snapshot.Get<LocalAccountSnapshot>()!;
                var persisted=await f.Store.ReadAssetsAsync(account,default);
                Check.Equal(3-(int)sequence,persisted.Items.Length);
                await Send(sequence,body);Check.Equal(0,other.Out.Count);
                Check.Equal((byte)0,sender.Frames().Single().Body[0]);
                Check.True(LocalItemRules.SameAssets(persisted,await f.Store.ReadAssetsAsync(account,default)));
            }
        }
        finally{NativeGameCodec.Enabled=native;}
    }
}
