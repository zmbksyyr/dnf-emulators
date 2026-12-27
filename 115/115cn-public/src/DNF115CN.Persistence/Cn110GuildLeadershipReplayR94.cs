#nullable enable
using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class Cn110GuildR28
{
    public const string LeadershipReplayDdlR94 = """
        CREATE TABLE IF NOT EXISTS cn110_guild_leadership_receipt_r94(
          receipt_id INTEGER PRIMARY KEY AUTOINCREMENT,
          guild_id INTEGER NOT NULL REFERENCES cn110_guild_r28(guild_id) ON DELETE CASCADE,
          source_character INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
          target_character INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
          response TEXT NOT NULL CHECK(length(response) BETWEEN 1 AND 256),
          committed_at INTEGER NOT NULL CHECK(committed_at>=0));
        CREATE INDEX IF NOT EXISTS ix_cn110_guild_leadership_receipt_r94
          ON cn110_guild_leadership_receipt_r94(guild_id,receipt_id DESC);
        """;

    private static bool TryReplayLeadershipR94(SqliteConnection db, SqliteTransaction tx,
        long guild, long source, long target, out string response)
    {
        response = string.Empty;
        if (guild <= 0 || source <= 0 || target <= 0) return false;
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            SELECT r.response
            FROM cn110_guild_leadership_receipt_r94 r
            JOIN cn110_guild_r28 g ON g.guild_id=r.guild_id AND g.leader=r.target_character
            JOIN cn110_guild_member_r28 old ON old.guild_id=r.guild_id AND old.character_id=r.source_character
            WHERE r.guild_id=$guild AND r.source_character=$source AND r.target_character=$target
              AND r.receipt_id=(SELECT max(receipt_id) FROM cn110_guild_leadership_receipt_r94 WHERE guild_id=$guild);
            """;
        q.Parameters.AddWithValue("$guild", guild);
        q.Parameters.AddWithValue("$source", source);
        q.Parameters.AddWithValue("$target", target);
        response = Convert.ToString(q.ExecuteScalar()) ?? string.Empty;
        return response.Length != 0;
    }

    private static void SaveLeadershipReceiptR94(SqliteConnection db, SqliteTransaction tx,
        long guild, long source, long target, string response, long now)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            INSERT INTO cn110_guild_leadership_receipt_r94(
              guild_id,source_character,target_character,response,committed_at)
            VALUES($guild,$source,$target,$response,$now);
            """;
        q.Parameters.AddWithValue("$guild", guild);
        q.Parameters.AddWithValue("$source", source);
        q.Parameters.AddWithValue("$target", target);
        q.Parameters.AddWithValue("$response", response);
        q.Parameters.AddWithValue("$now", now);
        if (q.ExecuteNonQuery() != 1)
            throw new InvalidOperationException("Guild leadership receipt was not persisted");
    }
}
