using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class FatigueItemTests
{
    private static readonly string Hash=new('A',64);
    private static LocalItemTemplate Template()=>new(7005,LocalItemKind.Stackable,65,120,ushort.MaxValue,99,0,1,ushort.MaxValue,Hash);
    private static LocalFatigueItemDefinition Definition()=>new(Template(),30,100,1000,null,["village","seria room"]);
    private static readonly Towns TownCatalog=new();
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Fatigue item native fixed156 exact boundary daily rollover level scene and source qualification",Rules);
        yield return("Fatigue item SQLite source debit fatigue shared cooldown immediate replay reconnect and final source",Lifecycle);
        yield return("Fatigue item cancellation rollback discarded prepare and uncertain COMMIT preserve durable facts",Failures);
        yield return("Fatigue item daily count persists with debit rejects replay bypass and resets at06",DailyUses);
        yield return("Fatigue resources finite add-fatigue lifecycle and purchase metadata never create a daily use limit",Resources);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Actual PVF no-usage-count fatigue family prepares verified sources and refuses special qualification",ActualResources);
        yield return("Actual PVF10164964 daily100 fatigue potion prepares complete source and restores100",ActualDailyPotion);
    }

    private sealed class Towns:ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>town==38;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>town is 38 or 39;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>false;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
    }
    private sealed class Catalog:ILocalFatigueItemCatalog
    {
        public LocalFatigueItemDefinition Current=Definition();
        public LocalFatigueItemDefinition? GetFatigueItem(uint id)=>id==Current.Template.TemplateId?Current:null;
    }
    private sealed class Fixture
    {
        public required QuestCinematicTests.Fixture F;
        public required PotionTests.FaultStore Store;
        public readonly Catalog Catalog=new();
        public long Now=new DateTimeOffset(2026,10,17,2,0,0,TimeSpan.Zero).ToUnixTimeMilliseconds();
        public LocalFatigueItemReplay? Replay;
        public LocalDungeonState? Run;
        public LocalTownRecovery? Recovery;
        public LocalFatigueItemCommand Request(ushort sequence=321)=>new(sequence,65,0);
        public ICommandExecutor Executor=>new LocalFatigueItemExecutor(Store,Catalog,TownCatalog,new FoundationExecutor(),()=>Now);
        public CommandContext Context(LocalAccountSnapshot? account=null)
        {
            var context=F.Context(account);var modules=context.Snapshot.Modules!;
            if(Replay is not null)modules=modules.SetItem(typeof(LocalFatigueItemReplay),Replay);
            if(Run is not null)modules=modules.SetItem(typeof(LocalDungeonState),Run);
            if(Recovery is not null)modules=modules.SetItem(typeof(LocalTownRecovery),Recovery);
            return context with {Snapshot=context.Snapshot with {Modules=modules}};
        }
        public uint Count=>LocalItemRules.All(F.Assets).Where(i=>i.Template.TemplateId==7005).Aggregate(0u,(n,i)=>n+i.Count);
        public ushort Fatigue=>F.Account.Selected!.Gameplay.Progression.Fatigue;
        public async Task<LocalFatigueItemOutcome> Apply(LocalFatigueItemStatus expected,LocalFatigueItemCommand? request=null)
        {
            var effect=await Executor.ExecuteAsync(request??Request(),Context(),default);using var prepared=effect.Prepared;
            var result=(LocalFatigueItemOutcome)(prepared is null?effect:prepared.Commit()??prepared.Success).Outcome!;
            Check.Equal(expected,result.Result);
            foreach(var state in result.StateChanges)switch(state)
            {case LocalAccountSnapshot a:F.Account=a;break;case LocalAssetsSnapshot a:F.Assets=a;break;case LocalFatigueItemReplay r:Replay=r;break;}
            return result;
        }
        public async Task Unchanged(string facts,LocalAssetsSnapshot assets)
        {Check.Equal(facts,F.Facts());Check.True(LocalItemRules.SameAssets(assets,await F.Store.ReadAssetsAsync(F.Account,default)));}
        public static async Task<Fixture> Create(Guid? owner=null,DateTimeOffset? acquiredAt=null)
        {
            var f=await QuestCinematicTests.Fixture.Create("fatigue-item",owner);var result=new Fixture{F=f,Store=new(f.Store)};
            if(acquiredAt is {} instant)result.Now=instant.ToUnixTimeMilliseconds();
            var c=f.Account.Selected!;
            await f.Save(c with {Gameplay=c.Gameplay with {Progression=c.Gameplay.Progression with
                {Fatigue=20,FatigueDay=LocalProgressionRules.DayKey(DateTimeOffset.FromUnixTimeMilliseconds(result.Now))}}});
            var next=LocalAssetsRules.PlanGrant(f.Account,f.Assets,[new(Template(),3,new(0,0))]);
            using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default))
            {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
            return result;
        }
    }
    private static async Task Rules()
    {
        var f=await Fixture.Create();var account=f.F.Account;var c=account.Selected!;var definition=Definition();
        LocalFatigueItemPlan Plan(LocalCharacter character,LocalFatigueItemDefinition? item=null)
            =>LocalFatigueItemRules.Plan(account with {Selected=character},f.F.Assets,f.Request(),item??definition,TownCatalog,f.Now);
        LocalCharacter With(ushort remaining)=>c with {Gameplay=c.Gameplay with {Progression=c.Gameplay.Progression with {Fatigue=remaining}}};
        Check.Equal((ushort)156,Plan(With(126)).Character.Gameplay.Progression.Fatigue);
        Check.Equal((ushort)30,Plan(With(0)).Character.Gameplay.Progression.Fatigue);
        Check.Throws<InvalidDataException>(()=>Plan(With(127)));
        Check.Throws<InvalidDataException>(()=>Plan(With(156)));
        Check.Equal((ushort)156,Plan(With(0),definition with {Amount=156}).Character.Gameplay.Progression.Fatigue);
        Check.Throws<InvalidDataException>(()=>Plan(With(1),definition with {Amount=156}));
        Check.Throws<InvalidDataException>(()=>Plan(With(0),definition with {Amount=0}));
        Check.Throws<InvalidDataException>(()=>Plan(With(0),definition with {Amount=157}));
        Check.Throws<InvalidDataException>(()=>Plan(c with {Gameplay=c.Gameplay with {Progression=c.Gameplay.Progression with {Fatigue=157}}}));
        Check.Throws<InvalidDataException>(()=>Plan(c with {Gameplay=c.Gameplay with {Progression=c.Gameplay.Progression with {FatigueDay=20261016}}}));
        // A future saved day never rolls backward. The original state remains immutable.
        Check.Equal(20261018L,Plan(c with {Gameplay=c.Gameplay with {Progression=c.Gameplay.Progression with {FatigueDay=20261018}}}).Character.Gameplay.Progression.FatigueDay);
        Check.Equal((ushort)20,c.Gameplay.Progression.Fatigue);Check.Equal(3u,f.Count);
        string facts=f.F.Facts();var assets=f.F.Assets;
        foreach(var request in new[]{f.Request() with {List=2},f.Request() with {Slot=64},f.Request() with {Reserved0=1},
            f.Request() with {Action=108},f.Request() with {Reserved1=1},f.Request() with {Reserved2=1}})
        {await f.Apply(LocalFatigueItemStatus.Rejected,request);await f.Unchanged(facts,assets);}
        foreach(var invalid in new[]{definition with {MaximumLevel=1},definition with {UsablePlaces=["seria room"]},
            definition with {UsablePlaces=[]},definition with {UsablePlaces=["village","dungeon"]},
            definition with {Template=definition.Template with {ResourceHash=new string('B',64)}},
            definition with {Template=definition.Template with {UsableJobs=2}},
            definition with {Template=definition.Template with {ResourceExpiration=f.Now/1000-1}}})
        {f.Catalog.Current=invalid;await f.Apply(LocalFatigueItemStatus.Rejected);await f.Unchanged(facts,assets);}
        f.Catalog.Current=definition;
        foreach(var phase in new[]{LocalDungeonPhase.Selecting,LocalDungeonPhase.Loading,LocalDungeonPhase.Ready})
        {f.Run=new(account.OwnerGuid,account.Epoch,c.Id,phase,1,[],null);await f.Apply(LocalFatigueItemStatus.Rejected);}
        f.Run=null;f.Recovery=new(account.OwnerGuid,account.Epoch,c.Id,Guid.NewGuid());await f.Apply(LocalFatigueItemStatus.Rejected);f.Recovery=null;
        Check.True(!LocalFatigueItemRules.CanUse(account with {Phase=LocalEntryPhase.TownLoading},null,null));
        Check.True(!LocalFatigueItemRules.CanUse(account with {Selected=c with {Gameplay=c.Gameplay with {Progression=c.Gameplay.Progression with {Hp=0}}}},null,null));
        Check.Equal((ushort)50,Plan(c with {Level=100}).Character.Gameplay.Progression.Fatigue);
        await f.Unchanged(facts,assets);
    }
    private static async Task Lifecycle()
    {
        var f=await Fixture.Create();var original=f.F.Account.Selected!;var source=LocalItemRules.All(f.F.Assets).Single();var request=f.Request();
        await f.Apply(LocalFatigueItemStatus.Used,request);Check.Equal((ushort)50,f.Fatigue);Check.Equal(2u,f.Count);
        Check.Equal(source.InstanceId,LocalItemRules.All(f.F.Assets).Single().InstanceId);
        Check.Equal(f.Now+1000,f.F.Account.Selected!.Gameplay.PotionCooldowns["item:7005"]);
        Check.Equal(original.Gameplay.Progression with {Fatigue=50},f.F.Account.Selected.Gameplay.Progression);
        Check.Equal(original.Gameplay.Quests,f.F.Account.Selected.Gameplay.Quests);Check.True(f.F.Assets.Receipts.IsEmpty);
        string facts=f.F.Facts();var assets=f.F.Assets;await f.Apply(LocalFatigueItemStatus.Replay,request);await f.Unchanged(facts,assets);
        await f.Apply(LocalFatigueItemStatus.Rejected,f.Request(322));await f.Unchanged(facts,assets);
        f.Now+=1000;await f.Apply(LocalFatigueItemStatus.Used,f.Request(322));Check.Equal((ushort)80,f.Fatigue);Check.Equal(1u,f.Count);
        var stale=f.Context();await f.F.Reconnect(Guid.NewGuid());f.Replay=null;
        await f.Apply(LocalFatigueItemStatus.Rejected,f.Request(323));Check.Equal((ushort)80,f.Fatigue);Check.Equal(1u,f.Count);
        var old=await f.Executor.ExecuteAsync(request,stale,default);Check.Equal(LocalFatigueItemStatus.LeaseLost,((LocalFatigueItemOutcome)old.Outcome!).Result);
        f.Now+=1000;await f.Apply(LocalFatigueItemStatus.Used,f.Request(323));Check.Equal((ushort)110,f.Fatigue);Check.Equal(0u,f.Count);
        facts=f.F.Facts();assets=f.F.Assets;await f.Apply(LocalFatigueItemStatus.Replay,f.Request(323));await f.Unchanged(facts,assets);
        f.Now+=1000;await f.Apply(LocalFatigueItemStatus.Rejected,f.Request(324));await f.Unchanged(facts,assets);
        // The same shared key used by HP/MP and EXP consumables must block this owner too.
        var g=await Fixture.Create();g.Catalog.Current=Definition() with {CooldownGroup=2};var c=g.F.Account.Selected!;
        await g.F.Save(c with {Gameplay=c.Gameplay with {PotionCooldowns=ImmutableDictionary<string,long>.Empty.Add("group:2",g.Now+1)}});
        await g.Apply(LocalFatigueItemStatus.Rejected);g.Now++;await g.Apply(LocalFatigueItemStatus.Used);Check.Equal((ushort)50,g.Fatigue);
    }
    private sealed record Boot(Fixture Fixture):IModuleOutcome
    {public string Status=>"SyntheticFatigueBoot";public ImmutableArray<IModuleState> StateChanges=>[Fixture.F.Account,Fixture.F.Assets];}
    private sealed class Bootstrap:ICommandExecutor
    {
        public Fixture Fixture=null!;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"SyntheticFatigueBoot"}
                ?ValueTask.FromResult(new CommandEffect("SyntheticFatigueBoot",new Boot(Fixture)))
                :Fixture.Executor.ExecuteAsync(command,context,token);
    }
    private static async Task Failures()
    {
        var f=await Fixture.Create();f.Catalog.Current=Definition() with {DailyLimit=1};string facts=f.F.Facts();var assets=f.F.Assets;
        using(var cancel=new CancellationTokenSource())
        {cancel.Cancel();await Check.ThrowsAsync<OperationCanceledException>(async()=>await f.Executor.ExecuteAsync(f.Request(),f.Context(),cancel.Token));}
        var discarded=await f.Executor.ExecuteAsync(f.Request(),f.Context(),default);Check.True(discarded.Prepared is not null);discarded.Prepared!.Dispose();
        await f.Unchanged(facts,assets);
        foreach(string change in new[]{"'$.Locked',json('true')","'$.ExpiresAt',1"})
        {
            f.F.Sql("UPDATE local_item_assets SET attributes_json=json_set(attributes_json,"+change+")");
            f.F.Assets=await f.F.Store.ReadAssetsAsync(f.F.Account,default);var prior=f.F.Assets;
            await f.Apply(LocalFatigueItemStatus.Rejected);await f.Unchanged(facts,prior);
            f.F.Sql("UPDATE local_item_assets SET attributes_json=json_set(attributes_json,'$.Locked',json('false'),'$.ExpiresAt',NULL)");
            f.F.Assets=await f.F.Store.ReadAssetsAsync(f.F.Account,default);
        }
        f.F.Sql("CREATE TRIGGER reject_fatigue BEFORE UPDATE OF gameplay_json ON local_entry_characters BEGIN SELECT RAISE(ABORT,'fatigue rollback'); END");
        try{await f.Apply(LocalFatigueItemStatus.PersistenceFailure);await f.Unchanged(facts,assets);}
        finally{f.F.Sql("DROP TRIGGER reject_fatigue");}
        foreach(var fault in new[]{PotionTests.Fault.Before,PotionTests.Fault.After})
        {
            var boot=new Bootstrap();await using var owner=new GameSession(8,boot);var g=await Fixture.Create(owner.Id);boot.Fixture=g;
            g.Catalog.Current=Definition() with {DailyLimit=1};
            await owner.SubmitAsync(new ObserveFrameCommand("SyntheticFatigueBoot"));var before=g.F.Assets;g.Store.Next=fault;
            Exception? observed=null;try{await owner.SubmitAsync(g.Request());}catch(Exception ex){observed=ex;}
            Check.True(ReferenceEquals(g.Store.Cause,observed));await owner.Completion.WaitAsync(TimeSpan.FromSeconds(10));
            Check.True(!owner.Snapshot.Active);Check.True(ReferenceEquals(observed,owner.UncertainCommit!.Cause));
            Check.Equal(1,g.Store.Calls);Check.Equal(1,g.Store.Disposals);Check.True(LocalItemRules.SameAssets(before,owner.Snapshot.Get<LocalAssetsSnapshot>()!));
            await g.F.Reconnect(Guid.NewGuid());g.Replay=null;bool committed=fault==PotionTests.Fault.After;
            Check.Equal(committed?2u:3u,g.Count);Check.Equal(committed?(ushort)50:(ushort)20,g.Fatigue);
            Check.Equal(committed?1:0,g.F.Account.Selected!.Gameplay.FatigueItemUses.Count);
            Check.True(g.F.Assets.Receipts.IsEmpty);await g.Apply(committed?LocalFatigueItemStatus.Rejected:LocalFatigueItemStatus.Used);
        }
    }

    private static async Task DailyUses()
    {
        var f=await Fixture.Create();f.Catalog.Current=Definition() with {DailyLimit=1};
        await f.Apply(LocalFatigueItemStatus.Used);Check.Equal((ushort)50,f.Fatigue);Check.Equal(2u,f.Count);
        Check.Equal((byte)1,f.F.Account.Selected!.Gameplay.FatigueItemUses[7005].Count);
        string facts=f.F.Facts();var assets=f.F.Assets;
        await f.Apply(LocalFatigueItemStatus.Replay);await f.Unchanged(facts,assets);
        f.Now+=1000;var rejected=await f.Apply(LocalFatigueItemStatus.Rejected,f.Request(322));
        Check.Equal("Fatigue item daily use limit has been reached",rejected.Reason!);await f.Unchanged(facts,assets);
        await f.F.Reconnect(Guid.NewGuid());f.Replay=null;
        rejected=await f.Apply(LocalFatigueItemStatus.Rejected,f.Request(323));
        Check.Equal("Fatigue item daily use limit has been reached",rejected.Reason!);
        Check.Equal((byte)1,f.F.Account.Selected!.Gameplay.FatigueItemUses[7005].Count);
        // The day before06 still shares the old quota; after06 new fatigue must
        // first be spent before another potion is eligible, independently of quota.
        f.Now=new DateTimeOffset(2026,10,17,21,59,59,TimeSpan.Zero).ToUnixTimeMilliseconds();
        await f.Apply(LocalFatigueItemStatus.Rejected,f.Request(324));
        f.Now+=1000;await f.Apply(LocalFatigueItemStatus.Rejected,f.Request(325));Check.Equal(2u,f.Count);
        var c=f.F.Account.Selected!;
        await f.F.Save(c with {Gameplay=c.Gameplay with {Progression=c.Gameplay.Progression with {Fatigue=20,FatigueDay=20261018}}});
        await f.Apply(LocalFatigueItemStatus.Used,f.Request(326));Check.Equal(1u,f.Count);
        Check.Equal(new LocalFatigueItemUse(20261018,1),f.F.Account.Selected!.Gameplay.FatigueItemUses[7005]);
        f.Now-=24*60*60*1000;await f.Apply(LocalFatigueItemStatus.Rejected,f.Request(327));Check.Equal(1u,f.Count);
        var other=await Fixture.Create();other.Catalog.Current=Definition() with {DailyLimit=1};
        await other.Apply(LocalFatigueItemStatus.Used);Check.Equal((ushort)50,other.Fatigue);
    }

    private static string Text()=>"[name]\n`Synthetic fatigue source`\n[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n"
        +"[attach type]\n`[account]`\n[stackable type]\n`[expert town potion]` 0\n[stack limit]\n99\n"
        +"[action type]\n`[add fatigue]` 30\n[/action type]\n[action usable place]\n`[village]` `[seria room]`\n[/action usable place]\n"
        +"[use action packet]\n1\n[cool time]\n1000\n[cooltime maintenance]\n1 1 1\n";
    private static LocalFatigueItemDefinition Parse(string text)=>LocalFatigueItemResources.Parse(LocalPvfGiftItemTemplates.Parse(7105,false,text,Hash),text);
    private static Task Resources()
    {
        var item=Parse(Text());Check.Equal((ushort)30,item.Amount);Check.Equal((byte)100,item.MaximumLevel);Check.True(item.CooldownGroup is null);
        string buying="[need material]\n8073 65\n[/need material]\n[daily purchase limit]\n`account` 1\n[reset daily purchase item]\n";
        var bought=Parse(Text()+buying);Check.Equal(item.Amount,bought.Amount);Check.Equal(item.CooldownMilliseconds,bought.CooldownMilliseconds);
        Check.Equal(item.Template,bought.Template);Check.True(item.UsablePlaces.SequenceEqual(bought.UsablePlaces));
        foreach(string lifetime in new[]{"[expiration date]\n`2030-11-30 06:00:00`\n","[usable period]\n7\n","[daily delete item]\n1\n"})
        {
            var definition=Parse(Text()+lifetime);Check.Equal(item.Amount,definition.Amount);
            Check.True(definition.Template.ResourceExpiration is not null||definition.Template.RelativeLifetimeSeconds!=0||definition.Template.DailyDeletion);
            Check.Throws<InvalidDataException>(()=>LocalFatigueItemResources.Parse(item.Template,Text()+lifetime));
        }
        Check.Equal((byte)1,Parse(Text()+"[total usable count]\n1\n").DailyLimit);
        Check.Equal((byte)0,item.DailyLimit);Check.Equal((byte)0,bought.DailyLimit);
        foreach(string invalid in new[]{Text()+"[total usable count]\n0\n",Text()+"[total usable count]\n256\n",
            Text()+"[total weekly usable count]\n1\n",Text()+"[total usable count group]\n1\n",
            Text()+"[impossible contents]\n`delete booster`\n[/impossible contents]\n",
            Text()+"[hp recovery]\n30\n",Text()+"[expert type]\n`[alchemist]`\n",
            Text()+"[item category]\n`must use at pcbang`\n[/item category]\n",Text()+"[unknown fatigue qualification]\n1\n",
            Text().Replace("1 1 1","1 0 1",StringComparison.Ordinal),Text().Replace("`[add fatigue]` 30","`[add fatigue]` 0",StringComparison.Ordinal),
            Text().Replace("`[add fatigue]` 30","`[add fatigue]` 157",StringComparison.Ordinal),
            Text().Replace("`[add fatigue]` 30","`[random recovery fatigue]` 30",StringComparison.Ordinal),
            Text().Replace("`[add fatigue]` 30","`[add fatigue]` 30 1",StringComparison.Ordinal),
            Text().Replace("[/action type]\n","",StringComparison.Ordinal),Text().Replace("[use action packet]\n1","[use action packet]\n0",StringComparison.Ordinal)})
            Check.Throws<InvalidDataException>(()=>Parse(invalid));
        return Task.CompletedTask;
    }
    private static readonly uint[] ActualIds=
    [7518,7644,7645,8079,8132,8133,8221,2600413,2749135,10000884,10000885,10002578,10002851,10002900,
        10003093,10004133,10005059,10005187,10005911,10006112,10013077,10013078,10094058,10098020,
        10098506,10098507,10098508,10098509,10098510,10098511,10098512,10098513,10098514,10098515,
        10148005,10148598,10148601,10158697,10158966,10160408,10161254,10163829,10310325,10318852,
        490002780,490007909,490007911,490007913,490019854,490020183,490022685,490022686,490704742,
        490704743,490706432,490706433,490707529,490708179,490708525,490709073,490709752];
    private static Task ActualResources()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var index=provider.ReadIndex("stackable",1024*1024);var catalog=new LocalFatigueItemResources();
        var items=new LocalPvfItemTemplates(provider);int prepared=0;
        Check.Equal(61,ActualIds.Length);Check.Equal(61,ActualIds.Distinct().Count());
        foreach(uint id in ActualIds)
        {
            string path=index.Entries[id],text=provider.ReadText(path,1024*1024),hash=provider.Probe(path).Sha256;
            if(id==8221)
            {Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(id,false,text,hash));continue;}
            var source=LocalPvfGiftItemTemplates.Parse(id,false,text,hash);
            bool accepted=catalog.Prepare(source,text);
            if(id is 490007909 or 490007911 or 490007913 or 2600413)
            {Check.True(!accepted);Check.True(catalog.GetFatigueItem(id) is null);continue;}
            Check.True(accepted,"Expected ordinary fatigue source to prepare: "+id);prepared++;
            var item=catalog.GetFatigueItem(id)!;Check.True(ReferenceEquals(source,item.Template));Check.True(item.Amount is >0 and <=156);
            items.RegisterGiftTemplates([source]);
            var registered=items.GetFatigueItem(id);Check.True(registered is not null,"Runtime fatigue catalog was not populated: "+id);
            Check.Equal(item.Amount,registered!.Amount);Check.Equal(item.Template,registered.Template);
            if(id==490706432){Check.Equal((ushort)10,item.Amount);Check.True(source.DailyDeletion);Check.Equal(1000u,item.CooldownMilliseconds);}
            if(id==490706433)Check.Equal((ushort)30,item.Amount);
            if(id==490709073)Check.Equal((ushort)50,item.Amount);
        }
        Check.Equal(56,prepared);return Task.CompletedTask;
    }
    private static async Task ActualDailyPotion()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        string path=provider.ReadIndex("stackable",1024*1024).Entries[10164964];
        string text=provider.ReadText(path,1024*1024),hash=provider.Probe(path).Sha256;
        var source=LocalPvfGiftItemTemplates.Parse(10164964,false,text,hash);
        var items=new LocalPvfItemTemplates(provider);items.RegisterGiftTemplates([source]);
        var definition=items.GetFatigueItem(10164964)!;Check.True(definition is not null);
        Check.Equal((ushort)100,definition!.Amount);Check.Equal((byte)1,definition.DailyLimit);
        Check.Equal(10000u,definition.CooldownMilliseconds);Check.Equal(1u,source.StackLimit);
        // The shared inventory debit checks wall-clock expiry. Issue this finite-life
        // potion on the same day used for the character's initial fatigue quota.
        var acquiredAt=DateTimeOffset.UtcNow;
        var f=await Fixture.Create(acquiredAt:acquiredAt);var c=f.F.Account.Selected!;
        var grant=LocalGiftBoxRules.Grant(source,1,acquiredAt);
        var granted=LocalAssetsRules.PlanGrant(f.F.Account,f.F.Assets,[grant]);
        using(var write=await f.F.Store.PrepareGameplayChangeAsync(f.F.Account,f.F.Assets,c,granted,default))
        {write.Commit();f.F.Account=write.ProposedAccount;f.F.Assets=write.ProposedAssets;granted=write.ProposedAssets;}
        var row=LocalItemRules.All(granted).Single(i=>i.Template.TemplateId==10164964);
        var expiry=acquiredAt.AddDays(30).ToUnixTimeSeconds();
        Check.Equal<long?>(expiry,row.Attributes.ExpiresAt);
        var request=f.Request() with {Slot=row.Slot};
        Check.Throws<InvalidDataException>(()=>LocalFatigueItemRules.Plan(f.F.Account,granted,request,definition,TownCatalog,expiry*1000));
        var plan=LocalFatigueItemRules.Plan(f.F.Account,granted,request,definition,TownCatalog,f.Now);
        Check.Equal((ushort)120,plan.Character.Gameplay.Progression.Fatigue);
        Check.Equal((byte)1,plan.Character.Gameplay.FatigueItemUses[10164964].Count);
        Check.True(!LocalItemRules.All(plan.Assets).Any(i=>i.Template.TemplateId==10164964));
    }
}
