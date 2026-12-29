using System.Collections.Immutable;
using System.Diagnostics;
using System.Net.Sockets;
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
    private static Task PickupBurstPlayers()=>DeathBurst(27000,150,300,nativePlayers:true,pickup:true);
    private sealed class RoomDrops : ILocalDungeonDropCatalog
    {
        public string Hash=>new('D',64);
        public int Calls {get;private set;}
        public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,ushort actor,LocalDungeonMonster monster)
        {Calls++;return actor==402?[ItemReward]:[GoldReward];}
    }
    private static async Task DeathBurst(int historyCount,int inputLength,int resultLength,bool richProfile=false,bool nativePlayers=false,bool pickup=false,bool teammate=false,bool mixed=false)
    {
        const int count=40;
        var drops=pickup?new RoomDrops():null;
        await using var f=await Fixture.Create(count,nativePlayers:nativePlayers,dropCatalog:drops);using var socket=await f.Open();
        await LocalEntryTests.List(socket);ushort id=await LocalEntryTests.Create(socket,"BURST",2);
        var history=Enumerable.Range(0,historyCount).ToImmutableDictionary(i=>$"synthetic-history:{i}",
            i=>new LocalRewardReceipt($"synthetic-history:{i}",new string(pickup?'图':'I',inputLength),new string('R',resultLength),1));
        string historyJson=JsonSerializer.Serialize(history);
        using(var db=Database(f.Database))
        using(var sql=db.CreateCommand())
        {
            sql.CommandText="UPDATE local_character_receipts SET receipts_json=$history WHERE character_id=$id; SELECT count(*) FROM local_receipt_entries WHERE character_id=$id";
            if(nativePlayers)sql.CommandText=NativeStorageSql.Rewrite(sql.CommandText);
            sql.Parameters.AddWithValue("$history",historyJson);sql.Parameters.AddWithValue("$id",id);
            Check.Equal((long)historyCount,(long)sql.ExecuteScalar()!);
        }
        int bagCount=richProfile&&nativePlayers?96:0;
        if(richProfile)SeedBurstProfile(f.Database,id,nativePlayers,bagCount);
        await SelectTown(f,socket,id,3);await Enter(f,socket,id,6);
        var original=f.Assets.Items;
        if(richProfile)Check.Equal(70+bagCount,original.Length);
        byte[]? carried=bagCount==0?null:Enumerable.Range(0,bagCount)
            .SelectMany(i=>Core(BurstSlot(i),(uint)(1070+i),1,0)).ToArray();
        ushort killer=id;
        if(teammate)
        {
            killer=checked((ushort)(id+1));
            await f.Owner.SubmitAsync(new LocalDungeonPartyRosterCommand(f.Run.RunId,2,[id,killer]),f.Token);
            Check.True(f.Run.PartyActors.SetEquals([id,killer]));
        }
        int collected=0;
        if(mixed)
            collected=await MixedPickupWaves(socket,id,carried!,count);
        else
        {
            long allocated=GC.GetTotalAllocatedBytes(true);var elapsed=Stopwatch.StartNew();
            // Open-loop burst: send all deaths before awaiting any reply, retaining queue delay.
            for(int i=0;i<count;i++)await LocalEntryTests.Send(socket,39,Death((ushort)(402+i),killer),(ushort)(100+i));
            var latencies=new List<double>();
            for(int i=0;i<count;i++)
            {
                var death=await LocalEntryTests.ReadExpected(socket,0,38,(ushort)(100+i));
                Check.Equal((ushort)(402+i),System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(death.Body));
                await LocalEntryTests.ReadExpected(socket,0,37,(ushort)(100+i));latencies.Add(elapsed.Elapsed.TotalMilliseconds);
            }
            double total=elapsed.Elapsed.TotalMilliseconds;allocated=GC.GetTotalAllocatedBytes(true)-allocated;
            await Barrier(socket,200);
            Console.WriteLine($"DEATH_BURST count={count} history={historyCount} historyBytes={System.Text.Encoding.UTF8.GetByteCount(historyJson)} totalMs={total:F1} p50Ms={latencies[19]:F1} p95Ms={latencies[37]:F1} maxMs={latencies[^1]:F1} allocatedBytes={allocated} logging=JSONL synthetic=True nativePlayers={nativePlayers} teammate={teammate}");
        }
        if(teammate)
        {
            var revision=f.Character.Revision;
            await LocalEntryTests.Send(socket,39,Death(402,killer),150);
            await LocalEntryTests.ReadExpected(socket,0,38,150);await Barrier(socket,151);
            Check.Equal(revision,f.Character.Revision);
            await MeasureTransitionReads(f);
        }
        Check.Equal(count,f.Run.DeadActors.Count);Check.Equal(historyCount+count+collected,f.Assets.Receipts.Count);
        Check.Equal(400UL,(ulong)f.Character.Gameplay.Progression.Experience);Check.Equal(count,drops?.Calls??f.Drops.Calls);
        if(pickup)
        {
            Check.Equal(count-collected,f.Run.GroundDrops.Count);
            var requests=Enumerable.Range(0,count).Select(BurstPickup).ToArray();
            var latencies=new List<double>(count);
            long allocated=GC.GetTotalAllocatedBytes(true);var elapsed=Stopwatch.StartNew();
            for(int i=collected;i<count;i++)await LocalEntryTests.Send(socket,43,requests[i],(ushort)(201+i));
            for(int i=collected;i<count;i++)
            {
                await ReadPickup(socket,requests[i],(ushort)(201+i),id,i!=0,(uint)(i*17),carried:carried);
                latencies.Add(elapsed.Elapsed.TotalMilliseconds);
            }
            elapsed.Stop();allocated=GC.GetTotalAllocatedBytes(true)-allocated;
            if(!mixed)Console.WriteLine($"PICKUP_BURST count={count} totalMs={elapsed.Elapsed.TotalMilliseconds:F1} firstMs={latencies[0]:F1} p50Ms={latencies[19]:F1} p95Ms={latencies[37]:F1} allocatedBytes={allocated} nativePlayers=True synthetic=True");
            await Barrier(socket,241);Check.True(f.Run.GroundDrops.IsEmpty);
            var revision=f.Character.Revision;
            await Pickup(socket,requests[^1],242,id,true,39*17,replay:true,carried:carried);
            await Barrier(socket,243);
            Check.Equal(revision,f.Character.Revision);Check.Equal(39*17L,f.Assets.Gold);
            Check.Equal(original.Length+1,f.Assets.Items.Length);
            var equipment=f.Assets.Items.Single(row=>row.Template.TemplateId==120);
            Check.True(equipment.InstanceId!=Guid.Empty&&!original.Any(row=>row.InstanceId==equipment.InstanceId));
        }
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
        Check.Equal(historyCount+count+(pickup?count:0),assets.Receipts.Count);
        foreach(var pair in history)Check.True(LocalItemRules.SameReceipt(pair.Value,assets.Receipts[pair.Key]));
        Check.True(LocalItemRules.SameAssets(f.Assets,assets));
        if(richProfile)
        {
            Check.Equal(70+bagCount+(pickup?1:0),assets.Items.Length);
            Check.Equal(2905,durable.Selected!.Gameplay.Quests.Cleared.Count);
            var byId=assets.Items.ToDictionary(row=>row.InstanceId);
            foreach(var item in original)Check.True(LocalItemRules.Same(item,byId[item.InstanceId]));
            if(nativePlayers)
            {
                Check.Equal(70L,Scalar(f.Database,"SELECT count(*) FROM native_item WHERE list=2"));
                Check.Equal(bagCount+1L,Scalar(f.Database,"SELECT count(*) FROM native_item WHERE list=0"));
                Check.Equal(2905L,Scalar(f.Database,"SELECT json_array_length(state_json,'$.Completed') FROM native_quests"));
            }
        }
    }
    private static byte[] BurstPickup(int i)
    {
        byte[] body=(byte[])ItemPickup.Clone();
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2),(ushort)(402+i));
        return body;
    }
    private static async Task<int> MixedPickupWaves(Socket socket,ushort id,byte[] carried,int count)
    {
        // Observe the equipment drop before asking for it. Each wave picks a known
        // drop, without waiting for a single reply from that wave's new kills.
        var first=await Kill(socket,Death(402,id),100,10);
        AssertGroundNotice(first,402,id,0x01920001,1,ItemReward);
        const int size=8;
        for(int wave=0;wave<count/size;wave++)
        {
            int start=Math.Max(1,wave*size),end=(wave+1)*size;
            byte[] request=BurstPickup(wave);ushort seq=(ushort)(201+wave);
            for(int i=start;i<end;i++)await LocalEntryTests.Send(socket,39,Death((ushort)(402+i),id),(ushort)(100+i));
            var pause=GC.GetTotalPauseDuration();int full=GC.CollectionCount(2);
            long sent=Stopwatch.GetTimestamp();
            await LocalEntryTests.Send(socket,43,request,seq);
            for(int i=start;i<end;i++)
            {
                var death=await LocalEntryTests.ReadExpected(socket,0,38,(ushort)(100+i));
                Check.Equal((ushort)(402+i),System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(death.Body));
                await LocalEntryTests.ReadExpected(socket,0,37,(ushort)(100+i));
            }
            await ReadPickup(socket,request,seq,id,wave!=0,(uint)(wave*17),carried:carried);
            double clientMs=Stopwatch.GetElapsedTime(sent).TotalMilliseconds;
            Console.WriteLine($"MIXED_PICKUP seq={seq} kills={end-start} equipment={wave==0} clientMs={clientMs:F3} pauseMs={(GC.GetTotalPauseDuration()-pause).TotalMilliseconds:F3} gen2={GC.CollectionCount(2)-full}");
        }
        await Barrier(socket,200);
        return count/size;
    }
    // Compare only the database reads replaced at room load and settlement on
    // the same warm connection pool. No latency threshold depends on the host.
    private static async Task MeasureTransitionReads(Fixture f)
    {
        var account=f.Account;var assets=f.Assets;
        const int rounds=20;
        var full=new Stopwatch();var head=new Stopwatch();var roster=new Stopwatch();var lease=new Stopwatch();
        Check.True(await f.Store.ReceiptsCurrentAsync(account,assets,f.Token));
        for(int i=0;i<rounds;i++)
        {
            full.Start();var saved=await f.Store.ReadAssetsAsync(account,f.Token);full.Stop();
            Check.True(ReferenceEquals(assets.Receipts,saved.Receipts));
            head.Start();bool matches=await f.Store.ReceiptsCurrentAsync(account,assets,f.Token);head.Stop();
            Check.True(matches);
            roster.Start();var previous=await f.Store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,f.Token);roster.Stop();
            lease.Start();var current=await f.Store.ReadSelectedLeaseAsync(account.OwnerGuid,account.Epoch,f.Token);lease.Stop();
            Check.Equal((previous.Phase,previous.Selected!.Id,previous.Selected.Revision),current);
        }
        Console.WriteLine($"TRANSITION_READS rounds={rounds} fullMs={full.Elapsed.TotalMilliseconds:F2} receiptHeadMs={head.Elapsed.TotalMilliseconds:F2} rosterMs={roster.Elapsed.TotalMilliseconds:F2} leaseMs={lease.Elapsed.TotalMilliseconds:F2}");
    }
    private static ushort BurstSlot(int i)=>(ushort)(57+i/32*48+i%32);
    private static void SeedBurstProfile(string path,ushort id,bool nativePlayers,int bagCount)
    {
        using var db=Database(path);using var tx=db.BeginTransaction();
        using var query=db.CreateCommand();query.Transaction=tx;
        string TableSql(string sql)=>nativePlayers?NativeStorageSql.Rewrite(sql):sql;
        if(nativePlayers)
        {
            query.CommandText="CREATE TEMP TABLE s9a1_dirty(domain TEXT,id INTEGER,account TEXT,PRIMARY KEY(domain,id,account))";
            query.ExecuteNonQuery();NativeSaveExport.InstallDelta(db,tx);
        }
        query.CommandText=TableSql("SELECT gameplay_json FROM local_entry_characters WHERE id=$id");query.Parameters.AddWithValue("$id",id);
        var profile=JsonSerializer.Deserialize<LocalGameplayProfile>((string)query.ExecuteScalar()!)!;
        profile=profile with {Quests=profile.Quests with {Cleared=Enumerable.Range(10000,2905).ToImmutableDictionary(i=>(ushort)i,_=>(byte)1)}};
        query.CommandText=TableSql("UPDATE local_entry_characters SET gameplay_json=$profile,personal_capacity_100=152 WHERE id=$id");
        query.Parameters.AddWithValue("$profile",JsonSerializer.Serialize(profile));Check.Equal(1,query.ExecuteNonQuery());
        for(int i=0;i<70+bagCount;i++)
        {
            ushort first=(ushort)(i<70?57:BurstSlot((i-70)/32*32));
            var template=new LocalItemTemplate((uint)(1000+i),LocalItemKind.Stackable,first,(ushort)(first+47),ushort.MaxValue,9999,0,1,1,new string('A',64));
            byte[] raw=new byte[119];System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(raw,template.TemplateId);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(4),1);
            using var insert=db.CreateCommand();insert.Transaction=tx;
            insert.CommandText=TableSql("INSERT INTO local_item_assets(account,character_id,instance_id,template_json,count,location,slot,attributes_json,raw119,detail) VALUES('local',$id,$uid,$template,1,$location,$slot,$attributes,$raw,$detail)");
            insert.Parameters.AddWithValue("$id",id);insert.Parameters.AddWithValue("$uid",Guid.NewGuid().ToString("N"));
            insert.Parameters.AddWithValue("$template",JsonSerializer.Serialize(template));insert.Parameters.AddWithValue("$slot",i<70?i:BurstSlot(i-70));
            insert.Parameters.AddWithValue("$location",i<70?2:0);
            insert.Parameters.AddWithValue("$attributes",JsonSerializer.Serialize(new LocalItemAttributes(0,0)));
            insert.Parameters.AddWithValue("$raw",raw);insert.Parameters.AddWithValue("$detail",Array.Empty<byte>());
            Check.Equal(1,insert.ExecuteNonQuery());
        }
        if(nativePlayers)
        {
            NativeSaveExport.Flush(db,tx);
            query.CommandText="DELETE FROM s9a1_pending";query.ExecuteNonQuery();
        }
        tx.Commit();
    }

}
