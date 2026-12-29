using Microsoft.Data.Sqlite;
using Serve100.Game;

namespace Serve100.Tests;

internal static class ActivityReadTests
{
    internal static async Task PooledReads()
    {
        await using var f=await ActivityFixture.New("activity-reads",(_,inner,_)=>inner,reuseConnections:true);
        var store=f.Store;
        var owner=f.Account;
        try
        {
            // The fixture has a single pooled handle. Count full inventory scans, not elapsed time.
            int scans=0;
            using(var db=store.NewStoreConnection())
            {
                db.Open();
                SQLitePCL.strdelegate_trace trace=(_,sql)=>
                {
                    if(sql.Contains("SELECT instance_id FROM s9a1_local_weapon_assets WHERE account=",StringComparison.Ordinal))
                        scans++;
                };
                SQLitePCL.raw.sqlite3_trace(db.Handle!,trace,null);
            }
            var initial=await store.ReadFestivalAttendanceAsync(owner,default);
            await store.ReadFissureWatcherAsync(owner,default);
            await store.ReadWeeklyMissionAsync(owner,default);
            await store.ReadPeriodConnectionAsync(owner,default);
            await store.ReadSupportAsync(owner,f.Time.Now,default);
            f.Time.Now=f.Time.Now.AddSeconds(45);
            var later=await store.ReadFestivalAttendanceAsync(owner,default);
            Check.Equal(initial.Seconds+45,later.Seconds);
            Check.Equal(1,scans);

            // A write on the same handle advances total_changes without advancing data_version.
            using(var db=store.NewStoreConnection())
            {
                db.Open();
                using var update=db.CreateCommand();
                update.CommandText="UPDATE s9a1_local_entry_characters SET revision=revision+1 WHERE id=$id";
                update.Parameters.AddWithValue("$id",owner.Selected!.Id);
                Check.Equal(1,update.ExecuteNonQuery());
            }
            await Check.ThrowsAsync<LocalEntryLeaseException>(()=>store.ReadWeeklyMissionAsync(owner,default));
            var fresh=await store.ReadLocalEntryAsync(owner.OwnerGuid,owner.Epoch,default);
            await store.ReadWeeklyMissionAsync(fresh,default);

            // A second handle's uncommitted takeover is invisible until it commits.
            using var other=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=f.Path,Pooling=false}.ToString());
            other.Open();
            using var tx=other.BeginTransaction();
            using var command=other.CreateCommand();
            command.Transaction=tx;
            command.CommandText="UPDATE s9a1_local_entry_accounts SET epoch=epoch+1 WHERE account=$account";
            command.Parameters.AddWithValue("$account",fresh.Account);
            Check.Equal(1,command.ExecuteNonQuery());
            int before=scans;
            await store.ReadFissureWatcherAsync(fresh,default);
            Check.Equal(before,scans);
            tx.Commit();
            await Check.ThrowsAsync<LocalEntryLeaseException>(()=>store.ReadFissureWatcherAsync(fresh,default));
        }
        finally{await store.CheckpointPlayersAsync(default);}
    }
}
