#nullable enable
using System;
using System.IO;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class SqliteIllusion1317Store(SqliteConnectionFactory factory)
{
    public const string Schema = """
CREATE TABLE IF NOT EXISTS client_illusion_request_1317(
 account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
 character_id INTEGER NOT NULL PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,
 last_request BLOB NOT NULL CHECK(length(last_request)=15),
 received_count INTEGER NOT NULL CHECK(received_count BETWEEN 1 AND 2147483647),
 first_seen_ms INTEGER NOT NULL CHECK(first_seen_ms>=0),
 last_seen_ms INTEGER NOT NULL CHECK(last_seen_ms>=first_seen_ms));
""";

    public int Record(long account, long character, ReadOnlySpan<byte> request, long now, Action? ensureCurrentSelection = null)
    {
        if (account <= 0 || character <= 0 || now < 0 || request.Length != 15)
            throw new InvalidDataException("C1317 invalid owner, timestamp or request size");
        if (request[1] != 1 || request[2..].IndexOfAnyExcept((byte)0) >= 0)
            throw new InvalidDataException("C1317 unsupported operation or reserved fields");

        ensureCurrentSelection?.Invoke();
        using var connection = factory.Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("$account", account);
        command.Parameters.AddWithValue("$character", character);
        command.Parameters.AddWithValue("$request", request.ToArray());
        command.Parameters.AddWithValue("$now", now);
        command.CommandText = "SELECT COUNT(*) FROM character WHERE account_id=$account AND character_id=$character";
        if (Convert.ToInt32(command.ExecuteScalar()) != 1)
            throw new InvalidDataException("C1317 owner mismatch");
        // [SERVER_POLICY] Retain current-contract requests without fabricating
        // illusion item consumption or the independent S0 scalar notification.
        command.CommandText = """
INSERT INTO client_illusion_request_1317(account_id,character_id,last_request,received_count,first_seen_ms,last_seen_ms)
VALUES($account,$character,$request,1,$now,$now)
ON CONFLICT(character_id) DO UPDATE SET
 account_id=excluded.account_id,last_request=excluded.last_request,
 received_count=CASE WHEN client_illusion_request_1317.account_id=excluded.account_id
   THEN MIN(client_illusion_request_1317.received_count+1,2147483647) ELSE 1 END,
 first_seen_ms=CASE WHEN client_illusion_request_1317.account_id=excluded.account_id
   THEN client_illusion_request_1317.first_seen_ms ELSE excluded.first_seen_ms END,
 last_seen_ms=CASE WHEN client_illusion_request_1317.account_id=excluded.account_id
   THEN MAX(client_illusion_request_1317.last_seen_ms,excluded.last_seen_ms) ELSE excluded.last_seen_ms END
RETURNING received_count;
""";
        int count = Convert.ToInt32(command.ExecuteScalar());
        ensureCurrentSelection?.Invoke();
        transaction.Commit();
        return count;
    }
}
