using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static class SupportGuideTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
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

    private static async Task Guides()
    {
        var f=await QuestCinematicTests.Fixture.Create("support-guide");
        await using var owner=new GameSession(8,new Seed(f));
        await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("Seed"));
        var original=f.Facts();
        var before=NativeClientViewFlags.Path;
        bool wasNative=NativeGameCodec.Enabled;
        var path=Path.Combine(Program.Work,"support-"+Guid.NewGuid().ToString("N")+".json");
        try
        {
            NativeClientViewFlags.Path=path;
            NativeGameCodec.Enabled=true;
            var handler=NativeFinishedModule.Routes([]).Single(p=>p.Key.Opcode==1758).Value;
            var push=NativeFinishedTemplates.AfterBootstrap.Single(p=>p.Opcode==1810);
            var frames=new List<WirePacket>();
            var context=new RouteContext(owner,(bytes,_)=>
            {
                frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            },(_,_)=>ValueTask.CompletedTask);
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
            await Run(8,35,true);await Run(8,11,true);await Run(8,11,true);await Run(8,63,true);
            NativeClientViewFlags.Path="";NativeClientViewFlags.Path=path;
            Check.Bytes(expected,NativeFinishedModule.PushBody(push,f.Account));
            Check.Bytes(new byte[576],NativeFinishedModule.PushBody(push,f.Account with {Account="other"}));
            var other=f.Account.Selected! with {Id=99};
            Check.Bytes(expected,NativeFinishedModule.PushBody(push,f.Account with {Selected=other,Characters=[other]}));
            var template=new byte[576];template[64]=1;template[^1]=1;
            var preserved=NativeClientViewFlags.SupportGuides(template,f.Account);
            Check.Bytes(template[64..],preserved[64..]);
            Check.Equal(original,f.Facts());
            Directory.CreateDirectory(path+".tmp");
            await Run(8,42,false);
            Check.Equal(original,f.Facts());
            NativeClientViewFlags.Path=path+".invalid";
            File.WriteAllText(NativeClientViewFlags.Path,"{");
            Array.Clear(expected);
            await Run(8,42,false);
            Check.Equal("{",File.ReadAllText(NativeClientViewFlags.Path));
        }
        finally{NativeClientViewFlags.Path=before;NativeGameCodec.Enabled=wasNative;}
    }
}
