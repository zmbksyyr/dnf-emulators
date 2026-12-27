using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public static class Cn110ClubBaselineRecoveryR110
{
    public static bool EnsureForCurrentMember(SqliteConnection db, SqliteTransaction tx, long account)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = "SELECT EXISTS(SELECT 1 FROM cn110_club_member_r26 WHERE account_id=$account)";
        q.Parameters.AddWithValue("$account", account);
        if (Convert.ToInt64(q.ExecuteScalar()) != 1) return false;
        Cn110ClubBaselineRewardR108.EnsurePersonal(db, tx, account);
        return true;
    }
}
