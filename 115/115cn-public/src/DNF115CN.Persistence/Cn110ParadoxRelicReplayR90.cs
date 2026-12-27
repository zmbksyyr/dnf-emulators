#nullable enable
using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class Cn110ParadoxStoreR25
{
    public const string RelicReplayDdlR90 = """
        CREATE TABLE IF NOT EXISTS cn110_paradox_relic_receipt_r90(
          account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
          character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
          ticket INTEGER NOT NULL CHECK(ticket BETWEEN 1 AND 2147483647),
          verb TEXT NOT NULL CHECK(verb IN('k','d')),
          held_before TEXT NOT NULL CHECK(length(held_before) BETWEEN 1 AND 32),
          pending_before TEXT NOT NULL CHECK(length(pending_before) BETWEEN 1 AND 32),
          held_after TEXT NOT NULL CHECK(length(held_after) BETWEEN 1 AND 32),
          response TEXT NOT NULL CHECK(length(response) BETWEEN 1 AND 256),
          committed_at INTEGER NOT NULL CHECK(committed_at>=0),
          PRIMARY KEY(account_id,ticket));
        """;

    private static bool TryReplayRelicR90(SqliteConnection db, SqliteTransaction tx,
        long account, long character, char verb, int ticket, out string response)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            SELECT character_id,verb,response
            FROM cn110_paradox_relic_receipt_r90
            WHERE account_id=$account AND ticket=$ticket;
            """;
        q.Parameters.AddWithValue("$account", account);
        q.Parameters.AddWithValue("$ticket", ticket);
        using var row = q.ExecuteReader();
        if (!row.Read())
        {
            response = string.Empty;
            return false;
        }
        response = row.GetInt64(0) == character && row.GetString(1) == verb.ToString()
            ? row.GetString(2)
            : "该遗物选择码已用于另一项选择。";
        return true;
    }

    private static void SaveRelicReceiptR90(SqliteConnection db, SqliteTransaction tx,
        long account, long character, char verb, int ticket, string heldBefore,
        string pendingBefore, string heldAfter, string response, long now)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            INSERT INTO cn110_paradox_relic_receipt_r90(
              account_id,character_id,ticket,verb,held_before,pending_before,held_after,response,committed_at)
            VALUES($account,$character,$ticket,$verb,$heldBefore,$pendingBefore,$heldAfter,$response,$now);
            """;
        q.Parameters.AddWithValue("$account", account);
        q.Parameters.AddWithValue("$character", character);
        q.Parameters.AddWithValue("$ticket", ticket);
        q.Parameters.AddWithValue("$verb", verb.ToString());
        q.Parameters.AddWithValue("$heldBefore", heldBefore);
        q.Parameters.AddWithValue("$pendingBefore", pendingBefore);
        q.Parameters.AddWithValue("$heldAfter", heldAfter);
        q.Parameters.AddWithValue("$response", response);
        q.Parameters.AddWithValue("$now", now);
        if (q.ExecuteNonQuery() != 1)
            throw new InvalidOperationException("Paradox relic selection receipt was not persisted");
    }
}
