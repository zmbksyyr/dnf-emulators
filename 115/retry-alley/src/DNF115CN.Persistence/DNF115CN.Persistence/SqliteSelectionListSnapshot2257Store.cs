#nullable enable
using System;
using System.IO;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

/// <summary>Per-character exact C2257 snapshot under opaque-state SERVER_POLICY.</summary>
public sealed class SqliteSelectionListSnapshot2257Store(SqliteConnectionFactory factory)
{
    public const int LogicalBytes = 82;
    public const string Schema = """
CREATE TABLE IF NOT EXISTS client_selection_snapshot_2257(
 account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
 character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,
 snapshot BLOB NOT NULL CHECK(length(snapshot)=82),
 snapshot_sha256 TEXT NOT NULL CHECK(length(snapshot_sha256)=64),
 revisions INTEGER NOT NULL CHECK(revisions BETWEEN 1 AND 2147483647),
 first_seen INTEGER NOT NULL,last_seen INTEGER NOT NULL);
""";

    public int Record(long account, long character, ReadOnlySpan<byte> snapshot, long now)
    {
        if (account <= 0 || character <= 0 || now < 0 || snapshot.Length != LogicalBytes
            || snapshot[0] != 0 || snapshot[1] != 10)
            throw new InvalidDataException("C2257 invalid owner/snapshot shape");
        using var connection = factory.Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("$a", account);
        command.Parameters.AddWithValue("$c", character);
        command.CommandText = "SELECT COUNT(*) FROM character WHERE account_id=$a AND character_id=$c";
        if (Convert.ToInt32(command.ExecuteScalar()) != 1) throw new InvalidDataException("C2257 owner mismatch");
        command.Parameters.Add("$b", SqliteType.Blob).Value = snapshot.ToArray();
        command.Parameters.AddWithValue("$h", Convert.ToHexString(SHA256.HashData(snapshot)).ToLowerInvariant());
        command.Parameters.AddWithValue("$n", now);
        // [SERVER_POLICY] Persist the exact opaque native snapshot only. Replay
        // is a no-op; changed data increments revision without granting authority.
        command.CommandText = """
INSERT INTO client_selection_snapshot_2257(account_id,character_id,snapshot,snapshot_sha256,revisions,first_seen,last_seen)
VALUES($a,$c,$b,$h,1,$n,$n)
ON CONFLICT(character_id) DO UPDATE SET snapshot=excluded.snapshot,
 snapshot_sha256=excluded.snapshot_sha256,revisions=MIN(client_selection_snapshot_2257.revisions+1,2147483647),
 last_seen=MAX(client_selection_snapshot_2257.last_seen,excluded.last_seen)
WHERE client_selection_snapshot_2257.account_id=excluded.account_id
 AND client_selection_snapshot_2257.snapshot<>excluded.snapshot;
""";
        int changed = command.ExecuteNonQuery();
        transaction.Commit();
        return changed;
    }
}
