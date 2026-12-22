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
    private static async Task Indexes()
    {
        string folder=Path.Combine(Program.Work,"players-index-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        string path=Path.Combine(folder,"players.sqlite3");
        var first=SqliteStateStore.OpenPlayers(path,folder);await first.InitializeLocalEntryAsync(default);
        string[] names=["s9a1_perf_item_account","s9a1_perf_weapon_account"];
        using(var db=first.NewStoreConnection())
        {
            await db.OpenAsync();using var sql=db.CreateCommand();
            foreach(string name in names){sql.CommandText="DROP INDEX "+name;sql.ExecuteNonQuery();}
        }
        var again=SqliteStateStore.OpenPlayers(path,folder);await again.InitializeLocalEntryAsync(default);
        using var check=again.NewStoreConnection();await check.OpenAsync();using var plan=check.CreateCommand();
        plan.CommandText="EXPLAIN QUERY PLAN SELECT instance_id FROM s9a1_local_item_assets WHERE account='local' AND (character_id=1 OR location IN (12,44,45))";
        using var rows=plan.ExecuteReader();Check.True(rows.Read());Check.True(rows.GetString(3).Contains(names[0],StringComparison.Ordinal),rows.GetString(3));
    }
}
