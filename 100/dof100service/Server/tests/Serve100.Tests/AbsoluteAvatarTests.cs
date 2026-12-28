using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class AbsoluteAvatarTests
{
    private sealed class Catalog(byte count=4,byte grade=2):ILocalAbsoluteAvatarCatalog
    {
        public LocalItemTemplate Source=new(490706390,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,new('A',64)){PvfGiftItem=true};
        public Dictionary<uint,LocalAvatarCompoundInput> Inputs=Enumerable.Range(0,count).ToDictionary(i=>(uint)(100+i),i=>new LocalAvatarCompoundInput(SpecialAssetsTests.Template(LocalSpecialItemKind.Avatar,(ushort)(i%8),(uint)(100+i)),grade,true));
        public static LocalAvatarBoxProduct Product(LocalSpecialTemplate template)=>new(template,ImmutableDictionary<byte,ushort>.Empty.Add(4,ushort.MaxValue)){Model=3};
        public LocalAbsoluteAvatarDefinition? Definition(byte job,uint source)=>job==0&&source==Source.TemplateId?new(Source,count,grade,[Product(SpecialAssetsTests.Template(LocalSpecialItemKind.Avatar,3,300))]):null;
        public LocalAvatarCompoundInput? Input(uint id)=>Inputs.GetValueOrDefault(id);
    }
    private static LocalAbsoluteAvatarCompoundCommand Request(int count=4)=>new(1113,65,300,4,Enumerable.Range(0,count).Select(i=>new LocalAbsoluteAvatarInput((ushort)i,(uint)(100+i))).ToImmutableArray());
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Absolute avatar1113 independent144B opaque request and exact55B eight signed input slots ACK",Wire);
        yield return("Absolute avatar four eight PVF grade part choice atomic SQLite rollback forged stale and cold recovery",Storage);
        yield return("Absolute avatar real TCP1113 complete ACK bags permanent result replay and reconnect",Tcp);
        yield return("Absolute avatar uncertain COMMIT before after retires owner and recovers exact facts",Unknown);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Actual PVF absolute perfect dream source groups parts abilities and independent memory pool",Actual);
        yield return("Actual PVF perfect avatar C1113 consumes slot77 and four live swordman inputs once and persists belt choice zero",PerfectSwordman);
    }
    private static byte[] Body(LocalAbsoluteAvatarCompoundCommand request)
    {
        byte[] body=Enumerable.Repeat((byte)0xAB,144).ToArray();BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(13),request.Source);body[15]=0;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(16),request.Product);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(20),request.Ability);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(22),checked((ushort)request.Inputs.Length));
        for(int i=0;i<request.Inputs.Length;i++){BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(24+i*6),request.Inputs[i].Slot);BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(26+i*6),request.Inputs[i].TemplateId);}
        return body;
    }
    private static Task Wire()
    {
        byte[] raw=new byte[144];raw.AsSpan().Fill(0xCD);
        Convert.FromHexString("4100002C01000004000400000064000000010065000000020066000000030067000000").CopyTo(raw,13);
        var request=LocalAbsoluteAvatarPackets.Read(raw);Check.Equal((ushort)65,request.Source);Check.Equal(300u,request.Product);Check.Equal((ushort)4,request.Ability);
        Check.Equal(4,request.Inputs.Length);Check.Equal(103u,request.Inputs[3].TemplateId);
        byte[] expected=new byte[55];expected[0]=1;expected[7]=0x2C;expected[8]=1;expected[11]=4;
        expected[17]=1;expected[19]=2;expected[21]=3;expected.AsSpan(23,8).Fill(255);
        Check.Bytes(expected,LocalAbsoluteAvatarPackets.Accepted(request,0));
        var changed=(byte[])raw.Clone();changed.AsSpan(0,13).Fill(0xEE);changed.AsSpan(48).Fill(0x77);
        Check.True(request.Inputs.SequenceEqual(LocalAbsoluteAvatarPackets.Read(changed).Inputs));
        Check.Throws<ProtocolException>(()=>LocalAbsoluteAvatarPackets.Read(raw[..^1]));
        changed=(byte[])raw.Clone();changed[22]=9;Check.Throws<ProtocolException>(()=>LocalAbsoluteAvatarPackets.Read(changed));
        changed=(byte[])raw.Clone();changed[30]=0;Check.Throws<ProtocolException>(()=>LocalAbsoluteAvatarPackets.Read(changed));
        Check.Bytes([0,17,0],LocalAbsoluteAvatarPackets.Rejected());return Task.CompletedTask;
    }
    private static async Task<(QuestCinematicTests.Fixture,Catalog)> Create(byte count=4,byte grade=2,uint sourceCount=3)
    {
        var f=await QuestCinematicTests.Fixture.Create("absolute-avatar");var catalog=new Catalog(count,grade);var c=f.Account.Selected!;
        var grants=catalog.Inputs.Values.Select(x=>LocalGiftSpecialRewards.Avatar(Catalog.Product(x.Template),4,DateTimeOffset.UtcNow,1234567)).ToImmutableArray();
        var profile=LocalSpecialAssetsRules.PlanGrant(c.Gameplay,grants);
        var assets=LocalAssetsRules.PlanGrant(f.Account,f.Assets,LocalGiftBoxRules.Grant(catalog.Source,sourceCount,DateTimeOffset.UtcNow));
        // Exercise the inventory source used by the wire vector; acquisition now prefers quick slots.
        assets=assets with {Items=assets.Items.Select(x=>x with {Slot=65}).ToImmutableArray()};
        using var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,c with {Gameplay=profile},assets,default);
        write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;return(f,catalog);
    }
    private static async Task Storage()
    {
        foreach(byte count in new byte[]{4,8})
        {
            var(f,c)=await Create(count,count==8?(byte)1:(byte)2);await BattlePassWorkshopTests.Enable(f);
            var request=Request(count);string before=f.Facts();
            var account=f.Account;var assets=f.Assets;
            LocalAbsoluteAvatarPlan Plan(LocalAbsoluteAvatarCompoundCommand r)=>LocalAbsoluteAvatarRules.Plan(f.Account,f.Assets,r,c,DateTimeOffset.UtcNow.ToUnixTimeSeconds(),1234569);
            foreach(var bad in new[]{request with {Product=999},request with {Ability=3},request with {Inputs=request.Inputs.SetItem(1,request.Inputs[0])},request with {Inputs=request.Inputs.RemoveAt(0)}})
                Check.Throws<InvalidDataException>(()=>Plan(bad));
            var old=c.Inputs[100];c.Inputs[100]=old with {Grade=count==8?(byte)2:(byte)1};Check.Throws<InvalidDataException>(()=>Plan(request));c.Inputs[100]=old;
            Check.Equal(before,f.Facts());var plan=Plan(request);
            using(var abandoned=await f.Store.PrepareAbsoluteAvatarCompoundAsync(f.Account,f.Assets,plan,default)){}
            Check.Equal(before,f.Facts());
            f.Sql("CREATE TRIGGER reject_absolute BEFORE UPDATE OF gameplay_json ON local_entry_characters BEGIN SELECT RAISE(ABORT,'absolute rollback'); END");
            await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var rejected=await f.Store.PrepareAbsoluteAvatarCompoundAsync(f.Account,f.Assets,plan,default);});
            Check.Equal(before,f.Facts());f.Sql("DROP TRIGGER reject_absolute");
            await Check.ThrowsAsync<InvalidDataException>(async()=>{using var forged=await f.Store.PrepareAbsoluteAvatarCompoundAsync(f.Account,f.Assets,plan with {Seed=1234570},default);});
            using(var write=await f.Store.PrepareAbsoluteAvatarCompoundAsync(f.Account,f.Assets,plan,default)){write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
            await f.Reconnect(Guid.NewGuid());Check.Equal(2u,f.Assets.Items.Single().Count);
            BattlePassWorkshopTests.Verify(f.Account,f.Assets,compound:1);
            var product=f.Account.Selected!.Gameplay.SpecialAssets.Items.Single();Check.Equal(300u,product.Template.TemplateId);
            Check.True(product.Attributes.ExpiresAt is null&&product.InstanceId!=Guid.Empty&&product.Avatar!.DetailId!=Guid.Empty);
            await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var stale=await f.Store.PrepareAbsoluteAvatarCompoundAsync(account,assets,plan,default);});
        }
    }
    private sealed record Boot(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {public string Status=>"AbsoluteBoot";public ImmutableArray<IModuleState> StateChanges=>[Account,Assets];}
    private sealed class Bootstrap(QuestCinematicTests.Fixture f,ICommandExecutor inner):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"AbsoluteBoot"}?ValueTask.FromResult(new CommandEffect("AbsoluteBoot",new Boot(f.Account,f.Assets))):inner.ExecuteAsync(command,context,token);
    }
    private static async Task Unknown()
    {
        foreach(var fault in new[]{PotionTests.Fault.Before,PotionTests.Fault.After})
        {
            var(f,c)=await Create();var store=new PotionTests.FaultStore(f.Store){Next=fault};
            await using var owner=new GameSession(8,new Bootstrap(f,new LocalAbsoluteAvatarExecutor(store,c,new FoundationExecutor(),()=>1234569)));
            await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("AbsoluteBoot"));
            Exception? observed=null;try{await owner.SubmitAsync(Request());}catch(Exception ex){observed=ex;}
            Check.True(ReferenceEquals(store.Cause,observed));await owner.Completion.WaitAsync(TimeSpan.FromSeconds(10));
            Check.True(!owner.Snapshot.Active&&ReferenceEquals(observed,owner.UncertainCommit!.Cause));Check.Equal(1,store.Calls);Check.Equal(1,store.Disposals);
            await f.Reconnect(Guid.NewGuid());Check.Equal(fault==PotionTests.Fault.After?2u:3u,f.Assets.Items.Single().Count);
            Check.Equal(fault==PotionTests.Fault.After?1:4,f.Account.Selected!.Gameplay.SpecialAssets.Items.Length);
        }
    }
    private static async Task Tcp()
    {
        var(f,c)=await Create(sourceCount:1);using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await using var owner=new GameSession(8,new Bootstrap(f,new LocalAbsoluteAvatarExecutor(f.Store,c,new FoundationExecutor(),()=>1234569)));
        await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("AbsoluteBoot"));
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},new RouteRegistry(LocalAbsoluteAvatarModule.Routes((_,_,_)=>{})),new MemorySink(),NullLogger.Instance,()=>owner);
        await server.StartAsync();using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var cancel=deadline.Token.Register(socket.Dispose);await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
        byte[] body=Body(Request());await LocalEntryTests.Send(socket,1113,body,1113);
        var ack=(await LocalEntryTests.ReadExpected(socket,1,1113,1113)).Body;Check.Equal(55,ack.Length);Check.Equal((byte)1,ack[0]);
        await LocalEntryTests.ReadExpected(socket,0,13,1113);var bag=(await LocalEntryTests.ReadExpected(socket,0,13,1113)).Body;
        Check.Equal(0,BinaryPrimitives.ReadInt32LittleEndian(bag.AsSpan(11)));string committed=f.Facts();
        await LocalEntryTests.Send(socket,1113,body,1113);Check.Bytes([0,17,0],(await LocalEntryTests.ReadExpected(socket,1,1113,1113)).Body);
        await LocalEntryTests.ReadExpected(socket,0,13,1113);await LocalEntryTests.ReadExpected(socket,0,13,1113);Check.Equal(committed,f.Facts());
        f.Account=owner.Snapshot.Get<LocalAccountSnapshot>()!;f.Assets=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
        Check.True(f.Assets.Items.IsEmpty);
        var changed=body.ToArray();changed[20]=3;
        await LocalEntryTests.Send(socket,1113,changed,1113);
        Check.Bytes([0,17,0],(await LocalEntryTests.ReadExpected(socket,1,1113,1113)).Body);
        await LocalEntryTests.ReadExpected(socket,0,488,1113);
        Check.Equal(committed,f.Facts());
        await f.Reconnect(Guid.NewGuid());Check.Equal(300u,f.Account.Selected!.Gameplay.SpecialAssets.Items.Single().Template.TemplateId);
    }
    private static async Task PerfectSwordman()
    {
        if(string.IsNullOrWhiteSpace(Program.ExternalFixtures))throw new InvalidDataException("Explicit PVF evidence is required");
        using var provider=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));
        var catalog=new LocalAbsoluteAvatarCatalog(provider,new LocalAvatarCompoundCatalog(provider));
        // Decoded C1113, 2026-12-20 18:46:25. The source template comes from the bag, not the request.
        var request=new LocalAbsoluteAvatarCompoundCommand(207,77,401530039,0,
            [new(2,401550267),new(3,401560190),new(4,401570155),new(9,401540203)]);
        var f=await QuestCinematicTests.Fixture.Create("perfect-swordman");
        var character=f.Account.Selected! with {Level=100};Check.Equal((byte)0,character.Job);
        catalog.Prepare(character.Job,490706390,request.Inputs.Select(x=>x.TemplateId));
        var definition=catalog.Definition(character.Job,490706390)!;
        Check.Equal((byte)4,definition.Count);Check.Equal((byte)2,definition.Grade);
        var commerce=new LocalCommerceCatalog(provider);var now=DateTimeOffset.UtcNow;
        // Rebuild slots 0..9 from PVF so the first free slot after synthesis is 2.
        (uint Id,byte Choice)[] bag=[(401600042,0),(42601,4),(401550267,4),(401560190,4),(401570155,2),
            (401520179,2),(401500237,9),(401530166,4),(401510202,0),(401540203,0)];
        var grants=bag.Select(x=>
        {
            commerce.PrepareGmSpecialItem(x.Id);
            return LocalGiftSpecialRewards.Create(commerce.FindGmSpecialItem(x.Id)!,x.Choice,now,1234567);
        }).ToImmutableArray();
        var profile=LocalSpecialAssetsRules.PlanGrant(character.Gameplay,grants);
        var assets=LocalAssetsRules.PlanGrant(f.Account,f.Assets,LocalGiftBoxRules.Grant(definition.Source,1,now));
        assets=assets with {Items=assets.Items.Select(x=>x with {Slot=request.Source}).ToImmutableArray()};
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,character with {Gameplay=profile},assets,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        await using var owner=new GameSession(8,new Bootstrap(f,new LocalAbsoluteAvatarExecutor(f.Store,catalog,new FoundationExecutor(),()=>1234569)));
        await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("AbsoluteBoot"));
        var before=f.Account.Selected!.Gameplay.SpecialAssets.Items;
        var result=(LocalAbsoluteAvatarOutcome)(await owner.SubmitAsync(request)).Outcome!;
        Check.True(result.Result==LocalAvatarCompoundStatus.Used,result.Reason??result.Status);
        Check.Equal(LocalAvatarCompoundStatus.Replay,((LocalAbsoluteAvatarOutcome)(await owner.SubmitAsync(request)).Outcome!).Result);
        await f.Reconnect(Guid.NewGuid());Check.True(f.Assets.Items.IsEmpty);
        var after=f.Account.Selected!.Gameplay.SpecialAssets.Items;
        Check.Equal(7,after.Length);
        foreach(var row in before)
            Check.Equal(!request.Inputs.Any(x=>x.Slot==row.Slot),after.Any(x=>x.InstanceId==row.InstanceId&&x.Slot==row.Slot));
        var product=after.Single(x=>x.Slot==2);
        Check.Equal(request.Product,product.Template.TemplateId);Check.Equal((ushort)7,product.Template.WornSlot);
        Check.Equal(request.Ability,product.Attributes.Durability);Check.Equal(result.Product!.InstanceId,product.InstanceId);
        Check.True(product.Attributes.ExpiresAt is null&&product.Avatar!.DetailId!=Guid.Empty);
    }
    private static Task Actual()
    {
        if(string.IsNullOrWhiteSpace(Program.ExternalFixtures))throw new InvalidDataException("Explicit PVF evidence is required");
        using var provider=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));
        var normal=new LocalAvatarCompoundCatalog(provider);var catalog=new LocalAbsoluteAvatarCatalog(provider,normal);
        foreach(uint source in new uint[]{490706390,490708348,10007246,10007247,10007847,490706930})
        {
            catalog.Prepare(5,source,[1610013,405560159]);var definition=catalog.Definition(5,source)!;
            Check.Equal(source,definition.Source.TemplateId);Check.Equal(source is 490706390 or 490708348?(byte)4:(byte)8,definition.Count);
            Check.Equal(source==10007247?(byte)1:(byte)2,definition.Grade);Check.Equal(8,definition.Products.Length);
            Check.True(definition.Products.All(x=>x.Template.ResourceExpiration is null&&x.ResourcePeriod==0));
            Check.Equal(source is 490706390 or 490708348?405560044u:source==10007847?1610031u:source==490706930?105560444u:105560445u,definition.Products.Single(x=>x.Template.WornSlot==1).Template.TemplateId);
        }
        normal.PrepareMemory(5);var memory=normal.Pool(5,1,2683630)!;
        Check.True(memory.Memory);Check.Equal(6,memory.Rare.Length);Check.Equal(900u,memory.BaseRate);Check.Equal(250u,memory.AdvancedRate);
        Check.True(LocalAvatarCompoundRules.Rates(memory,0,2).SequenceEqual(new[]{700,700,700,700,5600,5600}));
        Check.Equal(2683630u,normal.Source(2683630)!.TemplateId);return Task.CompletedTask;
    }
}
