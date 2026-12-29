#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
namespace DNF115CN.Persistence;
/// <summary>Local raw C137 intake. Client report semantics and response values remain unresolved.</summary>
public sealed class SqliteReport137Store(SqliteConnectionFactory factory)
{
    public const string Schema = """
CREATE TABLE IF NOT EXISTS user_report_137(
 report_id INTEGER PRIMARY KEY,
 account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
 character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
 raw_type INTEGER NOT NULL CHECK(raw_type BETWEEN 0 AND 4294967295),
 raw_selector INTEGER NOT NULL CHECK(raw_selector BETWEEN 0 AND 255),
 payload BLOB NOT NULL CHECK(length(payload)>=16 AND length(payload)%8=0),
 payload_sha256 TEXT NOT NULL CHECK(length(payload_sha256)=64),
 candidates_json TEXT NOT NULL,
 state TEXT NOT NULL DEFAULT 'pending' CHECK(state IN ('pending','reviewed')),
 created_ms INTEGER NOT NULL CHECK(created_ms>=0),
 reviewed_ms INTEGER,resolution TEXT,
 UNIQUE(account_id,character_id,payload_sha256),
 CHECK((state='pending' AND reviewed_ms IS NULL AND resolution IS NULL)
    OR (state='reviewed' AND reviewed_ms>=created_ms AND resolution IS NOT NULL)));
CREATE INDEX IF NOT EXISTS user_report_137_pending ON user_report_137(state,created_ms,report_id);
""";
    public (long ReportId, bool Created) Submit(long account, long character,
        ReadOnlySpan<byte> payload, string candidatesJson, long now)
    {
        if (account <= 0 || character <= 0 || payload.Length < 16 || payload.Length % 8 != 0 || now < 0)
            throw new InvalidDataException("C137 invalid selected owner, transport body or timestamp");
        using (var candidates = JsonDocument.Parse(candidatesJson))
        {
            if (candidates.RootElement.ValueKind != JsonValueKind.Array
                || candidates.RootElement.GetArrayLength() is < 1 or > 2)
                throw new InvalidDataException("C137 requires all validated candidate layouts");
        }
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
            throw new InvalidDataException("C137 selected owner mismatch");
        command.Parameters.AddWithValue("$type", (long)BinaryPrimitives.ReadUInt32LittleEndian(bytes));
        command.Parameters.AddWithValue("$selector", bytes[4]);
        command.Parameters.Add("$payload", SqliteType.Blob).Value = bytes;
        command.Parameters.AddWithValue("$hash", hash);
        command.Parameters.AddWithValue("$candidates", candidatesJson);
        command.Parameters.AddWithValue("$now", now);
        // Local server policy preserves the entire transport body and every valid layout.
        // Identical resubmissions preserve the original row and review state.
        // Intake performs no external submission and no automatic moderation action.
        command.CommandText = """
INSERT INTO user_report_137(account_id,character_id,raw_type,raw_selector,payload,payload_sha256,candidates_json,created_ms)
VALUES($account,$character,$type,$selector,$payload,$hash,$candidates,$now)
ON CONFLICT(account_id,character_id,payload_sha256) DO NOTHING;
""";
        bool created = command.ExecuteNonQuery() == 1;
        command.CommandText = "SELECT report_id,payload FROM user_report_137 WHERE account_id=$account AND character_id=$character AND payload_sha256=$hash";
        long id;
        using (var reader = command.ExecuteReader())
        {
            if (!reader.Read() || !bytes.AsSpan().SequenceEqual((byte[])reader[1]))
                throw new InvalidDataException("C137 intake identity mismatch");
            id = reader.GetInt64(0);
        }
        transaction.Commit();
        return (id, created);
    }
}
