using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

// Synthetic assets and isolated SQLite only; no player data, PVF or client is used.
internal static class SharedMaterialStorageTests
{
    private static LocalItemTemplate Crystal=>new(3033,LocalItemKind.Stackable,121,176,ushort.MaxValue,uint.MaxValue,0,1,1,new string('A',64));
    private static LocalItemTemplate Soul=>new(10100115,LocalItemKind.Stackable,121,176,ushort.MaxValue,uint.MaxValue,0,1,1,new string('A',64));
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Shared material SQLite two characters restore one full UID and permanent grant receipt",SharedGrant);
        yield return("Shared material SQLite stale account revision and replaced owner cannot write",AccountFence);
        yield return("Shared material SQLite disposal SQL failure and stored core tampering roll back every fact",Rollback);
        yield return("Shared material SQLite bag/shared conversion retains UID core detail and rolls back",OwnerConversion);
        yield return("Shared material schema v8 preserves v7 assets mailbox receipts and rolls back full DDL failure",Upgrade);
        yield return("Shared material schema enforces exact native template slots quantity and opaque core",Constraints);
    }
    private static SqliteConnection Open(string path)
    {var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false,ForeignKeys=true}.ToString());db.Open();return db;}
    private static void Sql(string path,string sql)
    {using var db=Open(path);using var command=db.CreateCommand();command.CommandText=sql;command.ExecuteNonQuery();}
    private static long Number(string path,string sql)
    {using var db=Open(path);using var command=db.CreateCommand();command.CommandText=sql;return Convert.ToInt64(command.ExecuteScalar());}
    private static string Rows(string path,string sql)
    {
        using var db=Open(path);using var command=db.CreateCommand();command.CommandText=sql;using var reader=command.ExecuteReader();var rows=new List<string>();
        while(reader.Read())rows.Add(JsonSerializer.Serialize(Enumerable.Range(0,reader.FieldCount).Select(i=>reader.IsDBNull(i)?null:reader.GetValue(i)).ToArray()));
        return string.Join('\n',rows.Order(StringComparer.Ordinal));
    }
    private static string Image(string path)
    {
        string schema=Rows(path,"SELECT name,type,tbl_name,sql FROM sqlite_schema ORDER BY name");var tables=new List<string>();
        using(var db=Open(path))using(var command=db.CreateCommand())
        {command.CommandText="SELECT name FROM sqlite_schema WHERE type='table' ORDER BY name";using var reader=command.ExecuteReader();while(reader.Read())tables.Add(reader.GetString(0));}
        return Number(path,"PRAGMA user_version")+"\n"+schema+"\n"+string.Join('\n',tables.Select(t=>t+":"+Rows(path,"SELECT * FROM \""+t.Replace("\"","\"\"",StringComparison.Ordinal)+"\"")));
    }
    private static async Task<(SqliteStateStore Store,string Path,LocalAccountSnapshot Account)> New(string name,int characters=1)
    {
        string path=Path.Combine(Program.Work,"shared-material-"+name+"-"+Guid.NewGuid().ToString("N")+".db");var store=new SqliteStateStore(path);
        await store.InitializeLocalEntryAsync(default);LocalAccountSnapshot account;
        using(var write=await store.PrepareLoginAsync(Guid.NewGuid(),default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default)){write.Commit();account=write.Proposed;}
        for(int i=0;i<characters;i++)
            using(var write=await store.PrepareCreateAsync(account,"Shared"+(char)('A'+i),new(0,new(ImmutableDictionary<string,long>.Empty),new string('A',64)),1,default))
            {write.Commit();account=write.Proposed;}
        account=await Select(store,account,0);return(store,path,account);
    }
    private static async Task<LocalAccountSnapshot> Select(SqliteStateStore store,LocalAccountSnapshot account,int index)
    {
        if(account.Selected is not null && account.Selected.Id!=account.Characters[index].Id)
        {
            using var roster=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList,Selected=null},false,default);
            roster.Commit();account=roster.Proposed;
        }
        using var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters[index]},false,default);
        write.Commit();return write.Proposed;
    }
    private static async Task<(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets)> Commit(SqliteStateStore store,
        LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAssetsSnapshot next)
    {
        using var write=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,next,default);
        write.Commit();return(write.ProposedAccount,write.ProposedAssets);
    }
    private static async Task SharedGrant()
    {
        var (store,path,account)=await New("grant",2);var before=await store.ReadAssetsAsync(account,default);
        var receipt=new LocalRewardReceipt("shared:test:reward","one-source","frozen-crystal-and-soul");
        var plan=LocalAssetMutations.PlanChange(account,before,[],[new(Crystal,12,new(0,0)),new(Soul,7,new(0,0))],new(Gold:5),receipt);
        Check.True(plan.Items.All(r=>r.InstanceId==Guid.Empty));var committed=await Commit(store,account,before,plan);account=committed.Account;
        Check.Equal(1L,account.AssetRevision);Check.Equal(1L,committed.Assets.AccountRevision);
        Check.Equal(2L,Number(path,"SELECT COUNT(*) FROM local_shared_material_assets WHERE account='local'"));
        Check.Equal(0L,Number(path,"SELECT COUNT(*) FROM local_item_assets"));
        Check.True((await store.ReadOwnedItemTemplateIdsAsync(default)).SequenceEqual(new uint[]{3033,10100115}));
        var crystal=committed.Assets.Items.Single(r=>r.Template.TemplateId==3033);var soul=committed.Assets.Items.Single(r=>r.Template.TemplateId==10100115);
        Check.Equal((ushort)363,crystal.Slot);Check.Equal((ushort)369,soul.Slot);Check.True(crystal.InstanceId!=Guid.Empty && soul.InstanceId!=Guid.Empty);
        var saved=committed.Assets.Receipts[receipt.Key];Check.Equal(2,saved.Grants.Length);Check.Equal(1L,saved.Revision);
        Check.True(saved.Grants.Any(g=>g.InstanceId==crystal.InstanceId && g.Location==0 && g.Slot==363 && g.Granted==12));
        Check.True(ReferenceEquals(committed.Assets,LocalAssetMutations.PlanChange(account,committed.Assets,[],[new(Crystal,12,new(0,0))],new(Gold:5),receipt)));
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
        account=await Select(store,account,1);var second=await store.ReadAssetsAsync(account,default);
        Check.True(LocalItemRules.Same(crystal,second.Items.Single(r=>r.Template.TemplateId==3033)));
        Check.True(LocalItemRules.Same(soul,second.Items.Single(r=>r.Template.TemplateId==10100115)));
        Check.Equal(1L,second.AccountRevision);Check.Equal(0L,second.Gold);Check.True(second.Receipts.IsEmpty);
        var spent=await Commit(store,account,second,LocalAssetMutations.Consume(account,second,new LocalAssetDebit(crystal.InstanceId,3,crystal)));
        account=await Select(store,spent.Account,0);var first=await store.ReadAssetsAsync(account,default);
        Check.Equal(9u,first.Items.Single(r=>r.InstanceId==crystal.InstanceId).Count);Check.Equal(2L,account.AssetRevision);
        Check.True(LocalItemRules.SameReceipt(saved,first.Receipts[receipt.Key]));
        string image=Image(path);await new SqliteStateStore(path).InitializeLocalEntryAsync(default);Check.Equal(image,Image(path));
    }
    private static async Task AccountFence()
    {
        var (store,path,account)=await New("fence");var before=await store.ReadAssetsAsync(account,default);
        var plan=LocalAssetMutations.PlanGrant(account,before,new LocalAssetGrant(Crystal,3,new(0,0)));var first=await Commit(store,account,before,plan);
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var stale=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,plan,default);});
        account=first.Account;before=first.Assets;Sql(path,"UPDATE local_entry_accounts SET asset_revision=asset_revision+1");
        string changed=Image(path);var next=LocalAssetMutations.PlanGrant(account,before,new LocalAssetGrant(Soul,1,new(0,0)));
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var stale=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,next,default);});
        Check.Equal(changed,Image(path));
        var staleOwner=account;using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
        account=await Select(store,account,0);changed=Image(path);
        await Check.ThrowsAsync<LocalEntryLeaseException>(()=>store.ReadAssetsAsync(staleOwner,default));Check.Equal(changed,Image(path));
    }
    private static async Task Rollback()
    {
        var (store,path,account)=await New("rollback");var before=await store.ReadAssetsAsync(account,default);
        var plan=LocalAssetMutations.PlanChange(account,before,[],[new(Crystal,8,new(0,0))],new(Gold:17),new("atomic:shared","source","result"));
        string original=Image(path);using(var abandoned=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,plan,default))
            Check.True(abandoned.ProposedAssets.Items.Single().InstanceId!=Guid.Empty);
        Check.Equal(original,Image(path));
        Sql(path,"CREATE TRIGGER reject_shared BEFORE INSERT ON local_shared_material_assets BEGIN SELECT RAISE(ABORT,'shared insert fault'); END;");
        string faulted=Image(path);await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var write=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,plan,default);});
        Check.Equal(faulted,Image(path));Sql(path,"DROP TRIGGER reject_shared");
        Sql(path,"CREATE TRIGGER alter_shared AFTER INSERT ON local_shared_material_assets BEGIN UPDATE local_shared_material_assets SET detail=X'41' WHERE instance_id=NEW.instance_id; END;");
        faulted=Image(path);await Check.ThrowsAsync<InvalidDataException>(async()=>{using var write=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,plan,default);});
        Check.Equal(faulted,Image(path));Sql(path,"DROP TRIGGER alter_shared");Check.Equal(original,Image(path));
        var committed=await Commit(store,account,before,plan);account=committed.Account;before=committed.Assets;
        Sql(path,"CREATE TRIGGER alter_shared_update AFTER UPDATE ON local_shared_material_assets BEGIN UPDATE local_shared_material_assets SET count=count+1 WHERE instance_id=NEW.instance_id; END;");
        plan=LocalAssetMutations.Consume(account,before,new LocalAssetDebit(before.Items.Single().InstanceId,1,before.Items.Single()));faulted=Image(path);
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var write=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,plan,default);});Check.Equal(faulted,Image(path));
    }
    private static async Task OwnerConversion()
    {
        var (store,path,account)=await New("conversion");var before=await store.ReadAssetsAsync(account,default);
        var row=new LocalItemAsset(Guid.Empty,Crystal,4,0,121,new(0,0),ImmutableArray.CreateRange(new byte[119]),[]);
        // Model an existing pre-v8 character instance, then move its complete core.
        var legacy=await Commit(store,account,before,before with {Items=[row]});account=legacy.Account;before=legacy.Assets;row=before.Items.Single();
        var plan=before with {Items=[row with {Slot=363}]};string original=Image(path);
        using(var abandoned=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,plan,default))Check.Equal(row.InstanceId,abandoned.ProposedAssets.Items.Single().InstanceId);
        Check.Equal(original,Image(path));
        Sql(path,"CREATE TRIGGER reject_shared_conversion BEFORE INSERT ON local_shared_material_assets BEGIN SELECT RAISE(ABORT,'conversion failure'); END;");
        string faulted=Image(path);await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var write=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,plan,default);});
        Check.Equal(faulted,Image(path));Sql(path,"DROP TRIGGER reject_shared_conversion");
        var shared=await Commit(store,account,before,plan);Check.True(LocalItemRules.Same(row with {Slot=363},shared.Assets.Items.Single()));
        Check.Equal(0L,Number(path,"SELECT COUNT(*) FROM local_item_assets"));Check.Equal(1L,Number(path,"SELECT COUNT(*) FROM local_shared_material_assets"));
        account=shared.Account;before=shared.Assets;plan=before with {Items=[before.Items.Single() with {Location=2,Slot=0}]};
        var restored=await Commit(store,account,before,plan);Check.True(LocalItemRules.Same(row with {Location=2,Slot=0},restored.Assets.Items.Single()));
        Check.Equal(1L,Number(path,"SELECT COUNT(*) FROM local_item_assets"));Check.Equal(0L,Number(path,"SELECT COUNT(*) FROM local_shared_material_assets"));
    }
    private static async Task Upgrade()
    {
        string path=DatabaseMigrationTests.HistoricalLocalDatabase(3);var store=new SqliteStateStore(path);await store.InitializeAsync(default);
        var steps=SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).ToArray();
        using(var db=Open(path))using(var tx=db.BeginTransaction())
        {
            foreach(var step in steps.Skip(3).Take(4))await step.Apply(db,tx,default);
            using var marker=db.CreateCommand();marker.Transaction=tx;marker.CommandText="UPDATE next_schema_modules SET version=7 WHERE module='local-entry'";marker.ExecuteNonQuery();tx.Commit();
        }
        var identity=Guid.Parse("12345678-1122-3344-5566-778899aabbcc");var raw=new byte[119];raw[50]=0xa5;raw[118]=0x5a;
        var attributes=new LocalItemAttributes(0,0,Binding:1,ExpiresAt:4102444800,Locked:true);
        var delivery=LocalMailboxRules.Deliver(200,LocalMailboxState.Empty,"legacy:shared",new("SYSTEM","Old material","Kept attachment",8,[new(Crystal,2,new(0,0))]),17);
        var profile=(LocalGameplayProfile.Empty with {Mailbox=delivery.Next}).MaterializePendingAssets(()=>Guid.Parse("99887766-5544-3322-1100-aabbccddeeff"));
        var receipt=new LocalRewardReceipt("legacy:reward","original-input","original-result",7){Grants=[new(identity,3033,0,121,4)]};
        using(var db=Open(path))using(var update=db.CreateCommand())
        {
            update.CommandText="""
                INSERT INTO local_item_assets(character_id,instance_id,template_json,count,location,slot,attributes_json,raw119,detail)
                    VALUES(200,$uid,$template,4,0,121,$attributes,$raw,X'112233');
                UPDATE local_entry_characters SET gold=1234,gameplay_json=$profile,receipts_json=$receipts;
                UPDATE local_entry_accounts SET asset_revision=3;
                """;
            update.Parameters.AddWithValue("$uid",identity.ToString("N"));update.Parameters.AddWithValue("$template",JsonSerializer.Serialize(Crystal));
            update.Parameters.AddWithValue("$attributes",JsonSerializer.Serialize(attributes));update.Parameters.AddWithValue("$raw",raw);
            update.Parameters.AddWithValue("$profile",JsonSerializer.Serialize(profile));update.Parameters.AddWithValue("$receipts",JsonSerializer.Serialize(ImmutableDictionary<string,LocalRewardReceipt>.Empty.Add(receipt.Key,receipt)));update.ExecuteNonQuery();
        }
        const string accountSql="SELECT account,owner,epoch,phase,selected_id,cera,asset_revision,cargo_capacity FROM local_entry_accounts";
        string weaponSql;
        using(var db=Open(path))using(var columns=db.CreateCommand())
        {
            columns.CommandText="PRAGMA table_info(local_weapon_assets)";using var reader=columns.ExecuteReader();var names=new List<string>();
            while(reader.Read())names.Add("\""+reader.GetString(1).Replace("\"","\"\"")+"\"");
            weaponSql="SELECT "+string.Join(',',names)+" FROM local_weapon_assets";
        }
        string original=Image(path),accounts=Rows(path,accountSql),characters=Rows(path,"SELECT * FROM local_entry_characters"),items=Rows(path,"SELECT * FROM local_item_assets"),weapons=Rows(path,weaponSql);
        var published=steps[7];steps[7]=published with {Apply=async(db,tx,token)=>
        {await published.Apply(db,tx,token);using var update=db.CreateCommand();update.Transaction=tx;update.CommandText="UPDATE local_entry_characters SET gold=0,revision=99";update.ExecuteNonQuery();throw new InvalidOperationException("shared schema DDL fault");}};
        using(var db=Open(path))await Check.ThrowsAsync<InvalidOperationException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,steps,default));
        Check.Equal(original,Image(path));Check.Equal(7L,Number(path,"SELECT version FROM next_schema_modules WHERE module='local-entry'"));
        // Compare the historical v8 step before later published migrations add fields or normalize JSON.
        using(var db=Open(path))using(var tx=db.BeginTransaction())
        {
            await published.Apply(db,tx,default);
            using var marker=db.CreateCommand();marker.Transaction=tx;marker.CommandText="UPDATE next_schema_modules SET version=8 WHERE module='local-entry'";marker.ExecuteNonQuery();tx.Commit();
        }
        Check.Equal(8L,Number(path,"SELECT version FROM next_schema_modules WHERE module='local-entry'"));
        Check.Equal(accounts,Rows(path,accountSql));Check.Equal(characters,Rows(path,"SELECT * FROM local_entry_characters"));
        Check.Equal(items,Rows(path,"SELECT * FROM local_item_assets"));Check.Equal(weapons,Rows(path,weaponSql));Check.Equal(0L,Number(path,"SELECT COUNT(*) FROM local_shared_material_assets"));
        await store.InitializeLocalEntryAsync(default);Check.Equal((long)steps.Length,Number(path,"SELECT version FROM next_schema_modules WHERE module='local-entry'"));
        Check.Equal(1L,Number(path,"SELECT COUNT(*) FROM local_entry_accounts WHERE length(game_options)=0 AND oculus_guide_bindings_json='[]'"));
        var account=await store.ReadLocalEntryAsync(Guid.Parse("11223344-5566-7788-99aa-bbccddeeff00"),7,default);var assets=await store.ReadAssetsAsync(account,default);
        var old=assets.Items.Single();Check.Equal(identity,old.InstanceId);Check.Equal((ushort)121,old.Slot);Check.Equal(attributes,old.Attributes);Check.Bytes(raw,old.Raw119.ToArray());Check.Bytes([0x11,0x22,0x33],old.Detail.ToArray());
        Check.True(LocalItemRules.SameReceipt(receipt,assets.Receipts[receipt.Key]));Check.Equal(profile.ReservedAssets().Single().InstanceId,account.Selected!.Gameplay.ReservedAssets().Single().InstanceId);
        string upgraded=Image(path);await new SqliteStateStore(path).InitializeLocalEntryAsync(default);Check.Equal(upgraded,Image(path));
    }
    private static async Task Constraints()
    {
        var (store,path,account)=await New("constraints");var before=await store.ReadAssetsAsync(account,default);
        var committed=await Commit(store,account,before,LocalAssetMutations.PlanGrant(account,before,new LocalAssetGrant(Crystal,1,new(0,0))));
        string original=Image(path);
        foreach(string sql in new[]{"UPDATE local_shared_material_assets SET slot=364","UPDATE local_shared_material_assets SET count=0","UPDATE local_shared_material_assets SET count=4294967296",
            "UPDATE local_shared_material_assets SET raw119=zeroblob(118)","UPDATE local_shared_material_assets SET detail='not a blob'","UPDATE local_shared_material_assets SET template_json='{}'",
            "UPDATE local_shared_material_assets SET account='missing'","UPDATE local_shared_material_assets SET instance_id='00000000000000000000000000000000'"})
        {Check.Throws<SqliteException>(()=>Sql(path,sql));Check.Equal(original,Image(path));}
        Sql(path,"UPDATE local_shared_material_assets SET count=4294967295");Check.Equal((long)uint.MaxValue,Number(path,"SELECT count FROM local_shared_material_assets"));
        Check.Equal(uint.MaxValue,(await store.ReadAssetsAsync(committed.Account,default)).Items.Single().Count);
        Sql(path,"""
            INSERT INTO local_item_assets(character_id,instance_id,template_json,count,location,slot,attributes_json,raw119,detail)
                SELECT (SELECT selected_id FROM local_entry_accounts),instance_id,template_json,1,0,121,attributes_json,raw119,detail
                FROM local_shared_material_assets;
            """);
        await Check.ThrowsAsync<InvalidDataException>(()=>store.ReadLocalEntryAsync(committed.Account.OwnerGuid,committed.Account.Epoch,default));
    }
}
