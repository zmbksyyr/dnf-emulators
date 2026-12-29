#nullable enable
using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class Cn110PlayTasksR28
{
    public const string RadiantPathReplayDdlR78 = """
        CREATE TABLE IF NOT EXISTS cn110_path_receipt_r78(
          account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
          character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
          operation TEXT NOT NULL CHECK(length(operation) BETWEEN 4 AND 32),
          ticket TEXT NOT NULL CHECK(length(ticket) BETWEEN 5 AND 64),
          response TEXT NOT NULL CHECK(length(response) BETWEEN 1 AND 256),
          gold_changed INTEGER NOT NULL CHECK(gold_changed IN (0,1)),
          recorded_at INTEGER NOT NULL CHECK(recorded_at>=0),
          PRIMARY KEY(account_id,character_id,operation,ticket));
        """;

    private static string RadiantPathOperationR78(PlayTaskCommandR28 cmd) =>
        cmd.Verb == "path-go" ? $"path-go:{cmd.Slot}" : cmd.Verb;

    private static bool TryReplayRadiantPathR78(SqliteConnection db, SqliteTransaction tx,
        long account, long character, PlayTaskCommandR28 cmd,
        out (string Text, bool GoldChanged) receipt)
    {
        receipt = default;
        if (cmd.Verb is not ("path-go" or "path-fast" or "path-take") ||
            string.IsNullOrEmpty(cmd.Ticket)) return false;
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            SELECT response,gold_changed FROM cn110_path_receipt_r78
            WHERE account_id=$account AND character_id=$character
              AND operation=$operation AND ticket=$ticket;
            """;
        q.Parameters.AddWithValue("$account", account);
        q.Parameters.AddWithValue("$character", character);
        q.Parameters.AddWithValue("$operation", RadiantPathOperationR78(cmd));
        q.Parameters.AddWithValue("$ticket", cmd.Ticket);
        using var reader = q.ExecuteReader();
        if (!reader.Read()) return false;
        receipt = (reader.GetString(0), reader.GetInt32(1) != 0);
        return true;
    }

    private static void SaveRadiantPathReceiptR78(SqliteConnection db, SqliteTransaction tx,
        long account, long character, PlayTaskCommandR28 cmd, string response,
        bool goldChanged, long now)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            INSERT INTO cn110_path_receipt_r78(
              account_id,character_id,operation,ticket,response,gold_changed,recorded_at)
            VALUES($account,$character,$operation,$ticket,$response,$gold,$now);
            """;
        q.Parameters.AddWithValue("$account", account);
        q.Parameters.AddWithValue("$character", character);
        q.Parameters.AddWithValue("$operation", RadiantPathOperationR78(cmd));
        q.Parameters.AddWithValue("$ticket", cmd.Ticket);
        q.Parameters.AddWithValue("$response", response);
        q.Parameters.AddWithValue("$gold", goldChanged ? 1 : 0);
        q.Parameters.AddWithValue("$now", now);
        if (q.ExecuteNonQuery() != 1)
            throw new InvalidOperationException("Radiant path receipt was not persisted");
    }
}
