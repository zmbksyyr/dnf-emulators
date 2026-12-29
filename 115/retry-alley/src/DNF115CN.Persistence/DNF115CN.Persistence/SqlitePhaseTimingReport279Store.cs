#nullable enable
using System;
using System.IO;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

/// <summary>Latest exact per-character native C279 phase timing report.</summary>
public sealed class SqlitePhaseTimingReport279Store(SqliteConnectionFactory factory)
{
    public const int MaximumPhases = 8;
    public const int MaximumNestedRows = 10;
    public const int MaximumBytes = 350;

    public readonly record struct Snapshot(byte[] Bytes, int PhaseCount, int NestedCount, bool HasKey1);

    public const string Schema = """
CREATE TABLE IF NOT EXISTS client_phase_timing_report_279(
 account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
 character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,
 snapshot BLOB NOT NULL CHECK(length(snapshot) BETWEEN 1 AND 350),
 snapshot_sha256 TEXT NOT NULL CHECK(length(snapshot_sha256)=64),
 phase_count INTEGER NOT NULL CHECK(phase_count BETWEEN 0 AND 8),
 nested_count INTEGER NOT NULL CHECK(nested_count BETWEEN 0 AND 10),
 has_key1 INTEGER NOT NULL CHECK(has_key1 IN (0,1)),
 revisions INTEGER NOT NULL CHECK(revisions BETWEEN 1 AND 2147483647),
 first_seen INTEGER NOT NULL,last_seen INTEGER NOT NULL,
 CHECK(length(snapshot)=1+11*phase_count+has_key1+26*nested_count),
 CHECK(has_key1=1 OR nested_count=0),
 CHECK(phase_count>=has_key1));
""";

    public static Snapshot ParseSnapshot(ReadOnlySpan<byte> body)
    {
        // Current shared IDB sub_14645B110 serializes the sorted map size
        // and keys0..7. Key1 uses sub_14645B950, the others sub_14645BA20.
        if (body.IsEmpty || body[0] > MaximumPhases)
            throw new InvalidDataException("C279 phase count missing/out of range");

        int phaseCount = body[0];
        int offset = 1;
        int previousKey = -1;
        int nestedCount = 0;
        bool hasKey1 = false;
        for (int index = 0; index < phaseCount; index++)
        {
            if (body.Length - offset < 11)
                throw new InvalidDataException("C279 phase record truncated");
            int key = body[offset];
            if (key > 7 || key <= previousKey)
                throw new InvalidDataException("C279 phase keys must be unique and ascending in0..7");
            previousKey = key;
            offset += 11;
            if (key != 1)
                continue;

            hasKey1 = true;
            if (body.Length <= offset)
                throw new InvalidDataException("C279 nested count missing");
            nestedCount = body[offset++];
            if (nestedCount > MaximumNestedRows || body.Length - offset < 26 * nestedCount)
                throw new InvalidDataException("C279 nested count/records invalid");
            for (int row = 0; row < nestedCount; row++)
            {
                // sub_14645B8F0 writes opaque u32, then tagged0/1 base
                // records. Preserve raw float bits, including NaN/Inf.
                if (body[offset + 4] != 0 || body[offset + 15] != 1)
                    throw new InvalidDataException("C279 nested tag order mismatch");
                offset += 26;
            }
        }

        // Opcode279 selects cipher slot13, whose block size is8 bytes.
        int paddedBytes = (offset + 7) & ~7;
        if ((body.Length != offset && body.Length != paddedBytes)
            || body[offset..].IndexOfAnyExcept((byte)0) >= 0)
            throw new InvalidDataException("C279 length/padding mismatch");
        return new Snapshot(body[..offset].ToArray(), phaseCount, nestedCount, hasKey1);
    }

    public int Record(long account, long character, ReadOnlySpan<byte> bytes, long now)
    {
        if (account <= 0 || character <= 0 || now < 0)
            throw new InvalidDataException("C279 invalid owner/timestamp");
        Snapshot snapshot = ParseSnapshot(bytes);
        if (snapshot.Bytes.Length != bytes.Length)
            throw new InvalidDataException("C279 store requires an unpadded snapshot");

        using var connection = factory.Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("$account", account);
        command.Parameters.AddWithValue("$character", character);
        command.CommandText = "SELECT COUNT(*) FROM character WHERE account_id=$account AND character_id=$character";
        if (Convert.ToInt32(command.ExecuteScalar()) != 1)
            throw new InvalidDataException("C279 owner mismatch");

        command.Parameters.Add("$snapshot", SqliteType.Blob).Value = snapshot.Bytes;
        command.Parameters.AddWithValue("$hash", Convert.ToHexString(SHA256.HashData(snapshot.Bytes)).ToLowerInvariant());
        command.Parameters.AddWithValue("$phases", snapshot.PhaseCount);
        command.Parameters.AddWithValue("$nested", snapshot.NestedCount);
        command.Parameters.AddWithValue("$key1", snapshot.HasKey1 ? 1 : 0);
        command.Parameters.AddWithValue("$now", now);
        // [SERVER_POLICY] Retain exact advisory bytes under the selected
        // owner. Replay preserves every column. A changed snapshot advances
        // one saturated revision. This report grants no gameplay authority.
        command.CommandText = """
INSERT INTO client_phase_timing_report_279(account_id,character_id,snapshot,snapshot_sha256,phase_count,nested_count,has_key1,revisions,first_seen,last_seen)
VALUES($account,$character,$snapshot,$hash,$phases,$nested,$key1,1,$now,$now)
ON CONFLICT(character_id) DO UPDATE SET
 snapshot=excluded.snapshot,snapshot_sha256=excluded.snapshot_sha256,
 phase_count=excluded.phase_count,nested_count=excluded.nested_count,has_key1=excluded.has_key1,
 revisions=MIN(client_phase_timing_report_279.revisions+1,2147483647),
 last_seen=MAX(client_phase_timing_report_279.last_seen,excluded.last_seen)
WHERE client_phase_timing_report_279.account_id=excluded.account_id
 AND client_phase_timing_report_279.snapshot<>excluded.snapshot;
""";
        int changed = command.ExecuteNonQuery();
        transaction.Commit();
        return changed;
    }
}
