using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class Level100CapsuleTests
{
    private static readonly string Hash=new('A',64);
    private const ulong TargetExperience=9_801_000_000UL;
    private static readonly Progression ProgressionCatalog=new();
    private static readonly Skills SkillCatalog=new();
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Level100 capsule U64 exact target retains paid skills branch stage quests and adds only future level SP TP",Rules);
        yield return("Level100 capsule SQLite debit progression replay replacement owner and level100 refusal share one commit",Lifecycle);
        yield return("Level100 capsule qualification cancellation discarded preparation and SQL rollback preserve all prior facts",Rejections);
        yield return("Level100 capsule uncertain COMMIT retires owner and restores only actual persisted growth and source count",UnknownCommit);
    }

    private static LocalCharacter Character(byte level,byte grow=0x21)=>new(1,0,"CAPSULE",0,level,1,0,
        new(ImmutableDictionary<string,long>.Empty.Add("sentinel",77)),38,0,0,0,0,0,"SYNTHETIC")
        {Gameplay=new([new(10,3,8)],new(0,17,3,grow,100,156,0,100,80),
            LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(3156,2)},true){DuelSkills=new([new(10,1,12)],57,7)}};
    private static Task Rules()
    {
        foreach(byte level in new byte[]{1,85,99})
        {
            var before=Character(level);var after=LocalLevel100CapsuleRules.Use(before,ProgressionCatalog,SkillCatalog);
            Check.Equal((byte)100,after.Level);Check.Equal(TargetExperience,after.Gameplay.Progression.Experience);
            Check.Equal((ushort)(17+(100-level)*2),after.Gameplay.Progression.Sp);
            Check.Equal((ushort)(57+(100-level)*2),after.Gameplay.DuelSkills!.Sp);
            Check.Equal((ushort)(7+Enumerable.Range(level+1,100-level).Count(n=>n>=50)),after.Gameplay.DuelSkills.Tp);
            Check.Equal(new LocalLearnedSkill(10,1,12),after.Gameplay.DuelSkills.Skills.Single(s=>s.Id==10));
            Check.Equal((byte)1,after.Gameplay.DuelSkills.Skills.Single(s=>s.Id==20).Level);
            Check.Equal((ushort)(3+Enumerable.Range(level+1,100-level).Count(n=>n>=50)),after.Gameplay.Progression.Tp);
            Check.Equal((byte)0x21,after.Gameplay.Progression.GrowType);Check.Equal(before.Gameplay.Quests,after.Gameplay.Quests);
            Check.Equal(new LocalLearnedSkill(10,3,8),after.Gameplay.Skills.Single(s=>s.Id==10));
            Check.Equal((byte)1,after.Gameplay.Skills.Single(s=>s.Id==20).Level);Check.Equal(77L,after.Stats.Get("sentinel"));
            Check.Equal(1100L,after.Stats.Get("hp_max"));Check.Equal(before.Gameplay.Progression.Hp,after.Gameplay.Progression.Hp);
            Check.Equal((ulong)0,before.Gameplay.Progression.Experience);Check.Equal(level,before.Level);
        }
        Check.Throws<InvalidDataException>(()=>LocalLevel100CapsuleRules.Use(Character(1,0),ProgressionCatalog,SkillCatalog));
        var novice=Character(1,0);var selected=LocalLevel100CapsuleRules.Use(novice,1,ProgressionCatalog,SkillCatalog);
        Check.Equal((byte)100,selected.Level);Check.Equal((byte)1,selected.Gameplay.Progression.GrowType);
        Check.Equal(novice.Gameplay.Quests,selected.Gameplay.Quests);Check.Equal(TargetExperience,selected.Gameplay.Progression.Experience);
        Check.Equal(new LocalLearnedSkill(10,3,8),selected.Gameplay.Skills.Single(s=>s.Id==10));Check.True(selected.Gameplay.Skills.Any(s=>s.Id==20));
        foreach(uint invalid in new uint[]{0,2,6,uint.MaxValue})
            Check.Throws<InvalidDataException>(()=>LocalLevel100CapsuleRules.Use(novice,invalid,ProgressionCatalog,SkillCatalog));
        Check.Throws<InvalidDataException>(()=>LocalLevel100CapsuleRules.Use(Character(85),1,ProgressionCatalog,SkillCatalog));
        foreach(byte job in new byte[]{9,10})
        {
            var special=Character(85,0x20) with {Job=job};var basic=LocalLevel100CapsuleRules.Use(special,ProgressionCatalog,SkillCatalog);
            Check.Equal(job,basic.Job);Check.Equal((byte)100,basic.Level);Check.Equal((byte)0x20,basic.Gameplay.Progression.GrowType);
            Check.Equal(TargetExperience,basic.Gameplay.Progression.Experience);Check.True(basic.Gameplay.Skills.Any(s=>s.Id==20));
            Check.Throws<InvalidDataException>(()=>LocalLevel100CapsuleRules.Use(special,1,ProgressionCatalog,SkillCatalog));
        }
        Check.Throws<InvalidDataException>(()=>LocalLevel100CapsuleRules.Use(Character(100),ProgressionCatalog,SkillCatalog));
        var excess=Character(99);excess=excess with {Gameplay=excess.Gameplay with {Progression=excess.Gameplay.Progression with {Experience=TargetExperience+1}}};
        Check.Throws<InvalidDataException>(()=>LocalLevel100CapsuleRules.Use(excess,ProgressionCatalog,SkillCatalog));
        var overflow=Character(99);overflow=overflow with {Gameplay=overflow.Gameplay with {Progression=overflow.Gameplay.Progression with {Sp=ushort.MaxValue}}};
        Check.Throws<InvalidDataException>(()=>LocalLevel100CapsuleRules.Use(overflow,ProgressionCatalog,SkillCatalog));
        Check.Throws<InvalidDataException>(()=>LocalLevel100CapsuleRules.Use(Character(99),new Progression{InvalidThresholds=true},SkillCatalog));
        return Task.CompletedTask;
    }
    private sealed class Progression:ILocalProgressionCatalog
    {
        public bool InvalidThresholds;
        public long ThresholdForNext(byte level)=>InvalidThresholds?1:checked((long)level*level*1_000_000);
        public ushort SkillPointsAtLevel(byte level)=>2;
        public ushort TraitPointsAtLevel(byte level)=>(ushort)(level>=50?1:0);
        public LocalCharacterStats Growth(byte job,byte level,byte growType,LocalCharacterStats saved)=>saved with {Values=saved.Values.SetItem("hp_max",1000+level)};
    }
    private sealed class Skills:ILocalSkillCatalog
    {
        public ImmutableArray<LocalLearnedSkill> Initial(byte job)=>[];
        public bool SupportsBranch(byte job,byte grow)=>job==0&&grow==1;
        public LocalSkillDefinition? Get(byte job,ushort id)=>(job is 0 or 9 or 10)&&(id is 10 or 20)
            ?new(id,id==10,1,0,[20],[],[],[],[],[20],[],id==20?(byte)1:(byte)0,"SYNTHETIC"):null;
        public ImmutableArray<LocalSkillRequirement> AdvancementGrants(byte job,byte level,byte growType)=>level==100&&((growType&15)==1||job is 9 or 10)?[new(20,1)]:[];
    }
    private sealed class Towns:ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>true;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>true;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>false;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
    }
    private enum Fault {None,Before,After}
    private sealed class FaultStore(SqliteStateStore actual):ILocalAssetsStore
    {
        public Fault Next;public int Calls,Disposals;public IOException Cause {get;}=new("Synthetic uncertain capsule COMMIT");
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)=>actual.ReadAssetsAsync(expected,token);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)
            =>actual.PrepareAssetsAsync(expected,before,next,token);
        public async ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,CancellationToken token)
        {var write=await actual.PrepareGameplayChangeAsync(expected,before,character,next,token);var fault=Next;Next=Fault.None;return new Write(this,write,fault);}
        private sealed class Write(FaultStore owner,IPreparedLocalAssetsWrite actual,Fault fault):IPreparedLocalAssetsWrite
        {
            private bool _disposed;
            public LocalAccountSnapshot ProposedAccount=>actual.ProposedAccount;
            public LocalAssetsSnapshot ProposedAssets=>actual.ProposedAssets;
            public void Commit(){owner.Calls++;if(fault==Fault.Before)throw owner.Cause;actual.Commit();if(fault==Fault.After)throw owner.Cause;}
            public void Dispose(){if(_disposed)return;_disposed=true;owner.Disposals++;actual.Dispose();}
        }
    }
    private sealed class Fixture
    {
        public required QuestCinematicTests.Fixture F;
        public required FaultStore Store;
        public required LocalLevel100CapsuleDefinition Definition;
        public LocalLevel100CapsuleReplay? Replay;
        public LocalLevel100CapsuleCommand Request=>new(65,0,0,Definition.NativeAction,0,0,321);
        public ICommandExecutor Executor=>new LocalLevel100CapsuleExecutor(Store,()=>Definition,SkillCatalog,ProgressionCatalog,new Towns(),F.Executor(),()=>1_000_000);
        public CommandContext Context(LocalAccountSnapshot? account=null)
        {
            var context=F.Context(account);return Replay is null?context:context with {Snapshot=context.Snapshot with
                {Modules=context.Snapshot.Modules!.SetItem(typeof(LocalLevel100CapsuleReplay),Replay)}};
        }
        public uint SourceCount=>LocalItemRules.All(F.Assets).Where(i=>i.Template.TemplateId==LocalLevel100CapsuleRules.TemplateId).Aggregate(0u,(n,i)=>n+i.Count);
        public async Task<LocalLevel100CapsuleOutcome> Apply(LocalLevel100CapsuleStatus expected,LocalLevel100CapsuleCommand? request=null)
        {
            var effect=await Executor.ExecuteAsync(request??Request,Context(),default);using var prepared=effect.Prepared;
            var published=prepared is null?effect:prepared.Commit()??prepared.Success;var result=(LocalLevel100CapsuleOutcome)published.Outcome!;
            Check.Equal(expected,result.Result);
            foreach(var state in result.StateChanges)switch(state)
            {case LocalAccountSnapshot a:F.Account=a;break;case LocalAssetsSnapshot a:F.Assets=a;break;case LocalLevel100CapsuleReplay r:Replay=r;break;}
            return result;
        }
        public async Task Unchanged(string facts,LocalAssetsSnapshot assets)
        {Check.Equal(facts,F.Facts());Check.True(LocalItemRules.SameAssets(assets,await F.Store.ReadAssetsAsync(F.Account,default)));}
        public static async Task<Fixture> Create(Guid? owner=null,byte grow=0x21)
        {
            var f=await QuestCinematicTests.Fixture.Create("capsule",owner);
            var c=f.Account.Selected!;await f.Save(c with {Gameplay=c.Gameplay with {Skills=[new(10,3,8)],DuelSkills=new([new(10,1,12)],57,7),Progression=c.Gameplay.Progression with {GrowType=grow,Sp=17,Tp=3}}});
            var template=new LocalItemTemplate(LocalLevel100CapsuleRules.TemplateId,LocalItemKind.Stackable,65,120,ushort.MaxValue,100,0,1,ushort.MaxValue,Hash){PvfGiftItem=true};
            var next=LocalAssetsRules.PlanGrant(f.Account,f.Assets,new LocalAssetGrant(template,2,new(0,0)));
            using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default))
            {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
            return new(){F=f,Store=new(f.Store),Definition=new(template,LocalLevel100CapsuleRules.NativeAction,100,1000,["seria room"])};
        }
    }

    private static async Task Lifecycle()
    {
        var f=await Fixture.Create();var original=f.F.Account.Selected!;long gold=f.F.Assets.Gold;var stale=f.Context();
        await f.Apply(LocalLevel100CapsuleStatus.Used);Check.Equal(1u,f.SourceCount);
        var c=f.F.Account.Selected!;Check.Equal((byte)100,c.Level);Check.Equal(TargetExperience,c.Gameplay.Progression.Experience);
        Check.Equal((ushort)173,c.Gameplay.Progression.Sp);Check.Equal((ushort)54,c.Gameplay.Progression.Tp);
        Check.Equal((ushort)213,c.Gameplay.DuelSkills!.Sp);Check.Equal((ushort)58,c.Gameplay.DuelSkills.Tp);
        Check.Equal(new LocalLearnedSkill(10,1,12),c.Gameplay.DuelSkills.Skills.Single(s=>s.Id==10));
        Check.Equal((byte)0x21,c.Gameplay.Progression.GrowType);Check.Equal(original.Gameplay.Quests,c.Gameplay.Quests);
        Check.Equal(new LocalLearnedSkill(10,3,8),c.Gameplay.Skills.Single(s=>s.Id==10));Check.True(c.Gameplay.Skills.Any(s=>s.Id==20));
        Check.Equal(gold,f.F.Assets.Gold);Check.Equal(1,f.F.Assets.Receipts.Count);Check.Equal(original.Revision+1,c.Revision);
        string committed=f.F.Facts();var assets=f.F.Assets;
        await f.Apply(LocalLevel100CapsuleStatus.Replay);await f.Unchanged(committed,assets);
        await f.Apply(LocalLevel100CapsuleStatus.Rejected,f.Request with {Sequence=322});await f.Unchanged(committed,assets);
        await f.F.Reconnect(Guid.NewGuid());f.Replay=null;
        Check.Equal((byte)100,f.F.Account.Selected!.Level);Check.Equal(1u,f.SourceCount);Check.Equal(1,f.F.Assets.Receipts.Count);
        var old=await f.Executor.ExecuteAsync(f.Request,stale,default);Check.Equal(LocalLevel100CapsuleStatus.LeaseLost,((LocalLevel100CapsuleOutcome)old.Outcome!).Result);
        await f.Apply(LocalLevel100CapsuleStatus.Rejected);Check.Equal(1u,f.SourceCount);

        var choice=await Fixture.Create(grow:0);string novice=choice.F.Facts();var noviceAssets=choice.F.Assets;
        foreach(uint invalid in new uint[]{0,2,6,uint.MaxValue})
        {await choice.Apply(LocalLevel100CapsuleStatus.Rejected,choice.Request with {Argument0=invalid});await choice.Unchanged(novice,noviceAssets);}
        var request=choice.Request with {Argument0=1};
        choice.F.Sql("CREATE TRIGGER reject_capsule_choice BEFORE UPDATE OF gameplay_json ON local_entry_characters BEGIN SELECT RAISE(ABORT,'capsule choice rollback'); END");
        try{await choice.Apply(LocalLevel100CapsuleStatus.PersistenceFailure,request);await choice.Unchanged(novice,noviceAssets);}
        finally{choice.F.Sql("DROP TRIGGER reject_capsule_choice");}
        await choice.Apply(LocalLevel100CapsuleStatus.Used,request);
        Check.Equal((byte)100,choice.F.Account.Selected!.Level);Check.Equal((byte)1,choice.F.Account.Selected.Gameplay.Progression.GrowType);
        Check.Equal(1u,choice.SourceCount);Check.True(choice.F.Account.Selected.Gameplay.Skills.Any(s=>s.Id==20));
        committed=choice.F.Facts();assets=choice.F.Assets;
        await choice.Apply(LocalLevel100CapsuleStatus.Replay,request);await choice.Unchanged(committed,assets);
        await choice.Apply(LocalLevel100CapsuleStatus.Rejected,request with {Argument0=2});await choice.Unchanged(committed,assets);
    }
    private static async Task Rejections()
    {
        var f=await Fixture.Create();string original=f.F.Facts();var assets=f.F.Assets;
        foreach(var request in new[]{f.Request with {Action=1},f.Request with {Slot=66},f.Request with {List=1},f.Request with {Reserved=1},f.Request with {Argument0=1},f.Request with {Argument1=1}})
        {await f.Apply(LocalLevel100CapsuleStatus.Rejected,request);await f.Unchanged(original,assets);}
        var definition=f.Definition;
        foreach(var invalid in new[]{definition with {Template=definition.Template with {ResourceHash=new string('B',64)}},
            definition with {Template=definition.Template with {ResourceExpiration=999}},definition with {UsablePlaces=["village"]},definition with {TargetLevel=99}})
        {f.Definition=invalid;await f.Apply(LocalLevel100CapsuleStatus.Rejected);await f.Unchanged(original,assets);}
        f.Definition=definition;
        var phase=await f.Executor.ExecuteAsync(f.Request,f.Context(f.F.Account with {Phase=LocalEntryPhase.TownLoading}),default);
        Check.Equal(LocalLevel100CapsuleStatus.Rejected,((LocalLevel100CapsuleOutcome)phase.Outcome!).Result);
        foreach(string change in new[]{"'$.Locked',json('true')","'$.ExpiresAt',999"})
        {
            // Seed an existing locked/expired source only in this isolated DB;
            // normal gameplay is correctly unable to forge frozen attributes.
            f.F.Sql("UPDATE local_item_assets SET attributes_json=json_set(attributes_json,"+change+")");
            f.F.Assets=await f.F.Store.ReadAssetsAsync(f.F.Account,default);
            string saved=f.F.Facts();var before=f.F.Assets;await f.Apply(LocalLevel100CapsuleStatus.Rejected);await f.Unchanged(saved,before);
            f.F.Sql("UPDATE local_item_assets SET attributes_json=json_set(attributes_json,'$.Locked',json('false'),'$.ExpiresAt',NULL)");
            f.F.Assets=await f.F.Store.ReadAssetsAsync(f.F.Account,default);
        }
        original=f.F.Facts();assets=f.F.Assets;
        using(var cancellation=new CancellationTokenSource())
        {cancellation.Cancel();await Check.ThrowsAsync<OperationCanceledException>(async()=>await f.Executor.ExecuteAsync(f.Request,f.Context(),cancellation.Token));}
        var discarded=await f.Executor.ExecuteAsync(f.Request,f.Context(),default);Check.True(discarded.Prepared is not null);discarded.Prepared!.Dispose();await f.Unchanged(original,assets);
        f.F.Sql("CREATE TRIGGER reject_capsule BEFORE UPDATE OF gameplay_json ON local_entry_characters BEGIN SELECT RAISE(ABORT,'capsule rollback'); END");
        try{await f.Apply(LocalLevel100CapsuleStatus.PersistenceFailure);await f.Unchanged(original,assets);}
        finally{f.F.Sql("DROP TRIGGER reject_capsule");}
        await f.Apply(LocalLevel100CapsuleStatus.Used);Check.Equal(1u,f.SourceCount);
    }
    private sealed record BootOutcome(Fixture Fixture):IModuleOutcome
    {public string Status=>"SyntheticCapsuleBoot";public ImmutableArray<IModuleState> StateChanges=>[Fixture.F.Account,Fixture.F.Assets];}
    private sealed class Bootstrap:ICommandExecutor
    {
        public Fixture Fixture=null!;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)=>
            command is ObserveFrameCommand {Name:"SyntheticCapsuleBoot"}?ValueTask.FromResult(new CommandEffect("SyntheticCapsuleBoot",new BootOutcome(Fixture))):Fixture.Executor.ExecuteAsync(command,context,token);
    }
    private static async Task UnknownCommit()
    {
        foreach(var fault in new[]{Fault.Before,Fault.After})
        {
            var boot=new Bootstrap();await using var owner=new GameSession(8,boot);var f=await Fixture.Create(owner.Id);boot.Fixture=f;
            await owner.SubmitAsync(new ObserveFrameCommand("SyntheticCapsuleBoot"));var before=f.F.Assets;f.Store.Next=fault;
            Exception? observed=null;try{await owner.SubmitAsync(f.Request);}catch(Exception ex){observed=ex;}
            Check.True(ReferenceEquals(f.Store.Cause,observed));await owner.Completion.WaitAsync(TimeSpan.FromSeconds(10));
            Check.True(!owner.Snapshot.Active);Check.True(ReferenceEquals(observed,owner.UncertainCommit!.Cause));
            Check.True(LocalItemRules.SameAssets(before,owner.Snapshot.Get<LocalAssetsSnapshot>()!));Check.Equal((byte)22,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Level);
            Check.Equal(1,f.Store.Calls);Check.Equal(1,f.Store.Disposals);
            await f.F.Reconnect(Guid.NewGuid());bool committed=fault==Fault.After;
            Check.Equal(committed?1u:2u,f.SourceCount);Check.Equal(committed?(byte)100:(byte)22,f.F.Account.Selected!.Level);
            Check.Equal(committed?TargetExperience:0UL,f.F.Account.Selected.Gameplay.Progression.Experience);Check.Equal(committed?1:0,f.F.Assets.Receipts.Count);
            await f.Apply(committed?LocalLevel100CapsuleStatus.Rejected:LocalLevel100CapsuleStatus.Used);Check.Equal(1u,f.SourceCount);
        }
    }
}
