#nullable enable
using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class Cn110GuildR28
{
    public const string DisbandReplayDdlR93 = """
        CREATE TABLE IF NOT EXISTS cn110_guild_disband_receipt_r93(
          account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
          character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
          guild_id INTEGER NOT NULL CHECK(guild_id>0),
          guild_name TEXT NOT NULL COLLATE NOCASE CHECK(length(guild_name) BETWEEN 1 AND 32),
          response TEXT NOT NULL CHECK(length(response) BETWEEN 1 AND 256),
          committed_at INTEGER NOT NULL CHECK(committed_at>=0),
          PRIMARY KEY(account_id,character_id,guild_id));
        """;

    private static bool TryReplayDisbandR93(SqliteConnection db, SqliteTransaction tx,
        long account, long character, long currentGuild, long requestedGuild, out string response)
    {
        response = string.Empty;
        if (currentGuild != 0 || requestedGuild <= 0) return false;
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            SELECT response FROM cn110_guild_disband_receipt_r93
            WHERE account_id=$account AND character_id=$character AND guild_id=$guild;
            """;
        q.Parameters.AddWithValue("$account", account);
        q.Parameters.AddWithValue("$character", character);
        q.Parameters.AddWithValue("$guild", requestedGuild);
        response = Convert.ToString(q.ExecuteScalar()) ?? string.Empty;
        return response.Length != 0;
    }

    private static void SaveDisbandReceiptR93(SqliteConnection db, SqliteTransaction tx,
        long account, long character, long guild, string name, string response, long now)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            INSERT INTO cn110_guild_disband_receipt_r93(
              account_id,character_id,guild_id,guild_name,response,committed_at)
            VALUES($account,$character,$guild,$name,$response,$now);
            """;
        q.Parameters.AddWithValue("$account", account);
        q.Parameters.AddWithValue("$character", character);
        q.Parameters.AddWithValue("$guild", guild);
        q.Parameters.AddWithValue("$name", name);
        q.Parameters.AddWithValue("$response", response);
        q.Parameters.AddWithValue("$now", now);
        if (q.ExecuteNonQuery() != 1)
            throw new InvalidOperationException("Guild disband receipt was not persisted");
    }
}
