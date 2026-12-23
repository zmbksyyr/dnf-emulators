using System.Data;
using Microsoft.Data.Sqlite;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore
{
    // SQLite has one writer. Its provider retries a busy BEGIN by sleeping 150 ms at a time and then
    // fails after DefaultTimeout, so concurrent players starve. Queue writers in arrival order first;
    // SQLite still arbitrates other store instances and external processes.
    private readonly SemaphoreSlim _writeQueue=new(1,1);
}

/// <summary>Holds this store's writer turn from an immediate transaction until its commit, rollback or connection disposal.</summary>
internal class StoreConnection(string connectionString,SemaphoreSlim writeQueue):SqliteConnection(connectionString)
{
    private static readonly TimeSpan QueueTimeout=TimeSpan.FromSeconds(10);
    // The provider's pool marks a connection active before recording its owner, and clears the owner before the mark.
    // Another Open that needs a new connection in between reclaims it as leaked, and two players then share one
    // transaction. Taking and returning connections one at a time closes both windows.
    private static readonly object PoolGate=new();
    private int _reserved;

    public override void Open()
    {
        if(State==ConnectionState.Open)return;
        lock(PoolGate)base.Open();
        // A closing WAL connection briefly takes the file lock, which can collide with the next writer's BEGIN.
        // SQLite's own handler retries within milliseconds; the provider alone would sleep 150 ms per collision.
        using var command=CreateCommand();command.CommandText="PRAGMA busy_timeout=1000";command.ExecuteNonQuery();
    }
    internal async ValueTask ReserveWriterAsync(CancellationToken token)
    {
        if(Volatile.Read(ref _reserved)!=0)return;
        if(!await writeQueue.WaitAsync(QueueTimeout,token))throw Busy();
        Volatile.Write(ref _reserved,1);
    }
    public override SqliteTransaction BeginTransaction(IsolationLevel isolationLevel,bool deferred)
    {
        // Synchronous callers did not reserve a turn beforehand.
        if(!deferred&&Volatile.Read(ref _reserved)==0)
        {
            if(!writeQueue.Wait(QueueTimeout))throw Busy();
            Volatile.Write(ref _reserved,1);
        }
        return base.BeginTransaction(isolationLevel,deferred);
    }
    public override void Close(){lock(PoolGate)base.Close();}
    internal void ClearReused(){lock(PoolGate)ClearPool(this);}
    protected override void Dispose(bool disposing)
    {
        // Closing rolls back an unfinished transaction, so the next writer starts after the lock is free.
        try{base.Dispose(disposing);}
        finally{ReleaseWriter();}
    }
    internal void ReleaseWriter(){if(Interlocked.Exchange(ref _reserved,0)!=0)writeQueue.Release();}
    private static SqliteException Busy()=>new("The player store writer queue timed out",5);
}

internal static class StoreWriteQueue
{
    internal static async ValueTask<SqliteTransaction> BeginWriteAsync(this SqliteConnection db,CancellationToken token)
    {
        if(db is StoreConnection store)await store.ReserveWriterAsync(token);
        return db.BeginTransaction();
    }
    // Callers may start the next save before disposing a committed one, so the turn ends with the transaction.
    internal static void CommitWrite(this SqliteTransaction transaction)
    {
        var db=transaction.Connection;transaction.Commit();(db as StoreConnection)?.ReleaseWriter();
    }
    internal static void RollbackWrite(this SqliteTransaction transaction)
    {
        var db=transaction.Connection;transaction.Rollback();(db as StoreConnection)?.ReleaseWriter();
    }
}
