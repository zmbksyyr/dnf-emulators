using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class FateStorageTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Fate schema v6 through v12 preserves complete rows auxiliary objects and allocator",Upgrade);
        yield return("Fate schema DDL fault rolls back all data and markers and rejects external FK owners",Rollback);
        yield return("Fate collection44 uses shared account ownership exact UID core and strict SQL constraints",Collection);
        yield return("Fate ordinary asset movement and grants cannot escape the dedicated collection",Movement);
        yield return("Fate100 saved characters retain mainline level100 U64 progression and reject level101",Progression);
    }
    private static string NewPath()=>Path.Combine(Program.Work,"fate-storage-"+Guid.NewGuid().ToString("N")+".db");
    private static SqliteConnection Open(string path)
    {
        _=new SqliteStateStore(path);var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false,ForeignKeys=true}.ToString());
        db.Open();return db;
    }
    private static void Sql(SqliteConnection db,string sql,SqliteTransaction? tx=null)
    {using var command=db.CreateCommand();command.Transaction=tx;command.CommandText=sql;command.ExecuteNonQuery();}
    private static long Scalar(SqliteConnection db,string sql)
    {using var command=db.CreateCommand();command.CommandText=sql;return Convert.ToInt64(command.ExecuteScalar());}
    private static string Rows(SqliteConnection db,string sql)
    {
        using var command=db.CreateCommand();command.CommandText=sql;using var rows=command.ExecuteReader();var result=new List<string>();
        while(rows.Read())result.Add(JsonSerializer.Serialize(Enumerable.Range(0,rows.FieldCount).Select(i=>rows.IsDBNull(i)?null:rows.GetValue(i)).ToArray()));
        return string.Join('\n',result);
    }
    private static async Task<string> V6()
    {
        string path=NewPath();using var db=Open(path);
        Sql(db,"CREATE TABLE next_schema_metadata(baseline TEXT PRIMARY KEY,version INTEGER NOT NULL CHECK(version>=1));CREATE TABLE next_schema_modules(module TEXT PRIMARY KEY,version INTEGER NOT NULL CHECK(version>=1));INSERT INTO next_schema_metadata VALUES('serve100-next',1);PRAGMA user_version=1;");
        using(var tx=db.BeginTransaction())
        {
            foreach(var step in SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).Take(6))await step.Apply(db,tx,default);
            Sql(db,"INSERT INTO next_schema_modules VALUES('local-entry',6);",tx);tx.Commit();
        }
        Sql(db,"""
            INSERT INTO local_entry_characters(id,account,storage_slot,name,name_key,job,level,created,revision,stats_json,
                resource_hash,town,area,x,y,direction,state,wire_tail)
            VALUES(1,'local',0,'Preserve','preserve',0,100,1,9,'{"Values":{}}',
                'AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA',135,0,454,207,5,0,100);
            INSERT INTO local_item_assets(character_id,instance_id,template_json,count,location,slot,attributes_json,raw119,detail)
            VALUES(1,'112233445566778899aabbccddeeff00','{"TemplateId":123}',4,0,121,'{"UnknownSaved":17}',randomblob(119),X'0102ff');
            CREATE TABLE fate_migration_audit(uid TEXT NOT NULL);
            CREATE TRIGGER retained_item_audit AFTER UPDATE ON local_item_assets BEGIN INSERT INTO fate_migration_audit VALUES(NEW.instance_id); END;
            CREATE VIEW retained_item_view AS SELECT instance_id,raw119 FROM local_item_assets;
            CREATE INDEX retained_item_count ON local_item_assets(count);
            """);
        return path;
    }
    private static async Task Upgrade()
    {
        string path=await V6();string before;
        using(var db=Open(path))before=Rows(db,"SELECT * FROM local_item_assets");
        await new SqliteStateStore(path).InitializeLocalEntryAsync(default);
        using var after=Open(path);Check.Equal(before,Rows(after,"SELECT * FROM local_item_assets"));
        Check.Equal((long)SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry)[^1].Version,Scalar(after,"SELECT version FROM next_schema_modules WHERE module='local-entry'"));
        Check.Equal(9L,Scalar(after,"SELECT revision FROM local_entry_characters WHERE id=1"));
        Check.Equal(1L,Scalar(after,"SELECT next FROM local_asset_sequences WHERE name='pet_serial'"));
        Check.Equal(3L,Scalar(after,"SELECT COUNT(*) FROM sqlite_schema WHERE name IN ('retained_item_audit','retained_item_view','retained_item_count') AND sql NOT LIKE '%next_item_assets_v6%'"));
        Check.Equal(before.Split('\n').Length,checked((int)Scalar(after,"SELECT COUNT(*) FROM retained_item_view")));
        Sql(after,"UPDATE local_item_assets SET count=5;");Check.Equal(1L,Scalar(after,"SELECT COUNT(*) FROM fate_migration_audit"));
    }
    private static async Task Rollback()
    {
        string path=await V6();string before;
        using(var db=Open(path))before=Rows(db,"SELECT name,type,tbl_name,sql FROM sqlite_schema ORDER BY name")+Rows(db,"SELECT * FROM local_item_assets");
        var steps=SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).ToArray();var published=steps[10];
        steps[10]=published with {Apply=async(db,tx,token)=>{await published.Apply(db,tx,token);Sql(db,"UPDATE local_item_assets SET count=7",tx);throw new InvalidOperationException("injected post-DDL failure");}};
        using(var db=Open(path))await Check.ThrowsAsync<InvalidOperationException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,steps,default));
        using(var db=Open(path))
        {
            Check.Equal(before,Rows(db,"SELECT name,type,tbl_name,sql FROM sqlite_schema ORDER BY name")+Rows(db,"SELECT * FROM local_item_assets"));
            Check.Equal(6L,Scalar(db,"SELECT version FROM next_schema_modules WHERE module='local-entry'"));
        }
        await new SqliteStateStore(path).InitializeLocalEntryAsync(default);
        string foreign=await V6();using(var db=Open(foreign))Sql(db,"CREATE TABLE external_item_owner(uid TEXT REFERENCES local_item_assets(instance_id));");
        await Check.ThrowsAsync<InvalidDataException>(()=>new SqliteStateStore(foreign).InitializeLocalEntryAsync(default));
        using var original=Open(foreign);Check.Equal(6L,Scalar(original,"SELECT version FROM next_schema_modules WHERE module='local-entry'"));
    }
    private static LocalItemTemplate Template=>new(490023189,LocalItemKind.Stackable,121,176,ushort.MaxValue,1,0,1,ushort.MaxValue,new string('A',64)){FateCollection=true};
    private static async Task Collection()
    {
        string path=NewPath();var store=new SqliteStateStore(path);await store.InitializeLocalEntryAsync(default);
        LocalAccountSnapshot account;
        using(var write=await store.PrepareLoginAsync(Guid.NewGuid(),default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default)){write.Commit();account=write.Proposed;}
        for(int i=0;i<2;i++)using(var write=await store.PrepareCreateAsync(account,"Collect"+(char)('A'+i),new(0,new(ImmutableDictionary<string,long>.Empty),new string('A',64)),1,default)){write.Commit();account=write.Proposed;}
        Guid uid=Guid.NewGuid();byte[] core=Enumerable.Range(0,119).Select(i=>(byte)i).ToArray();
        using(var db=Open(path))
        {
            using var insert=db.CreateCommand();insert.CommandText="INSERT INTO local_item_assets(character_id,instance_id,template_json,count,location,slot,attributes_json,raw119,detail) VALUES(NULL,$uid,$template,1,44,0,$attributes,$raw,X'');";
            insert.Parameters.AddWithValue("$uid",uid.ToString("N"));insert.Parameters.AddWithValue("$template",JsonSerializer.Serialize(Template));
            insert.Parameters.AddWithValue("$attributes",JsonSerializer.Serialize(new LocalItemAttributes(0,0)));insert.Parameters.AddWithValue("$raw",core);insert.ExecuteNonQuery();
            foreach(string change in new[]{"count=2","slot=24","character_id=1","template_json='{}'"})
                Check.Throws<SqliteException>(()=>Sql(db,"UPDATE local_item_assets SET "+change+" WHERE location=44"));
        }
        foreach(var character in account.Characters)
        {
            if(account.Selected is not null)
                using(var roster=await store.PrepareSaveAsync(account,account with {Selected=null,Phase=LocalEntryPhase.CharacterList},false,default))
                {roster.Commit();account=roster.Proposed;}
            using(var select=await store.PrepareSaveAsync(account,account with {Selected=character,Phase=LocalEntryPhase.TownReady},false,default)){select.Commit();account=select.Proposed;}
            var assets=await store.ReadAssetsAsync(account,default);var collectible=assets.Items.Single();
            Check.Equal(uid,collectible.InstanceId);Check.Bytes(core,collectible.Raw119.ToArray());Check.Equal((byte)44,collectible.Location);
            var removal=assets with {Items=[]};await Check.ThrowsAsync<InvalidDataException>(async()=>
            {using var write=await store.PrepareGameplayChangeAsync(account,assets,character,removal,default);});
        }
    }
    private static Task Movement()
    {
        var character=new LocalCharacter(1,0,"Synthetic",0,100,1,0,new(ImmutableDictionary<string,long>.Empty),135,0,454,207,5,0,new string('A',64));
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character);
        var item=new LocalItemAsset(Guid.NewGuid(),Template,1,44,0,new(0,0),new byte[119].ToImmutableArray(),[]);
        var assets=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,1,0,[]){Items=[item]};LocalAssetsRules.Validate(assets,account);
        Check.Throws<InvalidDataException>(()=>LocalAssetMutations.PlanGrant(account,assets,new LocalAssetGrant(Template,1,new(0,0))));
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.Plan(account,assets,new(1,44,0,Template.TemplateId,1,0,121,0,0,uint.MaxValue,0,0)));
        Check.Throws<InvalidDataException>(()=>LocalItemRules.Validate(item with {Location=0,Slot=121},assets));
        return Task.CompletedTask;
    }
    private static Task Progression()
    {
        var profile=LocalProgressionState.Empty with {Sp=100,Hp=100,Mp=100};var stats=new LocalCharacterStats(ImmutableDictionary<string,long>.Empty.Add("hp_max",1000));
        var result=LocalProgressionRules.AddExperience(0,99,stats,profile,9900,new LocalGameplayRulesTests.ProgressionCatalog());
        Check.Equal((byte)100,result.Level);Check.Equal((ushort)300,result.Progression.Sp);Check.Equal(profile.Fatigue,result.Progression.Fatigue);
        var capped=LocalProgressionRules.AddExperience(0,100,result.Stats,result.Progression,uint.MaxValue,new LocalGameplayRulesTests.ProgressionCatalog());
        Check.Equal((byte)100,capped.Level);Check.Equal(result.Progression.Sp,capped.Progression.Sp);
        Check.Equal(9900UL+uint.MaxValue,capped.Progression.Experience);
        Check.Throws<InvalidDataException>(()=>LocalProgressionRules.AddExperience(0,101,stats,profile,1,new LocalGameplayRulesTests.ProgressionCatalog()));
        return Task.CompletedTask;
    }
}
