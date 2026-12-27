#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

/// <summary>Atomic receipts for roster mutations that predate inventory receipts.</summary>
public static class Cn110CharacterLifecycleReplayR143
{
    private sealed record Pending(string Kind, long Account, long? Character, string Key, byte[] Hash);
    public sealed record CreateReplay(CharacterCreateOutcome Outcome, CharacterRecord? Character);
    public sealed record DeleteReplay(long CharacterId, IReadOnlyList<CharacterRecord> Remaining);

    private sealed class Scope(Pending? previous) : IDisposable
    {
        public void Dispose() => ambient.Value = previous;
    }

    private static readonly AsyncLocal<Pending?> ambient = new();
    private static readonly AsyncLocal<SqliteConnectionFactory?> scopedFactory = new();
    private static SqliteConnectionFactory? defaultFactory;
    private static SqliteConnectionFactory? ActiveFactory => scopedFactory.Value ?? defaultFactory;

    public const string Schema = """
        CREATE TABLE IF NOT EXISTS cn110_character_lifecycle_r143(
            account_id INTEGER NOT NULL, operation_key TEXT NOT NULL,
            kind TEXT NOT NULL CHECK(kind IN ('create','delete')),
            request_hash BLOB NOT NULL CHECK(length(request_hash)=32),
            outcome INTEGER NOT NULL, character_id INTEGER,
            committed_at INTEGER NOT NULL,
            PRIMARY KEY(account_id,operation_key));
        """;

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
    public static void EnsureTables(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = Schema;
        command.ExecuteNonQuery();
    }

    public static string Resolve(long account, long character, string family, ushort sequence,
        ReadOnlySpan<byte> request) =>
        Cn110EconomicWireReplayR130.Resolve(account, character, family, sequence, request);

    public static IDisposable BeginCreate(long account, string key, ReadOnlySpan<byte> request) =>
        Begin(new Pending("create", account, null, key, SHA256.HashData(request)));

    public static IDisposable BeginDelete(long account, long character, string key,
        ReadOnlySpan<byte> request) =>
        Begin(new Pending("delete", account, character, key, SHA256.HashData(request)));

    private static IDisposable Begin(Pending pending)
    {
        Pending? previous = ambient.Value;
        ambient.Value = pending;
        return new Scope(previous);
    }

    public static CreateReplay? ReplayCreate(long account, string key, ReadOnlySpan<byte> request)
    {
        var row = Read(account, key, "create", request);
        if (row == null) return null;
        CharacterRecord? character = row.Value.Character is long id ? Store().Find(account, id) : null;
        return new CreateReplay((CharacterCreateOutcome)row.Value.Outcome, character);
    }

    public static DeleteReplay? ReplayDelete(long account, string key, ReadOnlySpan<byte> request)
    {
        var row = Read(account, key, "delete", request);
        if (row?.Character is not long id) return null;
        return new DeleteReplay(id, Store().List(account));
    }

    public static void RecordCreateFailure(long account, string key, ReadOnlySpan<byte> request,
        CharacterCreateOutcome outcome)
    {
        if (outcome == CharacterCreateOutcome.Created) throw new ArgumentException("Created must commit with the roster row");
        SqliteConnectionFactory source = ActiveFactory ?? throw new InvalidOperationException("R143 is unavailable");
        using var connection = source.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        Insert(connection, transaction, new Pending("create", account, null, key, SHA256.HashData(request)),
            (int)outcome, null);
        transaction.Commit();
    }

    // Called by SqliteCharacterStore in the same transaction that inserts the character.
    internal static void CommitCreate(SqliteConnection connection, SqliteTransaction transaction,
        CharacterCreateResult result)
    {
        Pending? pending = ambient.Value;
        if (pending is not { Kind: "create" } || result.Character is not { } character ||
            character.AccountId != pending.Account) return;
        Insert(connection, transaction, pending, (int)result.Outcome, character.Id);
    }

    // Called by SqliteCharacterStore in the same transaction that deletes and compacts the roster.
    internal static void CommitDelete(SqliteConnection connection, SqliteTransaction transaction,
        long account, CharacterDeletionResult result)
    {
        Pending? pending = ambient.Value;
        if (pending is not { Kind: "delete" } || pending.Account != account ||
            pending.Character != result.CharacterId) return;
        Insert(connection, transaction, pending, 1, result.CharacterId);
    }

    private static void Insert(SqliteConnection connection, SqliteTransaction transaction, Pending pending,
        int outcome, long? character)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO cn110_character_lifecycle_r143
                (account_id,operation_key,kind,request_hash,outcome,character_id,committed_at)
            VALUES($account,$key,$kind,$hash,$outcome,$character,unixepoch())
            ON CONFLICT(account_id,operation_key) DO NOTHING
            """;
        command.Parameters.AddWithValue("$account", pending.Account);
        command.Parameters.AddWithValue("$key", pending.Key);
        command.Parameters.AddWithValue("$kind", pending.Kind);
        command.Parameters.AddWithValue("$hash", pending.Hash);
        command.Parameters.AddWithValue("$outcome", outcome);
        command.Parameters.AddWithValue("$character", (object?)character ?? DBNull.Value);
        command.ExecuteNonQuery();
    }

    private static (int Outcome, long? Character)? Read(long account, string key, string kind,
        ReadOnlySpan<byte> request)
    {
        SqliteConnectionFactory source = ActiveFactory ?? throw new InvalidOperationException("R143 is unavailable");
        byte[] hash = SHA256.HashData(request);
        using var connection = source.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT request_hash,outcome,character_id FROM cn110_character_lifecycle_r143
            WHERE account_id=$account AND operation_key=$key AND kind=$kind
            """;
        command.Parameters.AddWithValue("$account", account);
        command.Parameters.AddWithValue("$key", key);
        command.Parameters.AddWithValue("$kind", kind);
        using var reader = command.ExecuteReader();
        if (!reader.Read()) return null;
        if (!CryptographicOperations.FixedTimeEquals((byte[])reader[0], hash))
            throw new InvalidDataException("Roster request key belongs to another body");
        return (reader.GetInt32(1), reader.IsDBNull(2) ? null : reader.GetInt64(2));
    }

    private static SqliteCharacterStore Store() =>
        new(ActiveFactory ?? throw new InvalidOperationException("R143 is unavailable"));
}
