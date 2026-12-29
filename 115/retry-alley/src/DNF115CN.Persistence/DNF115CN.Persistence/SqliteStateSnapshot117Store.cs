#nullable enable
using System;
using System.IO;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

/// <summary>Bounded character-owned latest native C117 snapshot, not authoritative combat state.</summary>
public sealed class SqliteStateSnapshot117Store(SqliteConnectionFactory factory)
{
    public const string Schema = """
CREATE TABLE IF NOT EXISTS client_state_snapshot_117(
 account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
 character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,
 snapshot BLOB NOT NULL CHECK(length(snapshot)=51),
 snapshot_sha256 TEXT NOT NULL CHECK(length(snapshot_sha256)=64),
 revisions INTEGER NOT NULL CHECK(revisions BETWEEN 1 AND 2147483647),
 first_seen INTEGER NOT NULL,last_seen INTEGER NOT NULL);
""";
    public int Record(long account, long character, ReadOnlySpan<byte> snapshot, long now)
    {
        if (account <= 0 || character <= 0 || now < 0 || snapshot.Length != 51)
            throw new InvalidDataException("C117 invalid owner/snapshot length");
        // Native literal fields are checked independently at the persistence boundary.
        if (snapshot[4] != 0 || snapshot[5] != 0 || snapshot[6] != 0 || snapshot[7] != 0 || snapshot[12] != 0)
            throw new InvalidDataException("C117 invalid reserved fields");
        using var connection = factory.Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("$a",account);
        command.Parameters.AddWithValue("$c",character);
        command.CommandText = "SELECT COUNT(*) FROM character WHERE account_id=$a AND character_id=$c";
        if (Convert.ToInt32(command.ExecuteScalar()) != 1) throw new InvalidDataException("C117 owner mismatch");
        command.Parameters.Add("$b",SqliteType.Blob).Value = snapshot.ToArray();
        command.Parameters.AddWithValue("$h",Convert.ToHexString(SHA256.HashData(snapshot)).ToLowerInvariant());
        command.Parameters.AddWithValue("$n",now);
        // [SERVER_POLICY] Preserve the proven native snapshot verbatim as a single
        // character-local row. Replays are no-ops, revisions saturate; no guessed
        // field mapping can alter HP, resources, ownership, rewards or peer routing.
        command.CommandText = """
INSERT INTO client_state_snapshot_117(account_id,character_id,snapshot,snapshot_sha256,revisions,first_seen,last_seen)
VALUES($a,$c,$b,$h,1,$n,$n)
ON CONFLICT(character_id) DO UPDATE SET snapshot=excluded.snapshot,
 snapshot_sha256=excluded.snapshot_sha256,revisions=MIN(client_state_snapshot_117.revisions+1,2147483647),
 last_seen=MAX(client_state_snapshot_117.last_seen,excluded.last_seen)
WHERE client_state_snapshot_117.account_id=excluded.account_id AND client_state_snapshot_117.snapshot<>excluded.snapshot;
""";
        int changed = command.ExecuteNonQuery();
        transaction.Commit();
        return changed;
    }
}
