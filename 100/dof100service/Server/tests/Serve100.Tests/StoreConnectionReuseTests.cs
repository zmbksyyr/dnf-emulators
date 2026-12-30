using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

// 多人并发：一个玩家卡住不拖累别人；复用连接不带上一次的残留；校验只查本账号但仍拦重复物品。
internal static class StoreConnectionReuseTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("A stalled player holds only their own projection gate",Gate);
        yield return("Reused save connections write the same native rows as fresh ones",Same);
        yield return("Native receipt schema40 migrates 35 MB and rolls back malformed history",UpgradeReceipts);
        yield return("Valley view skips unrelated compressed deaths in native account history",ValleyHistory);
        yield return("Indexed receipts bind the original key across appends and reject stale payloads",IndexedReceipt);
        yield return("Reused receipt proof invalidates same-length SQL edits, external commits and failed saves",ReceiptProof);
        yield return("Two online players retain large receipt histories across alternating gold and bag saves",AlternatingHistories);
        yield return("Reused save connections are never handed to two owners at once",Exclusive);
        yield return("Checkpoint releases reused connections and the store keeps working",Checkpoint);
        yield return("Role transfer attaches its login database on a separate connection every time",Transfer);
        yield return("GM account rename keeps characters, assets and password and refuses online or taken names",Rename);
        yield return("GM pickup hot store writes under player lock and joins legacy history once",PickupHistory);
        yield return("Asset validation ignores other accounts but still rejects a cross-table duplicate",Duplicate);
    }

    private sealed class Handler(Func<RouteContext,Task> run):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {await run(context);return new("Test");}
    }
    private static async Task Gate()
    {
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var entered=new TaskCompletionSource();
        await using var slow=new GameSession(8,new FoundationExecutor());await using var other=new GameSession(8,new FoundationExecutor());
        int inside=0,most=0;
        var key=new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,5000);
        var route=LocalRevivalModule.Routes([new(key,new Handler(async context=>
        {
            if(!ReferenceEquals(context.Session,slow))return;
            most=Math.Max(most,Interlocked.Increment(ref inside));entered.TrySetResult();
            await release.Task;Interlocked.Decrement(ref inside);
        }))]).Single(row=>row.Key==key).Value;
        var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,5000,1,new byte[1]),TransportKind.Game,PacketDirection.ClientToServer);
        Task Send(GameSession session)=>route.HandleAsync(packet,new(session,(_,_)=>ValueTask.CompletedTask,(_,_)=>ValueTask.CompletedTask),default).AsTask();
        var first=Send(slow);await entered.Task;var second=Send(slow);
        await Send(other).WaitAsync(TimeSpan.FromSeconds(5));
        Check.True(!first.IsCompleted&&!second.IsCompleted,"The same player's requests must stay in order");
        release.SetResult();await Task.WhenAll(first,second);Check.Equal(1,most);
    }

    private sealed class Player
    {
        internal required string Path;internal required SqliteStateStore Store;
        internal LocalAccountSnapshot Account=null!;internal LocalAssetsSnapshot Assets=null!;
        internal async Task Login()
        {
            using(var write=await Store.PrepareLoginAsync(Guid.NewGuid(),default)){write.Commit();Account=write.Proposed;}
            using(var write=await Store.PrepareSaveAsync(Account,Account with{Selected=Account.Characters.Single(),Phase=LocalEntryPhase.TownReady},false,default))
            {write.Commit();Account=write.Proposed;}
            Assets=await Store.ReadAssetsAsync(Account,default);
        }
        internal async Task Gold(long amount)
        {
            var next=LocalAssetMutations.PlanChange(Account,Assets,[],[],new(Gold:amount),new("test:"+Guid.NewGuid().ToString("N"),"{}","{}"));
            using var write=await Store.PrepareGameplayChangeAsync(Account,Assets,Account.Selected!,next,default);
            write.Commit();Account=write.ProposedAccount;Assets=write.ProposedAssets;
        }
    }
    private static async Task<string> Save(string name)
    {
        var source=await LocalGmGameTests.New(name);
        string path=System.IO.Path.Combine(Program.Work,name+"-"+Guid.NewGuid().ToString("N"),"players.sqlite3");
        await SqliteStateStore.CreatePlayersAsync(path,source.Path,null,default);return path;
    }
    private static async Task<Player> Open(string path,bool reuse)
    {
        var store=SqliteStateStore.OpenPlayers(path,System.IO.Path.GetDirectoryName(path)!,reuseConnections:reuse);
        await store.InitializeLocalEntryAsync(default);
        var player=new Player{Path=path,Store=store};await player.Login();return player;
    }
    private static async Task<long> Captured(SqliteStateStore store)
    {
        using var db=store.NewStoreConnection();await db.OpenAsync();using var sql=db.CreateCommand();
        sql.CommandText="SELECT COUNT(*) FROM sqlite_temp_schema WHERE name='s9a1_dirty'";
        if((long)sql.ExecuteScalar()! ==0)return -1;
        sql.CommandText="SELECT (SELECT COUNT(*) FROM temp.s9a1_dirty)+(SELECT COUNT(*) FROM temp.s9a1_before_character)";
        return (long)sql.ExecuteScalar()!;
    }
    private static string NativeCharacter(string path)
    {
        using var db=new SqliteConnection($"Data Source={path};Pooling=False");db.Open();
        using var sql=db.CreateCommand();
        sql.CommandText="SELECT * FROM character ORDER BY id";
        using var rows=sql.ExecuteReader();var text=new System.Text.StringBuilder();
        while(rows.Read())for(int i=0;i<rows.FieldCount;i++)
            text.Append(rows.GetName(i)).Append('=').Append(rows.GetValue(i) is byte[] raw?Convert.ToHexString(raw):rows.GetValue(i)).Append('\n');
        return text.ToString();
    }

    private static async Task Same()
    {
        string path=await Save("reuse-same"),copy=System.IO.Path.Combine(System.IO.Path.GetDirectoryName(path)!,"fresh","players.sqlite3");
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(copy)!);File.Copy(path,copy);
        var fresh=await Open(copy,false);var reused=await Open(path,true);
        try
        {
            Check.Equal(-1L,await Captured(fresh.Store));Check.Equal(0L,await Captured(reused.Store));
            foreach(var player in new[]{fresh,reused})
            {
                await player.Gold(100);
                // A write that never enters the native projection leaves captured rows on a reused connection.
                using(var db=player.Store.NewStoreConnection())
                {
                    await db.OpenAsync();using var tx=await db.BeginWriteAsync(default);using var sql=db.CreateCommand();sql.Transaction=tx;
                    sql.CommandText="UPDATE s9a1_local_entry_characters SET gold=gold+5;UPDATE s9a1_local_entry_characters SET gold=gold-5";
                    sql.ExecuteNonQuery();tx.CommitWrite();
                }
            }
            Check.True(await Captured(reused.Store)>0,"The case must really reuse the contaminated connection");
            foreach(var player in new[]{fresh,reused}){await player.Gold(23);await player.Gold(1);}
            Check.Equal(0L,await Captured(reused.Store));
            Check.Equal(fresh.Assets.Gold,reused.Assets.Gold);
            Check.Equal(NativeCharacter(copy),NativeCharacter(path));
            // An abandoned save rolls back and must not leak into the next one.
            var next=LocalAssetMutations.PlanChange(reused.Account,reused.Assets,[],[],new(Gold:999),new("test:abandoned","{}","{}"));
            (await reused.Store.PrepareGameplayChangeAsync(reused.Account,reused.Assets,reused.Account.Selected!,next,default)).Dispose();
            await fresh.Gold(7);await reused.Gold(7);
            Check.Equal(fresh.Assets.Gold,reused.Assets.Gold);Check.Equal(NativeCharacter(copy),NativeCharacter(path));
        }
        finally{await reused.Store.CheckpointPlayersAsync(default);}
    }

    private static async Task AlternatingHistories()
    {
        const int entries=27000,mib=1024*1024;
        string path=await Save("alternating-receipts");var a=await Open(path,true);var store=a.Store;
        var b=new Player{Path=path,Store=store};var players=new[]{a,b};
        try
        {
            using(LocalAccountContext.Use("second"))
            {
                LocalAccountSnapshot account;
                using(var w=await store.PrepareLoginAsync(Guid.NewGuid(),default)){w.Commit();account=w.Proposed;}
                using(var w=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default)){w.Commit();account=w.Proposed;}
                var template=new LocalEntryTests.SyntheticTemplates().Get(0)!;
                template=template with {Stats=new(template.Stats.Values.SetItem("inventory_limit",100000)),
                    Gameplay=new([new(12,1,0)],new(0,13,0,0,144,156,20261014,100,80),LocalQuestState.Empty,true)};
                using(var w=await store.PrepareCreateAsync(account,"Second",template,1,default)){w.Commit();}
                await b.Login();
            }
            long raw=0,payload=0;
            foreach(var p in players)
            {
                using var scope=LocalAccountContext.Use(p.Account.Account);
                // Escaped Unicode keeps each decoded history below 32 MiB. Both
                // UTF-8 rows fit together, but retaining both string graphs does not.
                string input=new('图',140),result=new(p==a?'A':'B',300);
                var rows=Enumerable.Range(0,entries).Select(i=>new LocalRewardReceipt($"test:{p.Account.Account}:{i:D5}",input,result,1))
                    .ToDictionary(row=>row.Key);
                byte[] json=System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(rows);
                long decoded=rows.Values.Sum(row=>row.RetainedBytes);
                Check.True(json.Length>=30*mib&&json.Length<=34*mib&&decoded<32*mib);
                raw+=json.Length;payload+=decoded;
                using(var db=store.NewStoreConnection())
                {
                    db.Open();using var sql=db.StoreCommand();
                    sql.CommandText="UPDATE local_character_receipts SET receipts_json=CAST($json AS TEXT) WHERE character_id=$id";
                    sql.Parameters.AddWithValue("$json",json);sql.Parameters.AddWithValue("$id",p.Account.Selected!.Id);
                    sql.ExecuteNonQuery();
                }
                p.Assets=await store.ReadAssetsAsync(p.Account,default);
                var item=new LocalItemTemplate(110,LocalItemKind.Stackable,121,176,ushort.MaxValue,1000,0,1,ushort.MaxValue,new string('A',64));
                var plan=LocalAssetMutations.PlanChange(p.Account,p.Assets,[],[new(item,7,new(0,0))],new(),new("test:bag","{}","{}"));
                using var grant=await store.PrepareGameplayChangeAsync(p.Account,p.Assets,p.Account.Selected!,plan,default);
                grant.Commit();p.Account=grant.ProposedAccount;p.Assets=grant.ProposedAssets;
            }
            Check.True(raw<96L*mib&&raw+payload>96L*mib);
            var initial=players.ToDictionary(p=>p,p=>(p.Assets.Gold,p.Assets.Items.Single().InstanceId));
            int reused=0;
            long allocated=GC.GetTotalAllocatedBytes(true);var clock=System.Diagnostics.Stopwatch.StartNew();
            for(int i=0;i<8;i++)
            foreach(var p in players)
            {
                using var scope=LocalAccountContext.Use(p.Account.Account);
                if(ReferenceEquals(p.Assets.Receipts,(await store.ReadAssetsAsync(p.Account,default)).Receipts))reused++;
                if(i%2==0)await p.Gold(p==a?1:2);
                else
                {
                    var row=p.Assets.Items.Single();ushort slot=(ushort)(row.Slot==122?123:122);
                    var plan=LocalAssetsRules.Plan(p.Account,p.Assets,new((ushort)i,0,row.Slot,row.Template.TemplateId,0,0,slot,0,0,uint.MaxValue,0,0));
                    using var move=await store.PrepareAssetsAsync(p.Account,p.Assets,plan.Next,default);
                    move.Commit();p.Account=move.ProposedAccount;p.Assets=move.ProposedAssets;
                }
            }
            clock.Stop();allocated=GC.GetTotalAllocatedBytes(true)-allocated;
            Console.WriteLine($"ALTERNATING_RECEIPTS rawBytes={raw} payloadBytes={payload} saves=16 reused={reused} elapsedMs={clock.Elapsed.TotalMilliseconds:F1} allocatedBytes={allocated}");
            // Concurrent writers can get distinct physical connections. A real
            // commit by the other player invalidates that connection's data_version.
            var start=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            async Task Play(Player p)
            {
                using var scope=LocalAccountContext.Use(p.Account.Account);
                await start.Task;
                for(int i=0;i<4;i++)
                {
                    await p.Gold(3);
                    Check.True(LocalItemRules.SameAssets(p.Assets,await store.ReadAssetsAsync(p.Account,default)));
                }
            }
            var left=Play(a);var right=Play(b);
            clock.Restart();start.SetResult();
            await Task.WhenAll(left,right);
            Console.WriteLine($"CONCURRENT_RECEIPTS players=2 saves=8 elapsedMs={clock.Elapsed.TotalMilliseconds:F1}");
            var reopened=SqliteStateStore.OpenPlayers(path,Path.GetDirectoryName(path)!);
            await reopened.InitializeLocalEntryAsync(default);
            foreach(var p in players)
            {
                using var scope=LocalAccountContext.Use(p.Account.Account);
                var account=await reopened.ReadLocalEntryAsync(p.Account.OwnerGuid,p.Account.Epoch,default);
                var saved=await reopened.ReadAssetsAsync(account,default);
                Check.Equal(entries+9,saved.Receipts.Count);
                Check.Equal(initial[p].Gold+(p==a?4:8)+12,saved.Gold);
                Check.Equal(initial[p].InstanceId,saved.Items.Single().InstanceId);
                Check.Equal((ushort)123,saved.Items.Single().Slot);
                Check.True(LocalItemRules.SameAssets(p.Assets,saved));
            }
            Check.Equal(16,reused);
        }
        finally{await store.CheckpointPlayersAsync(default);}
    }

    private static async Task ValleyHistory()
    {
        var player=await Open(await Save("valley-history"),true);
        var store=player.Store;var account=player.Account;var selected=account.Selected!;
        const int count=11028;
        try
        {
            using(var db=store.NewStoreConnection())
            {
                db.Open();using var tx=db.BeginTransaction();using var sql=db.StoreCommand();sql.Transaction=tx;
                sql.CommandText="INSERT INTO local_receipt_entries(character_id,receipt_key,receipt_json) VALUES($id,$key,CAST($json AS TEXT))";
                sql.Parameters.AddWithValue("$id",selected.Id);
                var key=sql.Parameters.Add("$key",SqliteType.Text);var data=sql.Parameters.Add("$json",SqliteType.Blob);
                var random=new Random(12);byte[] bytes=new byte[860];string result=new('R',1800);
                for(int i=0;i<count;i++)
                {
                    random.NextBytes(bytes);
                    var row=new LocalRewardReceipt($"dungeon-death:{i}:0:0:0:402",Convert.ToBase64String(bytes),result,1);
                    key.Value=row.Key;data.Value=System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(row,StoredReceiptConverter.Options);
                    Check.True(row.Packed is not null);sql.ExecuteNonQuery();
                }
                SqliteReceiptIndex.Import(db,tx,selected.Id,default);tx.Commit();
            }
            var actor=selected with {Level=100};var now=DateTimeOffset.UtcNow;
            async Task<(double Ms,long Bytes,string View)> Measure(bool narrow)
            {
                long begin=GC.GetTotalAllocatedBytes(true),start=System.Diagnostics.Stopwatch.GetTimestamp();
                var all=narrow?await store.ReadValleyViewHistoryAsync(account,default):await store.ReadAbaddonHistoryAsync(account,default);
                var view=LocalValleyView.Read(all,actor,now);
                var due=LocalGraveRunRules.Unpaid(all.Single());
                double ms=System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                long bytes=GC.GetTotalAllocatedBytes(true)-begin;
                Check.Equal(narrow?0:count,all.Single().Receipts.Count);Check.True(due is null);
                return(ms,bytes,System.Text.Json.JsonSerializer.Serialize(view));
            }
            var baseline=await Measure(false);Check.Equal(baseline.View,(await Measure(true)).View);
            foreach(bool narrow in new[]{false,true,true,false,false,true,true,false,false,true})
            {
                var sample=await Measure(narrow);Check.Equal(baseline.View,sample.View);
                Console.WriteLine($"VALLEY_VIEW entries={count} narrow={narrow} ms={sample.Ms:F3} bytes={sample.Bytes}");
            }
            Check.Equal(count,(await store.ReadAssetsAsync(account,default)).Receipts.Count);
        }
        finally{await store.CheckpointPlayersAsync(default);}
    }

    private static async Task UpgradeReceipts()
    {
        string path=await Save("receipt-schema40");
        using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false,ForeignKeys=true}.ToString());
        db.Open();
        using var sql=db.CreateCommand();
        long Number(string text){sql.CommandText=text;return (long)sql.ExecuteScalar()!;}
        using(var old=new SqliteConnection("Data Source=:memory:;Pooling=False;Foreign Keys=True"))
        {
            old.Open();
            using var tx=old.BeginTransaction();
            foreach(var step in SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).Take(40))
                await step.Apply(old,tx,default);
            using var ddl=old.CreateCommand();ddl.Transaction=tx;
            string Definition(string name)
            {
                ddl.CommandText=$"SELECT sql FROM sqlite_schema WHERE name='{name}'";
                return NativeStorageSql.Rewrite((string)ddl.ExecuteScalar()!);
            }
            sql.CommandText=$"""
                ALTER TABLE s9a1_local_entry_accounts DROP COLUMN event_cera;
                DROP TRIGGER s9a1_next_character_receipts_insert;
                DROP VIEW s9a1_local_character_receipts;
                DROP TABLE s9a1_local_receipt_index;
                DROP TABLE s9a1_local_receipt_entries;
                DROP TABLE s9a1_local_receipt_heads;
                {Definition("local_character_receipts")};
                {Definition("next_character_receipts_insert")};
                INSERT INTO s9a1_local_character_receipts(character_id) SELECT id FROM s9a1_local_entry_characters;
                UPDATE s9a1_next_schema_modules SET version=40 WHERE module='local-entry';
                """;
            sql.ExecuteNonQuery();
        }
        const string version="SELECT version FROM s9a1_next_schema_modules WHERE module='local-entry'";
        void Seed(string json)
        {
            sql.CommandText="UPDATE s9a1_local_character_receipts SET receipts_json=$json";
            sql.Parameters.AddWithValue("$json",json);Check.Equal(1,sql.ExecuteNonQuery());sql.Parameters.Clear();
        }
        var store=SqliteStateStore.OpenPlayers(path,Path.GetDirectoryName(path)!,reuseConnections:true);
        Seed("""{"valid":{"Key":"valid","Input":"x","Result":"ok"},"broken":{"Key":"wrong","Input":"x","Result":"bad"}}""");
        await Check.ThrowsAsync<InvalidDataException>(()=>store.InitializeLocalEntryAsync(default));
        Check.Equal(40L,Number(version));
        Check.Equal(0L,Number("SELECT count(*) FROM sqlite_schema WHERE name='s9a1_local_receipt_entries'"));
        Check.Equal(1L,Number("SELECT count(*) FROM s9a1_local_character_receipts WHERE json_extract(receipts_json,'$.broken.Key')='wrong'"));
        string input=new('图',150),result=new('R',300);
        var history=Enumerable.Range(0,27000).Select(i=>new LocalRewardReceipt($"synthetic-history:{i}",input,result,1))
            .Append(new("dungeon-death:legacy",new string('D',2000),"ok",1)).ToDictionary(row=>row.Key);
        string json=System.Text.Json.JsonSerializer.Serialize(history,StoredReceiptConverter.Options);
        Seed("  "+json+"   ");
        var clock=System.Diagnostics.Stopwatch.StartNew();
        await store.InitializeLocalEntryAsync(default);
        clock.Stop();
        Check.Equal(43L,Number(version));
        Check.Equal((long)history.Count,Number("SELECT count(*) FROM s9a1_local_receipt_entries"));
        Check.Equal(0L,Number("SELECT count(*) FROM pragma_foreign_key_check"));
        Check.Equal(0L,Number("SELECT count(*) FROM s9a1_pending"));
        var player=new Player{Path=path,Store=store};
        await player.Login();
        foreach(var (key,value) in history)Check.True(LocalItemRules.SameReceipt(value,player.Assets.Receipts[key]));
        long gold=player.Assets.Gold;
        await player.Gold(13);
        await store.CheckpointPlayersAsync(default);
        var fresh=await Open(path,false);
        Check.Equal(gold+13,fresh.Assets.Gold);
        Check.Equal(history.Count+1,fresh.Assets.Receipts.Count);
        Check.True(fresh.Assets.Receipts["dungeon-death:legacy"].Packed!=null);
        sql.CommandText="PRAGMA quick_check";Check.Equal("ok",(string)sql.ExecuteScalar()!);
        Console.WriteLine($"NATIVE_UPGRADE v40_v42 rows={history.Count} inputBytes={json.Length} upgradeMs={clock.Elapsed.TotalMilliseconds:F1} usedBytes={Number("SELECT (page_count-freelist_count)*page_size FROM pragma_page_count,pragma_freelist_count,pragma_page_size")}");
    }

    private static async Task IndexedReceipt()
    {
        string path=await Save("receipt-index");var player=await Open(path,true);
        var store=player.Store;
        try
        {
            await player.Gold(5);
            await player.Gold(7);
            await store.CheckpointPlayersAsync(default);
            player.Assets=await store.ReadAssetsAsync(player.Account,default);
            var rows=player.Assets.Receipts.Values.Where(r=>r.Key.StartsWith("test:",StringComparison.Ordinal)).ToArray();
            Check.Equal(2,rows.Length);
            Check.True(rows.All(r=>r.HasVerifiedPayload&&r.RetainedBytes==r.Key.Length*2+32));
            await player.Gold(1);
            Check.Equal("{}",rows[0].Input);
            var copy=rows[0] with {Result="copied"};
            Check.True(!copy.HasVerifiedPayload&&copy.Input=="{}"&&copy.Result=="copied"&&rows[0].Result=="{}");
            using var db=store.NewStoreConnection();db.Open();
            using var cmd=db.StoreCommand();
            cmd.CommandText="UPDATE local_receipt_entries SET receipt_json=replace(receipt_json,'{}','[]') WHERE receipt_key=$key";
            cmd.Parameters.AddWithValue("$key",rows[1].Key);
            Check.Equal(1,cmd.ExecuteNonQuery());
            bool rejected=false;
            try{_=rows[1].Input;}catch(InvalidDataException){rejected=true;}
            Check.True(rejected,"An unresolved snapshot must not silently take an edited receipt");
            var fresh=await store.ReadAssetsAsync(player.Account,default);
            Check.Equal("[]",fresh.Receipts[rows[1].Key].Input);
            Check.True(!fresh.Receipts[rows[1].Key].HasVerifiedPayload);
            Check.Equal("{}",fresh.Receipts[rows[0].Key].Input);
            cmd.CommandText="UPDATE local_receipt_entries SET receipt_json='{}' WHERE receipt_key=$key";
            Check.Equal(1,cmd.ExecuteNonQuery());
            rejected=false;
            try{_=await store.ReadAssetsAsync(player.Account,default);}catch(InvalidDataException){rejected=true;}
            Check.True(rejected,"An invalid unindexed row must fail validation on read");
        }
        finally{await store.CheckpointPlayersAsync(default);}
    }

    private static async Task ReceiptProof()
    {
        string path=await Save("receipt-proof");var player=await Open(path,true);
        var store=player.Store;
        try
        {
            await player.Gold(1);await player.Gold(2);
            foreach(bool pooled in new[]{true,false})
            {
                using(var db=pooled?store.NewStoreConnection():new SqliteConnection($"Data Source={path};Pooling=False"))
                {
                    db.Open();using var cmd=db.CreateCommand();
                    cmd.CommandText="UPDATE s9a1_local_receipt_entries SET receipt_key=replace(receipt_key,'test:','edit:'),receipt_json=replace(receipt_json,'test:','edit:')";
                    Check.True(cmd.ExecuteNonQuery()>=2);
                }
                bool rejected=false;
                try{await player.Gold(500);}catch(LocalEntryLeaseException){rejected=true;}
                Check.True(rejected,"An unchanged length and revision must not authenticate modified history");
                using(var db=store.NewStoreConnection())
                {
                    db.Open();using var cmd=db.CreateCommand();
                    cmd.CommandText="UPDATE s9a1_local_receipt_entries SET receipt_key=replace(receipt_key,'edit:','test:'),receipt_json=replace(receipt_json,'edit:','test:') WHERE receipt_key GLOB 'edit:*'";
                    Check.True(cmd.ExecuteNonQuery()>=2);
                }
                await player.Gold(4);
            }
            using(var db=store.NewStoreConnection())
            {
                db.Open();using var cmd=db.CreateCommand();
                cmd.CommandText="""
                    CREATE TEMP TRIGGER corrupt_proof AFTER UPDATE ON main.s9a1_local_entry_characters BEGIN
                        DELETE FROM s9a1_local_receipt_entries WHERE character_id=NEW.id;
                    END;
                    """;
                cmd.ExecuteNonQuery();
            }
            bool failed=false;
            try{await player.Gold(500);}catch(InvalidDataException){failed=true;}
            Check.True(failed,"A nested SQL edit after an incremental write must be detected on readback");
            using(var db=store.NewStoreConnection())
            {
                db.Open();using var cmd=db.CreateCommand();cmd.CommandText="DROP TRIGGER temp.corrupt_proof";cmd.ExecuteNonQuery();
            }
            await player.Gold(8);
            Check.True(LocalItemRules.SameAssets(player.Assets,await store.ReadAssetsAsync(player.Account,default)));
        }
        finally{await store.CheckpointPlayersAsync(default);}
    }

    private static async Task Exclusive()
    {
        string path=await Save("reuse-exclusive");
        var store=SqliteStateStore.OpenPlayers(path,System.IO.Path.GetDirectoryName(path)!,reuseConnections:true);
        await store.InitializeLocalEntryAsync(default);
        // Growing and shrinking bursts keep the provider creating connections while others are taken and returned.
        // Two store objects holding one native handle is the failure, whatever SQL it would corrupt.
        var held=new System.Collections.Concurrent.ConcurrentDictionary<IntPtr,int>();int shared=0,opened=0;
        void Use()
        {
            using var db=store.NewStoreConnection();db.Open();var handle=db.Handle!.DangerousGetHandle();
            if(!held.TryAdd(handle,0))Interlocked.Increment(ref shared);
            Interlocked.Increment(ref opened);Thread.SpinWait(200);held.TryRemove(handle,out _);
        }
        try
        {
            for(int round=0;round<30;round++)
            {
                var threads=Enumerable.Range(0,48).Select(_=>new Thread(()=>{for(int i=0;i<20;i++)Use();})).ToArray();
                foreach(var thread in threads)thread.Start();foreach(var thread in threads)thread.Join();
                using var any=(StoreConnection)store.NewStoreConnection();any.ClearReused();
            }
            Console.WriteLine($"REUSE opened={opened} shared={shared}");Check.Equal(0,shared);
        }
        finally{await store.CheckpointPlayersAsync(default);}
    }

    private static async Task Checkpoint()
    {
        string path=await Save("reuse-checkpoint");var player=await Open(path,true);await player.Gold(5);
        await player.Store.CheckpointPlayersAsync(default);
        // Exclusive access proves no idle handle survived; the shutdown copy instructions rely on it.
        using(File.Open(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){}
        Check.True(!File.Exists(path+"-wal")||new FileInfo(path+"-wal").Length==0);
        await player.Gold(6);await player.Store.CheckpointPlayersAsync(default);
    }

    private static async Task Transfer()
    {
        string path=await Save("reuse-transfer"),login=System.IO.Path.Combine(System.IO.Path.GetDirectoryName(path)!,"accounts.db");
        using(var db=new SqliteConnection($"Data Source={login};Pooling=False")){db.Open();using var sql=db.CreateCommand();sql.CommandText="CREATE TABLE probe(n)";sql.ExecuteNonQuery();}
        var player=await Open(path,true);
        try
        {
            for(int i=0;i<3;i++)
            {
                await player.Gold(1);
                await player.Store.TransferPlayersAsync("copy"+i,login,(db,tx)=>
                {using var sql=db.CreateCommand();sql.Transaction=tx;sql.CommandText="SELECT COUNT(*) FROM gm_login.probe";return sql.ExecuteScalar();},default);
            }
            await player.Gold(1);
        }
        finally{await player.Store.CheckpointPlayersAsync(default);}
    }

    private static GmPickupEventRecord PickupSample(string account) =>
        new(DateTimeOffset.UtcNow,account,1,"拾取者",2,"地下城",3,120,"史诗武器",4,true,true,false,"播报");

    private static Task PickupHistory()
    {
        string path=Path.Combine(Program.Work,"pickup-history.sqlite3");
        using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false}.ToString());
        db.Open();
        var initial=new GmOperationsStore(path);
        initial.SavePickupSettings(GmPickupSettings.Default with {Enabled=true,Template="原播报"});
        using var sql=db.CreateCommand();
        sql.CommandText="""
            INSERT INTO s9a1_pickup_events(at,account,character_id,character_name,dungeon,dungeon_name,difficulty,
                item,item_name,rarity,is_equipment,broadcast,linked)
            VALUES(@now,'alice01',1,'拾取者',2,'地下城',3,121,'旧武器',4,1,0,0),
                  (0,'alice01',1,'拾取者',2,'地下城',3,122,'已过期',4,1,0,0)
            """;
        sql.Parameters.AddWithValue("@now",DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        Check.Equal(2,sql.ExecuteNonQuery());
        var store=new GmOperationsStore(path);
        var sample=PickupSample("alice01");
        // 主库写锁一直持有到调用返回，首次建表及第 256 次清理也不能请求此锁。
        using(var writer=db.BeginTransaction())
        {
            store.AddPickupEvent(sample);
            writer.Rollback();
        }
        Check.Equal(3,initial.EventRecords(new(Type:"pickup")).Total);
        using(var writer=db.BeginTransaction())
        {
            for(int i=1;i<256;i++)store.AddPickupEvent(sample with {Account="other",Time=DateTimeOffset.UnixEpoch});
            writer.Rollback();
        }
        sql.CommandText="SELECT count(*) FROM s9a1_pickup_events";
        Check.Equal(2L,(long)sql.ExecuteScalar()!);
        foreach(var current in new[]{store,new GmOperationsStore(path)})
        {
            Check.Equal("原播报",current.PickupSettings().Template);
            var history=current.EventRecords(new(Type:"pickup"));
            Check.Equal(2,history.Total);
            Check.True(history.Items.Select(r=>r.ItemId).Order().SequenceEqual(new uint[]{120,121}));
            Check.Equal(2,history.Items.Select(r=>r.Id).Distinct().Count());
            Check.Equal(120u,current.EventRecords(new(BroadcastOnly:true)).Items.Single().ItemId);
            Check.Equal(history.Items[1],current.EventRecords(new(Offset:1,Limit:1)).Items.Single());
        }
        Check.Equal(1L,(long)sql.ExecuteScalar()!);
        return Task.CompletedTask;
    }

    private static async Task Rename()
    {
        string path=await Save("account-rename"),login=System.IO.Path.Combine(System.IO.Path.GetDirectoryName(path)!,"accounts.db");
        var logins=new RemoteAccounts(login,TimeSpan.FromHours(1));
        foreach(string name in new[]{"alice01","bob01"})Check.Equal(RemoteAccounts.Result.Ok,logins.Register(name,"pass-1234"));
        var player=await Open(path,true);var store=player.Store;
        try
        {
            LocalAccountSnapshot account;LocalAssetsSnapshot assets;
            using(LocalAccountContext.Use("alice01"))
            {
                using(var w=await store.PrepareLoginAsync(Guid.NewGuid(),default)){w.Commit();account=w.Proposed;}
                using(var w=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default)){w.Commit();account=w.Proposed;}
                var template=new LocalEntryTests.SyntheticTemplates().Get(0)!;
                template=template with {Stats=new(template.Stats.Values.SetItem("inventory_limit",100000)),
                    Gameplay=new([new(12,1,0)],new(0,13,0,0,144,156,LocalProgressionRules.DayKey(DateTimeOffset.UtcNow),100,80),LocalQuestState.Empty,true)};
                foreach(string name in new[]{"改名甲","改名乙"})
                    using(var w=await store.PrepareCreateAsync(account,name,template,(uint)account.Characters.Length+1,default)){w.Commit();account=w.Proposed;}
                using(var w=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters[0]},false,default)){w.Commit();account=w.Proposed;}
                assets=await store.ReadAssetsAsync(account,default);
                var item=new LocalItemTemplate(110,LocalItemKind.Stackable,121,176,ushort.MaxValue,1000,0,1,ushort.MaxValue,new string('A',64));
                var plan=LocalAssetMutations.PlanChange(account,assets,[],[new(item,7,new(0,0))],new(Gold:12345),new("test:rename","{}","{}"));
                using(var w=await store.PrepareGameplayChangeAsync(account,assets,account.Selected!,plan,default)){w.Commit();account=w.ProposedAccount;assets=w.ProposedAssets;}
            }
            async Task Refused(string from,string to)
            {
                try{await store.RenamePlayersAccountAsync(from,to,login,default);}
                catch(InvalidDataException){return;}
                Check.True(false,$"Rename {from} -> {to} must be refused");
            }
            string Triggers(){using var db=new SqliteConnection($"Data Source={path};Pooling=False");db.Open();using var sql=db.CreateCommand();
                sql.CommandText="SELECT group_concat(sql,';') FROM (SELECT sql FROM sqlite_master WHERE type='trigger' ORDER BY name)";return (string)sql.ExecuteScalar()!;}
            string triggers=Triggers();
            var operations=new GmOperationsStore(path);
            operations.AddPickupEvent(PickupSample("alice01"));
            await Refused("alice01","alice02"); // still online
            Check.Equal(1,operations.EventRecords(new(Type:"pickup",Account:"alice01")).Total);
            using(LocalAccountContext.Use("alice01"))await store.ReleaseOwnerAsync(account.OwnerGuid,default);
            await Refused("alice01","bob01");await Refused("alice01","local");await Refused("local","alice02");
            await Refused("alice01","Bad Name");await Refused("nobody01","alice02");
            await store.RenamePlayersAccountAsync("alice01","alice02",login,default);
            Check.Equal("alice02",operations.EventRecords(new(Type:"pickup")).Items.Single().Account);
            Check.Equal(triggers,Triggers());
            Check.Equal(RemoteAccounts.Result.NotFound,logins.Login("alice01","pass-1234",null,false).Result);
            Check.Equal(RemoteAccounts.Result.Ok,logins.Login("alice02","pass-1234",null,false).Result);
            foreach(var current in new[]{store,SqliteStateStore.OpenPlayers(path,System.IO.Path.GetDirectoryName(path)!)})
                using(LocalAccountContext.Use("alice02"))
                {
                    await current.InitializeLocalEntryAsync(default);
                    LocalAccountSnapshot next;
                    using(var w=await current.PrepareLoginAsync(Guid.NewGuid(),default)){w.Commit();next=w.Proposed;}
                    Check.True(next.Characters.Select(c=>(c.Id,c.Name)).SequenceEqual(account.Characters.Select(c=>(c.Id,c.Name))));
                    using(var w=await current.PrepareSaveAsync(next,next with {Phase=LocalEntryPhase.TownReady,Selected=next.Characters[0]},false,default)){w.Commit();next=w.Proposed;}
                    var kept=await current.ReadAssetsAsync(next,default);
                    Check.Equal(assets.Gold,kept.Gold);
                    Check.True(LocalItemRules.All(assets).Select(i=>(i.InstanceId,i.Count)).Order().SequenceEqual(LocalItemRules.All(kept).Select(i=>(i.InstanceId,i.Count)).Order()));
                    await current.ReleaseOwnerAsync(next.OwnerGuid,default);
                }
            await player.Gold(3);
        }
        finally{await store.CheckpointPlayersAsync(default);}
    }

    private static async Task Duplicate()
    {
        string path=await Save("scoped-validate");var player=await Open(path,false);
        void Sql(string text){using var db=new SqliteConnection($"Data Source={path};Pooling=False");db.Open();using var sql=db.CreateCommand();sql.CommandText=text;Check.Equal(1,sql.ExecuteNonQuery());}
        var template=new LocalItemTemplate(110,LocalItemKind.Stackable,121,176,ushort.MaxValue,1000,0,1,ushort.MaxValue,new string('A',64));
        var granted=LocalAssetMutations.PlanChange(player.Account,player.Assets,[],[new(template,2,new(0,0))],new(),new("test:item","{}","{}"));
        using(var write=await player.Store.PrepareGameplayChangeAsync(player.Account,player.Assets,player.Account.Selected!,granted,default))
        {write.Commit();player.Account=write.ProposedAccount;player.Assets=write.ProposedAssets;}
        string uid=LocalItemRules.All(player.Assets).First(row=>row.Template.TemplateId==110).InstanceId.ToString("N");
        // Another account already holds an unfinished staging row: it is not this player's save to reject.
        Sql("PRAGMA ignore_check_constraints=ON;PRAGMA foreign_keys=OFF;"+Copy("s9a1_local_item_assets","s9a1_local_item_assets",new string('1',32),"255"));
        await player.Gold(3);
        // The same identity in another table, held by another account, is still corruption.
        Sql("PRAGMA ignore_check_constraints=ON;PRAGMA foreign_keys=OFF;INSERT INTO s9a1_local_shared_material_assets(account,instance_id,template_json,count,slot,attributes_json,raw119,detail)"
            +$" SELECT 'other',instance_id,template_json,count,363,attributes_json,raw119,detail FROM s9a1_local_item_assets WHERE instance_id='{uid}'");
        bool rejected=false;
        try{await player.Gold(3);}catch(InvalidDataException){rejected=true;}
        Check.True(rejected,"A duplicate identity in another table must reject the save");

        string Copy(string from,string to,string id,string location)
        {
            using var db=new SqliteConnection($"Data Source={path};Pooling=False");db.Open();using var sql=db.CreateCommand();
            sql.CommandText=$"SELECT name FROM pragma_table_info('{from}')";using var rows=sql.ExecuteReader();var names=new List<string>();
            while(rows.Read())names.Add(rows.GetString(0));
            string values=string.Join(',',names.Select(n=>n switch{"account"=>"'other'","instance_id"=>$"'{id}'","location"=>location,"character_id"=>"NULL",_=>n}));
            return $"INSERT INTO {to}({string.Join(',',names)}) SELECT {values} FROM {from} WHERE instance_id='{uid}'";
        }
    }
}
