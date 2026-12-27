#nullable enable
using System;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public static class Cn110SkillWireReplayR139
{
    private static readonly System.Threading.AsyncLocal<SqliteConnectionFactory?> scopedFactory = new();
    private static SqliteConnectionFactory? defaultFactory;
    private static SqliteConnectionFactory? ActiveFactory => scopedFactory.Value ?? defaultFactory;
    public const string Schema = """
        CREATE TABLE IF NOT EXISTS cn110_skill_wire_r139(
            account_id INTEGER NOT NULL, character_id INTEGER NOT NULL,
            operation_key TEXT NOT NULL PRIMARY KEY, response BLOB NOT NULL,
            expires_at INTEGER NOT NULL);
        CREATE INDEX IF NOT EXISTS cn110_skill_wire_exp_r139
            ON cn110_skill_wire_r139(expires_at);
        """;

    public static void EnsureTables(SqliteConnection db)
    {
        using var command = db.CreateCommand();
        command.CommandText = Schema;
        command.ExecuteNonQuery();
    }

    public static void Configure(SqliteConnectionFactory value)
    {
        scopedFactory.Value = value;
        defaultFactory = value;
    }

    public static void ConfigureScoped(SqliteConnectionFactory value)
    {
        scopedFactory.Value = value;
        defaultFactory ??= value;
    }

    public static string Resolve(long account, long character, ushort opcode, ushort sequence, byte[] request)
    {
        byte[] identity = request.Length == 0 ? [0] : request;
        string key = Cn110EconomicWireReplayR130.Resolve(account, character, $"skill:{opcode}", sequence, identity);
        if (ActiveFactory is { } configured)
        {
            using var db = configured.Open();
            using var cleanup = db.CreateCommand();
            cleanup.CommandText = "DELETE FROM cn110_skill_wire_r139 WHERE expires_at<$now";
            cleanup.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            cleanup.ExecuteNonQuery();
        }
        return key;
    }

    public static byte[]? Replay(long account, long character, string key)
    {
        var configured = ActiveFactory ?? throw new InvalidOperationException("Skill replay store is unavailable");
        using var db = configured.Open();
        using var command = db.CreateCommand();
        command.CommandText = "SELECT response FROM cn110_skill_wire_r139 WHERE account_id=$a AND character_id=$c AND operation_key=$k AND expires_at>=$now";
        command.Parameters.AddWithValue("$a", account);
        command.Parameters.AddWithValue("$c", character);
        command.Parameters.AddWithValue("$k", key);
        command.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        return command.ExecuteScalar() as byte[] ?? Cn110SkillAtomicReplayR140.Replay(account, character, key);
    }

    public static void Commit(long account, long character, string key, byte[] response)
    {
        var configured = ActiveFactory ?? throw new InvalidOperationException("Skill replay store is unavailable");
        using var db = configured.Open();
        using var tx = db.BeginTransaction(deferred: false);
        using var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = "SELECT response FROM cn110_skill_wire_r139 WHERE account_id=$a AND character_id=$c AND operation_key=$k";
        command.Parameters.AddWithValue("$a", account);
        command.Parameters.AddWithValue("$c", character);
        command.Parameters.AddWithValue("$k", key);
        if (command.ExecuteScalar() is byte[] previous)
        {
            if (!CryptographicOperations.FixedTimeEquals(previous, response))
                throw new InvalidOperationException("Skill replay result changed");
            tx.Commit();
            return;
        }
        command.CommandText = "INSERT INTO cn110_skill_wire_r139(account_id,character_id,operation_key,response,expires_at) VALUES($a,$c,$k,$r,$exp)";
        command.Parameters.AddWithValue("$r", response);
        command.Parameters.AddWithValue("$exp", DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 900);
        command.ExecuteNonQuery();
        tx.Commit();
    }
}
