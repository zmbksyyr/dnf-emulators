#nullable enable
using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class Cn110GuildR28
{
    public const string FoundingReplayDdlR92 = """
        CREATE TABLE IF NOT EXISTS cn110_guild_founding_receipt_r92(
          guild_id INTEGER PRIMARY KEY REFERENCES cn110_guild_r28(guild_id) ON DELETE CASCADE,
          account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
          character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
          supporter_id INTEGER NOT NULL CHECK(supporter_id>0),
          name TEXT NOT NULL COLLATE NOCASE CHECK(length(name) BETWEEN 1 AND 32),
          fee INTEGER NOT NULL CHECK(fee>0),
          response TEXT NOT NULL CHECK(length(response) BETWEEN 1 AND 256),
          committed_at INTEGER NOT NULL CHECK(committed_at>=0),
          UNIQUE(account_id,character_id,guild_id));
        """;

    private static bool TryReplayFoundingR92(SqliteConnection db, SqliteTransaction tx,
        long account, long character, long currentGuild, out string response)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            SELECT response FROM cn110_guild_founding_receipt_r92
            WHERE guild_id=$guild AND account_id=$account AND character_id=$character
              AND EXISTS(SELECT 1 FROM cn110_guild_member_r28
                         WHERE guild_id=$guild AND character_id=$character)
              AND EXISTS(SELECT 1 FROM cn110_guild_r28
                         WHERE guild_id=$guild AND leader=$character);
            """;
        q.Parameters.AddWithValue("$guild", currentGuild);
        q.Parameters.AddWithValue("$account", account);
        q.Parameters.AddWithValue("$character", character);
        response = Convert.ToString(q.ExecuteScalar()) ?? string.Empty;
        return response.Length != 0;
    }

    private static void SaveFoundingReceiptR92(SqliteConnection db, SqliteTransaction tx,
        long account, long character, long supporter, long guild, string name, long fee,
        string response, long now)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            INSERT INTO cn110_guild_founding_receipt_r92(
              guild_id,account_id,character_id,supporter_id,name,fee,response,committed_at)
            VALUES($guild,$account,$character,$supporter,$name,$fee,$response,$now);
            """;
        q.Parameters.AddWithValue("$guild", guild);
        q.Parameters.AddWithValue("$account", account);
        q.Parameters.AddWithValue("$character", character);
        q.Parameters.AddWithValue("$supporter", supporter);
        q.Parameters.AddWithValue("$name", name);
        q.Parameters.AddWithValue("$fee", fee);
        q.Parameters.AddWithValue("$response", response);
        q.Parameters.AddWithValue("$now", now);
        if (q.ExecuteNonQuery() != 1)
            throw new InvalidOperationException("Guild founding receipt was not persisted");
    }
}
