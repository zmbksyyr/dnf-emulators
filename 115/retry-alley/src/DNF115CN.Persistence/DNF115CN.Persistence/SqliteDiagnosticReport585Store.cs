#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

/// <summary>Latest opaque native C585 report for each selected character and report type.</summary>
public sealed class SqliteDiagnosticReport585Store(SqliteConnectionFactory factory)
{
    public readonly record struct Snapshot(byte[] Bytes, uint ReportType);
    // [SERVER_POLICY] Bound variable report storage independently of native type semantics.
    public const int MaximumPayloadLength = 4096;

    public const string Schema = """
CREATE TABLE IF NOT EXISTS client_diagnostic_report_585(
 account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
 character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
 report_type INTEGER NOT NULL CHECK(report_type BETWEEN 0 AND 136),
 snapshot BLOB NOT NULL CHECK(length(snapshot) BETWEEN 8 AND 4104 AND length(snapshot)%8=0),
 snapshot_sha256 TEXT NOT NULL CHECK(length(snapshot_sha256)=64),
 revisions INTEGER NOT NULL CHECK(revisions BETWEEN 1 AND 2147483647),
 first_seen INTEGER NOT NULL,last_seen INTEGER NOT NULL,
 PRIMARY KEY(character_id,report_type));
""";

    public static Snapshot ParseSnapshot(ReadOnlySpan<byte> body)
    {
        // Current IDB sub_146C36C00 writes ten u32 values. Sub_146C36D10
        // writes type/u32 length/raw bytes. Sub_146C36800 gates types0..136.
        if (body.Length < 8)
            throw new InvalidDataException("C585 report truncated");
        uint reportType = BinaryPrimitives.ReadUInt32LittleEndian(body);
        if (reportType > 136)
            throw new InvalidDataException("C585 report type outside native gate");
        // Every 40-byte report is a valid fixed form, including byte patterns
        // also produced by the variable sender. Preserve this wire ambiguity.
        if (body.Length == 40)
            return new Snapshot(body.ToArray(), reportType);

        uint payloadLength = BinaryPrimitives.ReadUInt32LittleEndian(body[4..]);
        if (payloadLength > MaximumPayloadLength)
            throw new InvalidDataException("C585 payload exceeds server capacity");
        int length = 8 + (int)payloadLength;
        int paddedLength = (length + 7) & ~7; // Opcode585 uses cipher slot11/block8.
        if ((body.Length != length && body.Length != paddedLength)
            || body[length..].IndexOfAnyExcept((byte)0) >= 0)
            throw new InvalidDataException("C585 length/padding mismatch");
        byte[] canonical = new byte[paddedLength];
        body[..length].CopyTo(canonical);
        return new Snapshot(canonical, reportType);
    }

    public int Record(long account, long character, ReadOnlySpan<byte> bytes, long now)
    {
        if (account <= 0 || character <= 0 || now < 0)
            throw new InvalidDataException("C585 invalid owner/timestamp");
        Snapshot snapshot = ParseSnapshot(bytes);
        using var connection = factory.Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("$account", account);
        command.Parameters.AddWithValue("$character", character);
        command.CommandText = "SELECT COUNT(*) FROM character WHERE account_id=$account AND character_id=$character";
        if (Convert.ToInt32(command.ExecuteScalar()) != 1)
            throw new InvalidDataException("C585 owner mismatch");
        command.Parameters.AddWithValue("$type", (long)snapshot.ReportType);
        command.Parameters.Add("$snapshot", SqliteType.Blob).Value = snapshot.Bytes;
        command.Parameters.AddWithValue("$hash", Convert.ToHexString(SHA256.HashData(snapshot.Bytes)).ToLowerInvariant());
        command.Parameters.AddWithValue("$now", now);
        // [SERVER_POLICY] Retain opaque reports without interpreting their
        // advisory fields. Exact replay preserves every persisted column.
        command.CommandText = """
INSERT INTO client_diagnostic_report_585(account_id,character_id,report_type,snapshot,snapshot_sha256,revisions,first_seen,last_seen)
VALUES($account,$character,$type,$snapshot,$hash,1,$now,$now)
ON CONFLICT(character_id,report_type) DO UPDATE SET
 snapshot=excluded.snapshot,snapshot_sha256=excluded.snapshot_sha256,
 revisions=MIN(client_diagnostic_report_585.revisions+1,2147483647),
 last_seen=MAX(client_diagnostic_report_585.last_seen,excluded.last_seen)
WHERE client_diagnostic_report_585.account_id=excluded.account_id
 AND client_diagnostic_report_585.snapshot<>excluded.snapshot;
""";
        int changed = command.ExecuteNonQuery();
        transaction.Commit();
        return changed;
    }
}
