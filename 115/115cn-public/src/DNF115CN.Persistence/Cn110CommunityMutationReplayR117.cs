#nullable enable
using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class Cn110GuildR28
{
    public const string CommunityMutationReplayDdlR117 = """
        CREATE TABLE IF NOT EXISTS cn110_guild_mutation_receipt_r117(
          guild_id INTEGER NOT NULL REFERENCES cn110_guild_r28(guild_id) ON DELETE CASCADE,
          actor_character INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
          operation TEXT NOT NULL CHECK(length(operation) BETWEEN 1 AND 16),
          target_character INTEGER NOT NULL DEFAULT 0 CHECK(target_character>=0),
          desired_value TEXT NOT NULL CHECK(length(desired_value)<=64),
          response TEXT NOT NULL CHECK(length(response) BETWEEN 1 AND 256),
          committed_at INTEGER NOT NULL CHECK(committed_at>=0),
          PRIMARY KEY(guild_id,actor_character,operation,target_character,desired_value));
        """;

    private static bool TryReplayGuildMutationR117(SqliteConnection db, SqliteTransaction tx,
        long guild, long actor, string operation, long target, string desired,
        bool currentStateMatches, out string response)
    {
        response = string.Empty;
        if (!currentStateMatches) return false;
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            SELECT response FROM cn110_guild_mutation_receipt_r117
            WHERE guild_id=$guild AND actor_character=$actor AND operation=$operation
              AND target_character=$target AND desired_value=$desired;
            """;
        q.Parameters.AddWithValue("$guild", guild);
        q.Parameters.AddWithValue("$actor", actor);
        q.Parameters.AddWithValue("$operation", operation);
        q.Parameters.AddWithValue("$target", target);
        q.Parameters.AddWithValue("$desired", desired);
        response = Convert.ToString(q.ExecuteScalar()) ?? string.Empty;
        return response.Length != 0;
    }

    private static void SaveGuildMutationR117(SqliteConnection db, SqliteTransaction tx,
        long guild, long actor, string operation, long target, string desired,
        string response, long now)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            INSERT INTO cn110_guild_mutation_receipt_r117(
              guild_id,actor_character,operation,target_character,desired_value,response,committed_at)
            VALUES($guild,$actor,$operation,$target,$desired,$response,$now)
            ON CONFLICT(guild_id,actor_character,operation,target_character,desired_value)
            DO UPDATE SET response=excluded.response,committed_at=excluded.committed_at;
            """;
        q.Parameters.AddWithValue("$guild", guild);
        q.Parameters.AddWithValue("$actor", actor);
        q.Parameters.AddWithValue("$operation", operation);
        q.Parameters.AddWithValue("$target", target);
        q.Parameters.AddWithValue("$desired", desired);
        q.Parameters.AddWithValue("$response", response);
        q.Parameters.AddWithValue("$now", now);
        if (q.ExecuteNonQuery() != 1)
            throw new InvalidOperationException("Guild mutation receipt was not persisted");
    }
}

public static class Cn110ClubMutationReplayR117
{
    public const string Ddl = """
        CREATE TABLE IF NOT EXISTS cn110_club_mutation_receipt_r117(
          account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
          character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
          club_id INTEGER NOT NULL,
          operation TEXT NOT NULL CHECK(length(operation) BETWEEN 1 AND 16),
          target_id INTEGER NOT NULL DEFAULT 0 CHECK(target_id>=0),
          desired_value TEXT NOT NULL CHECK(length(desired_value)<=64),
          response TEXT NOT NULL CHECK(length(response) BETWEEN 1 AND 256),
          committed_at INTEGER NOT NULL CHECK(committed_at>=0),
          PRIMARY KEY(account_id,character_id,club_id,operation,target_id,desired_value));
        """;

    public static bool TryReplay(SqliteConnection db, SqliteTransaction tx,
        long account, long character, long club, string operation, long target,
        string desired, bool currentStateMatches, out string response)
    {
        response = string.Empty;
        if (!currentStateMatches) return false;
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            SELECT response FROM cn110_club_mutation_receipt_r117
            WHERE account_id=$account AND character_id=$character AND club_id=$club
              AND operation=$operation AND target_id=$target AND desired_value=$desired;
            """;
        q.Parameters.AddWithValue("$account", account);
        q.Parameters.AddWithValue("$character", character);
        q.Parameters.AddWithValue("$club", club);
        q.Parameters.AddWithValue("$operation", operation);
        q.Parameters.AddWithValue("$target", target);
        q.Parameters.AddWithValue("$desired", desired);
        response = Convert.ToString(q.ExecuteScalar()) ?? string.Empty;
        return response.Length != 0;
    }

    public static void Save(SqliteConnection db, SqliteTransaction tx,
        long account, long character, long club, string operation, long target,
        string desired, string response, long now)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            INSERT INTO cn110_club_mutation_receipt_r117(
              account_id,character_id,club_id,operation,target_id,desired_value,response,committed_at)
            VALUES($account,$character,$club,$operation,$target,$desired,$response,$now)
            ON CONFLICT(account_id,character_id,club_id,operation,target_id,desired_value)
            DO UPDATE SET response=excluded.response,committed_at=excluded.committed_at;
            """;
        q.Parameters.AddWithValue("$account", account);
        q.Parameters.AddWithValue("$character", character);
        q.Parameters.AddWithValue("$club", club);
        q.Parameters.AddWithValue("$operation", operation);
        q.Parameters.AddWithValue("$target", target);
        q.Parameters.AddWithValue("$desired", desired);
        q.Parameters.AddWithValue("$response", response);
        q.Parameters.AddWithValue("$now", now);
        if (q.ExecuteNonQuery() != 1)
            throw new InvalidOperationException("Club mutation receipt was not persisted");
    }
}
