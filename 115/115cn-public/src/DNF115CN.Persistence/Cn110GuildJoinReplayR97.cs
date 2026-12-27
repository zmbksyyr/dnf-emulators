#nullable enable
using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class Cn110GuildR28
{
    public const string JoinReplayDdlR97 = """
        CREATE TABLE IF NOT EXISTS cn110_guild_join_receipt_r97(
          joined_character INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,
          guild_id INTEGER NOT NULL REFERENCES cn110_guild_r28(guild_id) ON DELETE CASCADE,
          actor_character INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
          operation TEXT NOT NULL CHECK(operation IN('apply','accept','approve')),
          response TEXT NOT NULL CHECK(length(response) BETWEEN 1 AND 256),
          committed_at INTEGER NOT NULL CHECK(committed_at>=0));
        """;

    private static bool TryReplayJoinR97(SqliteConnection db, SqliteTransaction tx,
        long joined, long guild, long actor, string operation, out string response)
    {
        response = string.Empty;
        if (joined <= 0 || guild <= 0 || actor <= 0) return false;
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            SELECT r.response FROM cn110_guild_join_receipt_r97 r
            JOIN cn110_guild_member_r28 m ON m.character_id=r.joined_character AND m.guild_id=r.guild_id
            WHERE r.joined_character=$joined AND r.guild_id=$guild
              AND r.actor_character=$actor AND r.operation=$operation;
            """;
        q.Parameters.AddWithValue("$joined", joined);
        q.Parameters.AddWithValue("$guild", guild);
        q.Parameters.AddWithValue("$actor", actor);
        q.Parameters.AddWithValue("$operation", operation);
        response = Convert.ToString(q.ExecuteScalar()) ?? string.Empty;
        return response.Length != 0;
    }

    private static void SaveJoinReceiptR97(SqliteConnection db, SqliteTransaction tx,
        long joined, long guild, long actor, string operation, string response, long now)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            INSERT INTO cn110_guild_join_receipt_r97(
              joined_character,guild_id,actor_character,operation,response,committed_at)
            VALUES($joined,$guild,$actor,$operation,$response,$now)
            ON CONFLICT(joined_character) DO UPDATE SET
              guild_id=excluded.guild_id,actor_character=excluded.actor_character,
              operation=excluded.operation,response=excluded.response,committed_at=excluded.committed_at;
            """;
        q.Parameters.AddWithValue("$joined", joined);
        q.Parameters.AddWithValue("$guild", guild);
        q.Parameters.AddWithValue("$actor", actor);
        q.Parameters.AddWithValue("$operation", operation);
        q.Parameters.AddWithValue("$response", response);
        q.Parameters.AddWithValue("$now", now);
        if (q.ExecuteNonQuery() != 1)
            throw new InvalidOperationException("Guild join receipt was not persisted");
    }
}
