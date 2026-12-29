#nullable enable
using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class Cn110GuildR28
{
    public const string LeaveReplayDdlR95 = """
        CREATE TABLE IF NOT EXISTS cn110_guild_leave_receipt_r95(
          account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
          character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,
          guild_id INTEGER NOT NULL CHECK(guild_id>0),
          left_day TEXT NOT NULL CHECK(length(left_day)=10),
          until_day TEXT NOT NULL CHECK(length(until_day)=10),
          response TEXT NOT NULL CHECK(length(response) BETWEEN 1 AND 256),
          committed_at INTEGER NOT NULL CHECK(committed_at>=0));
        """;

    private static bool TryReplayLeaveR95(SqliteConnection db, SqliteTransaction tx,
        long account, long character, long currentGuild, string currentDay, out string response)
    {
        response = string.Empty;
        if (currentGuild != 0) return false;
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            SELECT r.response
            FROM cn110_guild_leave_receipt_r95 r
            JOIN cn110_guild_wait_r28 w ON w.character_id=r.character_id AND w.until_day=r.until_day
            WHERE r.account_id=$account AND r.character_id=$character AND r.until_day>$day;
            """;
        q.Parameters.AddWithValue("$account", account);
        q.Parameters.AddWithValue("$character", character);
        q.Parameters.AddWithValue("$day", currentDay);
        response = Convert.ToString(q.ExecuteScalar()) ?? string.Empty;
        return response.Length != 0;
    }

    private static void SaveLeaveReceiptR95(SqliteConnection db, SqliteTransaction tx,
        long account, long character, long guild, string day, string untilDay, string response, long now)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            INSERT INTO cn110_guild_leave_receipt_r95(
              account_id,character_id,guild_id,left_day,until_day,response,committed_at)
            VALUES($account,$character,$guild,$day,$until,$response,$now)
            ON CONFLICT(character_id) DO UPDATE SET
              account_id=excluded.account_id,guild_id=excluded.guild_id,left_day=excluded.left_day,
              until_day=excluded.until_day,response=excluded.response,committed_at=excluded.committed_at;
            """;
        q.Parameters.AddWithValue("$account", account);
        q.Parameters.AddWithValue("$character", character);
        q.Parameters.AddWithValue("$guild", guild);
        q.Parameters.AddWithValue("$day", day);
        q.Parameters.AddWithValue("$until", untilDay);
        q.Parameters.AddWithValue("$response", response);
        q.Parameters.AddWithValue("$now", now);
        if (q.ExecuteNonQuery() != 1)
            throw new InvalidOperationException("Guild leave receipt was not persisted");
    }
}
