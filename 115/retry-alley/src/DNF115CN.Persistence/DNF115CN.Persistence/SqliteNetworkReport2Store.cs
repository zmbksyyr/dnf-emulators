#nullable enable
using System;
using System.IO;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

/// <summary>Account-local last report per proven kind; opaque text is digest-only.</summary>
public sealed class SqliteNetworkReport2Store(SqliteConnectionFactory factory)
{
    public const string Schema = """
CREATE TABLE IF NOT EXISTS network_report_2(
 account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
 kind INTEGER NOT NULL CHECK(kind BETWEEN 1 AND 6),
 field_a INTEGER NOT NULL CHECK(field_a BETWEEN 0 AND 4294967295),
 field_b INTEGER NOT NULL CHECK(field_b BETWEEN 0 AND 4294967295),
 field_c INTEGER NOT NULL CHECK(field_c BETWEEN 0 AND 65535),
 field_d INTEGER NOT NULL CHECK(field_d BETWEEN 0 AND 4294967295),
 text_bytes INTEGER NOT NULL CHECK(text_bytes BETWEEN 0 AND 1024),
 text_sha256 TEXT NOT NULL CHECK(length(text_sha256)=64),
 revisions INTEGER NOT NULL CHECK(revisions BETWEEN 1 AND 2147483647),
 first_seen INTEGER NOT NULL,last_seen INTEGER NOT NULL,
 PRIMARY KEY(account_id,kind));
""";
    public int Record(long account, byte kind, uint a, uint b, ushort c, uint d, int length, string digest, long now)
    {
        if (account <= 0 || kind is < 1 or > 6 || length is < 0 or > 1024 || now < 0
            || digest is null || digest.Length != 64 || digest.AsSpan().IndexOfAnyExcept("0123456789abcdef") >= 0)
            throw new InvalidDataException("C2 invalid owner/report metadata");
        using var connection = factory.Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("$a", account);
        command.CommandText = "SELECT COUNT(*) FROM account WHERE account_id=$a";
        if (Convert.ToInt32(command.ExecuteScalar()) != 1) throw new InvalidDataException("C2 unknown account");
        command.Parameters.AddWithValue("$k", (int)kind);
        command.Parameters.AddWithValue("$f1", (long)a);
        command.Parameters.AddWithValue("$f2", (long)b);
        command.Parameters.AddWithValue("$f3", (int)c);
        command.Parameters.AddWithValue("$f4", (long)d);
        command.Parameters.AddWithValue("$l", length);
        command.Parameters.AddWithValue("$h", digest);
        command.Parameters.AddWithValue("$n", now);
        // [SERVER_POLICY] Same report replay is a no-op. At most6 rows/account,
        // one atomic latest revision per kind. No routing or authoritative reward.
        command.CommandText = """
INSERT INTO network_report_2(account_id,kind,field_a,field_b,field_c,field_d,text_bytes,text_sha256,revisions,first_seen,last_seen)
VALUES($a,$k,$f1,$f2,$f3,$f4,$l,$h,1,$n,$n)
ON CONFLICT(account_id,kind) DO UPDATE SET
 field_a=excluded.field_a,field_b=excluded.field_b,field_c=excluded.field_c,field_d=excluded.field_d,
 text_bytes=excluded.text_bytes,text_sha256=excluded.text_sha256,
 revisions=MIN(network_report_2.revisions+1,2147483647),last_seen=MAX(network_report_2.last_seen,excluded.last_seen)
WHERE network_report_2.field_a<>excluded.field_a OR network_report_2.field_b<>excluded.field_b
 OR network_report_2.field_c<>excluded.field_c OR network_report_2.field_d<>excluded.field_d
 OR network_report_2.text_bytes<>excluded.text_bytes OR network_report_2.text_sha256<>excluded.text_sha256;
""";
        int changed = command.ExecuteNonQuery();
        transaction.Commit();
        return changed;
    }
}
