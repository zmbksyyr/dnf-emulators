#nullable enable
using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class SqliteWindowActivityStore
{
    // [SERVER_POLICY] Each unique, committed use is exactly one point. The ledger is the balance:
    // do not replace the state of another event edition or give the 4180 participation ticket credit.
    private const string StudyEdition="local-cn562170-study-490025699-v1";
    private const string ClearReward="clear:9607:once";
    public static bool CreditStudy(SqliteConnection db,SqliteTransaction tx,long account,long character,
        long instance,string operation,long now)
    {
        if(instance<=0 || !operation.StartsWith("use:",StringComparison.Ordinal) || operation.Length>200)return false;
        using var q=db.CreateCommand();q.Transaction=tx;
        q.CommandText="INSERT INTO account_activity_event_progress(account_id,event_id,edition,record_key,fingerprint,created_at) "+
            "SELECT $a,4180,$e,$k,$f,$t WHERE EXISTS(SELECT 1 FROM character WHERE account_id=$a AND character_id=$c AND tutorial_completed=1) "+
            "ON CONFLICT(account_id,event_id,edition,record_key) DO NOTHING";
        q.Parameters.AddWithValue("$a",account);q.Parameters.AddWithValue("$e",StudyEdition);q.Parameters.AddWithValue("$k",operation);
        q.Parameters.AddWithValue("$c",character);q.Parameters.AddWithValue("$t",now);
        q.Parameters.AddWithValue("$f",FormattableString.Invariant($"item:490025699:{character}:{instance}:+1"));
        return q.ExecuteNonQuery()==1;
    }
    public sealed partial class Session
    {
        private const string Entries="FROM account_activity_event_progress WHERE account_id=$p0 AND event_id=4180 AND edition=$p1 ";
        public (int Points,bool Claimed,bool Eligible) StudyStatus()
        {
            long account=Account();
            int points=Count("SELECT COUNT(*) "+Entries+"AND substr(record_key,1,4)='use:'",account,StudyEdition);
            bool claimed=Count("SELECT COUNT(*) "+Entries+"AND record_key=$p2",account,StudyEdition,ClearReward)==1;
            bool eligible=Count("SELECT EXISTS(SELECT 1 FROM character_dungeon_run WHERE character_id=$c AND dungeon_id=9607)")==1;
            return (points,claimed,eligible);
        }
        public bool MarkStudyReward(long now)=>Change(
            "INSERT INTO account_activity_event_progress(account_id,event_id,edition,record_key,fingerprint,created_at) "+
            "SELECT $p0,4180,$p1,$p2,'9607:'||$c||':'||run_id,$p3 FROM character_dungeon_run WHERE character_id=$c AND dungeon_id=9607 "+
            "ORDER BY run_id LIMIT 1 ON CONFLICT(account_id,event_id,edition,record_key) DO NOTHING",Account(),StudyEdition,ClearReward,now)==1;
    }
}
