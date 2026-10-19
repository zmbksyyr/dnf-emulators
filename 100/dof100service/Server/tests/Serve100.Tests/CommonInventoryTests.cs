using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

// Synthetic templates and isolated file databases; no resource archive or player data is read.
internal static class CommonInventoryTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Common45 frozen permission stack compatibility capacity and signed quantity policy",Rules);
        yield return("Common45 target v9 upgrade preserves rowid UID core detail dependencies and allocator",Upgrade);
        yield return("Common45 v10 DDL failure cancellation and external FK preserve complete v9 database",MigrationRollback);
        yield return("Common45 shared account CAS complete combined bag debit reward and committed recovery",SharedTransaction);
        yield return("Common45 abandoned cancelled and SQL fault prepared writes roll back both containers",Rollback);
        yield return("Common45 owner cancellation and uncertain commit retain original error and recover durable facts",OwnerBoundary);
    }
    private static LocalItemTemplate Common=>new(498,LocalItemKind.Stackable,121,176,ushort.MaxValue,100,0,1,ushort.MaxValue,new string('A',64))
        {AccountCommonInventory=true};
    private static LocalItemTemplate Bag=>Common with {TemplateId=499,AccountCommonInventory=false};
    private static LocalItemAsset Item(LocalItemTemplate template,uint count,ushort slot=0)=>new(Guid.NewGuid(),template,count,
        template.AccountCommonInventory?(byte)45:(byte)0,template.AccountCommonInventory?slot:template.FirstBagSlot,new(0,0),new byte[119].ToImmutableArray(),[]);
    private static LocalAccountSnapshot Account()
    {
        var character=new LocalCharacter(1,0,"Synthetic",0,100,1,0,new(ImmutableDictionary<string,long>.Empty),135,0,454,207,5,0,new string('A',64));
        return new("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character);
    }
    private static LocalAssetsSnapshot Assets(LocalAccountSnapshot account,params LocalItemAsset[] items)=>new(account.OwnerGuid,account.Epoch,
        account.Selected!.Id,account.Selected.Revision,[]){Items=items.ToImmutableArray(),AccountRevision=account.AssetRevision};
    private static Task Rules()
    {
        var account=Account();var before=Assets(account,Item(Common,98));
        var next=LocalAssetsRules.PlanGrant(account,before,new LocalAssetGrant(Common,5,new(0,0)));
        Check.Equal((uint)100,next.Items.Single(i=>i.Slot==0).Count);Check.Equal((uint)3,next.Items.Single(i=>i.Slot==1).Count);
        Check.Equal(before.Items[0].InstanceId,next.Items.Single(i=>i.Slot==0).InstanceId);
        Check.True(next.Items.All(i=>i.Location==45),"Common grant escaped native45");
        foreach(var template in new[]{Common with {Kind=LocalItemKind.Weapon},Common with {FateCollection=true}})
            Check.True(!LocalItemRules.ValidTemplate(template),"Invalid common permission accepted");
        foreach(var row in new[]{before.Items[0] with {Location=0,Slot=121},before.Items[0] with {Location=12},before.Items[0] with {Slot=50},before.Items[0] with {Count=0}})
            Check.Throws<InvalidDataException>(()=>LocalItemRules.Validate(row,before));
        var big=Common with {StackLimit=uint.MaxValue};var cap=Assets(account,Item(big,int.MaxValue));
        var extra=LocalAssetsRules.PlanGrant(account,cap,new LocalAssetGrant(big,1,new(0,0)));
        Check.Equal((uint)int.MaxValue,extra.Items.Single(i=>i.Slot==0).Count);Check.Equal((uint)1,extra.Items.Single(i=>i.Slot==1).Count);
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.PlanGrant(account,cap,new LocalAssetGrant(big,(uint)int.MaxValue+1,new(0,0))));
        Check.Throws<InvalidDataException>(()=>LocalItemRules.Validate(cap.Items[0] with {Count=(uint)int.MaxValue+1},cap));
        var full=Assets(account,Enumerable.Range(0,50).Select(i=>Item(Common,100,(ushort)i)).ToArray());
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.PlanGrant(account,full,new LocalAssetGrant(Common,1,new(0,0))));
        var raw=new byte[119];raw[51]=23;
        foreach(var incompatible in new[]{before.Items[0] with {Attributes=new(1,0)},before.Items[0] with {Raw119=raw.ToImmutableArray()},before.Items[0] with {Detail=[1]}})
        {
            var state=Assets(account,incompatible);var granted=LocalAssetsRules.PlanGrant(account,state,new LocalAssetGrant(Common,1,new(0,0)));
            Check.Equal(2,granted.Items.Length);Check.True(LocalItemRules.Same(incompatible,granted.Items.Single(i=>i.InstanceId==incompatible.InstanceId)),"Incompatible common stack rewritten");
        }
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.Plan(account,before,new(1,45,0,498,1,0,121,0,0,uint.MaxValue,0,0)));
        return Task.CompletedTask;
    }
    private static string NewPath()=>Path.Combine(Program.Work,"common45-"+Guid.NewGuid().ToString("N")+".db");
    private static SqliteConnection Open(string path)
    {
        _=new SqliteStateStore(path);var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false,ForeignKeys=true}.ToString());db.Open();return db;
    }
    private static void Sql(SqliteConnection db,string sql,SqliteTransaction? tx=null)
    {using var cmd=db.CreateCommand();cmd.Transaction=tx;cmd.CommandText=sql;cmd.ExecuteNonQuery();}
    private static long Scalar(SqliteConnection db,string sql)
    {using var cmd=db.CreateCommand();cmd.CommandText=sql;return Convert.ToInt64(cmd.ExecuteScalar());}
    private static string Rows(SqliteConnection db,string sql)
    {
        using var cmd=db.CreateCommand();cmd.CommandText=sql;using var rows=cmd.ExecuteReader();var result=new List<string>();
        while(rows.Read())result.Add(JsonSerializer.Serialize(Enumerable.Range(0,rows.FieldCount).Select(i=>rows.IsDBNull(i)?null:rows.GetValue(i)).ToArray()));
        return string.Join('\n',result);
    }
    private static string Snapshot(SqliteConnection db)=>Rows(db,"SELECT name,type,tbl_name,sql FROM sqlite_schema ORDER BY name")
        +Rows(db,"SELECT rowid,* FROM local_item_assets ORDER BY rowid")+Rows(db,"SELECT * FROM next_schema_modules")+Rows(db,"SELECT * FROM local_asset_sequences")
        +Rows(db,"SELECT * FROM local_entry_accounts")+Rows(db,"SELECT * FROM local_entry_characters")+Rows(db,"SELECT * FROM local_weapon_assets")+Rows(db,"SELECT * FROM common_migration_audit");
    private static async Task<string> V8()
    {
        string path=NewPath();using var db=Open(path);
        Sql(db,"CREATE TABLE next_schema_metadata(baseline TEXT PRIMARY KEY,version INTEGER NOT NULL CHECK(version>=1));CREATE TABLE next_schema_modules(module TEXT PRIMARY KEY,version INTEGER NOT NULL CHECK(version>=1));INSERT INTO next_schema_metadata VALUES('serve100-next',1);PRAGMA user_version=1;");
        using(var tx=db.BeginTransaction())
        {
            foreach(var step in SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).Take(9))await step.Apply(db,tx,default);
            Sql(db,"INSERT INTO next_schema_modules VALUES('local-entry',9)",tx);tx.Commit();
        }
        Sql(db,"""
            INSERT INTO local_entry_characters(id,account,storage_slot,name,name_key,job,level,created,revision,stats_json,
                resource_hash,town,area,x,y,direction,state,wire_tail)
            VALUES(1,'local',0,'Preserve','preserve',0,100,1,9,'{"Values":{}}',
                'AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA',135,0,454,207,5,0,100);
            INSERT INTO local_item_assets(rowid,character_id,instance_id,template_json,count,location,slot,attributes_json,raw119,detail)
            VALUES(73,1,'112233445566778899aabbccddeeff00','{"TemplateId":123}',4,0,121,'{"UnknownSaved":17}',randomblob(119),X'0102ff');
            CREATE TABLE common_migration_audit(uid TEXT NOT NULL);
            CREATE TRIGGER common_retained_trigger AFTER UPDATE ON local_item_assets BEGIN INSERT INTO common_migration_audit VALUES(NEW.instance_id); END;
            CREATE VIEW common_retained_view AS SELECT instance_id,raw119 FROM local_item_assets;
            CREATE VIEW common_dependent_view AS SELECT instance_id FROM common_retained_view;
            CREATE INDEX common_retained_index ON local_item_assets(count);
            UPDATE local_asset_sequences SET next=17;
            """);
        // These are v8 JSON facts: the new common permission does not exist in the saved template.
        string Legacy(LocalItemTemplate template)
        {var json=System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(template))!.AsObject();json.Remove("AccountCommonInventory");return json.ToJsonString();}
        using(var cmd=db.CreateCommand())
        {
            cmd.CommandText="""
                UPDATE local_item_assets SET template_json=$bag WHERE rowid=73;
                UPDATE local_entry_accounts SET cargo_capacity=2;
                INSERT INTO local_item_assets(rowid,character_id,instance_id,template_json,count,location,slot,attributes_json,raw119,detail)
                VALUES(97,NULL,'22222222222222222222222222222222',$bag,9,12,1,'{"QualitySeed":0,"Durability":0}',randomblob(119),X'1122');
                INSERT INTO local_item_assets(rowid,character_id,instance_id,template_json,count,location,slot,attributes_json,raw119,detail)
                VALUES(104,1,'33333333333333333333333333333333',$fate,1,0,123,'{"QualitySeed":0,"Durability":0}',randomblob(119),X'3344');
                """;
            cmd.Parameters.AddWithValue("$bag",Legacy(Bag));cmd.Parameters.AddWithValue("$fate",Legacy(Bag with {TemplateId=490023189}));cmd.ExecuteNonQuery();
        }
        return path;
    }
    private static async Task Upgrade()
    {
        string path=await V8();string before;using(var db=Open(path))before=Rows(db,"SELECT rowid,* FROM local_item_assets");
        var store=new SqliteStateStore(path);await store.InitializeLocalEntryAsync(default);await store.InitializeLocalEntryAsync(default);
        using var after=Open(path);Check.Equal(before,Rows(after,"SELECT rowid,* FROM local_item_assets"));
        Check.Equal((long)SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry)[^1].Version,Scalar(after,"SELECT version FROM next_schema_modules WHERE module='local-entry'"));
        Check.Equal(17L,Scalar(after,"SELECT next FROM local_asset_sequences"));Check.Equal(9L,Scalar(after,"SELECT revision FROM local_entry_characters"));
        Check.Equal(3L,Scalar(after,"SELECT COUNT(*) FROM common_dependent_view"));
        Check.Equal(3L,Scalar(after,"SELECT COUNT(*) FROM sqlite_schema WHERE name IN ('common_retained_trigger','common_retained_view','common_retained_index') AND sql NOT LIKE '%next_item_assets_v8%'"));
        Check.Equal(0L,Scalar(after,"SELECT COUNT(*) FROM local_item_assets WHERE COALESCE(json_extract(template_json,'$.AccountCommonInventory'),0)<>0"));
        Sql(after,"UPDATE local_item_assets SET count=5 WHERE location=0");Check.True(Scalar(after,"SELECT COUNT(*) FROM common_migration_audit")>=2);
        using(var cmd=after.CreateCommand())
        {
            cmd.CommandText="INSERT INTO local_item_assets(character_id,instance_id,template_json,count,location,slot,attributes_json,raw119,detail) VALUES(NULL,$uid,$template,7,45,49,$attributes,zeroblob(119),X'')";
            cmd.Parameters.AddWithValue("$uid",Guid.NewGuid().ToString("N"));cmd.Parameters.AddWithValue("$template",JsonSerializer.Serialize(Common));
            cmd.Parameters.AddWithValue("$attributes",JsonSerializer.Serialize(new LocalItemAttributes(0,0)));cmd.ExecuteNonQuery();
        }
        foreach(string change in new[]{"count=0","count=1.5","count=101","count=2147483648","slot=48.5","slot=50","character_id=1","location=0,character_id=1","location=12","template_json='{}'",
            "template_json=json_set(template_json,'$.Kind',0)","template_json=json_set(template_json,'$.FateCollection',1)",
            "template_json=json_set(template_json,'$.StackLimit','invalid')","template_json=json_set(template_json,'$.AccountCommonInventory',1)"})
            Check.Throws<SqliteException>(()=>Sql(after,"UPDATE local_item_assets SET "+change+" WHERE location=45"));
        Check.Throws<SqliteException>(()=>Sql(after,"INSERT INTO local_item_assets SELECT account,character_id,'00112233445566778899aabbccddeeff',template_json,count,location,slot,attributes_json,raw119,detail FROM local_item_assets WHERE location=45"));
    }
    private static async Task MigrationRollback()
    {
        foreach(bool cancel in new[]{false,true})
        {
            string path=await V8();string before;using(var db=Open(path))before=Snapshot(db);
            using var cts=new CancellationTokenSource();var steps=SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).ToArray();var published=steps[10];
            steps[10]=published with {Apply=async(db,tx,token)=>{await published.Apply(db,tx,token);Sql(db,"UPDATE local_item_assets SET count=7 WHERE location=0",tx);
                if(cancel)cts.Cancel();else throw new InvalidOperationException("injected post-v9-DDL failure");}};
            using(var db=Open(path))
                if(cancel)await Check.ThrowsAsync<OperationCanceledException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,steps,cts.Token));
                else await Check.ThrowsAsync<InvalidOperationException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,steps,default));
            using(var db=Open(path))Check.Equal(before,Snapshot(db));
            await new SqliteStateStore(path).InitializeLocalEntryAsync(default);
        }
        string foreign=await V8();string original;
        using(var db=Open(foreign)){Sql(db,"CREATE TABLE external_common_owner(uid TEXT REFERENCES LOCAL_ITEM_ASSETS(instance_id));INSERT INTO external_common_owner VALUES('112233445566778899aabbccddeeff00')");original=Snapshot(db);}
        await Check.ThrowsAsync<InvalidDataException>(()=>new SqliteStateStore(foreign).InitializeLocalEntryAsync(default));
        using var preserved=Open(foreign);Check.Equal(original,Snapshot(preserved));Check.Equal(1L,Scalar(preserved,"SELECT COUNT(*) FROM external_common_owner"));
    }
    private static async Task<(SqliteStateStore Store,string Path,LocalAccountSnapshot Account)> New()
    {
        string path=NewPath();var store=new SqliteStateStore(path);await store.InitializeLocalEntryAsync(default);LocalAccountSnapshot account;
        using(var write=await store.PrepareLoginAsync(Guid.NewGuid(),default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default)){write.Commit();account=write.Proposed;}
        for(int i=0;i<2;i++)using(var write=await store.PrepareCreateAsync(account,"Common"+(char)('A'+i),new(0,new(ImmutableDictionary<string,long>.Empty),new string('A',64)),1,default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Selected=account.Characters[0],Phase=LocalEntryPhase.TownReady},false,default)){write.Commit();account=write.Proposed;}
        return(store,path,account);
    }
    private static async Task<(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets)> Write(SqliteStateStore store,LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAssetsSnapshot next)
    {
        using var write=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,next,default);
        Check.True(LocalAssetsRules.MatchesMaterialization(before,next,write.ProposedAssets),"Prepared Common45 differs from plan");
        write.Commit();return(write.ProposedAccount,write.ProposedAssets);
    }
    private static async Task SharedTransaction()
    {
        var (store,path,account)=await New();var before=await store.ReadAssetsAsync(account,default);
        var seeded=await Write(store,account,before,LocalAssetsRules.PlanGrant(account,before,new LocalAssetGrant(Bag,4,new(0,0))));account=seeded.Account;before=seeded.Assets;
        var bag=before.Items.Single();var planned=LocalAssetsRules.PlanChange(account,before,[new(bag.InstanceId,1,bag)],[new(Common,7,new(0,0))],new(),new("common:combined","bag:1","shared:7"));
        var committed=await Write(store,account,before,planned);var stale=account;account=committed.Account;before=committed.Assets;
        Check.Equal(1L,account.AssetRevision);Check.Equal((uint)3,before.Items.Single(i=>i.Location==0).Count);
        var common=before.Items.Single(i=>i.Location==45);Check.True(common.InstanceId!=Guid.Empty,"Common45 UID was not committed");
        Check.Equal(common.InstanceId,before.Receipts["common:combined"].Grants.Single().InstanceId);
        using(var db=Open(path)){Check.Equal(1L,Scalar(db,"SELECT COUNT(*) FROM local_item_assets WHERE location=45 AND character_id IS NULL"));Check.Equal(1L,Scalar(db,"SELECT asset_revision FROM local_entry_accounts"));}
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var rejected=await store.PrepareGameplayChangeAsync(stale,seeded.Assets,stale.Selected!,planned,default);});
        foreach(var forged in new[]{common with {Location=0,Slot=122},common with {Template=common.Template with {AccountCommonInventory=false},Location=0,Slot=122},common with {InstanceId=bag.InstanceId}})
            await Check.ThrowsAsync<InvalidDataException>(async()=>{using var rejected=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,before with {Items=before.Items.Where(i=>i.Location!=45).Append(forged).ToImmutableArray()},default);});
        // Commit has no reply path here. A replacement owner must restore exactly the persisted shared UID/count.
        var old=account;using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
        using(var select=await store.PrepareSaveAsync(account,account with {Selected=account.Characters[1],Phase=LocalEntryPhase.TownReady},false,default)){select.Commit();account=select.Proposed;}
        var second=await store.ReadAssetsAsync(account,default);Check.True(LocalItemRules.Same(common,second.Items.Single()),"Other role did not read shared Common45");
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>await store.ReadAssetsAsync(old,default));
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var rejected=await store.PrepareGameplayChangeAsync(old,before,old.Selected!,before,default);});
        var updated=await Write(store,account,second,LocalAssetsRules.PlanGrant(account,second,new LocalAssetGrant(Common,2,new(0,0))));
        Check.Equal(2L,updated.Account.AssetRevision);Check.Equal(common.InstanceId,updated.Assets.Items.Single().InstanceId);Check.Equal((uint)9,updated.Assets.Items.Single().Count);
        var debit=await Write(store,updated.Account,updated.Assets,LocalAssetsRules.Consume(updated.Account,updated.Assets,new LocalAssetDebit(common.InstanceId,1,updated.Assets.Items.Single())));
        Check.Equal(3L,debit.Account.AssetRevision);Check.Equal(common.InstanceId,debit.Assets.Items.Single().InstanceId);Check.Equal((uint)8,debit.Assets.Items.Single().Count);
    }
    private static async Task Rollback()
    {
        var (store,path,account)=await New();var before=await store.ReadAssetsAsync(account,default);
        var seed=await Write(store,account,before,LocalAssetsRules.PlanGrant(account,before,new LocalAssetGrant(Bag,2,new(0,0))));account=seed.Account;before=seed.Assets;
        var bag=before.Items.Single();var next=LocalAssetsRules.PlanChange(account,before,[new(bag.InstanceId,1,bag)],[new(Common,5,new(0,0))],new(3),new("common:rollback","bag:1","common:5"));
        using(var abandoned=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,next,default))
            Check.Equal(before.AccountRevision+1,abandoned.ProposedAssets.AccountRevision);
        Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(account,default)),"Abandoned prepare changed shared or bag state");
        using(var cts=new CancellationTokenSource())
        {
            // Pre-cancel reaches the real store token and must leave the joint plan uncommitted.
            cts.Cancel();await Check.ThrowsAsync<OperationCanceledException>(async()=>{using var write=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,next,cts.Token);});
        }
        using(var db=Open(path))Sql(db,"CREATE TRIGGER fail_common BEFORE INSERT ON local_item_assets WHEN NEW.location=45 BEGIN SELECT RAISE(ABORT,'common SQL fault'); END");
        await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var write=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,next,default);});
        Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(account,default)),"SQL fault leaked bag debit shared grant wallet or receipt");
        using(var db=Open(path)){Check.Equal(0L,Scalar(db,"SELECT asset_revision FROM local_entry_accounts"));Check.Equal(1L,Scalar(db,"SELECT revision FROM local_entry_characters WHERE id=1"));Sql(db,"DROP TRIGGER fail_common");}
        using var writer=Open(path);using var held=writer.BeginTransaction();
        using(var unchanged=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,before,default)){Check.Equal(before.Revision,unchanged.ProposedAssets.Revision);unchanged.Commit();}
        held.Rollback();
    }
    private sealed record Bootstrap : SessionCommand;
    private sealed record CombinedGrant : SessionCommand;
    private sealed class CommonCommitFault : InvalidOperationException;
    private sealed class OwnerExecutor(SqliteStateStore store,int mode) : ICommandExecutor
    {
        public TaskCompletionSource Prepared {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int CommitCalls,DisposeCalls;
        public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            if(command is Bootstrap)
            {
                LocalAccountSnapshot account;
                using(var login=await store.PrepareLoginAsync(context.SessionId,token)){login.Commit();account=login.Proposed;}
                using(var select=await store.PrepareSaveAsync(account,account with {Selected=account.Characters[0],Phase=LocalEntryPhase.TownReady},false,token)){select.Commit();account=select.Proposed;}
                var assets=await store.ReadAssetsAsync(account,token);
                return new("CommonBootstrap",new LocalAssetsOutcome(LocalAssetsStatus.Projected,account,assets,Apply:true,ApplyAccount:true));
            }
            var before=context.Snapshot.Get<LocalAssetsSnapshot>()!;var owner=context.Snapshot.Get<LocalAccountSnapshot>()!;
            var bag=before.Items.Single(i=>i.Location==0);
            var next=LocalAssetsRules.PlanChange(owner,before,[new(bag.InstanceId,1,bag)],[new(Common,5,new(0,0))],new(),new("common:owner","bag:1","common:5"));
            var write=await store.PrepareGameplayChangeAsync(owner,before,owner.Selected!,next,token);
            try
            {
                var effect=new OwnerPrepared(this,write,mode);Prepared.TrySetResult();
                // Deliberately noncooperative late return exercises the owner's final commit guard.
                if(mode==0)await Release.Task.WaitAsync(TimeSpan.FromSeconds(10));
                return new("CommonOwner",Prepared:effect);
            }
            catch{write.Dispose();throw;}
        }
    }
    private sealed class OwnerPrepared(OwnerExecutor owner,IPreparedLocalAssetsWrite write,int mode) : IPreparedCommandEffect
    {
        private int _disposed;
        public CommandEffect Success {get;}=new("CommonOwner",new LocalAssetsOutcome(LocalAssetsStatus.Moved,write.ProposedAccount,write.ProposedAssets,Apply:true,ApplyAccount:true));
        public CommandEffect? Commit()
        {
            owner.CommitCalls++;
            if(mode==1)throw new CommonCommitFault();
            write.Commit();if(mode==2)throw new CommonCommitFault();return null;
        }
        public void Dispose(){if(Interlocked.Exchange(ref _disposed,1)==0){owner.DisposeCalls++;write.Dispose();}}
    }
    private static async Task OwnerBoundary()
    {
        foreach(int mode in new[]{0,1,2})
        {
            var (store,path,account)=await New();var before=await store.ReadAssetsAsync(account,default);
            _=await Write(store,account,before,LocalAssetsRules.PlanGrant(account,before,new LocalAssetGrant(Bag,2,new(0,0))));
            var executor=new OwnerExecutor(store,mode);await using var session=new GameSession(1,executor);
            await session.SubmitAsync(new Bootstrap());var snapshot=session.Snapshot;var owner=snapshot.Get<LocalAccountSnapshot>()!;var assets=snapshot.Get<LocalAssetsSnapshot>()!;
            var pending=session.SubmitAsync(new CombinedGrant());
            if(mode==0)
            {
                try{await executor.Prepared.Task.WaitAsync(TimeSpan.FromSeconds(10));session.Cancel();}
                finally{executor.Release.TrySetResult();}
                await Check.ThrowsAsync<OperationCanceledException>(async()=>await pending);
            }
            else
            {
                Exception? original=null;try{await pending;}catch(Exception ex){original=ex;}
                Check.True(original is CommonCommitFault,"Uncertain Common45 COMMIT lost original exception");
                Check.True(ReferenceEquals(original,session.UncertainCommit!.Cause),"Uncertain commit evidence differs");
            }
            await session.Completion.WaitAsync(TimeSpan.FromSeconds(10));Check.Equal(mode==0?0:1,executor.CommitCalls);Check.Equal(1,executor.DisposeCalls);
            Check.True(LocalItemRules.SameAssets(assets,session.Snapshot.Get<LocalAssetsSnapshot>()!),"Cancelled/uncertain owner published assets");
            Check.Equal(owner.AssetRevision,session.Snapshot.Get<LocalAccountSnapshot>()!.AssetRevision);
            using(var db=Open(path))
            {
                Check.Equal(mode==2?1L:0L,Scalar(db,"SELECT asset_revision FROM local_entry_accounts"));
                Check.Equal(mode==2?1L:2L,Scalar(db,"SELECT count FROM local_item_assets WHERE location=0"));
                Check.Equal(mode==2?5L:0L,Scalar(db,"SELECT COALESCE(SUM(count),0) FROM local_item_assets WHERE location=45"));
            }
            LocalAccountSnapshot recovered;
            using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();recovered=login.Proposed;}
            using(var select=await store.PrepareSaveAsync(recovered,recovered with {Selected=recovered.Characters[1],Phase=LocalEntryPhase.TownReady},false,default)){select.Commit();recovered=select.Proposed;}
            var restored=await store.ReadAssetsAsync(recovered,default);Check.Equal(mode==2?1:0,restored.Items.Length);
            if(mode==2){Check.Equal((uint)5,restored.Items.Single().Count);Check.True(restored.Items.Single().InstanceId!=Guid.Empty,"Committed shared UID lost on reconnect");}
            using var released=new FileStream(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None);Check.True(released.Length>0,"Owner did not release SQLite handles");
        }
    }
}
