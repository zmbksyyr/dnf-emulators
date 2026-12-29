using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public static class Cn110ClubReminderMembershipR107
{
    // A committed membership is newer authoritative state than either an unread
    // removal row or its reconnect receipt. Clear both generations atomically
    // with the join so an approval performed while the player is offline cannot
    // present a false "removed" notification after the account has rejoined.
    public static void ClearStale(SqliteConnection db, SqliteTransaction tx, long account)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            DELETE FROM cn110_club_reminder_r27 WHERE account_id=$account;
            DELETE FROM cn110_club_reminder_receipt_r106 WHERE account_id=$account;
            """;
        q.Parameters.AddWithValue("$account", account);
        q.ExecuteNonQuery();
    }
}
