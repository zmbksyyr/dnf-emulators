#nullable enable
using System;
using System.Threading;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public static class Cn110SkillAtomicReplayR140
{
    private sealed class Pending(long account, long character, string key,
        Func<CharacterRecord, SkillPageRecord[], byte[]> build)
    {
        public long Account { get; } = account;
        public long Character { get; } = character;
        public string Key { get; } = key;
        public Func<CharacterRecord, SkillPageRecord[], byte[]> Build { get; } = build;
    }

    private sealed class Scope(Pending pending, Pending? previous) : IDisposable
    {
        public void Dispose()
        {
            if (ReferenceEquals(current.Value, pending)) current.Value = previous;
        }
    }

    private static readonly AsyncLocal<Pending?> current = new();
    private static readonly AsyncLocal<SqliteConnectionFactory?> scopedFactory = new();
    private static SqliteConnectionFactory? defaultFactory;
    private static SqliteConnectionFactory? ActiveFactory => scopedFactory.Value ?? defaultFactory;
    public const string Schema = """
        CREATE TABLE IF NOT EXISTS cn110_skill_atomic_r140(
            account_id INTEGER NOT NULL, character_id INTEGER NOT NULL,
            operation_key TEXT NOT NULL PRIMARY KEY, response BLOB NOT NULL,
            expires_at INTEGER NOT NULL);
        CREATE INDEX IF NOT EXISTS cn110_skill_atomic_exp_r140
            ON cn110_skill_atomic_r140(expires_at);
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

    public static IDisposable Begin(long account, long character, string key,
        Func<CharacterRecord, SkillPageRecord[], byte[]> build)
    {
        if (string.IsNullOrWhiteSpace(key)) throw new ArgumentException("Missing skill replay key", nameof(key));
        var previous = current.Value;
        if (previous != null) throw new InvalidOperationException("Nested skill replay transaction");
        var pending = new Pending(account, character, key, build);
        current.Value = pending;
        return new Scope(pending, previous);
    }

    public static void CommitAmbient(SqliteConnection db, SqliteTransaction tx, long account, long character,
        CharacterRecord owner, SkillPageRecord[] pages)
    {
        var pending = current.Value;
        if (pending == null) return;
        if (pending.Account != account || pending.Character != character || owner.AccountId != account || owner.Id != character)
            throw new InvalidOperationException("Skill replay owner changed");
        byte[] response = pending.Build(owner, pages) ?? throw new InvalidOperationException("Missing skill replay response");
        using var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = "INSERT INTO cn110_skill_atomic_r140(account_id,character_id,operation_key,response,expires_at) VALUES($a,$c,$k,$r,$exp) " +
            "ON CONFLICT(operation_key) DO UPDATE SET response=excluded.response,expires_at=excluded.expires_at " +
            "WHERE account_id=excluded.account_id AND character_id=excluded.character_id AND response=excluded.response";
        command.Parameters.AddWithValue("$a", account);
        command.Parameters.AddWithValue("$c", character);
        command.Parameters.AddWithValue("$k", pending.Key);
        command.Parameters.AddWithValue("$r", response);
        command.Parameters.AddWithValue("$exp", DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 900);
        if (command.ExecuteNonQuery() != 1) throw new InvalidOperationException("Skill atomic replay conflict");
    }

    public static byte[]? Replay(long account, long character, string key)
    {
        var configured = ActiveFactory ?? throw new InvalidOperationException("Skill atomic replay store is unavailable");
        using var db = configured.Open();
        using var command = db.CreateCommand();
        command.CommandText = "SELECT response FROM cn110_skill_atomic_r140 WHERE account_id=$a AND character_id=$c AND operation_key=$k AND expires_at>=$now";
        command.Parameters.AddWithValue("$a", account);
        command.Parameters.AddWithValue("$c", character);
        command.Parameters.AddWithValue("$k", key);
        command.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        return command.ExecuteScalar() as byte[];
    }
}
