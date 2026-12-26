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
    private static Task DeathBurstRichProfile()=>DeathBurst(3349,1200,650,true);
    private static Task DeathBurstPlayers()=>DeathBurst(3349,1200,650,nativePlayers:true);
    private static async Task DeathBurst(int historyCount,int inputLength,int resultLength,bool richProfile=false,bool nativePlayers=false)
    {
        const int count=40;
        await using var f=await Fixture.Create(count,nativePlayers:nativePlayers);using var socket=await f.Open();
        await LocalEntryTests.List(socket);ushort id=await LocalEntryTests.Create(socket,"BURST",2);
        var history=Enumerable.Range(0,historyCount).ToImmutableDictionary(i=>$"synthetic-history:{i}",
            i=>new LocalRewardReceipt($"synthetic-history:{i}",new string('I',inputLength),new string('R',resultLength),1));
        string historyJson=JsonSerializer.Serialize(history);
        using(var db=Database(f.Database))
        using(var sql=db.CreateCommand())
        {
            sql.CommandText="UPDATE local_character_receipts SET receipts_json=$history WHERE character_id=$id";
            if(nativePlayers)sql.CommandText=NativeStorageSql.Rewrite(sql.CommandText);
            sql.Parameters.AddWithValue("$history",historyJson);sql.Parameters.AddWithValue("$id",id);
            Check.Equal(1,sql.ExecuteNonQuery());
        }
        if(richProfile)SeedBurstProfile(f.Database,id);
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
        Console.WriteLine($"DEATH_BURST count={count} history={historyCount} historyBytes={System.Text.Encoding.UTF8.GetByteCount(historyJson)} totalMs={total:F1} p50Ms={latencies[19]:F1} p95Ms={latencies[37]:F1} maxMs={latencies[^1]:F1} allocatedBytes={allocated} logging=JSONL synthetic=True nativePlayers={nativePlayers}");
        Check.Equal(count,f.Run.DeadActors.Count);Check.Equal(historyCount+count,f.Assets.Receipts.Count);
        Check.Equal(400UL,(ulong)f.Character.Gameplay.Progression.Experience);Check.Equal(count,f.Drops.Calls);
        var reopened=nativePlayers?SqliteStateStore.OpenPlayers(f.Database,Path.GetDirectoryName(f.Database)!):new SqliteStateStore(f.Database);
        if(nativePlayers)
        {
            Check.Equal(400L,Scalar(f.Database,"SELECT experience FROM native_progress"));
            Check.Equal(120L,Scalar(f.Database,"SELECT experience FROM native_adventure_account"));
            Check.Equal(0L,Scalar(f.Database,"SELECT count(*) FROM s9a1_pending"));
            await reopened.InitializeLocalEntryAsync(f.Token);
        }
        var durable=await reopened.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,f.Token);
        Check.Equal(400UL,durable.Selected!.Gameplay.Progression.Experience);
        var assets=await reopened.ReadAssetsAsync(durable,f.Token);
        Check.Equal(historyCount+count,assets.Receipts.Count);
        foreach(var pair in history)Check.True(LocalItemRules.SameReceipt(pair.Value,assets.Receipts[pair.Key]));
        Check.True(LocalItemRules.SameAssets(f.Assets,assets));
        if(richProfile)
        {Check.Equal(70,assets.Items.Length);Check.Equal(2905,durable.Selected!.Gameplay.Quests.Cleared.Count);}
    }
    private static void SeedBurstProfile(string path,ushort id)
    {
        using var db=Database(path);using var query=db.CreateCommand();
        query.CommandText="SELECT gameplay_json FROM local_entry_characters WHERE id=$id";query.Parameters.AddWithValue("$id",id);
        var profile=JsonSerializer.Deserialize<LocalGameplayProfile>((string)query.ExecuteScalar()!)!;
        profile=profile with {Quests=profile.Quests with {Cleared=Enumerable.Range(10000,2905).ToImmutableDictionary(i=>(ushort)i,_=>(byte)1)}};
        query.CommandText="UPDATE local_entry_characters SET gameplay_json=$profile,personal_capacity_100=152 WHERE id=$id";
        query.Parameters.AddWithValue("$profile",JsonSerializer.Serialize(profile));Check.Equal(1,query.ExecuteNonQuery());
        for(int i=0;i<70;i++)
        {
            var template=new LocalItemTemplate((uint)(1000+i),LocalItemKind.Stackable,57,104,ushort.MaxValue,9999,0,1,1,new string('A',64));
            byte[] raw=new byte[119];System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(raw,template.TemplateId);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(4),1);
            using var insert=db.CreateCommand();
            insert.CommandText="INSERT INTO local_item_assets(account,character_id,instance_id,template_json,count,location,slot,attributes_json,raw119,detail) VALUES('local',$id,$uid,$template,1,2,$slot,$attributes,$raw,$detail)";
            insert.Parameters.AddWithValue("$id",id);insert.Parameters.AddWithValue("$uid",Guid.NewGuid().ToString("N"));
            insert.Parameters.AddWithValue("$template",JsonSerializer.Serialize(template));insert.Parameters.AddWithValue("$slot",i);
            insert.Parameters.AddWithValue("$attributes",JsonSerializer.Serialize(new LocalItemAttributes(0,0)));
            insert.Parameters.AddWithValue("$raw",raw);insert.Parameters.AddWithValue("$detail",Array.Empty<byte>());
            Check.Equal(1,insert.ExecuteNonQuery());
        }
    }

}
