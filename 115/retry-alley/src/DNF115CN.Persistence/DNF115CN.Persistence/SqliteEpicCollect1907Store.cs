#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

/// <summary>Selected-owner receipts for the current epic-event request contract.</summary>
public sealed class SqliteEpicCollect1907Store(SqliteConnectionFactory factory)
{
    public const string Schema = """
CREATE TABLE IF NOT EXISTS client_epic_collect_request_1907(
 account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
 character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
 mode INTEGER NOT NULL CHECK(mode IN (0,1)),
 last_value INTEGER NOT NULL,
 last_request BLOB NOT NULL CHECK(length(last_request)=9),
 received_count INTEGER NOT NULL CHECK(received_count BETWEEN 1 AND 2147483647),
 first_seen_ms INTEGER NOT NULL CHECK(first_seen_ms>=0),
 last_seen_ms INTEGER NOT NULL CHECK(last_seen_ms>=first_seen_ms),
 PRIMARY KEY(character_id,mode));
""";

    public int Record(long account, long character, ReadOnlySpan<byte> request, long now)
    {
        if (account <= 0 || character <= 0 || now < 0 || request.Length != 9)
            throw new InvalidDataException("C1907 invalid owner, timestamp or request size");
        uint mode = BinaryPrimitives.ReadUInt32LittleEndian(request.Slice(1, 4));
        int value = BinaryPrimitives.ReadInt32LittleEndian(request.Slice(5, 4));
        if (mode > 1 || (mode == 1 && value != 0))
            throw new InvalidDataException("C1907 unsupported request shape");
        using var connection = factory.Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("$account", account);
        command.Parameters.AddWithValue("$character", character);
        command.Parameters.AddWithValue("$mode", (long)mode);
        command.Parameters.AddWithValue("$value", value);
        command.Parameters.AddWithValue("$request", request.ToArray());
        command.Parameters.AddWithValue("$now", now);
        command.CommandText = "SELECT COUNT(*) FROM character WHERE account_id=$account AND character_id=$character";
        if (Convert.ToInt32(command.ExecuteScalar()) != 1)
            throw new InvalidDataException("C1907 owner mismatch");
        // [SERVER_POLICY] Keep exact request receipts with saturated counts and
        // monotonic timestamps. Ownership transfer starts fresh receipt history.
        command.CommandText = """
INSERT INTO client_epic_collect_request_1907(account_id,character_id,mode,last_value,last_request,received_count,first_seen_ms,last_seen_ms)
VALUES($account,$character,$mode,$value,$request,1,$now,$now)
ON CONFLICT(character_id,mode) DO UPDATE SET
 account_id=excluded.account_id,last_value=excluded.last_value,last_request=excluded.last_request,
 received_count=CASE WHEN client_epic_collect_request_1907.account_id=excluded.account_id
   THEN MIN(client_epic_collect_request_1907.received_count+1,2147483647) ELSE 1 END,
 first_seen_ms=CASE WHEN client_epic_collect_request_1907.account_id=excluded.account_id
   THEN client_epic_collect_request_1907.first_seen_ms ELSE excluded.first_seen_ms END,
 last_seen_ms=CASE WHEN client_epic_collect_request_1907.account_id=excluded.account_id
   THEN MAX(client_epic_collect_request_1907.last_seen_ms,excluded.last_seen_ms) ELSE excluded.last_seen_ms END
RETURNING received_count;
""";
        int count = Convert.ToInt32(command.ExecuteScalar());
        transaction.Commit();
        return count;
    }
}
