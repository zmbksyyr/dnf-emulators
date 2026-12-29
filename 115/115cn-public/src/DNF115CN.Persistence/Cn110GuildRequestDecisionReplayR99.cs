#nullable enable
using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class Cn110GuildR28
{
    public const string RequestDecisionReplayDdlR99 = """
        CREATE TABLE IF NOT EXISTS cn110_guild_request_decision_receipt_r99(
          guild_id INTEGER NOT NULL REFERENCES cn110_guild_r28(guild_id) ON DELETE CASCADE,
          target_character INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
          actor_character INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
          operation TEXT NOT NULL CHECK(operation IN('cancel','decline','deny')),
          response TEXT NOT NULL CHECK(length(response) BETWEEN 1 AND 256),
          committed_at INTEGER NOT NULL CHECK(committed_at>=0),
          PRIMARY KEY(guild_id,target_character,operation));
        """;

    private static bool TryReplayRequestDecisionR99(SqliteConnection db, SqliteTransaction tx,
        long guild, long target, long actor, string operation, out string response)
    {
        response = string.Empty;
        if (guild <= 0 || target <= 0 || actor <= 0) return false;
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            SELECT r.response FROM cn110_guild_request_decision_receipt_r99 r
            WHERE r.guild_id=$guild AND r.target_character=$target
              AND r.actor_character=$actor AND r.operation=$operation
              AND NOT EXISTS(
                SELECT 1 FROM cn110_guild_request_r28 x
                WHERE x.guild_id=r.guild_id AND x.character_id=r.target_character)
              AND NOT EXISTS(
                SELECT 1 FROM cn110_guild_member_r28 m
                WHERE m.character_id=r.target_character);
            """;
        q.Parameters.AddWithValue("$guild", guild);
        q.Parameters.AddWithValue("$target", target);
        q.Parameters.AddWithValue("$actor", actor);
        q.Parameters.AddWithValue("$operation", operation);
        response = Convert.ToString(q.ExecuteScalar()) ?? string.Empty;
        return response.Length != 0;
    }

    private static void SaveRequestDecisionR99(SqliteConnection db, SqliteTransaction tx,
        long guild, long target, long actor, string operation, string response, long now)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            INSERT INTO cn110_guild_request_decision_receipt_r99(
              guild_id,target_character,actor_character,operation,response,committed_at)
            VALUES($guild,$target,$actor,$operation,$response,$now)
            ON CONFLICT(guild_id,target_character,operation) DO UPDATE SET
              actor_character=excluded.actor_character,response=excluded.response,
              committed_at=excluded.committed_at;
            """;
        q.Parameters.AddWithValue("$guild", guild);
        q.Parameters.AddWithValue("$target", target);
        q.Parameters.AddWithValue("$actor", actor);
        q.Parameters.AddWithValue("$operation", operation);
        q.Parameters.AddWithValue("$response", response);
        q.Parameters.AddWithValue("$now", now);
        if (q.ExecuteNonQuery() != 1)
            throw new InvalidOperationException("Guild request decision receipt was not persisted");
    }

    private static void ClearRequestDecisionR99(SqliteConnection db, SqliteTransaction tx,
        long guild, long target, bool invite)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = invite
            ? "DELETE FROM cn110_guild_request_decision_receipt_r99 WHERE guild_id=$guild AND target_character=$target AND operation='decline'"
            : "DELETE FROM cn110_guild_request_decision_receipt_r99 WHERE guild_id=$guild AND target_character=$target AND operation IN('cancel','deny')";
        q.Parameters.AddWithValue("$guild", guild);
        q.Parameters.AddWithValue("$target", target);
        q.ExecuteNonQuery();
    }
}
