#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class SqliteMissionRequest1982Store(SqliteConnectionFactory factory)
{
    public const string Schema = """
CREATE TABLE IF NOT EXISTS client_mission_request_1982(
 account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
 character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
 request_key INTEGER NOT NULL CHECK(request_key BETWEEN 1 AND 7),
 last_request BLOB NOT NULL CHECK(length(last_request)=25),
 received_count INTEGER NOT NULL CHECK(received_count BETWEEN 1 AND 2147483647),
 first_seen_ms INTEGER NOT NULL CHECK(first_seen_ms>=0),
 last_seen_ms INTEGER NOT NULL CHECK(last_seen_ms>=first_seen_ms),
 PRIMARY KEY(character_id,request_key));
""";

    public int Record(long account, long character, ReadOnlySpan<byte> request, long now, Action? ensureCurrentSelection = null)
    {
        if (account <= 0 || character <= 0 || now < 0 || request.Length != 25)
            throw new InvalidDataException("C1982 invalid owner, timestamp or request size");
        int requestKey = BinaryPrimitives.ReadInt32LittleEndian(request.Slice(1, 4));
        if (requestKey is < 1 or > 7)
            throw new InvalidDataException("C1982 unsupported mission-tree key");

        ensureCurrentSelection?.Invoke();
        using var connection = factory.Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("$account", account);
        command.Parameters.AddWithValue("$character", character);
        command.Parameters.AddWithValue("$requestKey", requestKey);
        command.Parameters.AddWithValue("$request", request.ToArray());
        command.Parameters.AddWithValue("$now", now);
        command.CommandText = "SELECT COUNT(*) FROM character WHERE account_id=$account AND character_id=$character";
        if (Convert.ToInt32(command.ExecuteScalar()) != 1)
            throw new InvalidDataException("C1982 owner mismatch");
        // [SERVER_POLICY] Selected-owner mission requests retain all25 bytes
        // with per-key saturated counters and monotonic timestamps.
        command.CommandText = """
INSERT INTO client_mission_request_1982(account_id,character_id,request_key,last_request,received_count,first_seen_ms,last_seen_ms)
VALUES($account,$character,$requestKey,$request,1,$now,$now)
ON CONFLICT(character_id,request_key) DO UPDATE SET
 account_id=excluded.account_id,last_request=excluded.last_request,
 received_count=CASE WHEN client_mission_request_1982.account_id=excluded.account_id
   THEN MIN(client_mission_request_1982.received_count+1,2147483647) ELSE 1 END,
 first_seen_ms=CASE WHEN client_mission_request_1982.account_id=excluded.account_id
   THEN client_mission_request_1982.first_seen_ms ELSE excluded.first_seen_ms END,
 last_seen_ms=CASE WHEN client_mission_request_1982.account_id=excluded.account_id
   THEN MAX(client_mission_request_1982.last_seen_ms,excluded.last_seen_ms) ELSE excluded.last_seen_ms END
RETURNING received_count;
""";
        int count = Convert.ToInt32(command.ExecuteScalar());
        ensureCurrentSelection?.Invoke();
        transaction.Commit();
        return count;
    }
}
