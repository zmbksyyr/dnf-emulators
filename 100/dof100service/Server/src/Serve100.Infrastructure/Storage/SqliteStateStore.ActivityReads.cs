using System.Runtime.CompilerServices;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Db=Serve100.Infrastructure.Storage.NativeSaveExport.Database;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore
{
    // One validated account per live session snapshot. Never retain a physical connection
    // or cache the activity documents, which depend on the clock and current switches.
    private sealed record ActivityRead(WeakReference<SQLitePCL.sqlite3> Handle,long Version,long Changes,LocalAccountSnapshot Snapshot);
    private readonly ConditionalWeakTable<LocalAccountSnapshot,ActivityRead> _activityReads=new();

    private async ValueTask<(long Uid,LocalAccountSnapshot Account)> ReadActivityOwner(
        SqliteConnection db,SqliteTransaction tx,Db sql,LocalAccountSnapshot expected,CancellationToken token,bool allowRoster=false,bool document=false)
    {
        void Validate(LocalAccountSnapshot actual)
        {
            // EV387 can also be requested after C8, before a character has been selected.
            if(document||allowRoster&&expected is {Phase:LocalEntryPhase.CharacterList,Selected:null})Fence(actual,expected);
            else FenceAssets(actual,expected);
        }

        // This first SELECT pins the WAL snapshot before either change counter is read.
        string account=LocalAccountContext.Current;
        long uid=AdventureUid(sql,account);
        if(_reusedConnectionString==null)
        {
            var current=await ReadLocalSnapshot(db,tx,token);
            Validate(current);
            return (uid,current);
        }

        // data_version covers commits by other handles. total_changes covers this
        // pooled handle's own writes, which do not advance its data_version.
        long version=(long)sql.Value("PRAGMA main.data_version")!;
        long changes=(long)sql.Value("SELECT total_changes()")!;
        if(_activityReads.TryGetValue(expected,out var last)&&last.Snapshot.Account==account
            &&last.Handle.TryGetTarget(out var handle)&&ReferenceEquals(handle,db.Handle)
            &&last.Version==version&&last.Changes==changes)
        {
            Validate(last.Snapshot);
            return (uid,last.Snapshot);
        }
        var snapshot=await ReadLocalSnapshot(db,tx,token);
        Validate(snapshot);
        _activityReads.AddOrUpdate(expected,new(new(db.Handle!),version,changes,snapshot));
        return (uid,snapshot);
    }
}
