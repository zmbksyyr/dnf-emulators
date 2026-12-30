#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class SqliteWeaponAppearance1592Store(SqliteConnectionFactory factory)
{
    public const string Schema = """
CREATE TABLE IF NOT EXISTS client_weapon_appearance_request_1592(
 account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
 character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
 mode INTEGER NOT NULL CHECK(mode IN (1,2)),
 last_slot INTEGER NOT NULL CHECK(last_slot BETWEEN 0 AND 65535),
 last_request BLOB NOT NULL CHECK(length(last_request)=8),
 received_count INTEGER NOT NULL CHECK(received_count BETWEEN 1 AND 2147483647),
 first_seen_ms INTEGER NOT NULL CHECK(first_seen_ms>=0),
 last_seen_ms INTEGER NOT NULL CHECK(last_seen_ms>=first_seen_ms),
 PRIMARY KEY(character_id,mode));
""";

    public int Record(long account, long character, ReadOnlySpan<byte> request, long now, Action? ensureCurrentSelection = null)
    {
        if (account <= 0 || character <= 0 || now < 0 || request.Length != 8)
            throw new InvalidDataException("C1592 invalid owner, timestamp or request size");
        uint mode = BinaryPrimitives.ReadUInt32LittleEndian(request.Slice(1, 4));
        ushort slot = BinaryPrimitives.ReadUInt16LittleEndian(request.Slice(6, 2));
        if (request[0] != 4 || mode is not (1 or 2) || request[5] != 0)
            throw new InvalidDataException("C1592 unsupported operation, mode or reserved field");

        ensureCurrentSelection?.Invoke();
        using var connection = factory.Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("$account", account);
        command.Parameters.AddWithValue("$character", character);
        command.Parameters.AddWithValue("$mode", (long)mode);
        command.Parameters.AddWithValue("$slot", (int)slot);
        command.Parameters.AddWithValue("$request", request.ToArray());
        command.Parameters.AddWithValue("$now", now);
        command.CommandText = "SELECT COUNT(*) FROM character WHERE account_id=$account AND character_id=$character";
        if (Convert.ToInt32(command.ExecuteScalar()) != 1)
            throw new InvalidDataException("C1592 owner mismatch");
        // [SERVER_POLICY] Selected-owner request receipts retain the latest slot
        // and raw request with saturated counters and monotonic timestamps.
        command.CommandText = """
INSERT INTO client_weapon_appearance_request_1592(account_id,character_id,mode,last_slot,last_request,received_count,first_seen_ms,last_seen_ms)
VALUES($account,$character,$mode,$slot,$request,1,$now,$now)
ON CONFLICT(character_id,mode) DO UPDATE SET
 account_id=excluded.account_id,last_slot=excluded.last_slot,last_request=excluded.last_request,
 received_count=CASE WHEN client_weapon_appearance_request_1592.account_id=excluded.account_id
   THEN MIN(client_weapon_appearance_request_1592.received_count+1,2147483647) ELSE 1 END,
 first_seen_ms=CASE WHEN client_weapon_appearance_request_1592.account_id=excluded.account_id
   THEN client_weapon_appearance_request_1592.first_seen_ms ELSE excluded.first_seen_ms END,
 last_seen_ms=CASE WHEN client_weapon_appearance_request_1592.account_id=excluded.account_id
   THEN MAX(client_weapon_appearance_request_1592.last_seen_ms,excluded.last_seen_ms) ELSE excluded.last_seen_ms END
RETURNING received_count;
""";
        int count = Convert.ToInt32(command.ExecuteScalar());
        ensureCurrentSelection?.Invoke();
        transaction.Commit();
        return count;
    }
}
