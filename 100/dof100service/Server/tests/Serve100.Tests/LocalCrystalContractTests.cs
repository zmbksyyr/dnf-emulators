using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

// Synthetic account97 entitlement and materials in test-owned SQLite only.
// Character preference and new-selection gates are the explicit reference policy,
// not a claim that the matched 100 client exposes an original server DB schema.
internal static class LocalCrystalContractTests
{
    private static readonly DateTimeOffset Now=DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Crystal selection Game current initialized owner expiry material and proof boundaries",Rules);
        yield return("Crystal selection SQLite exact preference rollback forged writer and cold reconnect",Storage);
        yield return("Crystal selection expired material-free origin1 replay never prepares and FF close persists",ReplayAndClose);
        yield return("Crystal selection SQLite character preferences remain independent across switches",CharacterScope);
        yield return("Crystal selection deferred SQLite COMMIT failure preserves owner publication and permits retry",CommitFailure);
    }

    private static LocalItemTemplate Crystal(uint id)=>new(id,LocalItemKind.Stackable,121,176,ushort.MaxValue,
        uint.MaxValue,0,1,1,new string('A',64));
    private static async Task<QuestCinematicTests.Fixture> Seed(string name,bool materials=true)
    {
        var f=await QuestCinematicTests.Fixture.Create("crystal-selection-"+name);
        if(materials)
        {
            var next=LocalAssetsRules.PlanGrant(f.Account,f.Assets,
                new LocalAssetGrant(Crystal(3033),3,new(0,0)),new LocalAssetGrant(Crystal(3262),2,new(0,0)));
            using var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default);
            write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;
        }
        // Isolated fixture setup, not a purchase or an offline player-data edit.
        f.Sql("INSERT INTO local_account_premium(account,premium_type,expires_at) VALUES('local',97,1800003600)");
        await f.Reconnect(Guid.NewGuid());
        Check.Equal((byte)255,f.Account.Selected!.Gameplay.CrystalContractSelection);
        Check.Equal(1_800_003_600L,f.Account.Premium.CrystalExpiresAt);
        return f;
    }

    private static async Task Rules()
    {
        var f=await Seed("rules");var account=f.Account;var before=f.Assets;
        foreach(byte selection in new byte[]{0,5})
        {
            var plan=LocalCrystalContractRules.Plan(account,before,0,selection,Now);
            Check.Equal(selection,plan.Character.Gameplay.CrystalContractSelection);
            Check.True(ReferenceEquals(before,plan.Assets));LocalCrystalContractRules.ValidatePlan(account,before,plan);
            Check.True(LocalItemRules.SameProfile(account.Selected!.Gameplay,
                LocalCrystalContractRules.RestoreSelection(plan.Character,account.Selected).Gameplay));
        }
        Check.Throws<InvalidDataException>(()=>LocalCrystalContractRules.Plan(account,before,0,1,Now));
        Check.Throws<InvalidDataException>(()=>LocalCrystalContractRules.Plan(account,before,0,0,Now.AddHours(1)));
        Check.Throws<InvalidDataException>(()=>LocalCrystalContractRules.Plan(account,before,0,0,Now.AddHours(2)));
        foreach(byte selection in new byte[]{6,254})
            Check.Throws<InvalidDataException>(()=>LocalCrystalContractRules.Plan(account,before,0,selection,Now));
        Check.Throws<InvalidDataException>(()=>LocalCrystalContractRules.Plan(account,before,2,0,Now));
        Check.Throws<LocalEntryLeaseException>(()=>LocalCrystalContractRules.Plan(account,before with {Epoch=before.Epoch+1},0,0,Now));
        var uninitialized=account with {Selected=account.Selected! with {Gameplay=account.Selected!.Gameplay with {Initialized=false}}};
        Check.Throws<InvalidDataException>(()=>LocalCrystalContractRules.Plan(uninitialized,before,0,0,Now));
        var plan0=LocalCrystalContractRules.Plan(account,before,0,0,Now);
        Check.Throws<InvalidDataException>(()=>LocalCrystalContractRules.ValidatePlan(account,before,plan0 with {Selection=5}));
        Check.Throws<InvalidDataException>(()=>LocalCrystalContractRules.ValidatePlan(account,before,plan0 with {Assets=before with {Gold=before.Gold+1}}));
        Check.Throws<InvalidDataException>(()=>LocalCrystalContractRules.ValidatePlan(account,before,
            plan0 with {Character=plan0.Character with {Level=23}}));
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.ValidateGameplayPlan(account,before,plan0.Character,before));
        Check.Throws<InvalidDataException>(()=>LocalCrystalContractRules.Validate(account.Selected!.Gameplay with {CrystalContractSelection=6}));
        string facts=Facts(f);
        var wrongOwner=await new LocalCrystalContractExecutor(f.Store,new FoundationExecutor(),()=>Now).ExecuteAsync(
            new LocalCrystalSelectionCommand(0,0),new CommandContext(Guid.NewGuid(),f.Context().Snapshot),default);
        Check.Equal(LocalCrystalSelectionStatus.LeaseLost,((LocalCrystalSelectionOutcome)wrongOwner.Outcome!).Result);
        Check.True(wrongOwner.Prepared is null);Check.True(((LocalCrystalSelectionOutcome)wrongOwner.Outcome!).StateChanges.IsEmpty);
        Check.Equal(facts,Facts(f));
    }

    private static async Task Storage()
    {
        var f=await Seed("storage");var before=f.Assets;var plan=LocalCrystalContractRules.Plan(f.Account,before,0,0,Now);
        string facts=Facts(f);
        using(var abandoned=await f.Store.PrepareCrystalSelectionAsync(f.Account,before,plan,default)){}
        Check.Equal(facts,Facts(f));
        await Check.ThrowsAsync<InvalidDataException>(async()=>
        {using var write=await f.Store.PrepareGameplayChangeAsync(f.Account,before,plan.Character,plan.Assets,default);});
        await Check.ThrowsAsync<InvalidDataException>(async()=>
        {using var write=await f.Store.PrepareCrystalSelectionAsync(f.Account,before,plan with {Assets=before with {Gold=before.Gold+1}},default);});
        await Check.ThrowsAsync<InvalidDataException>(async()=>
        {using var write=await f.Store.PrepareCrystalSelectionAsync(f.Account,before,plan with {Character=plan.Character with {Level=23}},default);});
        Check.Equal(facts,Facts(f));
        f.Sql("CREATE TRIGGER fail_crystal_selection BEFORE UPDATE OF gameplay_json ON local_entry_characters BEGIN SELECT RAISE(ABORT,'crystal selection rollback'); END");
        try
        {
            await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>
            {using var write=await f.Store.PrepareCrystalSelectionAsync(f.Account,before,plan,default);write.Commit();});
            Check.Equal(facts,Facts(f));
        }
        finally{f.Sql("DROP TRIGGER fail_crystal_selection");}
        long revision=f.Account.Selected!.Revision;long accountRevision=f.Account.AssetRevision;
        using(var write=await f.Store.PrepareCrystalSelectionAsync(f.Account,before,plan,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        Check.Equal((byte)0,f.Account.Selected!.Gameplay.CrystalContractSelection);
        Check.Equal(revision+1,f.Account.Selected.Revision);Check.Equal(accountRevision,f.Account.AssetRevision);
        Check.True(LocalItemRules.SameAssets(before,f.Assets));Check.Equal(3u,f.Assets.Items.Single(r=>r.Template.TemplateId==3033).Count);
        var stale=f.Account;await f.Reconnect(Guid.NewGuid());
        Check.Equal((byte)0,f.Account.Selected!.Gameplay.CrystalContractSelection);
        Check.Equal(revision+1,f.Account.Selected.Revision);
        var cold=new SqliteStateStore(f.File);await cold.InitializeLocalEntryAsync(default);
        var loaded=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.Equal((byte)0,loaded.Selected!.Gameplay.CrystalContractSelection);
        Check.True(LocalItemRules.SameAssets(f.Assets,await cold.ReadAssetsAsync(loaded,default)));
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{await f.Store.ReadAssetsAsync(stale,default);});
    }

    private static async Task ReplayAndClose()
    {
        var empty=await Seed("no-material",false);var emptyStore=new TrackedStore(empty.Store);
        string emptyFacts=Facts(empty);
        var refused=await Execute(empty,emptyStore,0,0);
        Check.Equal(LocalCrystalSelectionStatus.Rejected,refused.Result);Check.Equal(0,emptyStore.Prepares);
        Check.Equal("The selected crystal is unavailable",refused.Reason);Check.Equal(emptyFacts,Facts(empty));

        var f=await Seed("replay");var tracked=new TrackedStore(f.Store);
        Check.Equal(LocalCrystalSelectionStatus.Selected,(await Execute(f,tracked,0,0)).Result);
        Check.Equal(1,tracked.Prepares);Check.Equal(1,tracked.Commits);
        f.Sql("DELETE FROM local_shared_material_assets; UPDATE local_account_premium SET expires_at=1 WHERE premium_type=97; UPDATE local_entry_accounts SET asset_revision=asset_revision+1 WHERE account='local'");
        await f.Reconnect(Guid.NewGuid());Check.True(f.Assets.Items.IsEmpty);
        Check.Equal((byte)0,f.Account.Selected!.Gameplay.CrystalContractSelection);
        string facts=Facts(f);long revision=f.Account.Selected.Revision;
        foreach(byte origin in new byte[]{1,1,0})
        {
            Check.Equal(LocalCrystalSelectionStatus.Replay,(await Execute(f,tracked,origin,0)).Result);
            Check.Equal(facts,Facts(f));Check.Equal(revision,f.Account.Selected!.Revision);
            Check.Equal(1,tracked.Prepares);Check.Equal(1,tracked.Commits);
        }
        var rejected=await Execute(f,tracked,0,5);
        Check.Equal(LocalCrystalSelectionStatus.Rejected,rejected.Result);Check.Equal("Crystal contract is inactive",rejected.Reason);
        Check.Equal(facts,Facts(f));Check.Equal(1,tracked.Prepares);
        var before=f.Assets;
        Check.Equal(LocalCrystalSelectionStatus.Selected,(await Execute(f,tracked,0,255)).Result);
        Check.Equal((byte)255,f.Account.Selected!.Gameplay.CrystalContractSelection);
        Check.Equal(revision+1,f.Account.Selected.Revision);Check.Equal(2,tracked.Prepares);Check.Equal(2,tracked.Commits);
        Check.True(LocalItemRules.SameAssets(before,f.Assets));Check.Equal(1L,f.Account.Premium.CrystalExpiresAt);
        await f.Reconnect(Guid.NewGuid());Check.Equal((byte)255,f.Account.Selected!.Gameplay.CrystalContractSelection);
        facts=Facts(f);Check.Equal(LocalCrystalSelectionStatus.Replay,(await Execute(f,tracked,1,255)).Result);
        Check.Equal(facts,Facts(f));Check.Equal(2,tracked.Prepares);Check.Equal(2,tracked.Commits);
    }

    private static async Task CharacterScope()
    {
        var f=await Seed("scope");var tracked=new TrackedStore(f.Store);ushort first=f.Account.Selected!.Id;
        Check.Equal(LocalCrystalSelectionStatus.Selected,(await Execute(f,tracked,0,0)).Result);
        await Select(f,null);
        var template=new LocalEntryTests.SyntheticTemplates().Get(0)! with
            {Gameplay=new([],new(0,13,0,0,156,156,0,100,80),LocalQuestState.Empty,true)};
        using(var create=await f.Store.PrepareCreateAsync(f.Account,"CrystalAlt",template,1,default))
        {create.Commit();f.Account=create.Proposed;}
        ushort second=f.Account.Characters.Single(c=>c.Id!=first).Id;
        await Select(f,second);Check.Equal((byte)255,f.Account.Selected!.Gameplay.CrystalContractSelection);
        Check.Equal(1_800_003_600L,f.Account.Premium.CrystalExpiresAt);
        Check.Equal(LocalCrystalSelectionStatus.Selected,(await Execute(f,tracked,0,5)).Result);
        await Select(f,first);Check.Equal((byte)0,f.Account.Selected!.Gameplay.CrystalContractSelection);
        await Select(f,second);Check.Equal((byte)5,f.Account.Selected!.Gameplay.CrystalContractSelection);
        await f.Store.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        using(var login=await f.Store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();f.Account=login.Proposed;}
        await Select(f,first);Check.Equal((byte)0,f.Account.Selected!.Gameplay.CrystalContractSelection);
        await Select(f,second);Check.Equal((byte)5,f.Account.Selected!.Gameplay.CrystalContractSelection);
        Check.Equal(3u,f.Assets.Items.Single(r=>r.Template.TemplateId==3033).Count);
        Check.Equal(2u,f.Assets.Items.Single(r=>r.Template.TemplateId==3262).Count);
    }

    private static async Task CommitFailure()
    {
        var f=await Seed("commit");var tracked=new TrackedStore(f.Store);
        await using var owner=new GameSession(8,new Bootstrap(f,new LocalCrystalContractExecutor(tracked,new FoundationExecutor(),()=>Now)));
        await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("CrystalBoot"));
        var account=owner.Snapshot.Get<LocalAccountSnapshot>()!;var assets=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
        f.Sql("""
            CREATE TABLE crystal_fault_parent(id INTEGER PRIMARY KEY);
            CREATE TABLE crystal_fault_child(id INTEGER REFERENCES crystal_fault_parent(id) DEFERRABLE INITIALLY DEFERRED);
            CREATE TRIGGER crystal_commit_fault AFTER UPDATE OF gameplay_json ON local_entry_characters
                WHEN NEW.gameplay_json<>OLD.gameplay_json
                BEGIN INSERT INTO crystal_fault_child VALUES(999); END;
            """);
        string facts=Facts(f);
        var failed=await owner.SubmitAsync(new LocalCrystalSelectionCommand(0,0));
        Check.Equal(LocalCrystalSelectionStatus.PersistenceFailure,((LocalCrystalSelectionOutcome)failed.Outcome!).Result);
        Check.Equal(facts,Facts(f));Check.Equal(1,tracked.Prepares);Check.Equal(1,tracked.Commits);Check.Equal(1,tracked.Disposals);
        Check.Equal(0L,Number(f,"SELECT COUNT(*) FROM crystal_fault_child"));
        Check.True(ReferenceEquals(account,owner.Snapshot.Get<LocalAccountSnapshot>()));
        Check.True(ReferenceEquals(assets,owner.Snapshot.Get<LocalAssetsSnapshot>()));
        Check.True(owner.Snapshot.Active);Check.True(owner.UncertainCommit is null);
        f.Sql("DROP TRIGGER crystal_commit_fault");
        var retry=await owner.SubmitAsync(new LocalCrystalSelectionCommand(0,0));
        Check.Equal(LocalCrystalSelectionStatus.Selected,((LocalCrystalSelectionOutcome)retry.Outcome!).Result);
        Check.Equal((byte)0,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.CrystalContractSelection);
        Check.True(LocalItemRules.SameAssets(assets,owner.Snapshot.Get<LocalAssetsSnapshot>()!));Check.Equal(2,tracked.Commits);
    }

    private static async Task Select(QuestCinematicTests.Fixture f,ushort? id)
    {
        if(f.Account.Selected is not null)
        {
            using var list=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.CharacterList,Selected=null},false,default);
            list.Commit();f.Account=list.Proposed;
        }
        if(id is null)return;
        using(var select=await f.Store.PrepareSaveAsync(f.Account,f.Account with
            {Phase=LocalEntryPhase.TownReady,Selected=f.Account.Characters.Single(c=>c.Id==id)},false,default))
        {select.Commit();f.Account=select.Proposed;}
        f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);
    }

    private static async Task<LocalCrystalSelectionOutcome> Execute(QuestCinematicTests.Fixture f,TrackedStore store,byte origin,byte selection)
    {
        var effect=await new LocalCrystalContractExecutor(store,new FoundationExecutor(),()=>Now)
            .ExecuteAsync(new LocalCrystalSelectionCommand(origin,selection),f.Context(),default);
        using var prepared=effect.Prepared;
        var publication=prepared is null?effect:prepared.Commit()??prepared.Success;
        var outcome=(LocalCrystalSelectionOutcome)publication.Outcome!;
        if(outcome.Result is LocalCrystalSelectionStatus.Selected or LocalCrystalSelectionStatus.Replay)
        {f.Account=outcome.Account;f.Assets=outcome.Assets!;}
        else Check.True(outcome.StateChanges.IsEmpty);
        return outcome;
    }

    private static string Facts(QuestCinematicTests.Fixture f)
    {
        using var db=new SqliteConnection(new SqliteConnectionStringBuilder
            {DataSource=f.File,Pooling=false,Mode=SqliteOpenMode.ReadOnly}.ToString());db.Open();
        var facts=new List<string>();
        foreach(string table in new[]{"local_entry_accounts","local_entry_characters","local_account_premium",
            "local_shared_material_assets","local_item_assets","local_weapon_assets","local_asset_sequences"})
        {
            using var query=db.CreateCommand();query.CommandText="SELECT * FROM "+table;
            using var rows=query.ExecuteReader();var values=new List<string>();
            while(rows.Read())values.Add(JsonSerializer.Serialize(Enumerable.Range(0,rows.FieldCount)
                .Select(i=>rows.IsDBNull(i)?null:rows.GetValue(i)).ToArray()));
            facts.Add(table+":"+string.Join('\n',values.Order(StringComparer.Ordinal)));
        }
        return string.Join('\n',facts);
    }

    private static long Number(QuestCinematicTests.Fixture f,string sql)
    {
        using var db=new SqliteConnection(new SqliteConnectionStringBuilder
            {DataSource=f.File,Pooling=false,Mode=SqliteOpenMode.ReadOnly}.ToString());db.Open();
        using var query=db.CreateCommand();query.CommandText=sql;return Convert.ToInt64(query.ExecuteScalar());
    }

    private sealed record Boot(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {public string Status=>"SyntheticCrystalState";public ImmutableArray<IModuleState> StateChanges=>[Account,Assets];}
    private sealed class Bootstrap(QuestCinematicTests.Fixture f,ICommandExecutor inner):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"CrystalBoot"}
                ?ValueTask.FromResult(new CommandEffect("SyntheticCrystalState",new Boot(f.Account,f.Assets)))
                :inner.ExecuteAsync(command,context,token);
    }
    private sealed class TrackedStore(SqliteStateStore actual):ILocalAssetsStore
    {
        public int Prepares,Commits,Disposals;
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)=>actual.ReadAssetsAsync(expected,token);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
            LocalAssetsSnapshot next,CancellationToken token)=>actual.PrepareAssetsAsync(expected,before,next,token);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
            LocalCharacter character,LocalAssetsSnapshot next,CancellationToken token)=>actual.PrepareGameplayChangeAsync(expected,before,character,next,token);
        public async ValueTask<IPreparedLocalAssetsWrite> PrepareCrystalSelectionAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
            LocalCrystalSelectionPlan plan,CancellationToken token)
        {
            var write=await actual.PrepareCrystalSelectionAsync(expected,before,plan,token);Prepares++;
            return new TrackedWrite(this,write);
        }
        private sealed class TrackedWrite(TrackedStore owner,IPreparedLocalAssetsWrite actual):IPreparedLocalAssetsWrite
        {
            private int _disposed;
            public LocalAccountSnapshot ProposedAccount=>actual.ProposedAccount;
            public LocalAssetsSnapshot ProposedAssets=>actual.ProposedAssets;
            public LocalBattlePassGameplayProgress? BattlePassProgress=>actual.BattlePassProgress;
            public void Commit(){owner.Commits++;actual.Commit();}
            public void Dispose(){if(Interlocked.Exchange(ref _disposed,1)==0){owner.Disposals++;actual.Dispose();}}
        }
    }
}
