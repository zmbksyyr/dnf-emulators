using System.Collections.Immutable;
using System.Diagnostics;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class DungeonDropIntegrationTests
{
    private static Task DeathBurst()=>DeathBurst(1600,1100,700);
    private static Task DeathBurstLargeHistory()=>DeathBurst(2458,1500,700);
    private static async Task DeathBurst(int historyCount,int inputLength,int resultLength)
    {
        const int count=40;
        await using var f=await Fixture.Create(count);using var socket=await f.Open();
        await LocalEntryTests.List(socket);ushort id=await LocalEntryTests.Create(socket,"BURST",2);
        var history=Enumerable.Range(0,historyCount).ToImmutableDictionary(i=>$"synthetic-history:{i}",
            i=>new LocalRewardReceipt($"synthetic-history:{i}",new string('I',inputLength),new string('R',resultLength),1));
        string historyJson=JsonSerializer.Serialize(history);
        using(var db=Database(f.Database))
        using(var sql=db.CreateCommand())
        {
            sql.CommandText="UPDATE local_entry_characters SET receipts_json=$history WHERE id=$id";
            sql.Parameters.AddWithValue("$history",historyJson);sql.Parameters.AddWithValue("$id",id);
            Check.Equal(1,sql.ExecuteNonQuery());
        }
        await SelectTown(f,socket,id,3);await Enter(f,socket,id,6);
        long allocated=GC.GetTotalAllocatedBytes(true);var elapsed=Stopwatch.StartNew();
        // Open-loop burst: send all deaths before awaiting any reply, retaining queue delay.
        for(int i=0;i<count;i++)await LocalEntryTests.Send(socket,39,Death((ushort)(402+i),id),(ushort)(100+i));
        var latencies=new List<double>();
        for(int i=0;i<count;i++)
        {
            var death=await LocalEntryTests.ReadExpected(socket,0,38,(ushort)(100+i));
            Check.Equal((ushort)(402+i),System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(death.Body));
            await LocalEntryTests.ReadExpected(socket,0,37,(ushort)(100+i));latencies.Add(elapsed.Elapsed.TotalMilliseconds);
        }
        double total=elapsed.Elapsed.TotalMilliseconds;allocated=GC.GetTotalAllocatedBytes(true)-allocated;
        await Barrier(socket,200);
        Console.WriteLine($"DEATH_BURST count={count} history={historyCount} historyBytes={System.Text.Encoding.UTF8.GetByteCount(historyJson)} totalMs={total:F1} p50Ms={latencies[19]:F1} p95Ms={latencies[37]:F1} maxMs={latencies[^1]:F1} allocatedBytes={allocated} logging=JSONL synthetic=True");
        Check.Equal(count,f.Run.DeadActors.Count);Check.Equal(historyCount+count,f.Assets.Receipts.Count);
        Check.Equal(400UL,(ulong)f.Character.Gameplay.Progression.Experience);Check.Equal(count,f.Drops.Calls);
        var reopened=new SqliteStateStore(f.Database);
        var durable=await reopened.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,f.Token);
        var assets=await reopened.ReadAssetsAsync(durable,f.Token);
        Check.Equal(historyCount+count,assets.Receipts.Count);
        foreach(var pair in history)Check.True(LocalItemRules.SameReceipt(pair.Value,assets.Receipts[pair.Key]));
        Check.True(LocalItemRules.SameAssets(f.Assets,assets));
    }
}
