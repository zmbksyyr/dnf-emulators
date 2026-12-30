#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

/// <summary>Latest exact per-character native C250 timing report.</summary>
public sealed class SqliteTimingReport250Store(SqliteConnectionFactory factory)
{
    public const int MinimumBytes = 57;
    public const int MaximumRows = 100;
    public const int MaximumBytes = MinimumBytes + 9 * MaximumRows + 11 * MaximumRows;

    public readonly record struct Snapshot(byte[] Bytes, int Count7, int Count8);

    public const string Schema = """
CREATE TABLE IF NOT EXISTS client_timing_report_250(
 account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
 character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,
 snapshot BLOB NOT NULL CHECK(length(snapshot) BETWEEN 57 AND 2057),
 snapshot_sha256 TEXT NOT NULL CHECK(length(snapshot_sha256)=64),
 count7 INTEGER NOT NULL CHECK(count7 BETWEEN 0 AND 100),
 count8 INTEGER NOT NULL CHECK(count8 BETWEEN 0 AND 100),
 revisions INTEGER NOT NULL CHECK(revisions BETWEEN 1 AND 2147483647),
 first_seen INTEGER NOT NULL,last_seen INTEGER NOT NULL,
 CHECK(length(snapshot)=57+9*count7+11*count8));
""";

    public static Snapshot ParseSnapshot(ReadOnlySpan<byte> body)
    {
        // Current shared IDB sub_14645ADA0 writes a u8 followed by tags
        // 0..6,9 (u16 tag + u32 value), then tags7/8 with u16 counts.
        if (body.Length < MinimumBytes)
            throw new InvalidDataException("C250 report is truncated");

        int offset = 1;
        for (int index = 0; index < 8; index++)
        {
            int tag = index == 7 ? 9 : index;
            if (BinaryPrimitives.ReadUInt16LittleEndian(body[offset..]) != tag)
                throw new InvalidDataException("C250 scalar tag order mismatch");
            offset += 6;
        }

        if (BinaryPrimitives.ReadUInt16LittleEndian(body[offset..]) != 7)
            throw new InvalidDataException("C250 tag7 missing");
        int count7 = BinaryPrimitives.ReadUInt16LittleEndian(body[(offset + 2)..]);
        if (count7 > MaximumRows)
            throw new InvalidDataException("C250 tag7 count exceeds 100");
        offset += 4 + 9 * count7;

        if (body.Length < offset + 4)
            throw new InvalidDataException("C250 tag7 records are truncated");
        if (BinaryPrimitives.ReadUInt16LittleEndian(body[offset..]) != 8)
            throw new InvalidDataException("C250 tag8 missing");
        int count8 = BinaryPrimitives.ReadUInt16LittleEndian(body[(offset + 2)..]);
        // [SERVER_POLICY] Bound both native report lists to100. The native
        // owner reserves100 ten-byte rows and100 twelve-byte rows. Retain
        // their wire fields verbatim, including float bit patterns in tag8.
        if (count8 > MaximumRows)
            throw new InvalidDataException("C250 tag8 count exceeds 100");
        int logicalBytes = offset + 4 + 11 * count8;
        int paddedBytes = (logicalBytes + 15) & ~15;
        if ((body.Length != logicalBytes && body.Length != paddedBytes)
            || body[logicalBytes..].IndexOfAnyExcept((byte)0) >= 0)
            throw new InvalidDataException("C250 length/padding mismatch");

        return new Snapshot(body[..logicalBytes].ToArray(), count7, count8);
    }

    public int Record(long account, long character, ReadOnlySpan<byte> bytes, long now)
    {
        if (account <= 0 || character <= 0 || now < 0)
            throw new InvalidDataException("C250 invalid owner/timestamp");
        Snapshot snapshot = ParseSnapshot(bytes);
        if (snapshot.Bytes.Length != bytes.Length)
            throw new InvalidDataException("C250 store requires an unpadded snapshot");

        using var connection = factory.Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("$account", account);
        command.Parameters.AddWithValue("$character", character);
        command.CommandText = "SELECT COUNT(*) FROM character WHERE account_id=$account AND character_id=$character";
        if (Convert.ToInt32(command.ExecuteScalar()) != 1)
            throw new InvalidDataException("C250 owner mismatch");

        command.Parameters.Add("$snapshot", SqliteType.Blob).Value = snapshot.Bytes;
        command.Parameters.AddWithValue("$hash", Convert.ToHexString(SHA256.HashData(snapshot.Bytes)).ToLowerInvariant());
        command.Parameters.AddWithValue("$count7", snapshot.Count7);
        command.Parameters.AddWithValue("$count8", snapshot.Count8);
        command.Parameters.AddWithValue("$now", now);
        // [SERVER_POLICY] Preserve the latest opaque advisory report. Exact
        // replay leaves every column unchanged. This store grants no rewards.
        command.CommandText = """
INSERT INTO client_timing_report_250(account_id,character_id,snapshot,snapshot_sha256,count7,count8,revisions,first_seen,last_seen)
VALUES($account,$character,$snapshot,$hash,$count7,$count8,1,$now,$now)
ON CONFLICT(character_id) DO UPDATE SET
 snapshot=excluded.snapshot,snapshot_sha256=excluded.snapshot_sha256,
 count7=excluded.count7,count8=excluded.count8,
 revisions=MIN(client_timing_report_250.revisions+1,2147483647),
 last_seen=MAX(client_timing_report_250.last_seen,excluded.last_seen)
WHERE client_timing_report_250.account_id=excluded.account_id
 AND client_timing_report_250.snapshot<>excluded.snapshot;
""";
        int changed = command.ExecuteNonQuery();
        transaction.Commit();
        return changed;
    }
}
