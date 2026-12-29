#nullable enable
using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class Cn110MineWeekStoreR33
{
    public const string EntryReplayDdlR103 = """
        CREATE TABLE IF NOT EXISTS cn110_mine_entry_receipt_r103(
          account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
          tier INTEGER NOT NULL CHECK(tier BETWEEN 1 AND 3),
          character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
          week INTEGER NOT NULL,
          cleared INTEGER NOT NULL CHECK(cleared BETWEEN 0 AND 3),
          token TEXT NOT NULL CHECK(length(token)=32),
          committed_at INTEGER NOT NULL CHECK(committed_at>=0),
          PRIMARY KEY(account_id,tier));
        """;

    private static bool TryReplayEntryR103(SqliteConnection db, SqliteTransaction tx,
        long account, long character, int week, int tier, int cleared, out Guid token)
    {
        token = default;
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            SELECT r.token FROM cn110_mine_entry_receipt_r103 r
            JOIN cn110_mine_week_r33 p
              ON p.account_id=r.account_id AND p.tier=r.tier AND p.week=r.week
             AND p.cleared=r.cleared AND p.token=r.token
            WHERE r.account_id=$account AND r.tier=$tier
              AND r.character_id=$character AND r.week=$week AND r.cleared=$cleared
              AND EXISTS(SELECT 1 FROM character c
                         WHERE c.account_id=r.account_id AND c.character_id=r.character_id);
            """;
        q.Parameters.AddWithValue("$account", account);
        q.Parameters.AddWithValue("$character", character);
        q.Parameters.AddWithValue("$week", week);
        q.Parameters.AddWithValue("$tier", tier);
        q.Parameters.AddWithValue("$cleared", cleared);
        string value = Convert.ToString(q.ExecuteScalar()) ?? string.Empty;
        return Guid.TryParseExact(value, "N", out token);
    }

    private static void SaveEntryReceiptR103(SqliteConnection db, SqliteTransaction tx,
        long account, long character, int week, int tier, int cleared, Guid token, long now)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            INSERT INTO cn110_mine_entry_receipt_r103(
              account_id,tier,character_id,week,cleared,token,committed_at)
            VALUES($account,$tier,$character,$week,$cleared,$token,$now)
            ON CONFLICT(account_id,tier) DO UPDATE SET
              character_id=excluded.character_id,week=excluded.week,
              cleared=excluded.cleared,token=excluded.token,committed_at=excluded.committed_at;
            """;
        q.Parameters.AddWithValue("$account", account);
        q.Parameters.AddWithValue("$character", character);
        q.Parameters.AddWithValue("$week", week);
        q.Parameters.AddWithValue("$tier", tier);
        q.Parameters.AddWithValue("$cleared", cleared);
        q.Parameters.AddWithValue("$token", token.ToString("N"));
        q.Parameters.AddWithValue("$now", now);
        if (q.ExecuteNonQuery() != 1)
            throw new InvalidOperationException("Mine entry receipt was not persisted");
    }
}
