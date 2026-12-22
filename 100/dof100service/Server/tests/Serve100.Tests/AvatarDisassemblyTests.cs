using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;
namespace Serve100.Tests;
internal static class AvatarDisassemblyTests
{
    private sealed class Catalog:ILocalAvatarDisassemblyCatalog
    {
        public LocalAvatarDisassemblyDefinition Definition;
        public Catalog(ushort part=1)
        {
            var leaf=new LocalItemTemplate(201,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,new('B',64)){PvfGiftItem=true};
            Definition=new(SpecialAssetsTests.Template(LocalSpecialItemKind.Avatar,part,100),120,ImmutableDictionary<uint,int>.Empty,
                [new(10,180,[1000])],ImmutableDictionary<uint,LocalAvatarDisassemblyNode>.Empty.Add(201,new(leaf,[])).Add(1000,
                    new(null,[new(3,[new(1,new(201,1,leaf))])])));
        }
        public LocalAvatarDisassemblyDefinition? Get(uint id)=>id==100?Definition:null;
    }
    private static LocalAvatarDisassemblyCommand Request()=>new(202,0,100);
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Avatar disassembly independent C202 ACK vectors and every avatar part",Rules);
        yield return("Disassembly emblem projection covers slots345 through360 and cold login without deleting rewards",EmblemProjection);
        yield return("Avatar disassembly atomic removal rewards rollback forgery and cold recovery",Storage);
        yield return("Avatar disassembly real TCP result absolute counts authoritative bags and replay",()=>Tcp(false));
        yield return("Avatar disassembly real TCP high emblem slot345 preserves committed rewards and the connection",()=>Tcp(true));
        yield return("Avatar disassembly unknown COMMIT retires owner and retains actual facts",Unknown);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual avatar disassembly CHN grade points tier boosters and emblem leaves",Actual);}
    private static async Task<(QuestCinematicTests.Fixture,Catalog)> Create(ushort part=1)
    {
        var f=await QuestCinematicTests.Fixture.Create("avatar-disassembly");var c=new Catalog(part);
        var product=new LocalAvatarBoxProduct(c.Definition.Template,ImmutableDictionary<byte,ushort>.Empty.Add(0,ushort.MaxValue));
        var profile=LocalSpecialAssetsRules.PlanGrant(f.Account.Selected!.Gameplay,[LocalGiftSpecialRewards.Avatar(product,0,DateTimeOffset.UtcNow,1234567)]);
        using var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected with {Gameplay=profile},f.Assets,default);
        write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;return(f,c);
    }
    private static LocalAvatarDisassemblyPlan Plan(QuestCinematicTests.Fixture f,Catalog c)=>LocalAvatarDisassemblyRules.Plan(f.Account,f.Assets,Request(),c,DateTimeOffset.UtcNow.ToUnixTimeSeconds(),123);
    private static async Task Rules()
    {
        var dto=LocalAvatarDisassemblyPackets.Read(Convert.FromHexString("18009FC91900"));Check.Equal((ushort)24,dto.Slot);Check.Equal(1690015u,dto.Template);
        Check.Bytes(Convert.FromHexString("01180001004100C900000003000000"),LocalAvatarDisassemblyPackets.Accepted(24,[(65,201,3)]));
        Check.Bytes([0,0,0],LocalAvatarDisassemblyPackets.Rejected());
        foreach(var b in new[]{new byte[5],new byte[7],Convert.FromHexString("E00101000000"),new byte[6]})Check.Throws<ProtocolException>(()=>LocalAvatarDisassemblyPackets.Read(b));
        for(ushort part=0;part<12;part++)
        {
            var(f,c)=await Create(part);var plan=Plan(f,c);Check.Equal(0,plan.Character.Gameplay.SpecialAssets.Items.Length);Check.Equal(3u,plan.Assets.Items.Single().Count);
            LocalAvatarDisassemblyRules.ValidatePlan(f.Account,f.Assets,plan);
            if(part==0)
            {
                var filler=c.Definition.Nodes[201].Leaf! with {TemplateId=202};
                // Upstream acquisition also has six ordinary quick positions before the bag.
                int count=6+LocalItemRules.BagLastSlot(filler,f.Assets)-filler.FirstBagSlot+1;
                var filled=LocalAssetsRules.PlanGrant(f.Account,f.Assets,LocalGiftBoxRules.Grant(filler,checked((uint)count*filler.StackLimit),DateTimeOffset.UtcNow));
                var full=LocalItemRules.WithItems(filled,LocalItemRules.All(filled).Select(row=>row with {InstanceId=Guid.NewGuid()}));
                LocalAssetsRules.Validate(full,f.Account);
                Check.Throws<InvalidDataException>(()=>LocalAvatarDisassemblyRules.Plan(f.Account,full,Request(),c,DateTimeOffset.UtcNow.ToUnixTimeSeconds(),123));
                Check.Equal(1,f.Account.Selected!.Gameplay.SpecialAssets.Items.Length);
            }
            var original=f.Account;var item=original.Selected!.Gameplay.SpecialAssets.Items.Single();
            foreach(var altered in new[]{item with {Attributes=item.Attributes with {Locked=true}},item with {Attributes=item.Attributes with {ExpiresAt=1}},item with {Location=2},item with {Template=item.Template with {ResourceHash=new('C',64)}}})
            {
                f.Account=original with {Selected=original.Selected with {Gameplay=original.Selected.Gameplay with {SpecialAssets=original.Selected.Gameplay.SpecialAssets with {Items=[altered]}}}};
                Check.Throws<InvalidDataException>(()=>Plan(f,c));
            }
            f.Account=original;Check.Throws<InvalidDataException>(()=>LocalAvatarDisassemblyRules.Plan(f.Account,f.Assets,Request() with {Template=101},c,1,1));
        }
    }
    private static async Task EmblemProjection()
    {
        foreach(uint id in new uint[]{2550008,2550037,490706383})foreach(ushort slot in new ushort[]{345,346,347,360})
        {
            var(f,c)=await Create();
            var template=c.Definition.Nodes[201].Leaf! with {TemplateId=id,FirstBagSlot=289,LastBagSlot=360,PvfGiftItem=true};
            Check.True(LocalEmblemRules.IsEmblem(template));
            var grant=LocalGiftBoxRules.Grant(template,1,DateTimeOffset.UtcNow);
            var planned=LocalAssetsRules.PlanGrant(f.Account,f.Assets,grant);
            using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,planned,default))
            {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
            // Move this valid saved emblem into the high native page, using a real inventory move transaction.
            var item=f.Assets.Items.Single();
            var moved=LocalItemRules.WithItems(f.Assets,[item with {Slot=slot}]);
            using(var write=await f.Store.PrepareAssetsAsync(f.Account,f.Assets,moved,default))
            {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
            await f.Reconnect(Guid.NewGuid());var saved=f.Assets.Items.Single();
            Check.Equal(slot,saved.Slot);Check.Equal(id,saved.Template.TemplateId);
            var view=LocalAssetsModule.ItemView(saved);Check.True(view.Emblem);
            var bag=LocalAssetsModule.BagPacket(f.Assets);Check.Equal(362,bag.Length);
            var update=LocalAssetsPackets.OrdinaryBagUpdate(null,[view]);Check.Equal(122,update.Length);
            Check.Throws<ProtocolException>(()=>LocalAssetsPackets.OrdinaryBag(0,0,[view with {Emblem=false}]));
            Check.Throws<ProtocolException>(()=>LocalAssetsPackets.OrdinaryBag(0,0,[view with {Equipment=true}]));
        }
    }
    private static async Task Storage()
    {
        var(f,c)=await Create();await BattlePassWorkshopTests.Enable(f);var plan=Plan(f,c);string facts=f.Facts();
        using(await f.Store.PrepareAvatarDisassemblyAsync(f.Account,f.Assets,plan,default)){}Check.Equal(facts,f.Facts());
        f.Sql("CREATE TRIGGER fail_disassembly BEFORE UPDATE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'rollback disassembly'); END");
        try{await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var ignored=await f.Store.PrepareAvatarDisassemblyAsync(f.Account,f.Assets,plan,default);});}
        finally{f.Sql("DROP TRIGGER fail_disassembly");}Check.Equal(facts,f.Facts());
        var forged=plan with {Character=f.Account.Selected!};
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var ignored=await f.Store.PrepareAvatarDisassemblyAsync(f.Account,f.Assets,forged,default);});
        using(var write=await f.Store.PrepareAvatarDisassemblyAsync(f.Account,f.Assets,plan,default)){write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        Check.Equal(0,f.Account.Selected!.Gameplay.SpecialAssets.Items.Length);Check.Equal(3u,f.Assets.Items.Single().Count);
        await f.Reconnect(Guid.NewGuid());Check.Equal(0,f.Account.Selected!.Gameplay.SpecialAssets.Items.Length);Check.Equal(3u,f.Assets.Items.Single().Count);
        BattlePassWorkshopTests.Verify(f.Account,f.Assets,disjoint:1);
        Check.Throws<InvalidDataException>(()=>Plan(f,c));
    }
    private sealed record Boot(QuestCinematicTests.Fixture F):IModuleOutcome
    {public string Status=>"DisassemblyBoot";public ImmutableArray<IModuleState> StateChanges=>[F.Account,F.Assets];}
    private sealed class Bootstrap(QuestCinematicTests.Fixture f,ICommandExecutor inner):ICommandExecutor
    {public ValueTask<CommandEffect> ExecuteAsync(SessionCommand c,CommandContext context,CancellationToken token)=>c is ObserveFrameCommand {Name:"DisassemblyBoot"}
        ?ValueTask.FromResult(new CommandEffect("DisassemblyBoot",new Boot(f))):inner.ExecuteAsync(c,context,token);}
    private static async Task Tcp(bool highEmblem)
    {
        var(f,c)=await Create();using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var leaf=c.Definition.Nodes[201].Leaf!;
        if(highEmblem)
        {
            leaf=leaf with {TemplateId=2550037,FirstBagSlot=289,LastBagSlot=360};
            c.Definition=c.Definition with {Nodes=ImmutableDictionary<uint,LocalAvatarDisassemblyNode>.Empty
                .Add(leaf.TemplateId,new(leaf,[])).Add(1000,new(null,[new(3,[new(1,new(leaf.TemplateId,1,leaf))])]))};
        }
        // Fill the first56 native emblem slots. The partial stack in345 is
        // then updated by a real C202 transaction, rather than a forged view.
        var initial=LocalAssetsRules.PlanGrant(f.Account,f.Assets,LocalGiftBoxRules.Grant(leaf,highEmblem?56007u:7u,DateTimeOffset.UtcNow));
        using(var saved=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,initial,default)){saved.Commit();f.Account=saved.ProposedAccount;f.Assets=saved.ProposedAssets;}
        await using var owner=new GameSession(8,new Bootstrap(f,new LocalAvatarDisassemblyExecutor(f.Store,c,new FoundationExecutor())));
        await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("DisassemblyBoot"));
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},new RouteRegistry(LocalAvatarDisassemblyModule.Routes((_,_,_)=>{})),new MemorySink(),NullLogger.Instance,()=>owner);
        await server.StartAsync();using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var cancel=deadline.Token.Register(socket.Dispose);await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
        await LocalEntryTests.Send(socket,202,Convert.FromHexString("000064000000"),202);
        Check.Bytes(Convert.FromHexString(highEmblem?"0100000100590115E926000A000000":"01000001000300C90000000A000000"),
            (await LocalEntryTests.ReadExpected(socket,1,202,202)).Body);
        var bag=await LocalEntryTests.ReadExpected(socket,0,13,202);
        Check.Equal(highEmblem?7026:362,bag.Body.Length);
        if(highEmblem)Check.Bytes(Convert.FromHexString("590115E926000A000000"),bag.Body.AsSpan(bag.Body.Length-119,10).ToArray());
        await LocalEntryTests.ReadExpected(socket,0,13,202);
        await LocalEntryTests.Send(socket,202,Convert.FromHexString("000064000000"),202);
        Check.Bytes([0,0,0],(await LocalEntryTests.ReadExpected(socket,1,202,202)).Body);
        var reward=owner.Snapshot.Get<LocalAssetsSnapshot>()!.Items.Single(x=>x.Count<1000);
        Check.Equal(10u,reward.Count);Check.Equal(highEmblem?(ushort)345:(ushort)3,reward.Slot);
    }
    private static async Task Unknown()
    {
        foreach(var fault in new[]{PotionTests.Fault.Before,PotionTests.Fault.After})
        {
            var(f,c)=await Create();var store=new PotionTests.FaultStore(f.Store){Next=fault};
            await using var owner=new GameSession(8,new Bootstrap(f,new LocalAvatarDisassemblyExecutor(store,c,new FoundationExecutor())));
            await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("DisassemblyBoot"));
            Exception? observed=null;try{await owner.SubmitAsync(Request());}catch(Exception ex){observed=ex;}
            Check.True(ReferenceEquals(store.Cause,observed));await owner.Completion.WaitAsync(TimeSpan.FromSeconds(10));Check.True(!owner.Snapshot.Active);
            await f.Reconnect(Guid.NewGuid());Check.Equal(fault==PotionTests.Fault.After?0:1,f.Account.Selected!.Gameplay.SpecialAssets.Items.Length);
            Check.Equal(fault==PotionTests.Fault.After?3u:0u,f.Assets.Items.Sum(x=>(long)x.Count)==3?3u:0u);
        }
    }
    private static Task Actual()
    {
        using var pvf=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));
        var carrying=new LocalPlayerMailPolicy(pvf,new LocalPvfItemTemplates(pvf));var catalog=new LocalAvatarDisassemblyCatalog(pvf,carrying);
        catalog.Prepare(5,1690015,[]);var d=catalog.Get(1690015)!;Check.Equal(120,d.Points);Check.Equal(6,d.Tiers.Length);
        Check.True(d.Tiers.Single(x=>x.Minimum==120).Boosters.SequenceEqual(new uint[]{490701275,490706412,490701277}));
        Check.True(d.Nodes.Values.Where(x=>x.Leaf is not null).All(x=>x.Leaf!.Kind==LocalItemKind.Stackable));
        foreach(uint id in d.Nodes.Keys.Where(x=>d.Nodes[x].Leaf is not null))Check.True(carrying.ItemWeight(id)>=0);
        foreach(var (id,slot) in new (uint,ushort)[]{(42700,9),(401580062,8),(401600042,10)})
        {catalog.Prepare(0,id,[]);Check.Equal(slot,catalog.Get(id)!.Template.WornSlot);Check.Equal(20,catalog.Get(id)!.Points);}
        return Task.CompletedTask;
    }
}
