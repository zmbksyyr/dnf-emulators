using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;
using Serve100.Infrastructure.Resources;
namespace Serve100.Tests;

internal static class AuraSkinTests
{
    private const string Resource="""
        [name]
        `光环幻化栏扩展券`
        [grade]
        1
        [rarity]
        2
        [usable job]
        `[all]`
        [/usable job]
        [attach type]
        `[account]`
        [minimum level]
        1
        [weight]
        0
        [stackable type]
        `[material]` 0
        [stack limit]
        1
        [need material]
        490705400 3
        [/need material]
        [daily purchase limit]
        `account` 1
        """;
    private sealed class Catalog:ILocalAuraSkinCatalog
    {public LocalItemTemplate? Source {get;set;}=LocalAuraSkinCatalog.Parse(Resource,new('A',64));}
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Aura skin857 independent vectors exact ticket qualification and native mask preserving equipment quests",Rules);
        yield return("Aura native type9 appearance slot11 preserves full instances swap and cold restore",AppearanceMoves);
        yield return("Aura skin857 atomic ticket and permanent flag rollback forgery stale owner repeat and cold restore",Storage);
        yield return("Aura skin857 TCP committed mask before native ACK inventory and replay rejection",Tcp);
        yield return("Aura skin857 uncertain commit retires owner and restores only actual saved facts",Unknown);
        yield return("Pet skin action source accepts complete event category and rejects unknown malformed metadata",PetMetadata);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Actual PVF490700411 retains native material source and complete acquisition requirements",Actual);
        yield return("Actual PVF three pet skin tickets use507 and857 preserve legacy GM sources debit once and cold restore",ActualPets);
    }
    private static Task PetMetadata()
    {
        string resource=Resource.Replace("\r","").Replace("[weight]\n0\n","").Replace("`[material]` 0","`[etc]` 1")+
            "\n[action type]\n`[open creature skin slot]`\n[/action type]\n[use action packet]\n0\n[item category]\n`event`\n[/item category]\n";
        var item=LocalPvfGiftItemTemplates.Parse(490022060,false,resource,new('C',64));
        Check.Equal((uint)490022060,item.TemplateId);Check.Equal((ushort)65,item.FirstBagSlot);
        foreach(string invalid in new[]{resource.Replace("`event`","`unknown`"),resource.Replace("[/item category]",""),
            resource+"[unknown acquisition field]\n1\n",resource+"[item category]\n`event`\n[/item category]\n"})
            Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(490022060,false,invalid,new('C',64)));
        return Task.CompletedTask;
    }
    private sealed class UnexpectedPetUse:IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
            =>throw new InvalidOperationException("Pet skin request escaped its handler");
    }
    private static async Task ActualPets()
    {
        if(string.IsNullOrWhiteSpace(Program.ExternalFixtures))throw new InvalidDataException("Explicit read-only PVF evidence is required");
        using var provider=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));
        foreach(var entry in new[]{(Id:490020769u,Path:"stackable/490020001/chn_490020769.stk"),
            (Id:490022060u,Path:"stackable/490022001/chn_490022060.stk"),(Id:490703887u,Path:"stackable/cash/chn_490703887.stk")})
        foreach(ushort opcode in new ushort[]{507,857})
        {
            var catalog=new LocalAuraSkinCatalog(provider);catalog.PreparePet(entry.Id);
            Check.True(catalog.Source is null);
            foreach(uint other in new uint[]{490020769,490022060,490703887}.Where(id=>id!=entry.Id))Check.True(catalog.PetSource(other) is null);
            var template=catalog.PetSource(entry.Id)!;Check.True(template is not null);
            string definition=provider.ReadText(entry.Path,1024*1024);
            // Recreate the previous GM fallback without changing the original hash or stored creation facts.
            var legacy=LocalPvfItemTemplates.ParseGm(entry.Id,false,definition+"\n[unknown acquisition field]\n0\n",template!.ResourceHash)!;
            Check.True(LocalItemRules.SameBoxSourceTemplate(legacy,template),"legacy GM source must remain usable");
            var(f,_)=await Create();
            var granted=LocalAssetsRules.PlanGrant(f.Account,f.Assets,LocalGiftBoxRules.Grant(legacy,2,DateTimeOffset.UtcNow));
            var source=LocalItemRules.All(granted).First(row=>row.Template.TemplateId==entry.Id);
            if(opcode==507){granted=LocalItemRules.WithItems(granted,LocalItemRules.All(granted).Select(row=>row.InstanceId==source.InstanceId?row with {Slot=3}:row));source=source with {Slot=3};}
            using(var save=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,granted,default))
            {save.Commit();f.Account=save.ProposedAccount;f.Assets=save.ProposedAssets;}
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(25));
            await using var owner=new GameSession(8,new Bootstrap(f,new LocalAuraSkinExecutor(f.Store,catalog,new FoundationExecutor())));
            await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("AuraBoot"));
            var routes=LocalAuraSkinModule.Routes(catalog.Prepare,catalog.PreparePet).Append(new KeyValuePair<RouteKey,IFrameHandler>(
                new(TransportKind.Game,PacketDirection.ClientToServer,1,507),new UnexpectedPetUse()));
            await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},new RouteRegistry(LocalAuraSkinModule.PetUseRoutes(routes,catalog.PreparePet)),new MemorySink(),NullLogger.Instance,()=>owner);
            await server.StartAsync();using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
            using var cancel=deadline.Token.Register(socket.Dispose);await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
            var dto=new LocalQuestTicketDto(source.Slot,0,0,230,0,0);
            byte[] body=opcode==507?new PacketWriter(19).U16(source.Slot).U8(0).U32(0).U32(230).U32(0).U32(0).Bytes():new PacketWriter(4).U16(source.Slot).U16(33).Bytes();
            await LocalEntryTests.Send(socket,opcode,body,77);
            if(opcode==507)Check.Bytes(LocalQuestTicketPackets.Accepted(dto),(await LocalEntryTests.ReadExpected(socket,1,507,77)).Body);
            Check.Equal((byte)32,(byte)((await LocalEntryTests.ReadExpected(socket,0,2,77)).Body[127]&32));
            if(opcode==857)Check.Bytes(LocalAuraSkinPackets.Accepted(33),(await LocalEntryTests.ReadExpected(socket,1,857,77)).Body);
            await LocalEntryTests.ReadExpected(socket,0,13,77);
            f.Account=owner.Snapshot.Get<LocalAccountSnapshot>()!;f.Assets=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
            Check.True(f.Account.Selected!.Gameplay.PetSkinUnlocked);Check.True(!f.Account.Selected.Gameplay.AuraSkinUnlocked);
            Check.Equal((uint)1,LocalItemRules.All(f.Assets).Where(row=>row.Template.TemplateId==entry.Id).Aggregate(0u,(sum,row)=>sum+row.Count));
            string committed=f.Facts();await LocalEntryTests.Send(socket,opcode,body,77);
            Check.Bytes(opcode==507?LocalQuestTicketPackets.Rejected(dto):LocalAuraSkinPackets.Rejected(33),(await LocalEntryTests.ReadExpected(socket,1,opcode,77)).Body);
            Check.Equal(committed,f.Facts());await f.Reconnect(Guid.NewGuid());Check.True(f.Account.Selected!.Gameplay.PetSkinUnlocked);
            Check.Equal((byte)32,(byte)(LocalEntryModule.View(f.Account.Selected).EquipmentSlotMask&32));
        }
    }
    private static LocalAuraSkinCommand Request(ushort source=121)=>new(857,source,11);
    private static async Task<(QuestCinematicTests.Fixture F,Catalog C)> Create()
    {
        var f=await QuestCinematicTests.Fixture.Create("aura-skin");var c=new Catalog();
        var assets=LocalAssetsRules.PlanGrant(f.Account,f.Assets,LocalGiftBoxRules.Grant(c.Source!,2,DateTimeOffset.UtcNow));
        using var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,assets,default);
        write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;return(f,c);
    }
    private static LocalAuraSkinPlan Plan(QuestCinematicTests.Fixture f,Catalog c,ushort slot=121)
        =>LocalAuraSkinRules.Plan(f.Account,f.Assets,Request(slot),c,DateTimeOffset.UtcNow.ToUnixTimeSeconds());
    private static async Task Rules()
    {
        Check.Equal(((ushort)121,(ushort)11),LocalAuraSkinPackets.Read(Convert.FromHexString("79000B00")));
        Check.Bytes(Convert.FromHexString("010B00"),LocalAuraSkinPackets.Accepted(11));
        Check.Bytes(Convert.FromHexString("0000000B00"),LocalAuraSkinPackets.Rejected(11));
        foreach(var b in new byte[][]{[],[121,0,11],[121,0,11,0,0],[0,0,11,0],[121,0,12,0]})
            Check.Throws<ProtocolException>(()=>LocalAuraSkinPackets.Read(b));
        foreach(ushort slot in new ushort[]{3,8,121,176})Check.Equal(slot,LocalAuraSkinPackets.Read([(byte)slot,(byte)(slot>>8),11,0]).Source);
        Check.Throws<InvalidDataException>(()=>LocalAuraSkinCatalog.Parse(Resource.Replace("[material]","[etc]"),new('A',64)));
        var(f,c)=await Create();Check.Equal(2,f.Assets.Items.Length);Check.Equal((ushort)121,f.Assets.Items.Min(x=>x.Slot));
        var plan=Plan(f,c);Check.True(plan.Character.Gameplay.AuraSkinUnlocked);Check.Equal(1,plan.Assets.Items.Length);
        Check.Equal(f.Assets.Items.Single(x=>x.Slot==122).InstanceId,plan.Assets.Items.Single().InstanceId);
        foreach(byte mask in new byte[]{0,1,2,3,16,19})
        {
            var quests=LocalQuestState.Empty;
            foreach(var pair in new[]{(Bit:1,Quest:(ushort)649),(Bit:2,Quest:(ushort)650),(Bit:16,Quest:(ushort)2636)})
                if((mask&pair.Bit)!=0)quests=quests with {Cleared=quests.Cleared.Add(pair.Quest,1)};
            var character=plan.Character with {Gameplay=plan.Character.Gameplay with {Quests=quests}};
            var view=LocalEntryModule.View(character);Check.Equal((byte)(mask|8),view.EquipmentSlotMask);
            Check.Equal((byte)(mask|8),LocalEntryPackets.Mode1(view)[127]);Check.Equal((byte)(mask|8),LocalEntryPackets.Mode3(view)[119]);
        }
        var aura=SpecialAssetsTests.Asset(LocalSpecialItemKind.Avatar) with {Template=SpecialAssetsTests.Template(LocalSpecialItemKind.Avatar,9)};
        var closed=f.Account.Selected!.Gameplay with {SpecialAssets=f.Account.Selected.Gameplay.SpecialAssets with {Items=[aura]}};
        var move=new LocalAssetMove(19,1,0,100,1,3,11,0,0,uint.MaxValue,0,0);
        Check.Throws<InvalidDataException>(()=>LocalSpecialMoveRules.Plan(f.Account,closed,move));
        var opened=closed with {AuraSkinUnlocked=true};var worn=LocalSpecialMoveRules.Plan(f.Account,opened,move).Next;
        Check.Equal(aura.InstanceId,worn.SpecialAssets.Items.Single().InstanceId);Check.Equal((byte)3,worn.SpecialAssets.Items.Single().Location);
        // The merged level entitlement must not bypass the independent aura unlock.
        var overlevel=aura with {Template=aura.Template with {MinimumLevel=checked((byte)(f.Account.Selected!.Level+10))}};
        var premium=f.Account with {Premium=new(DateTimeOffset.UtcNow.ToUnixTimeSeconds()+3600)};
        var higherClosed=closed with {SpecialAssets=closed.SpecialAssets with {Items=[overlevel]}};
        var higherOpened=higherClosed with {AuraSkinUnlocked=true};
        Check.Throws<InvalidDataException>(()=>LocalSpecialMoveRules.Plan(premium,higherClosed,move));
        Check.Throws<InvalidDataException>(()=>LocalSpecialMoveRules.Plan(f.Account,higherOpened,move));
        Check.Throws<InvalidDataException>(()=>LocalSpecialMoveRules.Plan(premium,higherOpened,move,allowPremium:false));
        Check.Throws<InvalidDataException>(()=>LocalSpecialMoveRules.Plan(premium with {Premium=new(1)},higherOpened,move));
        Check.Equal(overlevel.InstanceId,LocalSpecialMoveRules.Plan(premium,higherOpened,move).Next.SpecialAssets.Items.Single().InstanceId);
        var original=c.Source!;c.Source=original with {ResourceHash=new('B',64)};
        Check.Throws<InvalidDataException>(()=>Plan(f,c));c.Source=original;
        foreach(var source in new[]{f.Assets.Items[0] with {Attributes=f.Assets.Items[0].Attributes with {Locked=true}},
            f.Assets.Items[0] with {Attributes=f.Assets.Items[0].Attributes with {ExpiresAt=1}}})
        {
            var assets=LocalItemRules.WithItems(f.Assets,LocalItemRules.All(f.Assets).Select(x=>x.InstanceId==source.InstanceId?source:x));
            Check.Throws<InvalidDataException>(()=>LocalAuraSkinRules.Plan(f.Account,assets,Request(source.Slot),c,DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
        }
        Check.Throws<InvalidDataException>(()=>LocalAuraSkinRules.Plan(f.Account,f.Assets,Request() with {Target=33},c,DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
    }
    private static async Task AppearanceMoves()
    {
        var(f,c)=await Create();var unlock=Plan(f,c);
        using(var saved=await f.Store.PrepareAuraSkinAsync(f.Account,f.Assets,unlock,default))
        {saved.Commit();f.Account=saved.ProposedAccount;f.Assets=saved.ProposedAssets;}
        var template=LocalPvfSpecialTemplates.Parse(401590137,"[equipment type]\n`[aurora avatar]`\n[usable job]\n`[all]`\n",new('A',64));
        Check.Equal((ushort)9,template.WornSlot);
        var grant=new LocalSpecialAssetGrant(template,new(1234567,45),new byte[153].ToImmutableArray(),new(Guid.Empty,[],[],0));
        var seed=LocalSpecialAssetsRules.PlanGrant(f.Account.Selected!.Gameplay,[grant,grant,grant]);
        using(var saved=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected with {Gameplay=seed},f.Assets,default))
        {saved.Commit();f.Account=saved.ProposedAccount;f.Assets=saved.ProposedAssets;}
        var originals=f.Account.Selected!.Gameplay.SpecialAssets.Items.OrderBy(r=>r.Slot).ToArray();
        var stats=f.Account.Selected.Stats;
        LocalAssetMove Move(byte from,ushort slot,uint id,byte to,ushort dest,uint other=0)=>new(19,from,slot,id,1,to,dest,other,0,uint.MaxValue,0,0);
        async Task Apply(LocalAssetMove request)
        {
            var next=LocalSpecialMoveRules.Plan(f.Account,f.Account.Selected!.Gameplay,request).Next;
            using var saved=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected with {Gameplay=next},f.Assets,default);
            saved.Commit();f.Account=saved.ProposedAccount;f.Assets=saved.ProposedAssets;
        }
        await Apply(Move(1,0,template.TemplateId,3,9));
        await Apply(Move(1,1,template.TemplateId,3,11));
        await f.Reconnect(Guid.NewGuid());
        var profile=f.Account.Selected!.Gameplay;
        Check.True(LocalSpecialAssetsRules.Same(originals[0] with {Location=3,Slot=9},profile.SpecialAssets.Items.Single(r=>r.Slot==9&&r.Location==3)));
        Check.True(LocalSpecialAssetsRules.Same(originals[1] with {Location=3,Slot=11},profile.SpecialAssets.Items.Single(r=>r.Slot==11&&r.Location==3)));
        Check.True(stats.Values.OrderBy(x=>x.Key).SequenceEqual(f.Account.Selected.Stats.Values.OrderBy(x=>x.Key)));
        var view=LocalEntryModule.View(f.Account.Selected);
        Check.Equal(1,view.Worn.Count(r=>r.Slot==9));Check.Equal(1,view.Worn.Count(r=>r.Slot==11));
        Check.True(LocalEntryPackets.Mode1(view).Length>0);Check.True(LocalEntryPackets.Mode3(view).Length>0);
        Check.True(LocalSpecialAssetsModule.BuildProjection(f.Account.Selected,f.Assets).Last().Body.Length>0);
        foreach(ushort wrongType in new ushort[]{0,8,10})
        {
            var wrong=originals[2] with {Template=template with {WornSlot=wrongType}};
            var invalid=profile with {SpecialAssets=profile.SpecialAssets with {Items=profile.SpecialAssets.Items.Select(r=>r.InstanceId==wrong.InstanceId?wrong:r).ToImmutableArray()}};
            Check.Throws<InvalidDataException>(()=>LocalSpecialMoveRules.Plan(f.Account,invalid,Move(1,2,template.TemplateId,3,11,template.TemplateId)));
            Check.Throws<InvalidDataException>(()=>LocalSpecialAssetsRules.Validate(new([wrong with {Location=3,Slot=11}])));
        }
        foreach(var attributes in new[]{originals[2].Attributes with {Locked=true},originals[2].Attributes with {ExpiresAt=1}})
        {
            var bad=profile with {SpecialAssets=profile.SpecialAssets with {Items=profile.SpecialAssets.Items.Select(r=>r.InstanceId==originals[2].InstanceId?r with {Attributes=attributes}:r).ToImmutableArray()}};
            Check.Throws<InvalidDataException>(()=>LocalSpecialMoveRules.Plan(f.Account,bad,Move(1,2,template.TemplateId,3,11,template.TemplateId)));
        }
        await Apply(Move(1,2,template.TemplateId,3,11,template.TemplateId));
        Check.True(LocalSpecialAssetsRules.Same(originals[2] with {Location=3,Slot=11},f.Account.Selected!.Gameplay.SpecialAssets.Items.Single(r=>r.Location==3&&r.Slot==11)));
        Check.True(LocalSpecialAssetsRules.Same(originals[1] with {Slot=2},f.Account.Selected.Gameplay.SpecialAssets.Items.Single(r=>r.Location==1&&r.Slot==2)));
        await Apply(Move(3,11,template.TemplateId,1,ushort.MaxValue));
        await f.Reconnect(Guid.NewGuid());
        Check.True(f.Account.Selected!.Gameplay.SpecialAssets.Items.All(r=>r.Location!=3||r.Slot!=11));
        Check.True(LocalSpecialAssetsRules.Same(originals[2] with {Slot=0},f.Account.Selected.Gameplay.SpecialAssets.Items.Single(r=>r.InstanceId==originals[2].InstanceId)));
    }
    private static async Task Storage()
    {
        var(f,c)=await Create();var plan=Plan(f,c);string before=f.Facts();
        using(await f.Store.PrepareAuraSkinAsync(f.Account,f.Assets,plan,default)){}Check.Equal(before,f.Facts());
        f.Sql("CREATE TRIGGER fail_aura BEFORE UPDATE OF gameplay_json ON local_entry_characters BEGIN SELECT RAISE(ABORT,'aura rollback'); END;");
        try{await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var ignored=await f.Store.PrepareAuraSkinAsync(f.Account,f.Assets,plan,default);});}
        finally{f.Sql("DROP TRIGGER fail_aura;");}Check.Equal(before,f.Facts());
        using(var cts=new CancellationTokenSource())
        {cts.Cancel();await Check.ThrowsAsync<OperationCanceledException>(async()=>{using var ignored=await f.Store.PrepareAuraSkinAsync(f.Account,f.Assets,plan,cts.Token);});}
        Check.Equal(before,f.Facts());
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var ignored=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,plan.Character,plan.Assets,default);});
        var forged=plan with {Assets=plan.Assets with {Gold=plan.Assets.Gold+1}};
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var ignored=await f.Store.PrepareAuraSkinAsync(f.Account,f.Assets,forged,default);});
        var oldAccount=f.Account;var oldAssets=f.Assets;await f.Reconnect(Guid.NewGuid());
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var ignored=await f.Store.PrepareAuraSkinAsync(oldAccount,oldAssets,plan,default);});
        plan=Plan(f,c);
        using(var saved=await f.Store.PrepareAuraSkinAsync(f.Account,f.Assets,plan,default))
        {saved.Commit();f.Account=saved.ProposedAccount;f.Assets=saved.ProposedAssets;}
        await f.Reconnect(Guid.NewGuid());Check.True(f.Account.Selected!.Gameplay.AuraSkinUnlocked);Check.Equal(1,f.Assets.Items.Length);
        Check.Equal((byte)8,(byte)(LocalEntryModule.View(f.Account.Selected).EquipmentSlotMask&8));
        string committed=f.Facts();Check.Throws<InvalidDataException>(()=>Plan(f,c,122));Check.Equal(committed,f.Facts());
        var reset=f.Account.Selected with {Gameplay=f.Account.Selected.Gameplay with {AuraSkinUnlocked=false}};
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var ignored=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,reset,f.Assets,default);});
    }
    private sealed record Boot(QuestCinematicTests.Fixture F):IModuleOutcome
    {public string Status=>"AuraBoot";public ImmutableArray<IModuleState> StateChanges=>[F.Account,F.Assets];}
    private sealed class Bootstrap(QuestCinematicTests.Fixture f,ICommandExecutor inner):ICommandExecutor
    {public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        =>command is ObserveFrameCommand {Name:"AuraBoot"}?ValueTask.FromResult(new CommandEffect("AuraBoot",new Boot(f))):inner.ExecuteAsync(command,context,token);}
    private static async Task Tcp()
    {
        var(f,c)=await Create();using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(25));
        await using var owner=new GameSession(8,new Bootstrap(f,new LocalAuraSkinExecutor(f.Store,c,new FoundationExecutor())));
        await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("AuraBoot"));
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},new RouteRegistry(LocalAuraSkinModule.Routes(()=>{})),new MemorySink(),NullLogger.Instance,()=>owner);
        await server.StartAsync();using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var cancel=deadline.Token.Register(socket.Dispose);await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
        await LocalEntryTests.Send(socket,857,Convert.FromHexString("79000B00"),857);
        var mode1=(await LocalEntryTests.ReadExpected(socket,0,2,857)).Body;Check.Equal((byte)8,(byte)(mode1[127]&8));
        Check.Bytes(Convert.FromHexString("010B00"),(await LocalEntryTests.ReadExpected(socket,1,857,857)).Body);
        await LocalEntryTests.ReadExpected(socket,0,13,857);
        Check.True(owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.AuraSkinUnlocked);
        Check.Equal(1,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Items.Length);
        string committed=f.Facts();await LocalEntryTests.Send(socket,857,Convert.FromHexString("79000B00"),857);
        Check.Bytes(Convert.FromHexString("0000000B00"),(await LocalEntryTests.ReadExpected(socket,1,857,857)).Body);Check.Equal(committed,f.Facts());
    }
    private static async Task Unknown()
    {
        foreach(var fault in new[]{PotionTests.Fault.Before,PotionTests.Fault.After})
        {
            var(f,c)=await Create();var store=new PotionTests.FaultStore(f.Store){Next=fault};
            await using var owner=new GameSession(8,new Bootstrap(f,new LocalAuraSkinExecutor(store,c,new FoundationExecutor())));
            await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("AuraBoot"));
            Exception? error=null;try{await owner.SubmitAsync(Request());}catch(Exception ex){error=ex;}
            Check.True(ReferenceEquals(store.Cause,error));await owner.Completion.WaitAsync(TimeSpan.FromSeconds(10));
            Check.True(!owner.Snapshot.Active);Check.True(ReferenceEquals(store.Cause,owner.UncertainCommit!.Cause));
            Check.True(!owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.AuraSkinUnlocked);
            Check.Equal(1,store.Calls);await f.Reconnect(Guid.NewGuid());bool committed=fault==PotionTests.Fault.After;
            Check.Equal(committed,f.Account.Selected!.Gameplay.AuraSkinUnlocked);Check.Equal(committed?1:2,f.Assets.Items.Length);
        }
    }
    private static Task Actual()
    {
        if(string.IsNullOrWhiteSpace(Program.ExternalFixtures))throw new InvalidDataException("Explicit read-only PVF evidence is required");
        using var provider=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));
        var c=new LocalAuraSkinCatalog(provider);c.Prepare();Check.True(c.Source is {TemplateId:490700411,FirstBagSlot:121,LastBagSlot:176,StackLimit:1});
        var templates=new LocalPvfSpecialTemplates(provider);templates.Prepare([401590137,401590070]);
        var actual=templates.Get(401590137)??throw new InvalidDataException("Actual aura template is absent");
        Check.Equal(LocalSpecialItemKind.Avatar,actual.Kind);Check.Equal((ushort)9,actual.WornSlot);
        Check.True(LocalSpecialAssetsRules.FitsWornSlot(actual,9));Check.True(LocalSpecialAssetsRules.FitsWornSlot(actual,11));
        Check.True(!LocalSpecialAssetsRules.FitsWornSlot(actual,10));
        Check.True(templates.Get(401590070) is {Kind:LocalSpecialItemKind.Avatar,WornSlot:9});
        return Task.CompletedTask;
    }
}
