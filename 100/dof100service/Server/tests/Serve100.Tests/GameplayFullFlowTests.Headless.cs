using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class GameplayFullFlowTests
{
    private sealed class HeadlessDrops : ILocalDungeonDropCatalog
    {
        public string Hash=>new('D',64);
        private static readonly LocalItemTemplate Equipment=new(120,LocalItemKind.Equipment,9,64,14,1,45,1,1,GameplayFullFlowTests.Hash){WornSlotIsNative=true};
        public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,ushort actor,LocalDungeonMonster monster)=>
            actor==402?[new(0,Equipment,345678901,45)]:[new(17)];
    }

    // Only history and catalogs are synthetic. Every room, award, pickup,
    // settlement, return and reconnect goes through the real loopback host.
    private static Task HeadlessRuns()=>HeadlessBatch(false);

    private sealed record Farmer(string Account,ushort Id,Socket Socket,int Count,long Bytes)
    {
        public HashSet<Guid> Loot {get;}=[];
        public double LoadMs;
        public LocalAssetsSnapshot Saved=null!;
    }

    private static LocalRewardReceipt Historical(ushort id,int i,bool compressed)
    {
        if(!compressed)return new($"synthetic-history:{i}",new string('图',150),new string('R',300),1);
        var bytes=new byte[860];new Random(id*100000+i).NextBytes(bytes);
        return new($"dungeon-archive:{id}:{i:D5}",Convert.ToBase64String(bytes),new string('R',1800),1);
    }

    private static (int Count,long Bytes) SeedHistory(Fixture f,ushort id,bool compressed)
    {
        using var db=f.Store.NewStoreConnection();db.Open();using var sql=db.StoreCommand();
        sql.Parameters.AddWithValue("$id",id);
        using var tx=db.BeginTransaction();sql.Transaction=tx;
        if(!compressed)
        {
            var history=Enumerable.Range(0,27000).Select(i=>Historical(id,i,false)).ToImmutableDictionary(x=>x.Key);
            var json=JsonSerializer.SerializeToUtf8Bytes(history);
            sql.CommandText="UPDATE local_character_receipts SET receipts_json=CAST($history AS TEXT) WHERE character_id=$id";
            sql.Parameters.AddWithValue("$history",json);sql.ExecuteNonQuery();
            SqliteReceiptIndex.Import(db,tx,id,default);tx.Commit();return(history.Count,json.Length);
        }
        sql.CommandText="INSERT INTO local_receipt_entries(character_id,receipt_key,receipt_json) VALUES($id,$key,CAST($json AS TEXT))";
        var key=sql.Parameters.Add("$key",SqliteType.Text);var value=sql.Parameters.Add("$json",SqliteType.Blob);
        int count=0;long size=0;
        while(size<35_000_000)
        {
            var entry=Historical(id,count++,true);
            var json=JsonSerializer.SerializeToUtf8Bytes(entry,StoredReceiptConverter.Options);
            Check.True(entry.Packed is not null);
            key.Value=entry.Key;value.Value=json;size+=json.Length;Check.Equal(1,sql.ExecuteNonQuery());
        }
        SqliteReceiptIndex.Import(db,tx,id,default);tx.Commit();return(count,size);
    }

    private static async Task HeadlessBatch(bool concurrent)
    {
        string[] accounts=concurrent?["farm_a","farm_b"]:["local"];
        await using var f=await Fixture.Create(nativePlayers:true,drops:new HeadlessDrops(),testAccounts:accounts);
        var players=new List<Farmer>();
        foreach(string name in accounts)
        {
            using var scope=LocalAccountContext.Use(name);
            var socket=await f.Open();await LocalEntryTests.List(socket);
            ushort id=await LocalEntryTests.Create(socket,"FARM"+(players.Count==0?"A":"B"),2);
            Check.Equal(name,f.Account.Account);
            var seed=SeedHistory(f,id,concurrent);
            players.Add(new(name,id,socket,seed.Count,seed.Bytes));
        }
        Check.Equal(accounts.Length,players.Select(p=>p.Id).Distinct().Count());
        if(concurrent)Fault(f,$"CREATE TRIGGER fail_pickup BEFORE INSERT ON local_receipt_entries WHEN NEW.character_id={players[0].Id} AND NEW.receipt_key GLOB 'dungeon-pickup:*' BEGIN SELECT RAISE(ABORT,'headless pickup failure'); END");
        async Task Together(Func<Farmer,Task> action)
        {
            var start=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var jobs=players.Select(async p=>{
                using var scope=LocalAccountContext.Use(p.Account);
                await start.Task;await action(p);
            }).ToArray();
            start.SetResult();await Task.WhenAll(jobs);
        }
        var beforeTownPause=GC.GetTotalPauseDuration();
        long allocated=GC.GetTotalAllocatedBytes(true);
        await Together(async p=>{
            var watch=Stopwatch.StartNew();await SelectTown(f,p.Socket,p.Id,3);
            p.LoadMs=watch.Elapsed.TotalMilliseconds;
            await Entrance(f,p.Socket,6);
        });
        long townAlloc=GC.GetTotalAllocatedBytes(true)-allocated;
        foreach(var p in players)
        {
            using var scope=LocalAccountContext.Use(p.Account);
            Check.Equal(p.Count,f.Assets.Receipts.Count);
            Check.True(f.Assets.Receipts.Values.All(r=>r.HasVerifiedPayload&&r.RetainedBytes==r.Key.Length*2+32),
                "Selecting a character read a historical payload");
        }
        var beforePlayPause=GC.GetTotalPauseDuration();
        var clock=Stopwatch.StartNew();
        await Together(p=>Farm(f,p,concurrent&&p==players[0]));
        double duration=clock.Elapsed.TotalMilliseconds;
        var playPause=GC.GetTotalPauseDuration()-beforePlayPause;
        long playAlloc=GC.GetTotalAllocatedBytes(true)-allocated-townAlloc;
        Check.Equal(2*players.Count,players.SelectMany(p=>p.Loot).Distinct().Count());
        foreach(var p in players)p.Socket.Dispose();
        await Check.Eventually(()=>f.Server.ActiveConnections==0);
        await f.Store.CheckpointPlayersAsync(f.Token);
        Console.WriteLine($"HEADLESS_BATCH players={players.Count} playMs={duration:F1} townGCPauseMs={(beforePlayPause-beforeTownPause).TotalMilliseconds:F1} playGCPauseMs={playPause.TotalMilliseconds:F1} townAllocated={townAlloc} playAllocated={playAlloc} managedBytes={GC.GetTotalMemory(false)} processPeakBytes={Process.GetCurrentProcess().PeakWorkingSet64} rollback={(concurrent?1:0)}");
        var reconnect=new Dictionary<ushort,Socket>();
        foreach(var p in players)
        {
            var login=await f.Open();await LocalEntryTests.List(login);reconnect.Add(p.Id,login);
        }
        await Together(async p=>{
            var clock=Stopwatch.StartNew();
            await SelectTown(f,reconnect[p.Id],p.Id,60,expectedGold:34);
            Console.WriteLine($"HEADLESS_RECONNECT id={p.Id} selectTownMs={clock.Elapsed.TotalMilliseconds:F1}");
            Check.Equal(60UL,f.Character.Gameplay.Progression.Experience);
            Check.True(p.Loot.SetEquals(f.Assets.Items.Select(i=>i.InstanceId)));
            Check.Equal(LocalDungeonPhase.Idle,f.Run.Phase);
        });
        var cold=SqliteStateStore.OpenPlayers(f.Database,Path.GetDirectoryName(f.Database)!);
        await cold.InitializeLocalEntryAsync(f.Token);
        foreach(var p in players)
        {
            using var scope=LocalAccountContext.Use(p.Account);
            var account=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,f.Token);
            var assets=await cold.ReadAssetsAsync(account,f.Token);
            Check.True(LocalItemRules.SameAssets(f.Assets,assets));
            Check.Equal(p.Count+14,assets.Receipts.Count);
            var last=Historical(p.Id,p.Count-1,concurrent);
            Check.True(LocalItemRules.SameReceipt(last,assets.Receipts[last.Key]));
            // A full offline audit deliberately reads every byte. Use one
            // ordered database cursor instead of simulating 27,000 logins.
            using var audit=cold.NewStoreConnection();audit.Open();
            using var sql=audit.StoreCommand();
            sql.CommandText="SELECT receipt_key,CAST(receipt_json AS BLOB) FROM local_receipt_entries WHERE character_id=$id";
            sql.Parameters.AddWithValue("$id",p.Id);
            var persisted=SqliteStateStore.ReadEntries(sql,f.Token);
            Check.Equal(assets.Receipts.Count,persisted.Count);
            for(int i=0;i<p.Count;i++)
            {
                var entry=Historical(p.Id,i,concurrent);
                Check.True(LocalItemRules.SameReceipt(entry,persisted[entry.Key]));
            }
            foreach(var pair in p.Saved.Receipts.Where(p=>!p.Key.StartsWith(concurrent?"dungeon-archive:":"synthetic-history:",StringComparison.Ordinal)))
                Check.True(LocalItemRules.SameReceipt(pair.Value,persisted[pair.Key]));
        }
        Check.Equal("[[0]]",SqlFacts(f.Database,"SELECT count(*) FROM s9a1_pending"));
        Check.Equal($"[[{players.Count},{60*players.Count}]]",SqlFacts(f.Database,"SELECT count(*),sum(experience) FROM native_progress"));
        Check.Equal($"[[{34*players.Count}]]",SqlFacts(f.Database,"SELECT sum(gold) FROM s9a1_local_entry_characters"));
        Check.Equal("[]",SqlFacts(f.Database,"PRAGMA foreign_key_check"));
    }

    private static void Fault(Fixture f,string statement)
    {
        using var db=f.Store.NewStoreConnection();db.Open();
        using var sql=db.StoreCommand();sql.CommandText=statement;sql.ExecuteNonQuery();
    }

    private static async Task Farm(Fixture f,Farmer p,bool rollback)
    {
        var socket=p.Socket;var id=p.Id;
        var watch=new Stopwatch();
        var runs=new HashSet<Guid>();var loot=p.Loot;
        string Facts()=>SqlFacts(f.Database,NativeStorageSql.Rewrite($"SELECT revision,gold,coin,gameplay_json,state FROM local_entry_characters WHERE id={id}"));
        ushort seq=10;uint gold=0,experience=0;
        var kills=new List<double>();var pickups=new List<double>();
        var killPauses=new List<double>();var pickupPauses=new List<double>();
        for(int round=0;round<2;round++)
        {
            await Enter(f,socket,id,seq);seq+=3;
            Check.True(runs.Add(f.Run.RunId));Check.Equal((ushort)402,LocalDungeonNavigation.ActorBase(f.Run));
            await Fight(false);Check.True(f.Run.ClearedRooms.Contains((0,1)));
            await Move(f,socket,1,1,seq++,true,58549,0);await Loaded(socket,seq);
            await QuestProjection(socket,seq++,0,0,false);
            await Move(f,socket,2,1,seq++,true,58550,1);await Loaded(socket,seq++);
            ushort boss=LocalDungeonNavigation.ActorBase(f.Run);
            await Fight(true);Check.True(f.Run.DungeonCleared);
            var summary=new byte[39];BinaryPrimitives.WriteUInt16LittleEndian(summary,id);
            BinaryPrimitives.WriteUInt16LittleEndian(summary.AsSpan(2),boss);
            await LocalEntryTests.Send(socket,117,summary,seq);
            Check.Bytes([1,1,(byte)boss,(byte)(boss>>8)],(await LocalEntryTests.ReadExpected(socket,0,115,seq)).Body);
            Check.Bytes([0],(await LocalEntryTests.ReadExpected(socket,0,31,seq++)).Body);
            await Settlement(socket,Result(),seq++,experience);
            string settled=Facts();await Settlement(socket,Result(),seq++,experience);Check.Equal(settled,Facts());
            await CardsAndExit(f,socket,seq++,Facts,checked((ushort)(153-3*round)));
            await Restore(f,socket,id,seq++,0,0,false,10,null,gold:gold);
            Check.Equal(LocalDungeonPhase.Idle,f.Run.Phase);
            Check.Equal((long)gold,f.Assets.Gold);Check.Equal((ulong)experience,f.Character.Gameplay.Progression.Experience);
        }
        p.Saved=f.Assets;
        Check.Equal(2,loot.Count);
        Console.WriteLine($"HEADLESS_TCP id={id} runs={runs.Count} historyBytes={p.Bytes} history={p.Count} selectTownMs={p.LoadMs:F1} killMs={string.Join(',',kills.Select(n=>n.ToString("F1")))} pickupMs={string.Join(',',pickups.Select(n=>n.ToString("F1")))} killGCPauseMs={string.Join(',',killPauses.Select(n=>n.ToString("F1")))} pickupGCPauseMs={string.Join(',',pickupPauses.Select(n=>n.ToString("F1")))} xp={experience} equipment={loot.Count} gold={gold} nativePlayers=True syntheticCatalogs=True");

        async Task Fight(bool isBoss)
        {
            ushort actor=LocalDungeonNavigation.ActorBase(f.Run);
            byte[] death=Death(actor,id);
            var pause=GC.GetTotalPauseDuration();
            watch.Restart();await LocalEntryTests.Send(socket,39,death,seq);
            var notice=(await LocalEntryTests.ReadExpected(socket,0,38,seq)).Body;
            Check.Equal(actor,BinaryPrimitives.ReadUInt16LittleEndian(notice));
            Check.Equal((ushort)1,BinaryPrimitives.ReadUInt16LittleEndian(notice.AsSpan(2)));
            experience+=isBoss?20U:10U;
            var exp=await LocalEntryTests.ReadExpected(socket,0,37,seq++);
            Check.Equal((ulong)experience,BinaryPrimitives.ReadUInt64LittleEndian(exp.Body.AsSpan(1)));
            kills.Add(watch.Elapsed.TotalMilliseconds);
            killPauses.Add((GC.GetTotalPauseDuration()-pause).TotalMilliseconds);
            var pickup=new byte[20];notice.AsSpan(4,4).CopyTo(pickup);
            uint key=BinaryPrimitives.ReadUInt32LittleEndian(pickup);
            Check.Equal(key,f.Run.GroundDrops.Single().Key);
            long revision=f.Character.Revision;
            await LocalEntryTests.Send(socket,39,death,seq);await DeathNotice(socket,seq++,actor);
            Check.Equal(revision,f.Character.Revision);
            if(rollback&&pickups.Count==0)
            {
                var before=Facts();
                await LocalEntryTests.Send(socket,43,pickup,seq);
                Check.Bytes([0,4,0],(await LocalEntryTests.ReadExpected(socket,1,43,seq++)).Body);
                Check.Equal(before,Facts());Check.True(f.Assets.Items.IsEmpty&&f.Run.GroundDrops.ContainsKey(key));
                Fault(f,"DROP TRIGGER fail_pickup");
            }
            pause=GC.GetTotalPauseDuration();
            watch.Restart();await LocalEntryTests.Send(socket,43,pickup,seq);
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,43,seq)).Body);
            var taken=await LocalEntryTests.ReadExpected(socket,0,39,seq);
            Check.Equal(key,BinaryPrimitives.ReadUInt32LittleEndian(taken.Body));
            var update=await LocalEntryTests.ReadExpected(socket,0,14,seq);
            // 首次拾取金币只回 N14 钱包；装备另带整页 N13，重放一律重发 N13。
            byte[]? bag=null;
            if(isBoss)gold+=17;
            else{bag=(await LocalEntryTests.ReadExpected(socket,0,13,seq)).Body;AssertBag(bag,gold,10);}
            seq++;
            pickups.Add(watch.Elapsed.TotalMilliseconds);
            pickupPauses.Add((GC.GetTotalPauseDuration()-pause).TotalMilliseconds);
            Check.True(f.Run.GroundDrops.IsEmpty);
            if(!isBoss)
            {
                var item=f.Assets.Items.Single(i=>!loot.Contains(i.InstanceId));
                Check.Equal(120U,item.Template.TemplateId);Check.True(item.InstanceId!=Guid.Empty&&loot.Add(item.InstanceId));
            }
            revision=f.Character.Revision;
            await LocalEntryTests.Send(socket,43,pickup,seq);
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,43,seq)).Body);
            Check.Bytes(update.Body,(await LocalEntryTests.ReadExpected(socket,0,14,seq)).Body);
            byte[] replayed=(await LocalEntryTests.ReadExpected(socket,0,13,seq++)).Body;
            if(bag is null)AssertBag(replayed,gold,10);else Check.Bytes(bag,replayed);
            Check.Equal(revision,f.Character.Revision);Check.Equal((long)gold,f.Assets.Gold);
        }
    }
}
