using System.Collections.Immutable;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class GameplayAssetsTests
{
    private static LocalRewardReceipt LongRun(Random random,int index)
    {
        var text=new StringBuilder("{\"Rows\":[");
        for(int i=0;i<150;i++)text.Append(i==0?"":",").Append("{\"Template\":").Append(random.Next(4)==0?random.Next(1<<30):490000000+i)
            .Append(",\"Location\":0,\"Slot\":").Append(i).Append(",\"Name\":\"中文\"}");
        return new($"dungeon-death:{index}",text.Append("]}").ToString(),index%7==0?"{\"RoomCleared\":true,\"Marker\":1}":"{\"RoomCleared\":false}",1);
    }
    private static async Task LongHistory()
    {
        var (store,path,account)=await New("long-history");
        var random=new Random(7);
        var history=Enumerable.Range(0,4400).Select(i=>LongRun(random,i)).ToImmutableDictionary(row=>row.Key);
        using(var db=Open(path))using(var sql=db.CreateCommand())
        {
            sql.CommandText="UPDATE local_character_receipts SET receipts_json=$json";
            sql.Parameters.AddWithValue("$json",JsonSerializer.Serialize(history));sql.ExecuteNonQuery();
        }
        var before=await store.ReadAssetsAsync(account,default);
        // The first write turns the plain history into its stored form.
        var next=LocalAssetMutations.PlanChange(account,before,[],[],new(1),LongRun(random,5000) with {Revision=0});
        var saved=await Write(store,account,before,next);
        store=new SqliteStateStore(path);account=saved.Account;before=await store.ReadAssetsAsync(account,default);
        var times=new List<double>();long bytes=GC.GetTotalAllocatedBytes(true);
        for(int i=0;i<40;i++)
        {
            next=LocalAssetMutations.PlanChange(account,before,[],[],new(1),LongRun(random,6000+i) with {Revision=0});
            long start=Stopwatch.GetTimestamp();
            saved=await Write(store,account,before,next);times.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            account=saved.Account;before=saved.Assets;
        }
        bytes=(GC.GetTotalAllocatedBytes(true)-bytes)/40;times.Sort();
        long live=GC.GetTotalMemory(true);
        using(var db=Open(path))using(var sql=db.CreateCommand())
        {
            sql.CommandText="SELECT length(CAST(receipts_json AS BLOB)) FROM local_character_receipts";
            Console.WriteLine($"LONGHISTORY stored={(long)sql.ExecuteScalar()!/1024}KB p50={times[20]:0.0}ms p95={times[38]:0.0}ms max={times[39]:0.0}ms alloc/save={bytes/1024}KB live={live/1048576}MB");
        }
        GC.KeepAlive(before);
        Check.Equal(4441,before.Receipts.Count);
        foreach(var pair in history)Check.True(LocalItemRules.SameReceipt(pair.Value,before.Receipts[pair.Key]));
        Check.True(LocalItemRules.SameAssets(before,await new SqliteStateStore(path).ReadAssetsAsync(account,default)));
        // A history whose expanded text is far beyond the memo budget must still be reused, not parsed again.
        string key="dungeon-death:7";
        var row=before.Receipts[key];
        Check.True(ReferenceEquals(row,(await store.ReadAssetsAsync(account,default)).Receipts[key]));
        Check.True(row.Packed is not null&&row.RetainedBytes<history[key].RetainedBytes/2);
        Check.True(row.ResultContains("\"Marker\"")&&row.ResultContains("\"Marker\"")&&!row.ResultContains("\"Absent\""));
        Check.True(!before.Receipts["dungeon-death:8"].ResultContains("\"Marker\""));
        // Copies keep the text but never the compressed record of a different receipt.
        var copy=row with {Key="dungeon-death:copy"};
        Check.True(copy.Packed is null&&copy.Input==history[key].Input&&copy.Result==history[key].Result);
        var edited=row with {Result="edited"};
        Check.True(edited.Input==history[key].Input&&edited.Result=="edited"&&row.Result==history[key].Result);
        Check.True(row==history[key] with {Grants=row.Grants}&&row!=edited&&row!=copy);
        Check.Equal(JsonSerializer.Serialize(history[key]),JsonSerializer.Serialize(row));
        Check.Equal("{\"Key\":\"k\",\"Input\":\"i\",\"Result\":\"r\",\"Revision\":3,\"Grants\":[]}",
            JsonSerializer.Serialize(new LocalRewardReceipt("k","i","r",3)));
    }
}
