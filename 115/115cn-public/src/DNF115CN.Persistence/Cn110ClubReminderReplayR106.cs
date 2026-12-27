#nullable enable
using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public static class Cn110ClubReminderReplayR106
{
    public const string Ddl = """
        CREATE TABLE IF NOT EXISTS cn110_club_reminder_receipt_r106(
          account_id INTEGER PRIMARY KEY REFERENCES account(account_id) ON DELETE CASCADE,
          removed_at INTEGER NOT NULL CHECK(removed_at>=0),
          response TEXT NOT NULL CHECK(length(response) BETWEEN 1 AND 256),
          recorded_at INTEGER NOT NULL CHECK(recorded_at>=0));
        """;

    public static bool TryTakeOrReplay(SqliteConnection db, SqliteTransaction tx,
        long account, long now, out string response)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.Parameters.AddWithValue("$account", account);
        q.CommandText = "SELECT removed_at FROM cn110_club_reminder_r27 WHERE account_id=$account";
        if (q.ExecuteScalar() is long removedAt)
        {
            const string notice = "游乐会移除提醒：因长期未登录阿拉德游乐会，已从游乐会移除。";
            q.Parameters.AddWithValue("$removed", removedAt);
            q.Parameters.AddWithValue("$response", notice);
            q.Parameters.AddWithValue("$now", now);
            q.CommandText = """
                DELETE FROM cn110_club_reminder_r27
                WHERE account_id=$account AND removed_at=$removed;
                """;
            if (q.ExecuteNonQuery() != 1)
                throw new System.Data.DBConcurrencyException("Club reminder changed while consuming it");
            q.CommandText = """
                INSERT INTO cn110_club_reminder_receipt_r106(account_id,removed_at,response,recorded_at)
                VALUES($account,$removed,$response,$now)
                ON CONFLICT(account_id) DO UPDATE SET
                  removed_at=excluded.removed_at,response=excluded.response,recorded_at=excluded.recorded_at;
                """;
            if (q.ExecuteNonQuery() != 1)
                throw new InvalidOperationException("Club reminder receipt was not persisted");
            response = notice;
            return true;
        }

        q.CommandText = "SELECT response FROM cn110_club_reminder_receipt_r106 WHERE account_id=$account";
        if (q.ExecuteScalar() is string replayed)
        {
            response = replayed;
            return true;
        }
        response = string.Empty;
        return false;
    }

    // A different successful club action proves the client progressed beyond the
    // reminder response, so its reconnect receipt no longer needs to be retained.
    public static void Acknowledge(SqliteConnection db, SqliteTransaction tx, long account)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = "DELETE FROM cn110_club_reminder_receipt_r106 WHERE account_id=$account";
        q.Parameters.AddWithValue("$account", account);
        q.ExecuteNonQuery();
    }
}
