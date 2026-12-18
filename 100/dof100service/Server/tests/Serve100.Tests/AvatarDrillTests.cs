using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;
namespace Serve100.Tests;
internal static class AvatarDrillTests
{
    private sealed class Catalog:ILocalAvatarDrillCatalog
    {
        public LocalAvatarDrillDefinition Source=new(new(7421,LocalItemKind.Stackable,65,120,ushort.MaxValue,10,0,1,ushort.MaxValue,new('A',64)),2);
        public LocalAvatarDrillTarget Target=new(SpecialAssetsTests.Template(LocalSpecialItemKind.Avatar) with {InitialAvatarSocketCount=2,InitialAvatarSocketLayout=new(1,2)},3);
        public LocalAvatarDrillDefinition? GetDrill(uint id)=>id==7421?Source:null;
        public LocalAvatarDrillTarget? GetTarget(uint id)=>id==100?Target:null;
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Avatar drill qualification native vectors no overwrite and complete identity",Rules);
        yield return("Avatar drill atomic debit sockets rollback forged writer and cold recovery",Storage);
        yield return("Avatar drill TCP206 ACK bags replay and unknown COMMIT owner retirement",TcpAndFaults);
        yield return("Avatar drill 206 committed sockets before ACK and absolute source after ACK in both layouts",CommittedFrames);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual PVF7421 action2 and rare two/three-hole layouts are prepared",Actual);}
    private static LocalAvatarDrillCommand Request()=>new(206,65,0,100);
    private static LocalSpecialAsset Avatar(LocalAccountSnapshot a)=>a.Selected!.Gameplay.SpecialAssets.Items.Single();
    private static async Task<(QuestCinematicTests.Fixture F,Catalog C)> Create()
    {
        var f=await QuestCinematicTests.Fixture.Create("avatar-drill");var c=new Catalog();
        var template=SpecialAssetsTests.Template(LocalSpecialItemKind.Avatar);
        var grant=LocalGiftSpecialRewards.Avatar(new(template,ImmutableDictionary<byte,ushort>.Empty.Add(2,ushort.MaxValue)),2,DateTimeOffset.UtcNow);
        var profile=LocalSpecialAssetsRules.PlanGrant(f.Account.Selected!.Gameplay,[grant]);
        var assets=LocalAssetsRules.PlanGrant(f.Account,f.Assets,[LocalGiftBoxRules.Grant(c.Source.Source,3,DateTimeOffset.UtcNow)]);
        // Exercise the inventory source used by the wire vector; acquisition now prefers quick slots.
        assets=assets with {Items=assets.Items.Select(x=>x with {Slot=65}).ToImmutableArray()};
        using var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected with {Gameplay=profile},assets,default);
        write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;return(f,c);
    }
    private static LocalAvatarDrillPlan Plan(QuestCinematicTests.Fixture f,Catalog c)=>LocalAvatarDrillRules.Plan(f.Account,f.Assets,Request(),c,DateTimeOffset.UtcNow.ToUnixTimeSeconds());
    private static async Task Rules()
    {
        Check.Equal(((ushort)0,100u,(ushort)65),LocalAvatarDrillPackets.Read([0,0,100,0,0,0,65,0]));
        Check.Bytes([1,0,0,65,0],LocalAvatarDrillPackets.Accepted(0,65));Check.Bytes([0,0,0],LocalAvatarDrillPackets.Rejected());
        foreach(byte[] bad in new byte[][]{[0,0,100,0,0,0,65],[0,0,100,0,0,0,65,0,0],[0,0,100,0,0,0,65,0,0xFF],[224,1,100,0,0,0,65,0]})Check.Throws<ProtocolException>(()=>LocalAvatarDrillPackets.Read(bad));
        var(f,c)=await Create();var original=Avatar(f.Account);var plan=Plan(f,c);
        byte[] expected=Convert.FromHexString("0100FFFFFFFF0200FFFFFFFF000000000000000000000000000000000000");
        Check.Bytes(expected,Avatar(f.Account with {Selected=plan.Character}).Avatar!.Sockets.ToArray());
        Check.True(LocalSpecialAssetsRules.Same(original with {Avatar=original.Avatar! with {Sockets=expected.ToImmutableArray()}},Avatar(f.Account with {Selected=plan.Character})));
        Check.Equal(2u,plan.Assets.Items.Single().Count);LocalAvatarDrillRules.ValidatePlan(f.Account,f.Assets,plan);
        Check.Throws<InvalidDataException>(()=>LocalAvatarDrillRules.Plan(f.Account,f.Assets,Request() with {AvatarTemplate=101},c,DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
        foreach(byte grade in new byte[]{0,1,2,4}){c.Target=c.Target with {Grade=grade};Check.Throws<InvalidDataException>(()=>Plan(f,c));}c.Target=c.Target with {Grade=3};
        var account=f.Account;
        foreach(var altered in new[]{original with {Attributes=original.Attributes with {Locked=true}},original with {Avatar=original.Avatar! with {Sockets=expected.ToImmutableArray()}},original with {Avatar=original.Avatar! with {Sockets=[0,0,1,0,0,0]}},original with {Attributes=original.Attributes with {ExpiresAt=1}}})
        {
            f.Account=account with {Selected=account.Selected! with {Gameplay=account.Selected.Gameplay with {SpecialAssets=account.Selected.Gameplay.SpecialAssets with {Items=[altered]}}}};
            Check.Throws<InvalidDataException>(()=>Plan(f,c));
        }
    }
    private static async Task Storage()
    {
        var(f,c)=await Create();c.Target=c.Target with {Template=c.Target.Template with {InitialAvatarSocketCount=3,InitialAvatarSocketLayout=new(16,4,4)}};var original=Avatar(f.Account);var plan=Plan(f,c);Check.Bytes(Convert.FromHexString("1000FFFFFFFF0400FFFFFFFF0400FFFFFFFF000000000000000000000000"),Avatar(f.Account with {Selected=plan.Character}).Avatar!.Sockets.ToArray());string facts=f.Facts();var before=f.Assets;
        using(await f.Store.PrepareAvatarDrillAsync(f.Account,before,plan,default)){}Check.Equal(facts,f.Facts());
        f.Sql("CREATE TRIGGER fail_drill BEFORE UPDATE ON local_item_assets BEGIN SELECT RAISE(ABORT,'drill rollback'); END;");
        try{await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var ignored=await f.Store.PrepareAvatarDrillAsync(f.Account,before,plan,default);});}
        finally{f.Sql("DROP TRIGGER fail_drill;");}Check.Equal(facts,f.Facts());
        var forged=plan with {Character=plan.Character with {Gameplay=plan.Character.Gameplay with {SpecialAssets=plan.Character.Gameplay.SpecialAssets with {Items=[Avatar(f.Account with {Selected=plan.Character}) with {Avatar=original.Avatar! with {Sockets=[1,0,0,0,0,0]}}]}}}};
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var ignored=await f.Store.PrepareAvatarDrillAsync(f.Account,before,forged,default);});
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var ignored=await f.Store.PrepareGameplayChangeAsync(f.Account,before,plan.Character,plan.Assets,default);});
        using(var write=await f.Store.PrepareAvatarDrillAsync(f.Account,before,plan,default)){write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        Check.Equal(2u,f.Assets.Items.Single().Count);var saved=Avatar(f.Account);Check.Equal(original.InstanceId,saved.InstanceId);
        await f.Reconnect(Guid.NewGuid());Check.True(LocalSpecialAssetsRules.Same(saved,Avatar(f.Account)));Check.Equal(2u,f.Assets.Items.Single().Count);
        Check.Throws<InvalidDataException>(()=>Plan(f,c));
    }
    private sealed record Boot(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {public string Status=>"DrillBoot";public ImmutableArray<IModuleState> StateChanges=>[Account,Assets];}
    private sealed class Bootstrap(QuestCinematicTests.Fixture f,ICommandExecutor inner):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"DrillBoot"}?ValueTask.FromResult(new CommandEffect("DrillBoot",new Boot(f.Account,f.Assets))):inner.ExecuteAsync(command,context,token);
    }
    private static async Task UnknownCommit()
    {
        foreach(var fault in new[]{PotionTests.Fault.Before,PotionTests.Fault.After})
        {
            var(f,c)=await Create();var store=new PotionTests.FaultStore(f.Store){Next=fault};
            await using var owner=new GameSession(8,new Bootstrap(f,new LocalAvatarDrillExecutor(store,c,new FoundationExecutor())));
            await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("DrillBoot"));var old=f.Assets;
            Exception? error=null;try{await owner.SubmitAsync(Request());}catch(Exception ex){error=ex;}
            Check.True(ReferenceEquals(store.Cause,error));await owner.Completion.WaitAsync(TimeSpan.FromSeconds(10));
            Check.True(!owner.Snapshot.Active);Check.True(ReferenceEquals(store.Cause,owner.UncertainCommit!.Cause));
            Check.True(LocalItemRules.SameAssets(old,owner.Snapshot.Get<LocalAssetsSnapshot>()!));Check.Equal(1,store.Calls);Check.Equal(1,store.Disposals);
            await f.Reconnect(Guid.NewGuid());bool saved=fault==PotionTests.Fault.After;
            Check.Equal(saved?2u:3u,f.Assets.Items.Single().Count);
            Check.True(saved?Avatar(f.Account).Avatar!.Sockets.Length==30:Avatar(f.Account).Avatar!.Sockets.IsEmpty);
        }
    }
    private static async Task TcpAndFaults()
    {
        await UnknownCommit();var(f,c)=await Create();
        await using var owner=new GameSession(8,new Bootstrap(f,new LocalAvatarDrillExecutor(f.Store,c,new FoundationExecutor())));
        await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("DrillBoot"));
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},new RouteRegistry(LocalAvatarDrillModule.Routes((_,_)=>{})),new MemorySink(),NullLogger.Instance,()=>owner);
        await server.StartAsync();using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
        await socket.ConnectAsync(IPAddress.Loopback,server.GamePort);
        await LocalEntryTests.Send(socket,206,[0,0,100,0,0,0,65,0],206);
        Check.Equal((byte)1,(await LocalEntryTests.ReadExpected(socket,0,13,206)).Body[0]);
        Check.Bytes([1,0,0,65,0],(await LocalEntryTests.ReadExpected(socket,1,206,206)).Body);
        Check.Equal((byte)0,(await LocalEntryTests.ReadExpected(socket,0,13,206)).Body[0]);
        await LocalEntryTests.Send(socket,206,[0,0,100,0,0,0,65,0],206);await LocalEntryTests.ReadExpected(socket,0,13,206);Check.Bytes([0,0,0],(await LocalEntryTests.ReadExpected(socket,1,206,206)).Body);
        await LocalEntryTests.ReadExpected(socket,0,13,206);
        Check.Equal(2u,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Items.Single().Count);
    }
    private static async Task CommittedFrames()
    {
        bool previous=Serve100.Protocol.Native.NativeGameCodec.Enabled;
        try
        {
            foreach(bool native in new[]{false,true})
            {
                Serve100.Protocol.Native.NativeGameCodec.Enabled=native;
                var(f,c)=await Create();
                await using var owner=new GameSession(8,new Bootstrap(f,new LocalAvatarDrillExecutor(f.Store,c,new FoundationExecutor())));
                await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("DrillBoot"));
                var handler=LocalAvatarDrillModule.Routes((_,_)=>{}).Single().Value;
                var frames=new List<WirePacket>();
                var context=new RouteContext(owner,(raw,_)=>{frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
                var request=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,206,206,[0,0,100,0,0,0,65,0]),TransportKind.Game,PacketDirection.ClientToServer);
                await handler.HandleAsync(request,context,default);
                var expectedOrder=new (byte,ushort)[]{(0,13),(1,206),(0,13)};
                Check.True(frames.Select(x=>(x.Class,x.Opcode)).SequenceEqual(expectedOrder));
                int width=native?153:119;
                byte[] avatars=frames[0].Body,bag=frames[2].Body;
                Check.Bytes([1,0,0,1,0,0,0,100,0,0,0],avatars[..11]);
                Check.Bytes([30,0,0,0],avatars[(5+width)..(9+width)]);
                Check.Bytes(Convert.FromHexString("0100FFFFFFFF0200FFFFFFFF000000000000000000000000000000000000"),avatars[(9+width)..(39+width)]);
                Check.Bytes([1,0,0,65,0],frames[1].Body);
                Check.Equal(5+3*width,bag.Length);Check.Bytes([0,0,0,3,0],bag[..5]);
                Check.Bytes([65,0,0xFD,0x1C,0,0,2,0,0,0],bag[(5+2*width)..(15+2*width)]);
                string facts=f.Facts();
                frames.Clear();await handler.HandleAsync(request,context,default);
                Check.True(frames.Select(x=>(x.Class,x.Opcode)).SequenceEqual(expectedOrder));
                Check.Bytes(avatars,frames[0].Body);Check.Bytes([0,0,0],frames[1].Body);Check.Bytes(bag,frames[2].Body);
                Check.Equal(facts,f.Facts());Check.Equal(2u,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Items.Single().Count);
            }
        }
        finally{Serve100.Protocol.Native.NativeGameCodec.Enabled=previous;}
    }
    private static Task Actual()
    {
        using var provider=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));
        var catalog=new LocalAvatarDrillCatalog(provider);catalog.Prepare(5,[405560044,1690013]);
        Check.Equal((byte)2,catalog.GetDrill(7421)!.NativeRestriction);Check.Equal(10u,catalog.GetDrill(7421)!.Source.StackLimit);
        var target=catalog.GetTarget(405560044)!;Check.Equal((byte)3,target.Grade);Check.Equal((byte)2,target.Template.InitialAvatarSocketCount);
        Check.Equal(30,LocalSpecialAssetsRules.InitialAvatarSockets(target.Template).Length);
        var pants=catalog.GetTarget(1690013)!;Check.Equal((byte)3,pants.Grade);Check.Equal((byte)3,pants.Template.InitialAvatarSocketCount);
        Check.Bytes(Convert.FromHexString("1000FFFFFFFF0400FFFFFFFF0400FFFFFFFF000000000000000000000000"),LocalSpecialAssetsRules.InitialAvatarSockets(pants.Template).ToArray());return Task.CompletedTask;
    }
}
