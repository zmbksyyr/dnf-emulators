#nullable enable
using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class Cn110GuildR28
{
    public const string KickReplayDdlR96 = """
        CREATE TABLE IF NOT EXISTS cn110_guild_kick_receipt_r96(
          guild_id INTEGER NOT NULL REFERENCES cn110_guild_r28(guild_id) ON DELETE CASCADE,
          actor_character INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
          target_character INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
          response TEXT NOT NULL CHECK(length(response) BETWEEN 1 AND 256),
          committed_at INTEGER NOT NULL CHECK(committed_at>=0),
          PRIMARY KEY(guild_id,target_character));
        """;

    private static bool TryReplayKickR96(SqliteConnection db, SqliteTransaction tx,
        long guild, long actor, long target, out string response)
    {
        response = string.Empty;
        if (guild <= 0 || actor <= 0 || target <= 0) return false;
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            SELECT response FROM cn110_guild_kick_receipt_r96 r
            WHERE guild_id=$guild AND actor_character=$actor AND target_character=$target
              AND NOT EXISTS(SELECT 1 FROM cn110_guild_member_r28 WHERE character_id=$target);
            """;
        q.Parameters.AddWithValue("$guild", guild);
        q.Parameters.AddWithValue("$actor", actor);
        q.Parameters.AddWithValue("$target", target);
        response = Convert.ToString(q.ExecuteScalar()) ?? string.Empty;
        return response.Length != 0;
    }

    private static void SaveKickReceiptR96(SqliteConnection db, SqliteTransaction tx,
        long guild, long actor, long target, string response, long now)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            INSERT INTO cn110_guild_kick_receipt_r96(
              guild_id,actor_character,target_character,response,committed_at)
            VALUES($guild,$actor,$target,$response,$now)
            ON CONFLICT(guild_id,target_character) DO UPDATE SET
              actor_character=excluded.actor_character,response=excluded.response,committed_at=excluded.committed_at;
            """;
        q.Parameters.AddWithValue("$guild", guild);
        q.Parameters.AddWithValue("$actor", actor);
        q.Parameters.AddWithValue("$target", target);
        q.Parameters.AddWithValue("$response", response);
        q.Parameters.AddWithValue("$now", now);
        if (q.ExecuteNonQuery() != 1)
            throw new InvalidOperationException("Guild kick receipt was not persisted");
    }
}
