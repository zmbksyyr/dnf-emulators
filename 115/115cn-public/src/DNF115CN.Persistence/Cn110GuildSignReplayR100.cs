#nullable enable
using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class Cn110GuildR28
{
    public const string SignReplayDdlR100 = """
        CREATE TABLE IF NOT EXISTS cn110_guild_sign_receipt_r100(
          character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
          guild_id INTEGER NOT NULL REFERENCES cn110_guild_r28(guild_id) ON DELETE CASCADE,
          sign_day TEXT NOT NULL CHECK(length(sign_day)=10),
          response TEXT NOT NULL CHECK(length(response) BETWEEN 1 AND 256),
          committed_at INTEGER NOT NULL CHECK(committed_at>=0),
          PRIMARY KEY(character_id,sign_day));
        """;

    private static bool TryReplaySignR100(SqliteConnection db, SqliteTransaction tx,
        long character, long guild, string day, out string response)
    {
        response = string.Empty;
        if (character <= 0 || guild <= 0 || day.Length != 10) return false;
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            SELECT r.response FROM cn110_guild_sign_receipt_r100 r
            JOIN cn110_guild_member_r28 m
              ON m.character_id=r.character_id AND m.guild_id=r.guild_id
             AND m.sign_day=r.sign_day
            WHERE r.character_id=$character AND r.guild_id=$guild AND r.sign_day=$day;
            """;
        q.Parameters.AddWithValue("$character", character);
        q.Parameters.AddWithValue("$guild", guild);
        q.Parameters.AddWithValue("$day", day);
        response = Convert.ToString(q.ExecuteScalar()) ?? string.Empty;
        return response.Length != 0;
    }

    private static void SaveSignReceiptR100(SqliteConnection db, SqliteTransaction tx,
        long character, long guild, string day, string response, long now)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            INSERT INTO cn110_guild_sign_receipt_r100(
              character_id,guild_id,sign_day,response,committed_at)
            VALUES($character,$guild,$day,$response,$now)
            ON CONFLICT(character_id,sign_day) DO UPDATE SET
              guild_id=excluded.guild_id,response=excluded.response,
              committed_at=excluded.committed_at;
            """;
        q.Parameters.AddWithValue("$character", character);
        q.Parameters.AddWithValue("$guild", guild);
        q.Parameters.AddWithValue("$day", day);
        q.Parameters.AddWithValue("$response", response);
        q.Parameters.AddWithValue("$now", now);
        if (q.ExecuteNonQuery() != 1)
            throw new InvalidOperationException("Guild sign receipt was not persisted");
    }
}
