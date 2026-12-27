#nullable enable
using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class Cn110ParadoxBattleStoreR26
{
    public const string AbandonReplayDdlR98 = """
        CREATE TABLE IF NOT EXISTS cn110_paradox_abandon_receipt_r98(
          account_id INTEGER PRIMARY KEY REFERENCES account(account_id) ON DELETE CASCADE,
          character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
          cell INTEGER NOT NULL CHECK(cell BETWEEN 0 AND 34),
          run_token TEXT NOT NULL CHECK(length(run_token) BETWEEN 34 AND 64),
          response TEXT NOT NULL CHECK(length(response) BETWEEN 1 AND 256),
          committed_at INTEGER NOT NULL CHECK(committed_at>=0));
        """;

    private static bool TryReplayAbandonR98(SqliteConnection db, SqliteTransaction tx,
        long account, long character, out string response)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            SELECT response FROM cn110_paradox_abandon_receipt_r98
            WHERE account_id=$account AND character_id=$character
              AND EXISTS(SELECT 1 FROM cn110_paradox_progress_r26
                         WHERE account_id=$account AND paid_cell=-1 AND token='');
            """;
        q.Parameters.AddWithValue("$account", account);
        q.Parameters.AddWithValue("$character", character);
        response = Convert.ToString(q.ExecuteScalar()) ?? string.Empty;
        return response.Length != 0;
    }

    private static void SaveAbandonReceiptR98(SqliteConnection db, SqliteTransaction tx,
        long account, long character, int cell, string token, string response, long now)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            INSERT INTO cn110_paradox_abandon_receipt_r98(
              account_id,character_id,cell,run_token,response,committed_at)
            VALUES($account,$character,$cell,$token,$response,$now)
            ON CONFLICT(account_id) DO UPDATE SET
              character_id=excluded.character_id,cell=excluded.cell,run_token=excluded.run_token,
              response=excluded.response,committed_at=excluded.committed_at;
            """;
        q.Parameters.AddWithValue("$account", account);
        q.Parameters.AddWithValue("$character", character);
        q.Parameters.AddWithValue("$cell", cell);
        q.Parameters.AddWithValue("$token", token);
        q.Parameters.AddWithValue("$response", response);
        q.Parameters.AddWithValue("$now", now);
        if (q.ExecuteNonQuery() != 1)
            throw new InvalidOperationException("Paradox abandon receipt was not persisted");
    }
}
