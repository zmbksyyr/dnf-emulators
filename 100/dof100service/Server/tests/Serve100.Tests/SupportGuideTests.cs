using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static class SupportGuideTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Native C63 preserves saved purchase limits and C120 keeps the character replacement state",AccountProjection);
        yield return("Support C1758 action 8 retains both N1810 sections across login and refuses uncommitted claims",Guides);
    }

    private sealed class Seed(QuestCinematicTests.Fixture f):ICommandExecutor
    {
        private readonly LocalEntryExecutor _entry=new(f.Store,new LocalEntryTests.SyntheticTemplates());
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand
                ?ValueTask.FromResult(new CommandEffect("Seed",new LocalAssetsOutcome(LocalAssetsStatus.Projected,
                    f.Account,f.Assets,Apply:true,ApplyAccount:true)))
                :_entry.ExecuteAsync(command,context,token);
    }

    private sealed class ProjectionReply:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            if(packet.Opcode==63)return new("LocalEntryAccountInfo");
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,1141,packet.Sequence,
                LocalClassChangePackets.ReplacementState(2,50)),token);
            return new("LocalEntryTownLoading");
        }
    }
    private static async Task AccountProjection()
    {
        bool wasNative=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            var f=await QuestCinematicTests.Fixture.Create("account-projection");
            await using var owner=new GameSession(8,new Seed(f));
            await f.Reconnect(owner.Id);
            f.Assets=f.Assets with {CashPurchases=f.Assets.CashPurchases.SetItem(310,new(LocalCashPurchaseLimits.WeekStart(DateTimeOffset.UtcNow),1))};
            await owner.SubmitAsync(new ObserveFrameCommand("Seed"));
            var frames=new List<WirePacket>();
            var context=new RouteContext(owner,(bytes,_)=>
            {
                frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            },(_,_)=>ValueTask.CompletedTask){CashPurchaseLimits=new Dictionary<uint,uint>{{310,3}}};
            var inner=new ProjectionReply();
            var routes=NativeFinishedModule.Routes(new ushort[]{63,120}.Select(op=>
                new KeyValuePair<RouteKey,IFrameHandler>(new(TransportKind.Game,PacketDirection.ClientToServer,1,op),inner)));
            foreach(var pair in routes.Where(p=>p.Key.Opcode is 63 or 120))
            {
                var raw=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,pair.Key.Opcode,1,[]);
                await pair.Value.HandleAsync(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ClientToServer),context,default);
            }
            Check.Bytes([2,50,0,0,0,0],frames.Single(p=>p.Opcode==1141).Body);
            if(NativeFinishedModule.FirstLoginMode)
            {
                var limits=frames.Single(p=>p.Opcode==851).Body;
                Check.Bytes(LocalCommerceModule.CashLimitsPacket(f.Assets,context.CashPurchaseLimits),limits);
                Check.Equal(2u,BitConverter.ToUInt32(limits,12));
            }
        }
        finally{NativeGameCodec.Enabled=wasNative;}
    }
    private static async Task Guides()
    {
        var f=await QuestCinematicTests.Fixture.Create("support-guide");
        await using var owner=new GameSession(8,new Seed(f));
        await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("Seed"));
        var original=f.Facts();
        var before=NativeClientViewFlags.Path;
        var previousDigestFile=NativeClientViewFlags.ShowStoryDigestFile;
        bool wasNative=NativeGameCodec.Enabled;
        var path=Path.Combine(Program.Work,"support-"+Guid.NewGuid().ToString("N")+".json");
        try
        {
            NativeClientViewFlags.Path=path;
            var showDigest=NativeClientViewFlags.ShowStoryDigestFile=path+".show-story-digest";
            NativeGameCodec.Enabled=true;
            var handler=NativeFinishedModule.Routes([]).Single(p=>p.Key.Opcode==1758).Value;
            var push=NativeFinishedTemplates.AfterBootstrap.Single(p=>p.Opcode==1810);
            var frames=new List<WirePacket>();
            var context=new RouteContext(owner,(bytes,_)=>
            {
                frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            },(_,_)=>ValueTask.CompletedTask);
            async Task<string> View(ushort op,params byte[] body)
            {
                var raw=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,op,701,body);
                var packet=PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ClientToServer);
                var h=NativeFinishedModule.Routes([]).Single(p=>p.Key.Opcode==op).Value;
                return (await h.HandleAsync(packet,context,default)).Outcome;
            }
            var expected=new byte[576];
            async Task Run(int action,int index,bool success)
            {
                frames.Clear();
                var body=new PacketWriter().Raw(new byte[13]).I32(action).I32(index).Bytes();
                body[0]=0xFA;body[12]=0x11;
                var raw=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,1758,700,[..body,0,0,0]);
                var packet=NativeGameCodec.LengthCandidates(raw)
                    .Select(c=>PacketCodec.Decode(c,TransportKind.Game,PacketDirection.ClientToServer))
                    .First(p=>BodyProbes.For(1758)!.Accepts(p));
                Check.Bytes(body,packet.Body);
                await handler.HandleAsync(packet,context,default);
                Check.Equal(success?2:1,frames.Count);
                Check.Equal(((byte)1,(ushort)1758,(ushort)700),(frames[0].Class,frames[0].Opcode,frames[0].Sequence));
                Check.Bytes(success?[1,..new byte[12]]:[0,1,..new byte[11]],frames[0].Body);
                if(success)
                {
                    expected[index]=1;
                    Check.Equal(((byte)0,(ushort)1810,(ushort)700),(frames[1].Class,frames[1].Opcode,frames[1].Sequence));
                    Check.Bytes(expected,frames[1].Body);
                }
                Check.Bytes(expected,NativeFinishedModule.PushBody(push,f.Account));
            }
            await Run(4,102,false);await Run(8,-1,false);await Run(8,64,false);
            Check.True(!File.Exists(path));
            var digest=NativeFinishedTemplates.AfterSelect.Single(p=>p.Opcode==1370);
            var level=(uint)f.Account.Selected!.Level;
            var expectedDigest=new byte[16];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(expectedDigest,level);
            Check.Bytes(expectedDigest,NativeFinishedModule.PushBody(digest,f.Account));
            Check.Bytes(new byte[16],digest.Body);
            Check.Bytes(new byte[16],NativeFinishedModule.PushBody(digest,f.Account with {Selected=null}));
            Check.True(!File.Exists(path));
            File.WriteAllText(showDigest,"");
            Check.Bytes(new byte[16],NativeFinishedModule.PushBody(digest,f.Account));
            await Run(8,35,true);await Run(8,11,true);await Run(8,11,true);await Run(8,63,true);
            Check.Equal("NativeUiGuideSaved",await View(495,38,0,0,0,0,0,0,0));
            Check.Equal("NativeStoryDigestSaved",await View(1438));
            NativeClientViewFlags.Path="";NativeClientViewFlags.Path=path;
            var guides=new byte[]{1,16,0,0,0,0,0,0};
            var marked=NativeClientViewFlags.UiGuides(guides,f.Account);
            Check.Bytes([2,16,38,0,0,0,0,0],marked);
            Check.Equal((uint)f.Account.Selected!.Level,BitConverter.ToUInt32(NativeClientViewFlags.StoryDigest(new byte[8],f.Account)));
            var higher=f.Account.Selected with {Level=(byte)(level+1)};
            var upgraded=f.Account with {Selected=higher,Characters=[higher]};
            File.Delete(showDigest);
            Check.Equal(level+1,BitConverter.ToUInt32(NativeFinishedModule.PushBody(digest,upgraded)));
            File.WriteAllText(showDigest,"");
            Check.Bytes(expectedDigest,NativeFinishedModule.PushBody(digest,upgraded));
            Check.Bytes(expected,NativeFinishedModule.PushBody(push,f.Account));
            Check.Bytes(new byte[576],NativeFinishedModule.PushBody(push,f.Account with {Account="other"}));
            var other=f.Account.Selected! with {Id=99};
            Check.Bytes(expected,NativeFinishedModule.PushBody(push,f.Account with {Selected=other,Characters=[other]}));
            Check.Bytes(guides,NativeClientViewFlags.UiGuides(guides,f.Account with {Selected=other,Characters=[other]}));
            var template=new byte[576];template[64]=1;template[^1]=1;
            var preserved=NativeClientViewFlags.SupportGuides(template,f.Account);
            Check.Bytes(template[64..],preserved[64..]);
            Check.Equal(original,f.Facts());
            Directory.CreateDirectory(path+".tmp");
            Check.Equal("NativeUiGuideIgnored",await View(495,39));
            Check.Bytes(marked,NativeClientViewFlags.UiGuides(guides,f.Account));
            await Run(8,42,false);
            Check.Equal(original,f.Facts());
            NativeClientViewFlags.Path=path+".invalid";
            File.WriteAllText(NativeClientViewFlags.Path,"{");
            Check.Equal("NativeStoryDigestIgnored",await View(1438));
            Check.Bytes(new byte[8],NativeClientViewFlags.StoryDigest(new byte[8],f.Account));
            Array.Clear(expected);
            await Run(8,42,false);
            Check.Equal("{",File.ReadAllText(NativeClientViewFlags.Path));
        }
        finally{NativeClientViewFlags.ShowStoryDigestFile=previousDigestFile;NativeClientViewFlags.Path=before;NativeGameCodec.Enabled=wasNative;}
    }
}
