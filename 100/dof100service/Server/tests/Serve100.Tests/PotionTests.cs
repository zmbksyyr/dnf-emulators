using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class PotionTests
{
    internal static readonly string Hash=new('A',64);
    internal static LocalItemTemplate Template(uint id)=>new(id,LocalItemKind.Stackable,65,120,ushort.MaxValue,99,0,1,ushort.MaxValue,Hash);
    internal static string Text(string effect="[hp recovery]\n`+` 180 1000 `myself`\n",string group="[cooltime group]\n0\n")=>
        "[name]\n`Synthetic potion`\n[usable job]\n`[all]`\n[/usable job]\n[minimum level]\n1\n[attach type]\n`[free]`\n[stackable type]\n`[waste]` 4\n[item group name]\n`potion`\n[cool time]\n10000\n"+group+effect;
    internal sealed class Catalog : ILocalPotionCatalog
    {
        public LocalPotionDefinition? GetPotion(uint id)=>id switch
        {
            10 or 12=>LocalPvfPotionCatalog.Parse(Template(id),Text()),
            11=>LocalPvfPotionCatalog.Parse(Template(id),Text("[mp recovery]\n`+` 150 1000 `myself`\n","[cooltime group]\n1\n")),
            13=>LocalPvfPotionCatalog.Parse(Template(id),Text("[hp recovery]\n`%` 12.5 1000 `myself`\n[mp recovery]\n`+` 10 0 `myself`\n","").Replace("10000\n","0\n")),
            _=>null
        };
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Potion PVF flat percent mixed duration group0 and unsupported effect grammar",Resources);
        yield return("Potion independent command44 success and failure vectors and malformed inputs",Protocol);
        yield return("Potion SQLite recovery debit shared cooldown exact deadline replay reconnect and restart",Lifecycle);
        yield return("Potion scene source identity expiry cancellation and SQL rollback keep all facts",Guards);
        yield return("Potion dungeon permission rejects town other mode unloaded scene and preserves cooldown through SQLite rollback and reconnect",DungeonScope);
        yield return("Potion uncertain COMMIT preserves original cause retires owner and recovers durable result",UnknownCommit);
        yield return("Potion native44 TCP success old source ordering replay refusal rollback and reconnect",CommerceIntegrationTests.PotionTcp);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Potion actual PVF 1107 1113 percent1119 and ordinary resource registration",ActualResources);}
    private static Task Resources()
    {
        var hp=LocalPvfPotionCatalog.Parse(Template(10),Text());Check.Equal(180m,hp.Hp!.Amount);Check.Equal(1000u,hp.Hp.DurationMilliseconds);
        Check.Equal(10000u,hp.CooldownMilliseconds);Check.Equal(0u,hp.CooldownGroup!.Value);Check.True(hp.Mp is null);
        var mixed=new Catalog().GetPotion(13)!;Check.True(mixed.Hp!.Percent);Check.Equal(12.5m,mixed.Hp.Amount);Check.True(mixed.CooldownGroup is null);
        var frozen=new LocalPvfPotionCatalog();Check.True(frozen.Prepare(Template(10),Text()));Check.Equal(hp,frozen.GetPotion(10)!);
        Check.True(!frozen.Prepare(Template(20),Text()+"[stat change]\n`%` 10 `attack`\n[/stat change]\n"));Check.True(frozen.GetPotion(20) is null);
        foreach(string invalid in new[]{Text().Replace("180 1000","-1 1000"),Text().Replace("180 1000","0 1000"),
            Text().Replace("180 1000","180 -1"),Text().Replace("myself","party"),Text().Replace("`+` 180","`%` 101"),
            Text()+"[cool time]\n1\n",Text()+"[action type]\n`[level up]`\n[/action type]\n",
            Text()+"[hp recovery]\n`+` 1 0 `myself`\n",Text().Replace("10000\n","-1\n"),
            Text().Replace("[cooltime group]\n0","[cooltime group]\n"),Text().Replace("[minimum level]\n1","[minimum level]\n0"),
            Text().Replace("[hp recovery]\n`+` 180 1000 `myself`\n","")})
            Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(Template(10),invalid));
        const string scope="[weekly delete item]\n4\n[action usable place]\n`[dungeon]`\n[/action usable place]\n[action usable dungeon]\n100000007 100002669\n[/action usable dungeon]\n[impossible contents]\n`ban redeemitem`\n[/impossible contents]\n";
        string dedicated=Text("[hp recovery]\n`%` 30 500 `myself`\n[mp recovery]\n`%` 30 500 `myself`\n","[cooltime group]\n102\n")
            .Replace("`[free]`","`[account]`",StringComparison.Ordinal).Replace("`[waste]` 4","`[waste]` 0",StringComparison.Ordinal)+scope;
        var dedicatedTemplate=LocalPvfGiftItemTemplates.Parse(10312870,false,dedicated,Hash);
        var dedicatedPotion=LocalPvfPotionCatalog.Parse(dedicatedTemplate,dedicated);
        Check.True(dedicatedPotion.Dungeons.SetEquals(new uint[]{100000007,100002669}));Check.Equal((byte)4,dedicatedTemplate.WeeklyDeletionDay!.Value);
        foreach(string bad in new[]{dedicated.Replace("100000007 100002669","400000389",StringComparison.Ordinal),
            dedicated.Replace("`[dungeon]`","`[town]`",StringComparison.Ordinal),dedicated.Replace("[weekly delete item]\n4","[weekly delete item]\n6",StringComparison.Ordinal),
            dedicated+"[stat change]\n`%` 15 `attack`\n[/stat change]\n",dedicated.Replace("[impossible contents]\n`ban redeemitem`\n[/impossible contents]\n","",StringComparison.Ordinal)})
            Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(dedicatedTemplate,bad));
        Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(dedicatedTemplate with {PvfGiftItem=false},dedicated));
        Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(Template(10),Text()+scope));
        return Task.CompletedTask;
    }
    private static Task Protocol()
    {
        byte[] raw=Convert.FromHexString("410000040302010A00000000000000");var use=LocalPotionPackets.Read(raw);
        Check.Equal((ushort)65,use.Slot);Check.Equal(0x01020304u,use.NativeReference);Check.Equal(10u,use.TemplateId);
        Check.Bytes(Convert.FromHexString("01410000040302010A000000"),LocalPotionPackets.Accepted(use));
        Check.Bytes(Convert.FromHexString("00000000040302010A000000"),LocalPotionPackets.Rejected(use));
        foreach(byte[] bad in new[]{raw[..14],raw.Concat(new byte[]{0}).ToArray(),Convert.FromHexString("410001040302010A00000000000000"),
            Convert.FromHexString("410000000000000A00000000000000"),Convert.FromHexString("410000040302010000000000000000"),
            Convert.FromHexString("41000004030201FFFFFFFF00000000"),Convert.FromHexString("410000040302010A00000001000000")})
            Check.Throws<ProtocolException>(()=>LocalPotionPackets.Read(bad));
        return Task.CompletedTask;
    }
    internal sealed class Fixture
    {
        public required QuestCinematicTests.Fixture F;
        public required FaultStore Store;
        public long Now=1_000_000;
        public LocalPotionReplay? Replay;
        public LocalDungeonState? Run;
        public LocalTownRecovery? Recovery {get;set;}
        public LocalDungeonSettlementState? Settlement {get;set;}
        public ILocalPotionCatalog PotionCatalog {get;set;}=new Catalog();
        public LocalPotionUseCommand Request(uint id=10,ushort sequence=321)=>new(sequence,LocalItemRules.All(F.Assets).First(i=>i.Template.TemplateId==id).Slot,0,0x01020304,id);
        public ICommandExecutor Executor=>new LocalPotionExecutor(Store,PotionCatalog,new FoundationExecutor(),()=>Now);
        public CommandContext Context(LocalAccountSnapshot? account=null)
        {
            var context=F.Context(account);var modules=context.Snapshot.Modules!;
            if(Replay is not null)modules=modules.SetItem(typeof(LocalPotionReplay),Replay);
            if(Run is not null)modules=modules.SetItem(typeof(LocalDungeonState),Run);
            if(Recovery is not null)modules=modules.SetItem(typeof(LocalTownRecovery),Recovery);
            if(Settlement is not null)modules=modules.SetItem(typeof(LocalDungeonSettlementState),Settlement);
            return context with {Snapshot=context.Snapshot with {Modules=modules}};
        }
        public async Task<LocalPotionOutcome> Apply(LocalPotionStatus expected,LocalPotionUseCommand? command=null)
        {
            var effect=await Executor.ExecuteAsync(command??Request(),Context(),default);using var prepared=effect.Prepared;
            var result=(LocalPotionOutcome)(prepared is null?effect:prepared.Commit()??prepared.Success).Outcome!;Check.Equal(expected,result.Result);
            foreach(var state in result.StateChanges)switch(state){case LocalAccountSnapshot a:F.Account=a;break;case LocalAssetsSnapshot a:F.Assets=a;break;case LocalPotionReplay p:Replay=p;break;}
            return result;
        }
        public uint Count(uint id)=>LocalItemRules.All(F.Assets).Where(i=>i.Template.TemplateId==id).Aggregate(0u,(n,i)=>n+i.Count);
        public static async Task<Fixture> Create(Guid? owner=null)
        {
            var f=await QuestCinematicTests.Fixture.Create("potion",owner);var c=f.Account.Selected!;
            await f.Save(c with {Stats=c.Stats with {Values=c.Stats.Values.SetItem("hp_max",10000).SetItem("mp_max",8000)},
                Gameplay=c.Gameplay with {Progression=c.Gameplay.Progression with {Hp=1000,Mp=500}}});
            var next=LocalAssetsRules.PlanGrant(f.Account,f.Assets,new uint[]{10,11,12,13}
                .Select(id=>new LocalAssetGrant(Template(id),3,new(0,0))).ToArray());
            using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default))
            {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
            return new(){F=f,Store=new(f.Store)};
        }
        public async Task Unchanged(string facts,LocalAssetsSnapshot before)
        {Check.Equal(facts,F.Facts());Check.True(LocalItemRules.SameAssets(before,await F.Store.ReadAssetsAsync(F.Account,default)));}
    }
    private static async Task Lifecycle()
    {
        var f=await Fixture.Create();var before=f.F.Account.Selected!;var source=LocalItemRules.All(f.F.Assets).First(i=>i.Template.TemplateId==10);
        var request=f.Request();await f.Apply(LocalPotionStatus.Used,request);Check.Equal(2u,f.Count(10));
        var character=f.F.Account.Selected!;Check.Equal(2800u,character.Gameplay.Progression.Hp);Check.Equal(500u,character.Gameplay.Progression.Mp);
        Check.Equal(before.Gameplay.Quests,character.Gameplay.Quests);Check.Equal(before.Stats,character.Stats);Check.Equal(before.Level,character.Level);
        Check.Equal(source.InstanceId,LocalItemRules.All(f.F.Assets).First(i=>i.Template.TemplateId==10).InstanceId);
        Check.Equal(1_010_000L,character.Gameplay.PotionCooldowns["group:0"]);Check.Equal(0,f.F.Assets.Receipts.Count);
        string facts=f.F.Facts();var saved=f.F.Assets;await f.Apply(LocalPotionStatus.Replay,request);await f.Unchanged(facts,saved);
        await f.Apply(LocalPotionStatus.Rejected,f.Request(12,322));await f.Unchanged(facts,saved);
        await f.Apply(LocalPotionStatus.Used,f.Request(11,323));Check.Equal(2000u,f.F.Account.Selected!.Gameplay.Progression.Mp);
        await f.Apply(LocalPotionStatus.Used,f.Request(13,324));Check.Equal(4050u,f.F.Account.Selected!.Gameplay.Progression.Hp);Check.Equal(2100u,f.F.Account.Selected.Gameplay.Progression.Mp);
        await f.F.Reconnect(Guid.NewGuid());f.Replay=null;
        await f.Apply(LocalPotionStatus.Rejected,f.Request(12,325));Check.Equal(3u,f.Count(12));
        var restarted=new SqliteStateStore(f.F.File);await restarted.InitializeLocalEntryAsync(default);
        Check.Equal(4050u,(await restarted.ReadLocalEntryAsync(f.F.Account.OwnerGuid,f.F.Account.Epoch,default)).Selected!.Gameplay.Progression.Hp);
        f.Now=1_009_999;await f.Apply(LocalPotionStatus.Rejected,f.Request(12,326));
        f.Now=1_010_000;await f.Apply(LocalPotionStatus.Used,f.Request(12,327));Check.Equal(5850u,f.F.Account.Selected!.Gameplay.Progression.Hp);
        // Saturation and the last stack unit are independently checked through the real store.
        f.Now+=10_000;await f.Apply(LocalPotionStatus.Used,f.Request(10,328));f.Now+=10_000;await f.Apply(LocalPotionStatus.Used,f.Request(10,329));Check.Equal(0u,f.Count(10));
        await f.Apply(LocalPotionStatus.Rejected,request with {Sequence=330});
        var saturated=f.F.Account.Selected!;await f.F.Save(saturated with {Gameplay=saturated.Gameplay with {Progression=saturated.Gameplay.Progression with {Hp=9999,Mp=7999}}});
        await f.Apply(LocalPotionStatus.Used,f.Request(13,331));Check.Equal(10000u,f.F.Account.Selected!.Gameplay.Progression.Hp);Check.Equal(8000u,f.F.Account.Selected.Gameplay.Progression.Mp);
    }
    private static async Task Guards()
    {
        var f=await Fixture.Create();var request=f.Request();string facts=f.F.Facts();var before=f.F.Assets;
        foreach(var bad in new[]{request with {TemplateId=11},request with {Slot=64},request with {List=2},request with {Reserved=1},request with {NativeReference=0}})
        {await f.Apply(LocalPotionStatus.Rejected,bad);await f.Unchanged(facts,before);}
        var account=f.F.Account;
        var definition=new Catalog().GetPotion(10)!;
        foreach(var invalid in new[]{definition with {MinimumLevel=23},definition with {MaximumLevel=21},definition with {UsableJobs=2},
            definition with {ResourceHash=new string('B',64)},definition with {Hp=null,Mp=null},definition with {WeeklyDeletionDay=4}})
            Check.Throws<InvalidDataException>(()=>LocalPotionRules.Plan(account,before,request,invalid,f.Now));
        var dead=account with {Selected=account.Selected! with {Gameplay=account.Selected.Gameplay with {Progression=account.Selected.Gameplay.Progression with {Hp=0}}}};
        Check.True(!LocalPotionRules.CanUse(dead,null,null,null));
        Check.True(LocalPotionRules.CanUse(account,null,null,null));
        var room=new LocalDungeonRoom(0,0,1,[]);var run=new LocalDungeonState(account.OwnerGuid,account.Epoch,account.Selected!.Id,LocalDungeonPhase.Ready,1,[],new(1,1,0,0,0,room)){RunId=Guid.NewGuid()};
        Check.True(LocalPotionRules.CanUse(account,run,null,null));Check.True(!LocalPotionRules.CanUse(account,run with {Phase=LocalDungeonPhase.Loading},null,null));
        Check.True(!LocalPotionRules.CanUse(account,run with {Owner=Guid.NewGuid()},null,null));
        Check.True(!LocalPotionRules.CanUse(account,run with {RunId=Guid.Empty},null,null));
        Check.True(!LocalPotionRules.CanUse(account,run with {Definition=null},null,null));
        Check.True(!LocalPotionRules.CanUse(account,run with {Death=new(0,0,0,0,"")},null,null));
        Check.True(!LocalPotionRules.CanUse(account,run,null,new(account.OwnerGuid,account.Epoch,account.Selected.Id,run.RunId,402)));
        Check.True(!LocalPotionRules.CanUse(account,null,new(account.OwnerGuid,account.Epoch,account.Selected.Id,Guid.NewGuid()),null));
        foreach(var attrs in new[]{new LocalItemAttributes(0,0,Locked:true),new LocalItemAttributes(0,0,ExpiresAt:1)})
        {
            var source=LocalItemRules.All(before).First(i=>i.Template.TemplateId==10);
            var invalid=LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(i=>i.InstanceId==source.InstanceId?i with {Attributes=attrs}:i));
            Check.Throws<InvalidDataException>(()=>LocalPotionRules.Plan(account,invalid,request,new Catalog().GetPotion(10)!,f.Now));
        }
        using(var cancel=new CancellationTokenSource()){cancel.Cancel();await Check.ThrowsAsync<OperationCanceledException>(async()=>await f.Executor.ExecuteAsync(request,f.Context(),cancel.Token));}
        var discarded=await f.Executor.ExecuteAsync(request,f.Context(),default);Check.True(discarded.Prepared is not null);discarded.Prepared!.Dispose();await f.Unchanged(facts,before);
        f.F.Sql("CREATE TRIGGER reject_potion BEFORE UPDATE OF gameplay_json ON local_entry_characters BEGIN SELECT RAISE(ABORT,'potion rollback'); END");
        try{await f.Apply(LocalPotionStatus.PersistenceFailure,request);await f.Unchanged(facts,before);}
        finally{f.F.Sql("DROP TRIGGER reject_potion");}
        f.Run=run;await f.Apply(LocalPotionStatus.Used,request);Check.True(ReferenceEquals(run,f.Run));
        var stale=f.Context();await f.F.Reconnect(Guid.NewGuid());
        var staleResult=await f.Executor.ExecuteAsync(request with {Sequence=999},stale,default);Check.Equal(LocalPotionStatus.LeaseLost,((LocalPotionOutcome)staleResult.Outcome!).Result);
    }
    private sealed class ScopedCatalog:ILocalPotionCatalog
    {
        public LocalPotionDefinition? GetPotion(uint id)=>new Catalog().GetPotion(id) is {} definition
            ?definition with {Dungeons=ImmutableHashSet.Create(100000007u,100002669u)}:null;
    }
    private static async Task DungeonScope()
    {
        var f=await Fixture.Create();f.PotionCatalog=new ScopedCatalog();var request=f.Request();var before=f.F.Assets;string facts=f.F.Facts();
        LocalDungeonState Run(uint id)
        {
            var account=f.F.Account;var room=new LocalDungeonRoom(0,0,1,[]);
            return new(account.OwnerGuid,account.Epoch,account.Selected!.Id,LocalDungeonPhase.Ready,1,[],new(id,1,0,0,0,room){ResourceHash=Hash})
                {RunId=Guid.NewGuid(),Room=room,InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
        }
        await f.Apply(LocalPotionStatus.Rejected,request);await f.Unchanged(facts,before);
        foreach(var run in new[]{Run(1),Run(400000389),Run(100000007) with {Phase=LocalDungeonPhase.Loading},
            Run(100000007) with {InitializedRooms=ImmutableHashSet<(byte,byte)>.Empty},Run(100000007) with {Room=null},
            Run(100000007) with {DungeonCleared=true}})
        {f.Run=run;await f.Apply(LocalPotionStatus.Rejected,request);await f.Unchanged(facts,before);}
        f.Run=Run(100000007);
        f.F.Sql("CREATE TRIGGER reject_scoped_potion BEFORE UPDATE OF gameplay_json ON local_entry_characters BEGIN SELECT RAISE(ABORT,'scoped potion rollback'); END");
        try{await f.Apply(LocalPotionStatus.PersistenceFailure,request);await f.Unchanged(facts,before);}
        finally{f.F.Sql("DROP TRIGGER reject_scoped_potion");}
        await f.Apply(LocalPotionStatus.Used,request);Check.Equal(2u,f.Count(10));
        var granted=f.F.Assets;facts=f.F.Facts();await f.Apply(LocalPotionStatus.Replay,request);await f.Unchanged(facts,granted);
        await f.F.Reconnect(Guid.NewGuid());f.Run=Run(100002669);
        await f.Apply(LocalPotionStatus.Rejected,request with {Sequence=322});Check.Equal(2u,f.Count(10));
        f.Now+=10000;await f.Apply(LocalPotionStatus.Used,request with {Sequence=323});Check.Equal(1u,f.Count(10));
        Check.Equal(4600u,f.F.Account.Selected!.Gameplay.Progression.Hp);
    }
    internal enum Fault { None,Before,After }
    internal sealed class FaultStore(SqliteStateStore actual):ILocalAssetsStore
    {
        public Fault Next;public int Calls,Disposals;public IOException Cause {get;}=new("Synthetic uncertain potion COMMIT");
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)=>actual.ReadAssetsAsync(expected,token);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)=>actual.PrepareAssetsAsync(expected,before,next,token);
        public async ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,CancellationToken token)
        {var write=await actual.PrepareGameplayChangeAsync(expected,before,character,next,token);var fault=Next;Next=Fault.None;return new Write(this,write,fault);}
        private sealed class Write(FaultStore owner,IPreparedLocalAssetsWrite actual,Fault fault):IPreparedLocalAssetsWrite
        {
            private bool _disposed;public LocalAccountSnapshot ProposedAccount=>actual.ProposedAccount;public LocalAssetsSnapshot ProposedAssets=>actual.ProposedAssets;
            public void Commit(){owner.Calls++;if(fault==Fault.Before)throw owner.Cause;actual.Commit();if(fault==Fault.After)throw owner.Cause;}
            public void Dispose(){if(_disposed)return;_disposed=true;owner.Disposals++;actual.Dispose();}
        }
    }
    private sealed record Boot(Fixture Fixture):IModuleOutcome
    {public string Status=>"SyntheticPotionBoot";public ImmutableArray<IModuleState> StateChanges=>[Fixture.F.Account,Fixture.F.Assets];}
    private sealed class Bootstrap:ICommandExecutor
    {
        public Fixture Fixture=null!;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)=>command is ObserveFrameCommand {Name:"SyntheticPotionBoot"}
            ?ValueTask.FromResult(new CommandEffect("SyntheticPotionBoot",new Boot(Fixture))):Fixture.Executor.ExecuteAsync(command,context,token);
    }
    private static async Task UnknownCommit()
    {
        foreach(var fault in new[]{Fault.Before,Fault.After})
        {
            var boot=new Bootstrap();await using var owner=new GameSession(8,boot);var f=await Fixture.Create(owner.Id);boot.Fixture=f;
            await owner.SubmitAsync(new ObserveFrameCommand("SyntheticPotionBoot"));var before=f.F.Assets;f.Store.Next=fault;
            Exception? observed=null;try{await owner.SubmitAsync(f.Request());}catch(Exception ex){observed=ex;}
            Check.True(ReferenceEquals(f.Store.Cause,observed));await owner.Completion.WaitAsync(TimeSpan.FromSeconds(10));
            Check.True(!owner.Snapshot.Active);Check.True(ReferenceEquals(observed,owner.UncertainCommit!.Cause));Check.Equal(1,f.Store.Calls);Check.Equal(1,f.Store.Disposals);
            Check.True(LocalItemRules.SameAssets(before,owner.Snapshot.Get<LocalAssetsSnapshot>()!));
            await f.F.Reconnect(Guid.NewGuid());bool committed=fault==Fault.After;
            Check.Equal(committed?2u:3u,f.Count(10));Check.Equal(committed?2800u:1000u,f.F.Account.Selected!.Gameplay.Progression.Hp);
            Check.Equal(committed?1_010_000L:0L,f.F.Account.Selected.Gameplay.PotionCooldowns.GetValueOrDefault("group:0"));
            Check.Equal(0,f.F.Assets.Receipts.Count);await f.Apply(committed?LocalPotionStatus.Rejected:LocalPotionStatus.Used);
        }
    }
    private static Task ActualResources()
    {
        using var effective=EffectiveConfiguration.Load(Program.Root);using var provider=new PvfResourceProvider(effective.PvfPath,effective.ClientProfilePath);
        var items=new LocalPvfItemTemplates(provider);items.Prepare([1107u,1113u,1119u]);
        var hp=items.GetPotion(1107)??throw new InvalidDataException("PVF HP potion did not prepare");
        var mp=items.GetPotion(1113)??throw new InvalidDataException("PVF MP potion did not prepare");
        var percent=items.GetPotion(1119)??throw new InvalidDataException("PVF percent potion without an item-group label did not prepare");
        Check.Equal(180m,hp.Hp!.Amount);Check.Equal(150m,mp.Mp!.Amount);Check.Equal(1000u,hp.Hp.DurationMilliseconds);Check.Equal(10000u,hp.CooldownMilliseconds);
        Check.Equal(0u,hp.CooldownGroup!.Value);Check.Equal(1u,mp.CooldownGroup!.Value);Check.Equal((byte)6,hp.MinimumLevel);
        Check.True(percent.Mp!.Percent);Check.Equal(30m,percent.Mp.Amount);Check.True(percent.CooldownGroup is null);Check.Equal(0u,percent.CooldownMilliseconds);
        Check.Equal(items.Get(1107)!.ResourceHash,hp.ResourceHash);items.Prepare([1107u,1113u]);Check.True(ReferenceEquals(hp,items.GetPotion(1107)));
        items.Prepare([10312870u,490015880u]);
        foreach(uint id in new uint[]{10312870,490015880})
        {
            var template=items.Get(id)??throw new InvalidDataException("Dedicated recovery acquisition was not prepared");
            var recovery=items.GetPotion(id)??throw new InvalidDataException("Dedicated recovery use definition was not prepared");
            Check.True(template.PvfGiftItem);Check.Equal((byte)4,template.WeeklyDeletionDay!.Value);Check.Equal(5u,template.StackLimit);
            Check.True(recovery.Dungeons.SetEquals(id==10312870?new uint[]{100000007,100002669}:new uint[]{400000389}));
            Check.Equal((byte)4,recovery.WeeklyDeletionDay!.Value);
            Check.Equal(30m,recovery.Hp!.Amount);Check.True(recovery.Hp.Percent);Check.Equal(30m,recovery.Mp!.Amount);Check.True(recovery.Mp.Percent);
            Check.Equal(500u,recovery.Hp.DurationMilliseconds);Check.Equal(500u,recovery.Mp.DurationMilliseconds);
            Check.Equal(10000u,recovery.CooldownMilliseconds);Check.Equal(102u,recovery.CooldownGroup!.Value);
            items.RegisterGiftTemplates([template]);Check.True(ReferenceEquals(recovery,items.GetPotion(id)));
        }
        return Task.CompletedTask;
    }
}
