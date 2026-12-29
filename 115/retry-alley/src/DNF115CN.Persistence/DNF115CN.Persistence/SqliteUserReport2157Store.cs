#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
namespace DNF115CN.Persistence;
/// <summary>Local moderation intake queue for selected-character CN115 C2157 submissions.</summary>
public sealed class SqliteUserReport2157Store(SqliteConnectionFactory factory)
{
    public const string Schema = """
CREATE TABLE IF NOT EXISTS user_report_2157(
 report_id INTEGER PRIMARY KEY,
 account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
 character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
 raw_kind INTEGER NOT NULL CHECK(raw_kind BETWEEN 0 AND 4294967295),
 reason0 INTEGER NOT NULL,reason1 INTEGER NOT NULL,reason2 INTEGER NOT NULL,
 payload BLOB NOT NULL CHECK(length(payload)=1200),
 payload_sha256 TEXT NOT NULL CHECK(length(payload_sha256)=64),
 state TEXT NOT NULL DEFAULT 'pending' CHECK(state IN ('pending','reviewed')),
 created_ms INTEGER NOT NULL CHECK(created_ms>=0),
 reviewed_ms INTEGER,resolution TEXT,
 UNIQUE(account_id,character_id,payload_sha256),
 CHECK((state='pending' AND reviewed_ms IS NULL AND resolution IS NULL)
    OR (state='reviewed' AND reviewed_ms>=created_ms AND resolution IS NOT NULL)));
CREATE INDEX IF NOT EXISTS user_report_2157_pending ON user_report_2157(state,created_ms,report_id);
""";
    public (long ReportId, bool Created) Submit(long account, long character, ReadOnlySpan<byte> payload, long now)
    {
        if (account <= 0 || character <= 0 || payload.Length != 1200 || now < 0)
            throw new InvalidDataException("C2157 invalid selected owner, body or timestamp");
        byte[] bytes = payload.ToArray();
        string hash = Convert.ToHexString(SHA256.HashData(bytes));
        using var connection = factory.Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("$account", account);
        command.Parameters.AddWithValue("$character", character);
        command.CommandText = "SELECT COUNT(*) FROM character WHERE account_id=$account AND character_id=$character";
        if (Convert.ToInt32(command.ExecuteScalar()) != 1)
            throw new InvalidDataException("C2157 selected owner mismatch");
        command.Parameters.AddWithValue("$kind", (long)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(1, 4)));
        command.Parameters.AddWithValue("$r0", BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(5, 4)));
        command.Parameters.AddWithValue("$r1", BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(9, 4)));
        command.Parameters.AddWithValue("$r2", BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(13, 4)));
        command.Parameters.Add("$payload", SqliteType.Blob).Value = bytes;
        command.Parameters.AddWithValue("$hash", hash);
        command.Parameters.AddWithValue("$now", now);
        // [SERVER_POLICY] Valid selected-character reports enter the local pending queue.
        // Exact resubmission by the same reporter returns the original row unchanged.
        // No external submission or automatic moderation action is performed here.
        command.CommandText = """
INSERT INTO user_report_2157(account_id,character_id,raw_kind,reason0,reason1,reason2,payload,payload_sha256,created_ms)
VALUES($account,$character,$kind,$r0,$r1,$r2,$payload,$hash,$now)
ON CONFLICT(account_id,character_id,payload_sha256) DO NOTHING;
""";
        bool created = command.ExecuteNonQuery() == 1;
        command.CommandText = "SELECT report_id,payload FROM user_report_2157 WHERE account_id=$account AND character_id=$character AND payload_sha256=$hash";
        long id;
        using (var reader = command.ExecuteReader())
        {
            if (!reader.Read() || !bytes.AsSpan().SequenceEqual((byte[])reader[1]))
                throw new InvalidDataException("C2157 intake identity mismatch");
            id = reader.GetInt64(0);
        }
        transaction.Commit();
        return (id, created);
    }
}
