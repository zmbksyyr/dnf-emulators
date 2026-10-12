using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

// Synthetic combat reports and isolated SQLite files; no player saves or PVF.
internal static class QuestDungeonCompletionTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Quest dungeon completion enforces loaded living current owner and saved objective evidence",Eligibility);
        yield return("Quest completed dungeon callback is read-only and settlement permits exact permanent claim replay",ClaimAndReplay);
        yield return("Quest dungeon claim disposal SQL rollback capacity and reconnect preserve one complete reward",TransactionFailures);
        yield return("Quest dungeon committed claim with lost COMMIT result retires owner and restores receipt once",UnknownCommit);
    }
    private static LocalItemTemplate Reward=>new(123,LocalItemKind.Stackable,65,65,ushort.MaxValue,1,0,1,1,new('A',64));
    private static LocalQuestDefinition Objective=>LocalQuestCatalog.Parse(3145,LocalGameplayRulesTests.MeetNpc
        .Replace("meet npc","clear map",StringComparison.Ordinal).Replace("100\n[/int data]","76126\n[/int data]",StringComparison.Ordinal)
        +"[dungeon info]\n3 -1\n[/dungeon info]\n[reward type]\n`[item]`\n[reward int data]\n123 1\n[/reward int data]\n");
    private static LocalGameplayOutcome Outcome(CommandEffect effect)=>(LocalGameplayOutcome)effect.Outcome!;
    private static LocalGameplayOutcome Commit(CommandEffect effect)
    {
        using var prepared=effect.Prepared;
        var publication=prepared?.Success??effect;
        Check.True(prepared?.Commit() is null);
        return Outcome(publication);
    }
    private static void Rejected(CommandEffect effect,LocalGameplayStatus status=LocalGameplayStatus.Rejected)
    {Check.True(effect.Prepared is null);Check.Equal(status,Outcome(effect).Result);Check.True(!Outcome(effect).Apply);}
    private static void Sql(string file,string text)
    {
        using var db=new SqliteConnection(new SqliteConnectionStringBuilder {DataSource=file,Pooling=false,ForeignKeys=true}.ToString());
        db.Open();using var sql=db.CreateCommand();sql.CommandText=text;sql.ExecuteNonQuery();
    }
    private static async Task Eligibility()
    {
        var f=await Fixture.Create("eligibility");
        Rejected(await f.Execute(new LocalQuestTriggerCommand(3145,0,0)));
        Rejected(await f.Execute(new LocalQuestCompleteCommand(3145)));
        Check.Equal(1U,f.Account.Selected!.Gameplay.Quests.Active[3145].Remaining[0]);
        await f.Kill();long revision=f.Account.Selected!.Revision;
        var account=f.Account;var run=f.Run;var character=account.Selected!;
        foreach(var invalid in new[]
        {
            run with {Phase=LocalDungeonPhase.Loading},
            run with {InitializedRooms=ImmutableHashSet<(byte,byte)>.Empty},
            run with {RunId=Guid.Empty},run with {Definition=null},run with {Room=null},
            run with {Owner=Guid.NewGuid()},run with {Epoch=run.Epoch+1},run with {CharacterId=2},
            run with {Death=new(0,0,0,Stopwatch.GetTimestamp(),"synthetic-player-death")}
        })
        {
            Rejected(await f.Executor().ExecuteAsync(new LocalQuestTriggerCommand(3145,0,0),f.Context(run:invalid),default));
            Rejected(await f.Executor().ExecuteAsync(new LocalQuestCompleteCommand(3145),f.Context(run:invalid),default));
        }
        foreach(var invalid in new[]
        {
            account with {Phase=LocalEntryPhase.TownLoading},
            account with {Selected=character with {Gameplay=character.Gameplay with {Initialized=false}}},
            account with {Selected=character with {Gameplay=character.Gameplay with
                {Progression=character.Gameplay.Progression with {Hp=0}}}}
        })
            Rejected(await f.Executor().ExecuteAsync(new LocalQuestCompleteCommand(3145),f.Context(account:invalid),default));
        var recovery=new LocalTownRecovery(account.OwnerGuid,account.Epoch,character.Id,run.RunId);
        foreach(var command in new SessionCommand[] {new LocalQuestTriggerCommand(3145,0,0),new LocalQuestCompleteCommand(3145)})
        {
            Rejected(await f.Executor().ExecuteAsync(command,f.Context(recovery:recovery),default));
            Rejected(await f.Executor().ExecuteAsync(command,f.Context(run:LocalDungeonState.Empty,recovery:recovery),default));
        }
        Rejected(await f.Executor().ExecuteAsync(new LocalQuestCompleteCommand(3145),f.Context(session:Guid.NewGuid()),default),LocalGameplayStatus.LeaseLost);
        foreach(var command in new SessionCommand[]
        {
            new LocalQuestAcceptCommand(3145),new LocalQuestAbandonCommand(3145),
            new LocalQuestTriggerCommand(3145,0,1),new LocalQuestTriggerCommand(3145,0x20,0),
            new LocalQuestTriggerCommand(3150,0,0),new LocalQuestCompleteCommand(3150)
        })Rejected(await f.Execute(command));
        foreach(var invalid in new[]
        {
            Objective with {Materials=[new(123,1)]},Objective with {AwakeningAward=new(0,1)},
            Objective with {Data=[76127]},Objective with {DestinationDungeons=[4]},
            Objective with {Kind=LocalQuestKind.HuntMonster,Data=[4,-1,1,1]},
            Objective with {Kind=LocalQuestKind.HuntEnemy,Data=[4,-1,1,1,1]},
            Objective with {Kind=LocalQuestKind.ClearCondition,Subtype=6,Data=[4,-1]}
        })
        {
            Rejected(await f.Executor(invalid).ExecuteAsync(new LocalQuestTriggerCommand(3145,0,0),f.Context(),default));
            Rejected(await f.Executor(invalid).ExecuteAsync(new LocalQuestCompleteCommand(3145),f.Context(),default));
        }
        var active=character.Gameplay.Quests.Active[3145];
        foreach(var invalid in new[]
        {
            active with {ObjectiveHash="changed"},active with {Remaining=[1]},active with {Remaining=[]},
            active with {Receipts=ImmutableHashSet<string>.Empty},active with {Receipts=ImmutableHashSet.Create(" ")},
            active with {Receipts=ImmutableHashSet.Create(new string('x',257))},
            active with {Receipts=ImmutableHashSet.Create("arbitrary-client-progress")},
            active with {Receipts=ImmutableHashSet.Create($"dungeon-room-clear:{Guid.NewGuid():N}:1:0:0:76126")},
            active with {Receipts=ImmutableHashSet.Create($"dungeon-death:{run.RunId:N}:")}
        })
        {
            var selected=character with {Gameplay=character.Gameplay with
                {Quests=character.Gameplay.Quests with {Active=character.Gameplay.Quests.Active.SetItem(3145,invalid)}}};
            var context=f.Context(account:account with {Selected=selected});
            Rejected(await f.Executor().ExecuteAsync(new LocalQuestTriggerCommand(3145,0,0),context,default));
            Rejected(await f.Executor().ExecuteAsync(new LocalQuestCompleteCommand(3145),context,default));
        }
        var durable=await f.Store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
        var assets=await f.Store.ReadAssetsAsync(durable,default);
        Check.Equal(revision,durable.Selected!.Revision);Check.Equal(25U,durable.Selected.Gameplay.Progression.Experience);
        Check.Equal(0U,durable.Selected.Gameplay.Quests.Active[3145].Remaining[0]);
        Check.True(assets.Items.IsEmpty);Check.True(!assets.Receipts.ContainsKey("quest:3145"));
    }
    private static async Task ClaimAndReplay()
    {
        var f=await Fixture.Create("claim");await f.Kill();
        var account=f.Account;long beforeRevision=account.Selected!.Revision;
        var callback=await f.Execute(new LocalQuestTriggerCommand(3145,0,0));
        Check.True(callback.Prepared is null);Check.Equal(LocalGameplayStatus.Progressed,Outcome(callback).Result);
        Check.Equal(0U,Outcome(callback).Remaining);Check.True(ReferenceEquals(account,Outcome(callback).Account));
        Check.Equal(beforeRevision,Outcome(callback).Account.Selected!.Revision);
        // Completion is a durable objective fact, so moving to another loaded
        // room does not reinterpret its already-cleared map or require a maze hint.
        var nextRoom=new LocalDungeonRoom(1,0,76127,[]);
        var definition=f.Run.Definition!;
        var later=f.Run with {Room=nextRoom,InitializedRooms=f.Run.InitializedRooms.Add((nextRoom.X,nextRoom.Y)),
            Definition=definition with {Rooms=definition.Rooms.Add(nextRoom),QuestConnections=ImmutableHashSet<ushort>.Empty}};
        var laterCallback=await f.Executor().ExecuteAsync(new LocalQuestTriggerCommand(3145,0,0),f.Context(run:later),default);
        Check.True(laterCallback.Prepared is null);Check.Equal(LocalGameplayStatus.Progressed,Outcome(laterCallback).Result);
        foreach(var supported in new[]
        {
            Objective with {Data=[76126,-1]},
            Objective with {Kind=LocalQuestKind.HuntMonster,Data=[3,-1,1,1]},
            Objective with {Kind=LocalQuestKind.HuntEnemy,Data=[-1,-1,1,1,1]},
            Objective with {Kind=LocalQuestKind.ClearCondition,Subtype=6,Data=[3,-1]}
        })
        {
            var response=await f.Executor(supported).ExecuteAsync(new LocalQuestTriggerCommand(3145,0,0),f.Context(),default);
            Check.True(response.Prepared is null);Check.Equal(LocalGameplayStatus.Progressed,Outcome(response).Result);
        }
        var completed=Commit(await f.Execute(new LocalQuestCompleteCommand(3145)));f.Adopt(completed);
        Check.Equal(LocalGameplayStatus.Completed,completed.Result);Check.Equal(250U,completed.ExperienceAward);
        Check.Equal((byte)1,f.Account.Selected!.Gameplay.Quests.Cleared[3145]);Check.True(!f.Account.Selected.Gameplay.Quests.Active.ContainsKey(3145));
        Check.Equal((byte)3,f.Account.Selected.Level);Check.Equal((ushort)23,f.Account.Selected.Gameplay.Progression.Sp);
        Check.Equal(275U,f.Account.Selected.Gameplay.Progression.Experience);Check.Equal(beforeRevision+1,f.Account.Selected.Revision);
        var granted=f.Assets.Items.Single();Check.Equal(123U,granted.Template.TemplateId);Check.Equal(1U,granted.Count);Check.True(granted.InstanceId!=Guid.Empty);
        var receipt=f.Assets.Receipts["quest:3145"];Check.Equal(granted.InstanceId,receipt.Grants.Single().InstanceId);
        Check.Equal(f.Account.Selected.Revision,receipt.Revision);
        var frozen=JsonSerializer.Deserialize<LocalQuestCompletionReceipt>(receipt.Result)!;
        Check.Equal((ushort)3145,frozen.QuestId);Check.Equal(Objective.Hash,frozen.ObjectiveHash);Check.Equal(250U,frozen.ExperienceAward);
        foreach(var command in new[] {new LocalQuestCompleteCommand(3145),new LocalQuestCompleteCommand(3145)})
        {
            var replay=await f.Execute(command);Check.True(replay.Prepared is null);Check.Equal(LocalGameplayStatus.Completed,Outcome(replay).Result);
            Check.Equal(250U,Outcome(replay).ExperienceAward);Check.Equal(f.Account.Selected.Revision,Outcome(replay).Account.Selected!.Revision);
            Check.True(LocalItemRules.SameAssets(f.Assets,Outcome(replay).Assets!));
        }
        foreach(var command in new[] {new LocalQuestCompleteCommand(3145,0),new LocalQuestCompleteCommand(3145,Multiplier:2),new LocalQuestCompleteCommand(3145,Tail:0)})
            Rejected(await f.Execute(command));
        Rejected(await f.Executor().ExecuteAsync(new LocalQuestCompleteCommand(3145),f.Context(run:f.Run with {Phase=LocalDungeonPhase.Loading}),default));
        Rejected(await f.Executor().ExecuteAsync(new LocalQuestCompleteCommand(3145),f.Context(recovery:
            new(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,f.Run.RunId)),default));
        Rejected(await f.Executor(Objective with {Hash="different"}).ExecuteAsync(new LocalQuestCompleteCommand(3145),f.Context(),default));
        var fresh=await f.Store.ReadAssetsAsync(f.Account,default);
        Check.True(LocalItemRules.SameAssets(f.Assets,fresh));Check.Equal(1,fresh.Items.Length);
        await f.Reconnect();
        var replayAfterReconnect=await f.Execute(new LocalQuestCompleteCommand(3145));
        Check.True(replayAfterReconnect.Prepared is null);Check.Equal(250U,Outcome(replayAfterReconnect).ExperienceAward);
        Check.Equal(granted.InstanceId,Outcome(replayAfterReconnect).Assets!.Items.Single().InstanceId);
        Check.Equal(receipt.Revision,Outcome(replayAfterReconnect).Account.Selected!.Revision);
        Check.Equal(receipt.Input,Outcome(replayAfterReconnect).Assets!.Receipts["quest:3145"].Input);
    }
    private static async Task TransactionFailures()
    {
        var f=await Fixture.Create("rollback");await f.Kill();
        var before=f.Account;var assets=f.Assets;
        var abandoned=await f.Execute(new LocalQuestCompleteCommand(3145));Check.True(abandoned.Prepared is not null);
        using(abandoned.Prepared!){Check.True(Outcome(abandoned.Prepared!.Success).Assets!.Items.Single().InstanceId!=Guid.Empty);}
        Check.True(LocalItemRules.SameAssets(assets,await f.Store.ReadAssetsAsync(before,default)));
        Sql(f.File,"CREATE TRIGGER quest_claim_failure BEFORE UPDATE OF receipts_json ON local_entry_characters WHEN NEW.receipts_json LIKE '%quest:3145%' BEGIN SELECT RAISE(ABORT,'synthetic quest claim rollback'); END");
        try {Rejected(await f.Execute(new LocalQuestCompleteCommand(3145)),LocalGameplayStatus.PersistenceFailure);}
        finally {Sql(f.File,"DROP TRIGGER quest_claim_failure");}
        var durable=await f.Store.ReadLocalEntryAsync(before.OwnerGuid,before.Epoch,default);
        Check.Equal(before.Selected!.Revision,durable.Selected!.Revision);Check.Equal(25U,durable.Selected.Gameplay.Progression.Experience);
        Check.Equal(0U,durable.Selected.Gameplay.Quests.Active[3145].Remaining[0]);Check.True(durable.Selected.Gameplay.Quests.Cleared.IsEmpty);
        Check.True(LocalItemRules.SameAssets(assets,await f.Store.ReadAssetsAsync(durable,default)));
        // The newly permitted scene uses the ordinary asset planner's capacity.
        var full=LocalAssetsRules.PlanGrant(f.Account,f.Assets,new LocalAssetGrant(Reward,1,new(0,0)));
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,full,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        Rejected(await f.Execute(new LocalQuestCompleteCommand(3145)));Check.True(!f.Assets.Receipts.ContainsKey("quest:3145"));
        var occupied=f.Assets.Items.Single();var emptied=LocalAssetsRules.Consume(f.Account,f.Assets,new LocalAssetDebit(occupied.InstanceId,1,occupied));
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,emptied,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        // Commit without publishing its preview models an ACK/publication loss.
        var effect=await f.Execute(new LocalQuestCompleteCommand(3145));Check.True(effect.Prepared is not null);
        LocalGameplayOutcome committed;
        using(effect.Prepared!){committed=Outcome(effect.Prepared!.Success);Check.True(effect.Prepared.Commit() is null);}
        Check.True(f.Account.Selected!.Gameplay.Quests.Active.ContainsKey(3145));Check.True(f.Assets.Items.IsEmpty);
        var stale=f.Context();await f.Reconnect();
        Rejected(await f.Executor().ExecuteAsync(new LocalQuestCompleteCommand(3145),stale,default),LocalGameplayStatus.LeaseLost);
        var replay=await f.Execute(new LocalQuestCompleteCommand(3145));Check.True(replay.Prepared is null);
        var replayed=Outcome(replay);var selected=replayed.Account.Selected!;
        Check.Equal(committed.Account.Selected!.Revision,selected.Revision);
        Check.Equal(275U,selected.Gameplay.Progression.Experience);
        Check.Equal(committed.Assets!.Items.Single().InstanceId,replayed.Assets!.Items.Single().InstanceId);
        Check.Equal(2,replayed.Assets!.Receipts.Count);
    }
    private static async Task UnknownCommit()
    {
        string file=Path.Combine(Program.Work,"quest-dungeon-unknown-"+Guid.NewGuid().ToString("N")+".db");
        var store=new SqliteStateStore(file);var cause=new IOException("Synthetic quest claim result lost after real SQLite COMMIT");
        var bootstrap=new Bootstrap();
        var executor=new LocalQuestsExecutor(new CommitLostStore(store,cause),new LocalGameplayRulesTests.QuestCatalog(Objective),
            new LocalGameplayRulesTests.ProgressionCatalog(),id=>id==123?Reward:null,bootstrap);
        await using var owner=new GameSession(4,executor);
        var f=await Fixture.Create("unknown",owner.Id,store,file);await f.Kill();bootstrap.Fixture=f;
        await owner.SubmitAsync(new ObserveFrameCommand("SyntheticQuestDungeonBootstrap"));
        var before=owner.Snapshot;Exception? observed=null;
        try {await owner.SubmitAsync(new LocalQuestCompleteCommand(3145));}catch(Exception error){observed=error;}
        Check.True(ReferenceEquals(cause,observed));Check.True(!owner.Snapshot.Active);Check.True(ReferenceEquals(cause,owner.UncertainCommit!.Cause));
        Check.True(ReferenceEquals(before.Get<LocalAccountSnapshot>(),owner.Snapshot.Get<LocalAccountSnapshot>()));
        Check.True(owner.Snapshot.Get<LocalAssetsSnapshot>()!.Items.IsEmpty);
        var reopened=new SqliteStateStore(file);await reopened.InitializeLocalEntryAsync(default);
        var durable=await reopened.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        var saved=await reopened.ReadAssetsAsync(durable,default);
        Check.Equal(275U,durable.Selected!.Gameplay.Progression.Experience);Check.Equal((byte)1,durable.Selected.Gameplay.Quests.Cleared[3145]);
        Check.Equal(saved.Items.Single().InstanceId,saved.Receipts["quest:3145"].Grants.Single().InstanceId);
        await f.Reconnect();var replay=await f.Execute(new LocalQuestCompleteCommand(3145));
        Check.True(replay.Prepared is null);Check.Equal(250U,Outcome(replay).ExperienceAward);
        Check.Equal(saved.Revision,Outcome(replay).Assets!.Revision);Check.Equal(saved.Items.Single().InstanceId,Outcome(replay).Assets!.Items.Single().InstanceId);
    }
    private sealed class Experience : ILocalDungeonExperienceCatalog
    {public string Hash=>new('E',64);public uint Reward(uint monsterLevel,uint playerLevel,uint type,decimal multiplier)=>25;}
    private sealed class Fixture
    {
        public required SqliteStateStore Store {get;init;}
        public required string File {get;init;}
        public required LocalAccountSnapshot Account {get;set;}
        public required LocalAssetsSnapshot Assets {get;set;}
        public required LocalDungeonState Run {get;set;}
        public LocalGameplayRulesTests.QuestCatalog Catalog {get;}=new(Objective,LocalQuestCatalog.Parse(3150,LocalGameplayRulesTests.MeetNpc));
        public LocalQuestsExecutor Executor(LocalQuestDefinition? objective=null)=>new(Store,
            objective is null?Catalog:new LocalGameplayRulesTests.QuestCatalog(objective),new LocalGameplayRulesTests.ProgressionCatalog(),
            id=>id==123?Reward:null,new FoundationExecutor());
        public CommandContext Context(LocalAccountSnapshot? account=null,LocalDungeonState? run=null,LocalTownRecovery? recovery=null,Guid? session=null)
        {
            account??=Account;run??=Run;
            return new(session??account.OwnerGuid,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
                .Add(typeof(LocalAccountSnapshot),account).Add(typeof(LocalAssetsSnapshot),Assets).Add(typeof(LocalDungeonState),run)
                .Add(typeof(LocalTownRecovery),recovery??LocalTownRecovery.Empty)
                .Add(typeof(LocalDungeonSettlementState),new LocalDungeonSettlementState(account.OwnerGuid,account.Epoch,account.Selected!.Id,run.RunId,402))));
        }
        public ValueTask<CommandEffect> Execute(SessionCommand command)=>Executor().ExecuteAsync(command,Context(),default);
        public void Adopt(LocalGameplayOutcome outcome){Account=outcome.Account;Assets=outcome.Assets!;}
        public async Task Kill()
        {
            byte[] body=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(body,402);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),Account.Selected!.Id);
            var combat=new LocalDungeonCombatExecutor(Store,Catalog,new LocalGameplayRulesTests.ProgressionCatalog(),new Experience(),new FoundationExecutor(),true);
            // Settlement starts after the boss death, never while minting it.
            var context=Context();context=context with {Snapshot=context.Snapshot with {Modules=context.Snapshot.Modules!.Remove(typeof(LocalDungeonSettlementState))}};
            var effect=await combat.ExecuteAsync(new LocalDungeonDeathCommand(402,Account.Selected.Id,body.ToImmutableArray()),context,default);
            Check.True(effect.Prepared is not null);
            using(effect.Prepared!)
            {
                var outcome=(LocalDungeonCombatOutcome)effect.Prepared!.Success.Outcome!;Check.True(effect.Prepared.Commit() is null);
                Account=outcome.Account;Assets=outcome.Assets!;Run=outcome.Run;
            }
        }
        public async Task Reconnect()
        {
            var reopened=new SqliteStateStore(File);await reopened.InitializeLocalEntryAsync(default);
            using(var login=await reopened.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();Account=login.Proposed;}
            using(var select=await reopened.PrepareSaveAsync(Account,Account with {Phase=LocalEntryPhase.TownReady,Selected=Account.Characters.Single()},false,default))
            {select.Commit();Account=select.Proposed;}
            Assets=await reopened.ReadAssetsAsync(Account,default);Run=LocalDungeonState.Empty;
        }
        public static async Task<Fixture> Create(string name,Guid? owner=null,SqliteStateStore? store=null,string? file=null)
        {
            file??=Path.Combine(Program.Work,"quest-dungeon-"+name+"-"+Guid.NewGuid().ToString("N")+".db");
            store??=new SqliteStateStore(file);await store.InitializeLocalEntryAsync(default);LocalAccountSnapshot account;
            using(var login=await store.PrepareLoginAsync(owner??Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
            using(var list=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default)){list.Commit();account=list.Proposed;}
            var template=new LocalEntryTests.SyntheticTemplates().Get(0)! with
                {Gameplay=new([],new(0,13,0,0,156,156,0,100,80),LocalQuestState.Empty,true)};
            using(var create=await store.PrepareCreateAsync(account,"Quest"+name,template,1,default)){create.Commit();account=create.Proposed;}
            using(var selected=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,default))
            {selected.Commit();account=selected.Proposed;}
            var assets=await store.ReadAssetsAsync(account,default);var room=new LocalDungeonRoom(0,0,76126,[new(1,1,3)]);
            var definition=new LocalDungeonDefinition(3,1,1,0,0,room){Rooms=[room],ResourceHash=new('A',64),QuestConnections=ImmutableHashSet.Create((ushort)3145)};
            var run=new LocalDungeonState(account.OwnerGuid,account.Epoch,account.Selected!.Id,LocalDungeonPhase.Ready,2,[3U],definition)
                {RunId=Guid.NewGuid(),RewardLevel=1,StartedAtTimestamp=Stopwatch.GetTimestamp(),Room=room,
                    InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
            var f=new Fixture {Store=store,File=file,Account=account,Assets=assets,Run=run};
            var character=LocalQuestsRules.Accept(account.Selected!,assets,Objective,f.Catalog);
            var npc=f.Catalog.Get(3150)!;character=LocalQuestsRules.Accept(character,assets,npc,f.Catalog);
            character=LocalQuestsRules.Trigger(character,assets,npc,0,0,f.Catalog);
            using(var write=await store.PrepareGameplayChangeAsync(account,assets,character,assets,default))
            {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
            return f;
        }
    }
    private sealed record SeedOutcome(Fixture Fixture) : IModuleOutcome
    {public string Status=>"SyntheticOnly";public ImmutableArray<IModuleState> StateChanges=>[Fixture.Account,Fixture.Assets,Fixture.Run];}
    private sealed class Bootstrap : ICommandExecutor
    {
        public Fixture Fixture {get;set;}=null!;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>ValueTask.FromResult(new CommandEffect("SyntheticQuestDungeonBootstrap",new SeedOutcome(Fixture)));
    }
    private sealed class CommitLostStore(SqliteStateStore actual,Exception cause) : ILocalAssetsStore
    {
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)=>actual.ReadAssetsAsync(expected,token);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)
            =>actual.PrepareAssetsAsync(expected,before,next,token);
        public async ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,CancellationToken token)
            =>new CommitLostWrite(await actual.PrepareGameplayChangeAsync(expected,before,character,next,token),cause);
        private sealed class CommitLostWrite(IPreparedLocalAssetsWrite actual,Exception cause) : IPreparedLocalAssetsWrite
        {
            public LocalAccountSnapshot ProposedAccount=>actual.ProposedAccount;
            public LocalAssetsSnapshot ProposedAssets=>actual.ProposedAssets;
            public void Commit(){actual.Commit();throw cause;}
            public void Dispose()=>actual.Dispose();
        }
    }
}
