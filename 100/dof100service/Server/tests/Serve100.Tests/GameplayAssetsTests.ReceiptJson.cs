using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class GameplayAssetsTests
{
    private static async Task ReceiptJsonIntegrity()
    {
        var (store,path,account)=await New("receipt-json");
        var old=new LocalRewardReceipt("legacy:\"\\中文", "input\n中文}","result\t\\",1);
        var history=ImmutableDictionary<string,LocalRewardReceipt>.Empty.Add(old.Key,old);
        void Replace(string json)
        {
            using var db=Open(path);using var sql=db.CreateCommand();
            sql.CommandText="UPDATE local_entry_characters SET receipts_json=$json WHERE id=$id";
            sql.Parameters.AddWithValue("$json",json);sql.Parameters.AddWithValue("$id",account.Selected!.Id);
            Check.Equal(1,sql.ExecuteNonQuery());
        }
        // Old JSON need not use the current writer's ordering, escapes or padding.
        Replace(" \n"+JsonSerializer.Serialize(history)+" \t\r\n");
        var before=await store.ReadAssetsAsync(account,default);
        Check.True(LocalItemRules.SameReceipt(old,before.Receipts[old.Key]));
        var next=LocalAssetMutations.PlanChange(account,before,[],[],new(7),new("new:\"中文","source","result"));
        using(var abandoned=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,next,default))
            Check.Equal(2,abandoned.ProposedAssets.Receipts.Count);
        Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(account,default)));
        var committed=await Write(store,account,before,next);account=committed.Account;before=committed.Assets;
        var reopened=new SqliteStateStore(path);
        Check.True(LocalItemRules.SameAssets(before,await reopened.ReadAssetsAsync(account,default)));
        using(var db=Open(path))using(var sql=db.CreateCommand())
        {
            sql.CommandText="SELECT json_valid(receipts_json),typeof(receipts_json) FROM local_entry_characters WHERE id=$id";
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
            sql.CommandText="CREATE TRIGGER corrupt_receipts AFTER UPDATE OF receipts_json ON local_entry_characters BEGIN UPDATE local_entry_characters SET receipts_json='{}' WHERE id=NEW.id; END";
            sql.ExecuteNonQuery();
        }
        // Serialization memoizes the proposed bytes, but readback must still
        // detect an AFTER trigger replacing them and roll back the whole write.
        await Throws<InvalidDataException>(async()=>{using var write=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,next,default);});
        Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(account,default)));
        using(var db=Open(path))using(var sql=db.CreateCommand())
        {sql.CommandText="DROP TRIGGER corrupt_receipts";sql.ExecuteNonQuery();}
        Replace("null");await Throws<InvalidDataException>(async()=>await store.ReadAssetsAsync(account,default));
        Replace(JsonSerializer.Serialize(before.Receipts));
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default))login.Commit();
        await Throws<LocalEntryLeaseException>(async()=>await store.ReadAssetsAsync(account,default));
    }

    private static async Task ReceiptJsonBudget()
    {
        var (store,path,account)=await New("receipt-budget");
        // Each receipt remains within the business payload limit; only the
        // aggregate exceeds the memo budget and must use the lossless fallback.
        var history=Enumerable.Range(0,130).ToImmutableDictionary(i=>$"large:{i}",
            i=>new LocalRewardReceipt($"large:{i}",new string('A',65000),"old",1));
        using(var db=Open(path))using(var sql=db.CreateCommand())
        {
            sql.CommandText="UPDATE local_entry_characters SET receipts_json=$json";
            sql.Parameters.AddWithValue("$json",JsonSerializer.Serialize(history));sql.ExecuteNonQuery();
        }
        var before=await store.ReadAssetsAsync(account,default);
        var next=LocalAssetMutations.PlanChange(account,before,[],[],new(1),new("beyond-budget","source","frozen"));
        var result=await Write(store,account,before,next);
        var restored=await new SqliteStateStore(path).ReadAssetsAsync(result.Account,default);
        Check.Equal(131,restored.Receipts.Count);Check.True(LocalItemRules.SameAssets(result.Assets,restored));
        foreach(var pair in history)Check.True(LocalItemRules.SameReceipt(pair.Value,restored.Receipts[pair.Key]));
    }

    private static async Task ReceiptJsonAppendBoundaries()
    {
        var (store,path,account)=await New("receipt-append-boundaries");
        var legacy=new LocalRewardReceipt("legacy:中文",new string('界',25000),new string('B',32000),1);
        var history=ImmutableDictionary<string,LocalRewardReceipt>.Empty.Add(legacy.Key,legacy);
        using(var db=Open(path))using(var sql=db.CreateCommand())
        {
            sql.CommandText="UPDATE local_entry_characters SET receipts_json=$json";
            sql.Parameters.AddWithValue("$json",JsonSerializer.Serialize(history,new JsonSerializerOptions
                {Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping}));sql.ExecuteNonQuery();
        }
        var before=await store.ReadAssetsAsync(account,default);
        // Cross a 64 KiB block and the bounded memo's segment compaction. The
        // legacy prefix contains raw multibyte UTF-8, so SQL must slice bytes.
        for(int i=0;i<140;i++)
        {
            var next=LocalAssetMutations.PlanChange(account,before,[],[],new(1),
                new($"append:{i}",new string('A',600),$"tail-marker-{i}"));
            var result=await Write(store,account,before,next);account=result.Account;before=result.Assets;
        }
        var restored=await new SqliteStateStore(path).ReadAssetsAsync(account,default);
        Check.Equal(141,restored.Receipts.Count);Check.Equal(140L,restored.Gold);
        Check.True(LocalItemRules.SameAssets(before,restored));Check.True(LocalItemRules.SameReceipt(legacy,restored.Receipts[legacy.Key]));
        using(var db=Open(path))using(var sql=db.CreateCommand())
        {
            sql.CommandText="SELECT receipts_json FROM local_entry_characters";string json=(string)sql.ExecuteScalar()!;
            string changed=json.Replace("tail-marker-139","TAIL-marker-139",StringComparison.Ordinal);
            Check.True(changed!=json);Check.Equal(System.Text.Encoding.UTF8.GetByteCount(json),System.Text.Encoding.UTF8.GetByteCount(changed));
            sql.CommandText="UPDATE local_entry_characters SET receipts_json=$json";sql.Parameters.AddWithValue("$json",changed);sql.ExecuteNonQuery();
        }
        Check.Equal("TAIL-marker-139",(await store.ReadAssetsAsync(account,default)).Receipts["append:139"].Result);
        var rejected=LocalAssetMutations.PlanChange(account,before,[],[],new(1),new("stale-append","source","result"));
        await Throws<LocalEntryLeaseException>(async()=>{using var write=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,rejected,default);});
    }
}
