using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class GameplayAssetsTests
{
    private static async Task ReceiptJsonIntegrity()
    {
        var (store,path,account)=await New("receipt-json");
        var old=new LocalRewardReceipt("legacy:\"\\中文", "input\n中文}","result\t\\",1);
        // Exercise overflow-page write/readback with an independent history
        // above13 MiB, including abandoned writes and trigger corruption.
        var history=Enumerable.Range(0,214).ToImmutableDictionary(i=>$"history:{i}",
            i=>new LocalRewardReceipt($"history:{i}",new string('H',65000),"old",1)).Add(old.Key,old);
        void Replace(string json)
        {
            using var db=Open(path);using var sql=db.CreateCommand();
            sql.CommandText="UPDATE local_character_receipts SET receipts_json=$json WHERE character_id=$id";
            sql.Parameters.AddWithValue("$json",json);sql.Parameters.AddWithValue("$id",account.Selected!.Id);
            sql.ExecuteNonQuery();
        }
        // Old JSON need not use the current writer's ordering, escapes or padding.
        Replace(" \n"+JsonSerializer.Serialize(history)+" \t\r\n");
        var before=await store.ReadAssetsAsync(account,default);
        Check.True(LocalItemRules.SameReceipt(old,before.Receipts[old.Key]));
        var next=LocalAssetMutations.PlanChange(account,before,[],[],new(7),new("new:\"中文","source","result"));
        using(var abandoned=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,next,default))
            Check.Equal(history.Count+1,abandoned.ProposedAssets.Receipts.Count);
        Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(account,default)));
        var committed=await Write(store,account,before,next);account=committed.Account;before=committed.Assets;
        // The new receipt must be atomic with the inventory mutation.
        // Both prepared disposal and a later asset SQL failure must undo it.
        var attempted=LocalAssetMutations.PlanChange(account,before,[],[new(Stack,1,new(0,0))],new(3),
            new("suffix-rollback","source","result"));
        using(var abandoned=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,attempted,default))
            Check.Equal(before.Receipts.Count+1,abandoned.ProposedAssets.Receipts.Count);
        Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(account,default)));
        using(var db=Open(path))using(var sql=db.CreateCommand())
        {sql.CommandText="CREATE TRIGGER reject_suffix_item BEFORE INSERT ON local_item_assets BEGIN SELECT RAISE(ABORT,'suffix rollback'); END";sql.ExecuteNonQuery();}
        await Throws<LocalEntryPersistenceException>(async()=>{using var write=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,attempted,default);});
        Check.True(LocalItemRules.SameAssets(before,await new SqliteStateStore(path).ReadAssetsAsync(account,default)));
        using(var db=Open(path))using(var sql=db.CreateCommand())
        {
            sql.CommandText="""
                DROP TRIGGER reject_suffix_item;
                CREATE TABLE receipt_observer(old_key TEXT,new_key TEXT);
                CREATE TRIGGER observe_receipts AFTER INSERT ON local_receipt_entries BEGIN
                    INSERT INTO receipt_observer VALUES(NULL,json_extract(NEW.receipt_json,'$.Key'));
                END;
                """;sql.ExecuteNonQuery();
        }
        next=LocalAssetMutations.PlanChange(account,before,[],[],new(1),new("observed","source","result"));
        committed=await Write(store,account,before,next);account=committed.Account;before=committed.Assets;
        using(var db=Open(path))using(var sql=db.CreateCommand())
        {
            sql.CommandText="SELECT old_key,new_key FROM receipt_observer";using(var row=sql.ExecuteReader())
            {Check.True(row.Read());Check.True(row.IsDBNull(0));Check.Equal("observed",row.GetString(1));Check.True(!row.Read());}
            sql.CommandText="DROP TRIGGER observe_receipts";sql.ExecuteNonQuery();
        }
        var reopened=new SqliteStateStore(path);
        Check.True(LocalItemRules.SameAssets(before,await reopened.ReadAssetsAsync(account,default)));
        using(var db=Open(path))using(var sql=db.CreateCommand())
        {
            sql.CommandText="SELECT json_valid(receipts_json),typeof(receipts_json) FROM local_character_receipts WHERE character_id=$id";
            sql.Parameters.AddWithValue("$id",account.Selected!.Id);using var row=sql.ExecuteReader();Check.True(row.Read());
            Check.Equal(1L,row.GetInt64(0));Check.Equal("text",row.GetString(1));
        }
        // Equal owner/revision/count is insufficient: actual bytes must match.
        var changed=before.Receipts.SetItem(old.Key,old with {Result="externally changed"});
        Replace(JsonSerializer.Serialize(changed));
        Check.Equal("externally changed",(await store.ReadAssetsAsync(account,default)).Receipts[old.Key].Result);
        next=LocalAssetMutations.PlanChange(account,before,[],[],new(3),new("later","source","result"));
        await Throws<LocalEntryLeaseException>(async()=>{using var write=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,next,default);});
        Replace(JsonSerializer.Serialize(before.Receipts));
        using(var db=Open(path))using(var sql=db.CreateCommand())
        {
            sql.CommandText="CREATE TRIGGER corrupt_receipts AFTER INSERT ON local_receipt_entries BEGIN DELETE FROM local_receipt_entries WHERE character_id=NEW.character_id; END";
            sql.ExecuteNonQuery();
        }
        // Deleting the entry before its index is inserted now trips the
        // composite foreign key first. Verify that precise error and rollback.
        bool fk=false;
        try{using var write=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,next,default);}
        catch(LocalEntryPersistenceException e) when(e.InnerException is SqliteException {SqliteExtendedErrorCode:787}){fk=true;}
        Check.True(fk);
        Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(account,default)));
        using(var db=Open(path))using(var sql=db.CreateCommand())
        {
            sql.CommandText="""
                DROP TRIGGER corrupt_receipts;
                CREATE TRIGGER corrupt_receipts AFTER INSERT ON local_receipt_index BEGIN
                    DELETE FROM local_receipt_entries WHERE character_id=NEW.character_id;
                END;
                """;
            sql.ExecuteNonQuery();
        }
        // A deletion after both inserts must still fail the version proof.
        await Throws<InvalidDataException>(async()=>{using var write=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,next,default);});
        Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(account,default)));
        using(var db=Open(path))using(var sql=db.CreateCommand())
        {sql.CommandText="DROP TRIGGER corrupt_receipts";sql.ExecuteNonQuery();}
        Check.Throws<SqliteException>(()=>Replace("null"));
        Replace(JsonSerializer.Serialize(before.Receipts));
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default))login.Commit();
        await Throws<LocalEntryLeaseException>(async()=>await store.ReadAssetsAsync(account,default));
    }

    private static async Task ReceiptJsonBudget()
    {
        var (store,path,account)=await New("receipt-budget");
        // A long-lived character can exceed 32 MiB both on disk and in decoded strings.
        var history=Enumerable.Range(0,520).ToImmutableDictionary(i=>$"large:{i}",
            i=>new LocalRewardReceipt($"large:{i}",new string('A',65000),"old",1));
        using(var db=Open(path))using(var sql=db.CreateCommand())
        {
            sql.CommandText="UPDATE local_character_receipts SET receipts_json=$json";
            sql.Parameters.AddWithValue("$json",JsonSerializer.Serialize(history));sql.ExecuteNonQuery();
        }
        var before=await store.ReadAssetsAsync(account,default);
        var timer=System.Diagnostics.Stopwatch.StartNew();
        long allocated=GC.GetTotalAllocatedBytes(true);
        var repeat=await store.ReadAssetsAsync(account,default);
        var readMs=timer.ElapsedMilliseconds;
        var readBytes=GC.GetTotalAllocatedBytes(true)-allocated;
        timer.Restart();
        allocated=GC.GetTotalAllocatedBytes(true);
        var next=LocalAssetMutations.PlanChange(account,before,[],[],new(1),new("above-32m","source","frozen"));
        var result=await Write(store,account,before,next);
        var appendMs=timer.ElapsedMilliseconds;
        var appendBytes=GC.GetTotalAllocatedBytes(true)-allocated;
        Console.WriteLine($"Receipt history warm read {readMs} ms / {readBytes} B, append {appendMs} ms / {appendBytes} B");
        Check.True(ReferenceEquals(before.Receipts,repeat.Receipts),"Reparsed an unchanged large history");
        Check.True(ReferenceEquals(result.Assets.Receipts,(await store.ReadAssetsAsync(result.Account,default)).Receipts),
            "Lost the large history memo after append");
        long StoredBytes()
        {
            using var db=Open(path);using var sql=db.CreateCommand();
            sql.CommandText="SELECT sum(length(CAST(receipt_json AS BLOB))) FROM local_receipt_entries";
            return (long)sql.ExecuteScalar()!;
        }
        long bytes=StoredBytes();
        Check.True(bytes>32*1024*1024);
        using(var db=Open(path))using(var sql=db.CreateCommand())
        {
            sql.CommandText="""
                CREATE TRIGGER no_history_updates BEFORE UPDATE ON local_receipt_entries BEGIN SELECT RAISE(ABORT,'old row changed'); END;
                CREATE TRIGGER no_history_deletes BEFORE DELETE ON local_receipt_entries BEGIN SELECT RAISE(ABORT,'old row deleted'); END;
                """;
            sql.ExecuteNonQuery();
        }
        timer.Restart();
        allocated=GC.GetTotalAllocatedBytes(true);
        next=LocalAssetMutations.PlanChange(result.Account,result.Assets,[],[],new(1),new("second-append","source","frozen"));
        result=await Write(store,result.Account,result.Assets,next);
        Console.WriteLine($"Receipt history one-row append {timer.ElapsedMilliseconds} ms / {GC.GetTotalAllocatedBytes(true)-allocated} B");
        long updated=StoredBytes();Check.True(updated-bytes is >0 and <1024);
        var restored=await new SqliteStateStore(path).ReadAssetsAsync(result.Account,default);
        Check.Equal(522,restored.Receipts.Count);Check.True(LocalItemRules.SameAssets(result.Assets,restored));
        foreach(var pair in history)Check.True(LocalItemRules.SameReceipt(pair.Value,restored.Receipts[pair.Key]));
        // A live snapshot must never hide an equal-length edit to an older record.
        using(var db=Open(path))using(var sql=db.CreateCommand())
        {
            sql.CommandText="DROP TRIGGER no_history_updates;DROP TRIGGER no_history_deletes;UPDATE local_receipt_entries SET receipt_json=replace(receipt_json,'frozen','edited') WHERE receipt_key='above-32m'";
            sql.ExecuteNonQuery();
        }
        Check.Equal(updated,StoredBytes());
        Check.Equal("edited",(await store.ReadAssetsAsync(result.Account,default)).Receipts["above-32m"].Result);
        GC.KeepAlive(result.Assets);
    }

    private static async Task ReceiptJsonAppendBoundaries()
    {
        var (store,path,account)=await New("receipt-append-boundaries");
        var legacy=new LocalRewardReceipt("legacy:中文",new string('界',25000),new string('B',32000),1);
        var history=ImmutableDictionary<string,LocalRewardReceipt>.Empty.Add(legacy.Key,legacy);
        using(var db=Open(path))using(var sql=db.CreateCommand())
        {
            sql.CommandText="UPDATE local_character_receipts SET receipts_json=$json";
            string json=JsonSerializer.Serialize(history,new JsonSerializerOptions
                {Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping});
            sql.Parameters.AddWithValue("$json",json+new string('\t',131072-System.Text.Encoding.UTF8.GetByteCount(json)));sql.ExecuteNonQuery();
        }
        var before=await store.ReadAssetsAsync(account,default);
        var replacement=before with {Receipts=before.Receipts.Remove(legacy.Key).Add("other",new("other","source","result"))};
        await Throws<InvalidDataException>(async()=>{using var write=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,replacement,default);});
        var overwrite=before with {Receipts=before.Receipts.SetItem(legacy.Key,legacy with {Result="modified"})};
        await Throws<InvalidDataException>(async()=>{using var write=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,overwrite,default);});
        // New rows must never change the original Unicode payload.
        for(int i=0;i<140;i++)
        {
            var next=LocalAssetMutations.PlanChange(account,before,[],[],new(1),
                new($"append:{i}",new string('A',600),$"tail-marker-{i}"));
            var result=await Write(store,account,before,next);account=result.Account;before=result.Assets;
            if(i==0)
            {
                using var db=Open(path);using var sql=db.CreateCommand();
                sql.CommandText="SELECT receipts_json FROM local_character_receipts";
                string stored=(string)sql.ExecuteScalar()!;
                Check.True(stored.StartsWith('{')&&stored.EndsWith('}'));
                Check.True(System.Text.Encoding.UTF8.GetByteCount(stored)<131072);
                Check.True(stored.Contains(legacy.Input,StringComparison.Ordinal));
                Check.True(ReferenceEquals(before.Receipts,(await store.ReadAssetsAsync(account,default)).Receipts));
            }
        }
        var restored=await new SqliteStateStore(path).ReadAssetsAsync(account,default);
        Check.Equal(141,restored.Receipts.Count);Check.Equal(140L,restored.Gold);
        Check.True(LocalItemRules.SameAssets(before,restored));Check.True(LocalItemRules.SameReceipt(legacy,restored.Receipts[legacy.Key]));
        using(var db=Open(path))using(var sql=db.CreateCommand())
        {
            sql.CommandText="SELECT receipts_json FROM local_character_receipts";string json=(string)sql.ExecuteScalar()!;
            Check.True(json.Contains(legacy.Input,StringComparison.Ordinal),"Compaction re-encoded the verified UTF-8 prefix");
            string changed=json.Replace("tail-marker-139","TAIL-marker-139",StringComparison.Ordinal);
            Check.True(changed!=json);Check.Equal(System.Text.Encoding.UTF8.GetByteCount(json),System.Text.Encoding.UTF8.GetByteCount(changed));
            sql.CommandText="UPDATE local_character_receipts SET receipts_json=$json";sql.Parameters.AddWithValue("$json",changed);sql.ExecuteNonQuery();
        }
        Check.Equal("TAIL-marker-139",(await store.ReadAssetsAsync(account,default)).Receipts["append:139"].Result);
        var rejected=LocalAssetMutations.PlanChange(account,before,[],[],new(1),new("stale-append","source","result"));
        await Throws<LocalEntryLeaseException>(async()=>{using var write=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,rejected,default);});
        // An auxiliary expression index must continue receiving normal SQL
        // updates; SQLite does not allow writable blobs on indexed columns.
        using(var db=Open(path))using(var sql=db.CreateCommand())
        {sql.CommandText="CREATE INDEX receipt_size ON local_receipt_entries(length(receipt_json))";sql.ExecuteNonQuery();}
        before=await store.ReadAssetsAsync(account,default);
        var indexed=LocalAssetMutations.PlanChange(account,before,[],[],new(1),new("indexed-append","source","result"));
        indexed=indexed with {Receipts=indexed.Receipts.Add("second",new("second","source","result"))};
        var final=await Write(store,account,before,indexed);
        Check.Equal(143,final.Assets.Receipts.Count);
        Check.Equal(final.Assets.Revision,final.Assets.Receipts["second"].Revision);
        Check.True(LocalItemRules.SameAssets(final.Assets,await new SqliteStateStore(path).ReadAssetsAsync(final.Account,default)));
    }
}
