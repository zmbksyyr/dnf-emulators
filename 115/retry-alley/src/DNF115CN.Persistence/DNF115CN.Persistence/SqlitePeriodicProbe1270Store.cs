#nullable enable
using System;
using System.IO;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

/// <summary>Durable receipt of the current client's empty periodic C1270 probe.</summary>
public sealed class SqlitePeriodicProbe1270Store(SqliteConnectionFactory factory)
{
    public const string Schema = """
CREATE TABLE IF NOT EXISTS client_periodic_probe_1270(
 account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
 character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,
 received_count INTEGER NOT NULL CHECK(received_count BETWEEN 1 AND 2147483647),
 first_seen_ms INTEGER NOT NULL CHECK(first_seen_ms>=0),
 last_seen_ms INTEGER NOT NULL CHECK(last_seen_ms>=first_seen_ms));
""";

    public int Record(long account, long character, long now)
    {
        if (account <= 0 || character <= 0 || now < 0)
            throw new InvalidDataException("C1270 invalid owner/timestamp");
        using var connection = factory.Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("$account", account);
        command.Parameters.AddWithValue("$character", character);
        command.Parameters.AddWithValue("$now", now);
        command.CommandText = "SELECT COUNT(*) FROM character WHERE account_id=$account AND character_id=$character";
        if (Convert.ToInt32(command.ExecuteScalar()) != 1)
            throw new InvalidDataException("C1270 owner mismatch");
        // [SERVER_POLICY] Each accepted empty probe refreshes durable liveness
        // and increments a saturated receipt count. It grants no gameplay rewards.
        // An ownership transfer starts the new owner's receipt history.
        command.CommandText = """
INSERT INTO client_periodic_probe_1270(account_id,character_id,received_count,first_seen_ms,last_seen_ms)
VALUES($account,$character,1,$now,$now)
ON CONFLICT(character_id) DO UPDATE SET
 account_id=excluded.account_id,
 received_count=CASE WHEN client_periodic_probe_1270.account_id=excluded.account_id
   THEN MIN(client_periodic_probe_1270.received_count+1,2147483647) ELSE 1 END,
 first_seen_ms=CASE WHEN client_periodic_probe_1270.account_id=excluded.account_id
   THEN client_periodic_probe_1270.first_seen_ms ELSE excluded.first_seen_ms END,
 last_seen_ms=CASE WHEN client_periodic_probe_1270.account_id=excluded.account_id
   THEN MAX(client_periodic_probe_1270.last_seen_ms,excluded.last_seen_ms) ELSE excluded.last_seen_ms END
RETURNING received_count;
""";
        int count = Convert.ToInt32(command.ExecuteScalar());
        transaction.Commit();
        return count;
    }
}
