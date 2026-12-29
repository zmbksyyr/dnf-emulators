using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public static class Cn110ClubBaselineRewardR108
{
    // Rank zero is PVF-authored at zero honour. Keep a baseline progress row for
    // every committed member so the existing automatic tier-delivery path can
    // issue it before the first sign. Empty last_day remains strictly before
    // every yyyy-MM-dd business day and therefore does not consume that sign.
    public static void EnsurePersonal(SqliteConnection db, SqliteTransaction tx, long account)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            INSERT OR IGNORE INTO cn110_club_personal_r26(account_id,last_day,honor)
            VALUES($account,'',0);
            """;
        q.Parameters.AddWithValue("$account", account);
        q.ExecuteNonQuery();
    }
}
