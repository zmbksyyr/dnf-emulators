using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class StoreWriteQueueTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Concurrent player writes queue without busy failures or lost updates",Concurrent);
        yield return("Player write queue releases after rollback, cancellation and undisposed commit",Release);
        yield return("Queued player logins leave pooled connections available to readers",QueuedLogins);
        yield return("Player store adds account indexes to existing saves without a schema version change",Indexes);
    }
    private static async Task<SqliteStateStore> Open(string name)
    {
        string folder=Path.Combine(Program.Work,name+"-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        var store=new SqliteStateStore(Path.Combine(folder,"state.db"));await store.InitializeLocalEntryAsync(default);
        using var db=store.NewStoreConnection();await db.OpenAsync();
        using var sql=db.CreateCommand();sql.CommandText="CREATE TABLE probe(n INTEGER NOT NULL);INSERT INTO probe VALUES(0)";sql.ExecuteNonQuery();
        return store;
    }
    private static async Task Add(SqliteStateStore store,int holdMilliseconds,bool commit=true)
    {
        using var db=store.NewStoreConnection();db.DefaultTimeout=2;await db.OpenAsync();
        using var tx=await db.BeginWriteAsync(default);using var sql=db.CreateCommand();sql.Transaction=tx;
        sql.CommandText="SELECT n FROM probe";long n=(long)sql.ExecuteScalar()!;
        await Task.Delay(holdMilliseconds);
        sql.CommandText="UPDATE probe SET n="+(n+1);sql.ExecuteNonQuery();
        if(commit)tx.CommitWrite();
    }
    private static async Task<long> Count(SqliteStateStore store)
    {
        using var db=store.NewStoreConnection();await db.OpenAsync();
        using var sql=db.CreateCommand();sql.CommandText="SELECT n FROM probe";return (long)sql.ExecuteScalar()!;
    }
    private static async Task Concurrent()
    {
        // 80 writers of at least 30 ms need longer than the two-second SQLite timeout: without the queue some fail.
        var store=await Open("write-queue");
        var watch=Stopwatch.StartNew();
        await Task.WhenAll(Enumerable.Range(0,80).Select(_=>Task.Run(()=>Add(store,30))));
        Check.Equal(80L,await Count(store));Console.WriteLine($"WRITE_QUEUE writers=80 totalMs={watch.ElapsedMilliseconds}");
    }
    private static async Task Release()
    {
        var store=await Open("write-release");
        await Add(store,1,commit:false);Check.Equal(0L,await Count(store));
        using(var held=store.NewStoreConnection())
        {
            await held.OpenAsync();using var tx=held.BeginTransaction();
            using var stop=new CancellationTokenSource(50);bool canceled=false;
            using(var waiting=store.NewStoreConnection())
            {
                await waiting.OpenAsync();
                try{using var never=await waiting.BeginWriteAsync(stop.Token);}catch(OperationCanceledException){canceled=true;}
            }
            Check.True(canceled,"A queued writer must observe cancellation");
            // Readers are never queued behind a writer.
            Check.Equal(0L,await Count(store));tx.CommitWrite();
        }
        var watch=Stopwatch.StartNew();await Add(store,1);Check.Equal(1L,await Count(store));
        // The next save may start while the committed connection is still open.
        using(var committed=store.NewStoreConnection())
        {
            await committed.OpenAsync();using var tx=await committed.BeginWriteAsync(default);tx.CommitWrite();
            await Add(store,1);Check.Equal(2L,await Count(store));
        }
        Check.True(watch.Elapsed<TimeSpan.FromSeconds(2),"A canceled waiter must not keep or duplicate the writer turn");
    }
    private static async Task QueuedLogins()
    {
        string folder=Path.Combine(Program.Work,"queued-logins-"+Guid.NewGuid().ToString("N"));
        var store=SqliteStateStore.OpenPlayers(Path.Combine(folder,"players.sqlite3"),folder,reuseConnections:true);
        await store.InitializeLocalEntryAsync(default);
        try
        {
            Guid owner=Guid.NewGuid();
            long epoch;
            using(var login=await store.PrepareLoginAsync(owner,default)){login.Commit();epoch=login.Proposed.Epoch;}
            using(var held=store.NewStoreConnection())
            {
                held.Open();
                using var tx=await held.BeginWriteAsync(default);
                // The only idle connection has a connection-local marker. A queued login must not take it.
                using(var spare=store.NewStoreConnection())
                {
                    spare.Open();using var sql=spare.CreateCommand();
                    sql.CommandText="CREATE TEMP TABLE login_pool_probe(n INTEGER)";sql.ExecuteNonQuery();
                }
                using var cancel=new CancellationTokenSource();
                var logins=Enumerable.Range(0,8).Select(_=>store.PrepareLoginAsync(Guid.NewGuid(),cancel.Token).AsTask()).ToArray();
                try
                {
                    Check.True(logins.All(t=>!t.IsCompleted));
                    using var reader=store.NewStoreConnection();reader.Open();using var probe=reader.CreateCommand();
                    probe.CommandText="SELECT COUNT(*) FROM sqlite_temp_schema WHERE name='login_pool_probe'";
                    long available=(long)probe.ExecuteScalar()!;
                    Console.WriteLine($"LOGIN_POOL queued={logins.Length} spareAvailable={available}");
                    Check.Equal(1L,available);
                    Check.Equal(owner,(await store.ReadLocalEntryAsync(owner,epoch,default)).OwnerGuid);
                }
                finally
                {
                    cancel.Cancel();
                    try{await Task.WhenAll(logins);}catch(OperationCanceledException){}
                    Check.True(logins.All(t=>t.IsCanceled));
                }
                tx.RollbackWrite();
            }
            using var next=await store.PrepareLoginAsync(Guid.NewGuid(),default);
            next.Commit();Check.Equal(epoch+1,next.Proposed.Epoch);
        }
        finally{await store.CheckpointPlayersAsync(default);}
    }
    private static async Task Indexes()
    {
        string folder=Path.Combine(Program.Work,"players-index-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        string path=Path.Combine(folder,"players.sqlite3");
        var first=SqliteStateStore.OpenPlayers(path,folder);await first.InitializeLocalEntryAsync(default);
        string[] kinds=["item","weapon"];
        using(var db=first.NewStoreConnection())
        {
            await db.OpenAsync();using var sql=db.CreateCommand();
            foreach(string kind in kinds)
            {
                sql.CommandText=$"DROP INDEX s9a1_perf_{kind}_inventory; CREATE INDEX s9a1_perf_{kind}_account ON s9a1_local_{kind}_assets(account)";
                sql.ExecuteNonQuery();
            }
        }
        var again=SqliteStateStore.OpenPlayers(path,folder);await again.InitializeLocalEntryAsync(default);
        using var check=again.NewStoreConnection();await check.OpenAsync();using var plan=check.CreateCommand();
        foreach(string kind in kinds)
        {
            plan.CommandText=$"EXPLAIN QUERY PLAN SELECT instance_id FROM s9a1_local_{kind}_assets WHERE account='local' AND (character_id=1 OR location IN (12,44,45))";
            using var rows=plan.ExecuteReader();Check.True(rows.Read());
            Check.True(rows.GetString(3).Contains($"COVERING INDEX s9a1_perf_{kind}_inventory",StringComparison.Ordinal),rows.GetString(3));
        }
    }
}
