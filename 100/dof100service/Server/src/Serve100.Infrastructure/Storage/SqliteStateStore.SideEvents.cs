using Microsoft.Data.Sqlite;
using Serve100.Game;
using Db=Serve100.Infrastructure.Storage.NativeSaveExport.Database;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore:ILocalSideEventsStore
{
    private const string SideDomain="pixel_airship";
    public Task<string?> ReadSideEventsAsync(LocalAccountSnapshot account,CancellationToken token)
        =>ReadActivityAsync(account,(db,uid,_)=>AdventureDoc(db,uid,SideDomain),token);

    // A single account document contains both the public view and all claim counters.
    // A concurrent claim, recommended clear or session takeover invalidates the plan.
    private static void SaveSideEvents(Db sql,string account,string? before,string next)
    {
        var uid=AdventureUid(sql,account);
        if(AdventureDoc(sql,uid,SideDomain)!=before)throw new LocalEntryLeaseException();
        WriteActivityDocument(sql,uid,SideDomain,ActivityDocument(next));
    }

    public async Task SaveSideEventsAsync(LocalAccountSnapshot account,string? previous,string next,CancellationToken token)
    {
        try
        {
            using var db=await OpenLocal(token);
            using var tx=await db.BeginWriteAsync(token);
            BeginPlayersWrite(db,tx);
            var current=await ReadLocalSnapshot(db,tx,token);
            FenceAssets(current,account);
            SaveSideEvents(new Db(db,tx),current.Account,previous,next);
            token.ThrowIfCancellationRequested();
            FlushPlayers(db,tx,token);
            tx.CommitWrite();
        }
        catch(SqliteException e){throw new LocalEntryPersistenceException("SideEventsCommit",e);}
    }

    public ValueTask<IPreparedLocalAssetsWrite> PrepareSideEventsAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot after,string? previous,string next,CancellationToken token)
        =>PrepareGameplayChangeCore(account,before,character,after,null,token,
            onWrite:sql=>SaveSideEvents(sql,account.Account,previous,next));

    private void ApplyAirshipClear(Db sql,long uid,int count)
    {
        if(!LocalFestivalCalendar.Active(2557))return;
        var raw=AdventureDoc(sql,uid,SideDomain);
        if(raw==null)return;
        var updated=LocalSideEvents.RecommendedClear(raw,count,OnlineClock.GetUtcNow());
        if(updated!=raw)WriteActivityDocument(sql,uid,SideDomain,ActivityDocument(updated));
    }
}
