#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

/// <summary>Latest exact per-character native C465 input counter report.</summary>
public sealed class SqliteInputCounterReport465Store(SqliteConnectionFactory factory)
{
    public readonly record struct Snapshot(byte[] Bytes, ushort Mode, uint Counter, uint? ElapsedSeconds);

    public const string Schema = """
CREATE TABLE IF NOT EXISTS client_input_counter_report_465(
 account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
 character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,
 snapshot BLOB NOT NULL CHECK(length(snapshot) IN (6,10)),
 snapshot_sha256 TEXT NOT NULL CHECK(length(snapshot_sha256)=64),
 report_mode INTEGER NOT NULL CHECK(report_mode BETWEEN 0 AND 65535),
 counter_value INTEGER NOT NULL CHECK(counter_value BETWEEN 0 AND 4294967295),
 elapsed_seconds INTEGER CHECK(elapsed_seconds BETWEEN 0 AND 4294967295),
 revisions INTEGER NOT NULL CHECK(revisions BETWEEN 1 AND 2147483647),
 first_seen INTEGER NOT NULL,last_seen INTEGER NOT NULL,
 CHECK((report_mode=32 AND length(snapshot)=10 AND elapsed_seconds IS NOT NULL)
    OR (report_mode<>32 AND length(snapshot)=6 AND elapsed_seconds IS NULL)));
""";

    public static Snapshot ParseSnapshot(ReadOnlySpan<byte> body)
    {
        // Current shared IDB sub_1421F7FE0/sub_1421F8C20 write u16/u32.
        // Mode32 appends the u32 elapsed clock value.
        if (body.Length < 6)
            throw new InvalidDataException("C465 report truncated");
        ushort mode = BinaryPrimitives.ReadUInt16LittleEndian(body);
        int length = mode == 32 ? 10 : 6;
        // Opcode465 selects Twofish slot3 with a16-byte cipher block.
        if ((body.Length != length && body.Length != 16)
            || body[length..].IndexOfAnyExcept((byte)0) >= 0)
            throw new InvalidDataException("C465 length/padding mismatch");
        uint counter = BinaryPrimitives.ReadUInt32LittleEndian(body[2..]);
        uint? elapsed = mode == 32 ? BinaryPrimitives.ReadUInt32LittleEndian(body[6..]) : null;
        return new Snapshot(body[..length].ToArray(), mode, counter, elapsed);
    }

    public int Record(long account, long character, ReadOnlySpan<byte> bytes, long now)
    {
        if (account <= 0 || character <= 0 || now < 0)
            throw new InvalidDataException("C465 invalid owner/timestamp");
        Snapshot snapshot = ParseSnapshot(bytes);
        if (snapshot.Bytes.Length != bytes.Length)
            throw new InvalidDataException("C465 store requires an unpadded snapshot");

        using var connection = factory.Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("$account", account);
        command.Parameters.AddWithValue("$character", character);
        command.CommandText = "SELECT COUNT(*) FROM character WHERE account_id=$account AND character_id=$character";
        if (Convert.ToInt32(command.ExecuteScalar()) != 1)
            throw new InvalidDataException("C465 owner mismatch");

        command.Parameters.Add("$snapshot", SqliteType.Blob).Value = snapshot.Bytes;
        command.Parameters.AddWithValue("$hash", Convert.ToHexString(SHA256.HashData(snapshot.Bytes)).ToLowerInvariant());
        command.Parameters.AddWithValue("$mode", (long)snapshot.Mode);
        command.Parameters.AddWithValue("$counter", (long)snapshot.Counter);
        command.Parameters.AddWithValue("$elapsed", snapshot.ElapsedSeconds is uint elapsed ? (object)(long)elapsed : DBNull.Value);
        command.Parameters.AddWithValue("$now", now);
        // [SERVER_POLICY] Preserve the advisory report with its opaque mode
        // under the selected owner. Exact replay preserves every column.
        // Changed reports advance one saturated revision.
        command.CommandText = """
INSERT INTO client_input_counter_report_465(account_id,character_id,snapshot,snapshot_sha256,report_mode,counter_value,elapsed_seconds,revisions,first_seen,last_seen)
VALUES($account,$character,$snapshot,$hash,$mode,$counter,$elapsed,1,$now,$now)
ON CONFLICT(character_id) DO UPDATE SET
 snapshot=excluded.snapshot,snapshot_sha256=excluded.snapshot_sha256,
 report_mode=excluded.report_mode,counter_value=excluded.counter_value,elapsed_seconds=excluded.elapsed_seconds,
 revisions=MIN(client_input_counter_report_465.revisions+1,2147483647),
 last_seen=MAX(client_input_counter_report_465.last_seen,excluded.last_seen)
WHERE client_input_counter_report_465.account_id=excluded.account_id
 AND client_input_counter_report_465.snapshot<>excluded.snapshot;
""";
        int changed = command.ExecuteNonQuery();
        transaction.Commit();
        return changed;
    }
}
