using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class GameplayAssetsTests
{
    private static async Task<string> LegacyReceiptDatabase(string name)
    {
        string path=Path.Combine(Program.Work,"receipt-v31-"+name+"-"+Guid.NewGuid().ToString("N")+".db");
        _=new SqliteStateStore(path);
        using var db=Open(path);
        using(var tx=db.BeginTransaction())
        {
            // Build the published v1-v31 chain, before v32 existed. The public
            // initializer correctly refuses truncated test chains.
            foreach(var step in SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).Take(31))
                await step.Apply(db,tx,default);
            using var metadata=db.CreateCommand();metadata.Transaction=tx;metadata.CommandText="""
                CREATE TABLE next_schema_metadata(baseline TEXT PRIMARY KEY,version INTEGER NOT NULL CHECK(version>=1));
                CREATE TABLE next_schema_modules(module TEXT PRIMARY KEY,version INTEGER NOT NULL CHECK(version>=1));
                INSERT INTO next_schema_metadata VALUES('serve100-next',1);
                INSERT INTO next_schema_modules VALUES('local-entry',31);
                PRAGMA user_version=1;
                """;metadata.ExecuteNonQuery();tx.Commit();
        }
        using var seed=db.CreateCommand();seed.CommandText="""
            INSERT INTO local_entry_characters(id,account,storage_slot,name,name_key,job,level,created,revision,
                stats_json,resource_hash,town,area,x,y,direction,state,wire_tail,gameplay_json,gold,coin,receipts_json)
                VALUES(7,'local',0,'LegacyA','LEGACYA',1,100,123456,8,'{"Values":{}}',$hash,38,1,450,234,5,3,100,'{}',12345,17,$receipts),
                      (19,'local',1,'LegacyB','LEGACYB',2,99,123457,3,'{"Values":{}}',$hash,38,1,451,235,5,3,100,'{}',987,9,'{}');
            UPDATE local_entry_accounts SET owner='112233445566778899aabbccddeeff00',epoch=7,phase=$phase,selected_id=7,
                cera=900,asset_revision=3,cargo_gold=77;
            """;
        seed.Parameters.AddWithValue("$hash",new string('A',64));seed.Parameters.AddWithValue("$phase",(int)LocalEntryPhase.TownReady);
        seed.Parameters.AddWithValue("$receipts"," \n{\"legacy:中文\":{\"Key\":\"legacy:中文\",\"Input\":\"原始\\n输入\",\"Result\":\"frozen\",\"Revision\":4,\"Grants\":[]}} \t");
        seed.ExecuteNonQuery();return path;
    }

    private static string ReceiptMigrationRows(string path,string sql,bool omitLegacy=false)
    {
        using var db=Open(path);using var command=db.CreateCommand();command.CommandText=sql;using var rows=command.ExecuteReader();
        var values=new List<object?>();
        while(rows.Read())for(int i=0;i<rows.FieldCount;i++)
        {
            if(omitLegacy&&rows.GetName(i)=="receipts_json")continue;
            values.Add(rows.IsDBNull(i)?null:rows.GetValue(i) is byte[] bytes?Convert.ToHexString(bytes):rows.GetValue(i));
        }
        return JsonSerializer.Serialize(values);
    }

    private static async Task ReceiptMigration()
    {
        string path=await LegacyReceiptDatabase("preserve");
        string characters=ReceiptMigrationRows(path,"SELECT * FROM local_entry_characters ORDER BY id",true);
        // v35 and v38 append hotkeys and mileage to the v31 account. Check
        // their exact defaults as well as every pre-existing column.
        string accounts=ReceiptMigrationRows(path,"SELECT *, X'' AS hotkeys, 0 AS mileage, 0 AS event_cera FROM local_entry_accounts");
        string sequences=ReceiptMigrationRows(path,"SELECT * FROM sqlite_sequence ORDER BY name");
        string history=ReceiptMigrationRows(path,"SELECT id,json(receipts_json) FROM local_entry_characters ORDER BY id");
        string legacyRows=ReceiptMigrationRows(path,"SELECT receipts_json FROM local_entry_characters ORDER BY id");
        var store=new SqliteStateStore(path);await store.InitializeLocalEntryAsync(default);
        Check.Equal(characters,ReceiptMigrationRows(path,"SELECT * FROM local_entry_characters ORDER BY id",true));
        Check.Equal(accounts,ReceiptMigrationRows(path,"SELECT * FROM local_entry_accounts"));
        Check.Equal(sequences,ReceiptMigrationRows(path,"SELECT * FROM sqlite_sequence ORDER BY name"));
        Check.Equal(history,ReceiptMigrationRows(path,"SELECT character_id,receipts_json FROM local_character_receipts ORDER BY character_id"));
        Check.Equal(legacyRows,ReceiptMigrationRows(path,"SELECT receipts_json FROM local_entry_characters ORDER BY id"));
        Check.Equal($"[{SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry)[^1].Version}]",ReceiptMigrationRows(path,"SELECT version FROM next_schema_modules WHERE module='local-entry'"));
        Check.Equal("[\"ok\"]",ReceiptMigrationRows(path,"PRAGMA integrity_check"));
        Check.Equal("[\"wal\"]",ReceiptMigrationRows(path,"PRAGMA journal_mode"));
        Check.Equal("[2]",ReceiptMigrationRows(path,"PRAGMA synchronous"));
        Check.Equal("[]",ReceiptMigrationRows(path,"PRAGMA foreign_key_check"));
        var account=await store.ReadLocalEntryAsync(Guid.Parse("11223344-5566-7788-99aa-bbccddeeff00"),7,default);
        var assets=await store.ReadAssetsAsync(account,default);
        Check.Equal("原始\n输入",assets.Receipts["legacy:中文"].Input);Check.Equal(12345L,assets.Gold);Check.Equal(77L,assets.AccountCargoGold);
        var next=LocalAssetMutations.PlanChange(account,assets,[],[],new(1),new("after-upgrade","source","frozen"));
        var saved=await Write(store,account,assets,next);
        Check.True(LocalItemRules.SameAssets(saved.Assets,await new SqliteStateStore(path).ReadAssetsAsync(saved.Account,default)));
        await new SqliteStateStore(path).InitializeLocalEntryAsync(default);
        Check.True(LocalItemRules.SameAssets(saved.Assets,await store.ReadAssetsAsync(saved.Account,default)));
        using var db=Open(path);using var legacy=db.CreateCommand();legacy.CommandText="UPDATE local_entry_characters SET receipts_json='{}' WHERE id=7";
        Check.Throws<SqliteException>(()=>legacy.ExecuteNonQuery());
    }

    private static async Task ReceiptMigrationRollback()
    {
        string path=await LegacyReceiptDatabase("rollback");
        string before=ReceiptMigrationRows(path,"SELECT * FROM local_entry_characters ORDER BY id");
        string accounts=ReceiptMigrationRows(path,"SELECT * FROM local_entry_accounts");
        foreach(bool cancel in new[]{false,true})
        {
            var steps=SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).ToArray();var published=steps[^1];
            using var cancellation=new CancellationTokenSource();
            steps[^1]=published with {Apply=async(db,tx,token)=>
            {
                await published.Apply(db,tx,token);
                if(cancel){cancellation.Cancel();token.ThrowIfCancellationRequested();}
                throw new InvalidOperationException("receipt upgrade rollback");
            }};
            using(var db=Open(path))
            {
                if(cancel)await Check.ThrowsAsync<OperationCanceledException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,steps,cancellation.Token));
                else await Check.ThrowsAsync<InvalidOperationException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,steps,default));
            }
            Check.Equal(before,ReceiptMigrationRows(path,"SELECT * FROM local_entry_characters ORDER BY id"));
            Check.Equal(accounts,ReceiptMigrationRows(path,"SELECT * FROM local_entry_accounts"));
            Check.Equal("[31]",ReceiptMigrationRows(path,"SELECT version FROM next_schema_modules WHERE module='local-entry'"));
            Check.Equal("[0]",ReceiptMigrationRows(path,"SELECT count(*) FROM sqlite_schema WHERE name='local_character_receipts' OR name LIKE 'next_%receipts_%'"));
        }
        using(var db=Open(path))using(var command=db.CreateCommand())
        {command.CommandText="CREATE TRIGGER legacy_receipt_observer AFTER UPDATE OF receipts_json ON local_entry_characters BEGIN SELECT NEW.receipts_json; END";command.ExecuteNonQuery();}
        await Check.ThrowsAsync<InvalidDataException>(()=>new SqliteStateStore(path).InitializeLocalEntryAsync(default));
        Check.Equal(before,ReceiptMigrationRows(path,"SELECT * FROM local_entry_characters ORDER BY id"));
        using(var db=Open(path))using(var command=db.CreateCommand())
        {command.CommandText="DROP TRIGGER legacy_receipt_observer";command.ExecuteNonQuery();}
        await new SqliteStateStore(path).InitializeLocalEntryAsync(default);
        Check.Equal($"[{SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry)[^1].Version}]",ReceiptMigrationRows(path,"SELECT version FROM next_schema_modules WHERE module='local-entry'"));
        Check.Equal("[\"ok\"]",ReceiptMigrationRows(path,"PRAGMA integrity_check"));
        Check.Equal("[]",ReceiptMigrationRows(path,"PRAGMA foreign_key_check"));
    }
}
