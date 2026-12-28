using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;
namespace Serve100.Tests;
internal static class EmblemCompoundTests
{
    private sealed class Catalog:ILocalEmblemCompoundCatalog
    {
        public LocalItemTemplate Input=new(2500026,LocalItemKind.Stackable,289,360,ushort.MaxValue,1000,0,1,ushort.MaxValue,new('A',64)){PvfGiftItem=true};
        public LocalItemTemplate Output=new(2550037,LocalItemKind.Stackable,289,360,ushort.MaxValue,1000,0,1,ushort.MaxValue,new('B',64)){PvfGiftItem=true};
        public LocalEmblemCompoundSource? Source(uint id)=>id==Input.TemplateId?new(Input,2):null;
        public LocalEmblemCompoundDefinition? Recipe(int grade,int count)=>grade!=2||count is <2 or >5?null:
            new(100,ImmutableDictionary<uint,LocalEmblemCompoundNode>.Empty.Add(100,new(null,[new(1,[new(1,new(Output.TemplateId,1,Output))])])).Add(Output.TemplateId,new(Output,[])));
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Emblem compound independent request reply vectors and aggregate source guards",Rules);
        yield return("Emblem compound SQLite writer revalidation rollback commit and cold restoration",Storage);
        yield return("Emblem compound real TCP native ACK authoritative inventory and semantic replay",()=>Tcp(false));
        yield return("Emblem compound real TCP reward in high emblem slot345 retains connection and committed result",()=>Tcp(true));
        yield return("Emblem compound exhausted source replay restores committed inventory without a second success callback",ExhaustedReplay);
        yield return("Emblem compound uncertain COMMIT before and after retires owner and restores actual assets",UnknownCommit);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual emblem compound five gorgeous and two platinum inputs preserve PVF emblem and fragment rewards",Actual);}
    private static LocalEmblemCompoundCommand Request(int count=5)=>new(256,Enumerable.Repeat(new LocalEmblemCompoundInput(289,2500026),count).ToImmutableArray());
    private static async Task<(QuestCinematicTests.Fixture F,Catalog C)> Create(bool high=false,uint count=8)
    {
        var f=await QuestCinematicTests.Fixture.Create("emblem-compound");var c=new Catalog();
        var grants=new List<LocalAssetGrant>{LocalGiftBoxRules.Grant(c.Input,count,DateTimeOffset.UtcNow)};
        if(high)grants.AddRange(Enumerable.Range(0,55).Select(i=>LocalGiftBoxRules.Grant(c.Input with {TemplateId=checked((uint)(2600000+i))},1,DateTimeOffset.UtcNow)));
        var next=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],grants.ToImmutableArray(),new());
        using var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default);
        write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;return(f,c);
    }
    private static LocalEmblemCompoundPlan Plan(QuestCinematicTests.Fixture f,Catalog c,LocalEmblemCompoundCommand? request=null)=>
        LocalEmblemCompoundRules.Plan(f.Account,f.Assets,request??Request(),c,DateTimeOffset.UtcNow.ToUnixTimeSeconds(),123);
    private static async Task Rules()
    {
        var rows=LocalEmblemCompoundPackets.Read(Convert.FromHexString("05BA2526002101BA2526002101BA2526002101BA2526002101BA2526002101"));
        Check.Equal(5,rows.Length);Check.True(rows.All(r=>r.Slot==289&&r.Template==2500026));
        Check.Bytes(Convert.FromHexString("010115E9260001000000"),LocalEmblemCompoundPackets.Accepted([(2550037,1)]));
        foreach(var body in new byte[][]{[],[1],Convert.FromHexString("01BA2526002101"),Convert.FromHexString("02BA2526002101"),
            Convert.FromHexString("02000000002101000000002101"),Convert.FromHexString("02BA2526002101BA2526002101FF")})
            Check.Throws<ProtocolException>(()=>LocalEmblemCompoundPackets.Read(body));
        var(f,c)=await Create();var plan=Plan(f,c);Check.Equal(3u,plan.Assets.Items.Single(i=>i.Template.TemplateId==c.Input.TemplateId).Count);
        Check.Equal(1u,plan.Assets.Items.Single(i=>i.Template.TemplateId==c.Output.TemplateId).Count);Check.Equal(f.Assets.Gold,plan.Assets.Gold);
        Check.True(LocalEmblemCompoundRules.SameRequest(Request(),Request()));
        Check.Throws<InvalidDataException>(()=>Plan(f,c,Request(1)));
        Check.Throws<InvalidDataException>(()=>Plan(f,c,new(256,[new(289,123),new(289,123)])));
        var source=f.Assets.Items.Single(i=>i.Template.TemplateId==c.Input.TemplateId);
        var shortBag=LocalItemRules.WithItems(f.Assets,[source with {Count=4}]);
        Check.Throws<InvalidDataException>(()=>LocalEmblemCompoundRules.Plan(f.Account,shortBag,Request(),c,DateTimeOffset.UtcNow.ToUnixTimeSeconds(),123));
        var locked=LocalItemRules.WithItems(f.Assets,[source with {Attributes=source.Attributes with {Locked=true}}]);
        Check.Throws<InvalidDataException>(()=>LocalEmblemCompoundRules.Plan(f.Account,locked,Request(),c,DateTimeOffset.UtcNow.ToUnixTimeSeconds(),123));
        Check.Throws<InvalidDataException>(()=>LocalEmblemCompoundRules.ValidatePlan(f.Account,f.Assets,plan with {Assets=plan.Assets with {Gold=plan.Assets.Gold+1}}));
        Check.Throws<InvalidDataException>(()=>LocalEmblemCompoundRules.ValidatePlan(f.Account,f.Assets,plan with {Rewards=[new(2550037,2)]}));
        c.Output=c.Input;var same=Plan(f,c);Check.Equal(4u,same.Assets.Items.Single(i=>i.Template.TemplateId==c.Input.TemplateId).Count);
        Check.Bytes(Convert.FromHexString("0101BA25260001000000"),LocalEmblemCompoundPackets.Accepted(same.Rewards.Select(r=>(r.Template,r.Count))));
    }
    private static async Task Storage()
    {
        var(f,c)=await Create();await BattlePassWorkshopTests.Enable(f);string before=f.Facts();var plan=Plan(f,c);
        using(var abandoned=await f.Store.PrepareEmblemCompoundAsync(f.Account,f.Assets,plan,default)){}
        Check.Equal(before,f.Facts());
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var forged=await f.Store.PrepareEmblemCompoundAsync(f.Account,f.Assets,plan with {Assets=plan.Assets with {Gold=plan.Assets.Gold+1}},default);});
        Check.Equal(before,f.Facts());
        using(var write=await f.Store.PrepareEmblemCompoundAsync(f.Account,f.Assets,plan,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var reward=f.Assets.Items.Single(i=>i.Template.TemplateId==c.Output.TemplateId);Check.True(reward.InstanceId!=Guid.Empty);
        await f.Reconnect(Guid.NewGuid());Check.Equal(3u,f.Assets.Items.Single(i=>i.Template.TemplateId==c.Input.TemplateId).Count);
        BattlePassWorkshopTests.Verify(f.Account,f.Assets,emblems:1);
        Check.Equal(reward.InstanceId,f.Assets.Items.Single(i=>i.Template.TemplateId==c.Output.TemplateId).InstanceId);
    }
    private sealed record Boot(QuestCinematicTests.Fixture F):IModuleOutcome
    {public string Status=>"CompoundBoot";public ImmutableArray<IModuleState> StateChanges=>[F.Account,F.Assets];}
    private sealed class Bootstrap(QuestCinematicTests.Fixture f,ICommandExecutor inner):ICommandExecutor
    {public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)=>command is ObserveFrameCommand {Name:"CompoundBoot"}
        ?ValueTask.FromResult(new CommandEffect("CompoundBoot",new Boot(f))):inner.ExecuteAsync(command,context,token);}
    private static async Task Tcp(bool high)
    {
        var(f,c)=await Create(high);await using var owner=new GameSession(8,new Bootstrap(f,new LocalEmblemCompoundExecutor(f.Store,c,new FoundationExecutor())));
        await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("CompoundBoot"));
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},new RouteRegistry(LocalEmblemCompoundModule.Routes(_=>{})),new MemorySink(),NullLogger.Instance,()=>owner);
        await server.StartAsync();using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};using var cancel=deadline.Token.Register(socket.Dispose);
        await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
        byte[] request=Convert.FromHexString("05BA2526002101BA2526002101BA2526002101BA2526002101BA2526002101");
        await LocalEntryTests.Send(socket,256,request,256);Check.Bytes(Convert.FromHexString("010115E9260001000000"),(await LocalEntryTests.ReadExpected(socket,1,256,256)).Body);
        await LocalEntryTests.ReadExpected(socket,0,13,256);
        if(high)Check.Equal((ushort)345,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Items.Single(i=>i.Template.TemplateId==c.Output.TemplateId).Slot);
        await LocalEntryTests.Send(socket,256,request,256);Check.Bytes([0,0,0],(await LocalEntryTests.ReadExpected(socket,1,256,256)).Body);
        await LocalEntryTests.ReadExpected(socket,0,13,256);Check.Equal(3u,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Items.Single(i=>i.Template.TemplateId==c.Input.TemplateId).Count);
    }
    private static async Task ExhaustedReplay()
    {
        bool previous=Serve100.Protocol.Native.NativeGameCodec.Enabled;
        try
        {
            foreach(bool native in new[]{false,true})
            {
                Serve100.Protocol.Native.NativeGameCodec.Enabled=native;
                var(f,c)=await Create(count:5);
                await using var owner=new GameSession(8,new Bootstrap(f,new LocalEmblemCompoundExecutor(f.Store,c,new FoundationExecutor())));
                await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("CompoundBoot"));
                int preparations=0;
                var handler=LocalEmblemCompoundModule.Routes(_=>preparations++).Single().Value;
                var frames=new List<WirePacket>();
                var context=new RouteContext(owner,(raw,_)=>{frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
                var request=Convert.FromHexString("05BA2526002101BA2526002101BA2526002101BA2526002101BA2526002101");
                WirePacket Packet(ushort seq,byte[] body)=>PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,256,seq,body),TransportKind.Game,PacketDirection.ClientToServer);
                await handler.HandleAsync(Packet(256,request),context,default);
                Check.True(frames.Select(x=>(x.Class,x.Opcode)).SequenceEqual(new (byte,ushort)[]{(1,256),(0,13)}));
                Check.Bytes(Convert.FromHexString("010115E9260001000000"),frames[0].Body);
                int width=native?153:119;var bag=frames[1].Body;
                Check.Equal(5+3*width,bag.Length);Check.Bytes([0,0,0,3,0],bag[..5]);
                Check.Bytes(Convert.FromHexString("210115E9260001000000"),bag[(5+2*width)..(15+2*width)]);
                var saved=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
                Check.Equal(c.Output.TemplateId,saved.Items.Single().Template.TemplateId);
                string facts=f.Facts();
                frames.Clear();await handler.HandleAsync(Packet(256,request),context,default);
                Check.True(frames.Select(x=>(x.Class,x.Opcode)).SequenceEqual(new (byte,ushort)[]{(1,256),(0,13)}));
                Check.Bytes([0,0,0],frames[0].Body);Check.Bytes(bag,frames[1].Body);
                foreach(var other in new[]{Packet(257,request),Packet(256,Convert.FromHexString("02BA2526002101BA2526002101"))})
                {
                    frames.Clear();await handler.HandleAsync(other,context,default);
                    Check.Equal((ushort)256,frames.Single().Opcode);Check.Bytes([0,0,0],frames[0].Body);
                }
                Check.Equal(1,preparations);Check.Equal(facts,f.Facts());
                Check.True(LocalItemRules.SameAssets(saved,await f.Store.ReadAssetsAsync(owner.Snapshot.Get<LocalAccountSnapshot>()!,default)));
            }
        }
        finally{Serve100.Protocol.Native.NativeGameCodec.Enabled=previous;}
    }
    private static async Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalEmblemCompoundCatalog(resources,new LocalPlayerMailPolicy(resources,new LocalPvfItemTemplates(resources)));catalog.Prepare([2500026,2540089,10094958]);
        Check.Equal(2,catalog.Source(2500026)!.Grade);Check.Equal(4,catalog.Source(2540089)!.Grade);Check.Equal(4,catalog.Source(10094958)!.Grade);
        foreach(var pair in new[]{(2,5),(4,2)})
        {
            var recipe=catalog.Recipe(pair.Item1,pair.Item2)!;Check.True(recipe.Root!=0);Check.True(recipe.Nodes.Count>1);
            Check.True(recipe.Nodes.Values.Where(n=>n.Leaf is not null).All(n=>LocalEmblemRules.IsEmblem(n.Leaf!)||n.Leaf!.TemplateId==490706607));
        }
        Check.True(catalog.Recipe(4,5) is null);
        Check.Equal(490704928u,catalog.GuildRecipe(1,2,2)!.Root);
        Check.Equal(490704955u,catalog.GuildRecipe(4,2,5)!.Root);
        Check.True(catalog.GuildRecipe(5,2,2) is null&&catalog.GuildRecipe(4,4,5) is null);
        Check.Equal(490701282u,catalog.Recipe(2,2)!.Root);
        var f=await QuestCinematicTests.Fixture.Create("actual-emblem-compound");
        var next=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],new uint[]{2500026,2540089,10094958}
            .Select(id=>LocalGiftBoxRules.Grant(catalog.Source(id)!.Template,8,DateTimeOffset.UtcNow)).ToImmutableArray(),new());
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        LocalEmblemCompoundInput Row(uint id)=>new(f.Assets.Items.Single(i=>i.Template.TemplateId==id).Slot,id);
        bool fragments=false;long time=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        foreach(var request in new[]{new LocalEmblemCompoundCommand(257,Enumerable.Repeat(Row(2500026),5).ToImmutableArray()),new(258,[Row(2540089),Row(10094958)])})
        {
            var guildPlan=LocalEmblemCompoundRules.Plan(f.Account,f.Assets,request,catalog,time,11,4);
            LocalEmblemCompoundRules.ValidatePlan(f.Account,f.Assets,guildPlan);
            for(int seed=0;seed<16;seed++)
            {
                var plan=LocalEmblemCompoundRules.Plan(f.Account,f.Assets,request,catalog,time,seed);
                LocalEmblemCompoundRules.ValidatePlan(f.Account,f.Assets,plan);Check.True(plan.Rewards.Length>0);
                fragments|=plan.Rewards.Any(r=>r.Template==490706607);
            }
            var saved=LocalEmblemCompoundRules.Plan(f.Account,f.Assets,request,catalog,time,123);
            using var write=await f.Store.PrepareEmblemCompoundAsync(f.Account,f.Assets,saved,default);write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;
        }
        Check.True(fragments,"Same-grade CHN rewards retain the configured emblem fragments");
        await f.Reconnect(Guid.NewGuid());Check.Equal(7u,f.Assets.Items.Single(i=>i.Template.TemplateId==2540089).Count);
    }
    private sealed class FaultStore(Serve100.Infrastructure.Storage.SqliteStateStore actual,bool after):ILocalAssetsStore
    {
        public int Calls,Disposals;public IOException Cause {get;}=new("Synthetic uncertain emblem COMMIT");
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)=>actual.ReadAssetsAsync(expected,token);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)=>actual.PrepareAssetsAsync(expected,before,next,token);
        public async ValueTask<IPreparedLocalAssetsWrite> PrepareEmblemCompoundAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalEmblemCompoundPlan plan,CancellationToken token)
            =>new Write(this,await actual.PrepareEmblemCompoundAsync(expected,before,plan,token),after);
        private sealed class Write(FaultStore owner,IPreparedLocalAssetsWrite actual,bool after):IPreparedLocalAssetsWrite
        {
            private bool disposed;public LocalAccountSnapshot ProposedAccount=>actual.ProposedAccount;public LocalAssetsSnapshot ProposedAssets=>actual.ProposedAssets;
            public void Commit(){owner.Calls++;if(after)actual.Commit();throw owner.Cause;}
            public void Dispose(){if(disposed)return;disposed=true;owner.Disposals++;actual.Dispose();}
        }
    }
    private static async Task UnknownCommit()
    {
        foreach(bool after in new[]{false,true})
        {
            var(f,c)=await Create();var store=new FaultStore(f.Store,after);
            await using var owner=new GameSession(8,new Bootstrap(f,new LocalEmblemCompoundExecutor(store,c,new FoundationExecutor())));
            await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("CompoundBoot"));var before=f.Assets;
            Exception? observed=null;try{await owner.SubmitAsync(Request());}catch(Exception ex){observed=ex;}
            Check.True(ReferenceEquals(store.Cause,observed));await owner.Completion.WaitAsync(TimeSpan.FromSeconds(10));
            Check.True(!owner.Snapshot.Active);Check.True(ReferenceEquals(observed,owner.UncertainCommit!.Cause));Check.Equal(1,store.Calls);Check.Equal(1,store.Disposals);
            Check.True(LocalItemRules.SameAssets(before,owner.Snapshot.Get<LocalAssetsSnapshot>()!));
            await f.Reconnect(Guid.NewGuid());Check.Equal(after?3u:8u,f.Assets.Items.Single(i=>i.Template.TemplateId==c.Input.TemplateId).Count);
            Check.Equal(after?1:0,f.Assets.Items.Count(i=>i.Template.TemplateId==c.Output.TemplateId));
        }
    }
}
