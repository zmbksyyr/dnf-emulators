#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class Cn110ChatShortcutStore(SqliteConnectionFactory factory)
{
    public const int Slots = 10;
    public const int TextBytes = 60;
    public const int RowBytes = 2 + TextBytes;

    public static void Validate(byte[] rows)
    {
        if (rows.Length > Slots * RowBytes || rows.Length % RowBytes != 0)
            throw new InvalidDataException("Invalid chat shortcut row count");
        int seen = 0;
        for (int at = 0; at < rows.Length; at += RowBytes)
        {
            int slot = BinaryPrimitives.ReadUInt16LittleEndian(rows.AsSpan(at));
            if (slot >= Slots || (seen & (1 << slot)) != 0)
                throw new InvalidDataException("Invalid or duplicate chat shortcut slot");
            seen |= 1 << slot;
        }
    }

    // Old databases can contain valid-width rows with obsolete keys or repeated slots.
    // Accept only complete rows from storage. New network updates are still validated strictly.
    private static byte[]? ReadSaved(object value)
    {
        if (value is not byte[] data) return null;
        var rows = new SortedDictionary<ushort, byte[]>();
        for (int offset = 0; offset + RowBytes <= data.Length; offset += RowBytes)
        {
            ushort key = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset));
            if (key < Slots) rows[key] = data.AsSpan(offset, RowBytes).ToArray();
        }
        return rows.Values.SelectMany(row => row).ToArray();
    }

    internal static void EnsureTables(SqliteConnection db)
    {
        using var tx = db.BeginTransaction();
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS account_chat_shortcut(
                account_id INTEGER PRIMARY KEY REFERENCES account(account_id) ON DELETE CASCADE,
                entries BLOB NOT NULL CHECK(typeof(entries)='blob' AND length(entries)<=620 AND length(entries)%62=0));
            CREATE TABLE IF NOT EXISTS character_chat_shortcut(
                character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,
                entries BLOB NOT NULL CHECK(typeof(entries)='blob' AND length(entries)<=620 AND length(entries)%62=0));
            """;
        cmd.ExecuteNonQuery();
        tx.Commit();
    }

    public (byte[]? Account, byte[]? Character)? Read(long account, long character)
    {
        using var db = factory.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT a.entries,s.entries FROM character c
            LEFT JOIN account_chat_shortcut a USING(account_id)
            LEFT JOIN character_chat_shortcut s USING(character_id)
            WHERE c.account_id=$a AND c.character_id=$c
            """;
        cmd.Parameters.AddWithValue("$a", account);
        cmd.Parameters.AddWithValue("$c", character);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) return null;
        return (ReadSaved(reader[0]), ReadSaved(reader[1]));
    }

    public bool Save(long account, long character, byte scope, byte[] updates)
    {
        if (scope > 1) throw new InvalidDataException("Invalid chat shortcut scope");
        Validate(updates);
        using var db = factory.Open();
        using var tx = db.BeginTransaction(deferred: false);
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.Parameters.AddWithValue("$a", account);
        cmd.Parameters.AddWithValue("$c", character);
        cmd.CommandText = "SELECT 1 FROM character WHERE account_id=$a AND character_id=$c";
        if (cmd.ExecuteScalar() == null) return false;

        var (table, key, owner) = scope == 1
            ? ("account_chat_shortcut", "account_id", "$a")
            : ("character_chat_shortcut", "character_id", "$c");
        cmd.CommandText = $"SELECT entries FROM {table} WHERE {key}={owner}";
        byte[] previous = ReadSaved(cmd.ExecuteScalar() ?? DBNull.Value) ?? [];
        var merged = new SortedDictionary<ushort, byte[]>();
        foreach (var source in new[] { previous, updates })
            for (int at = 0; at < source.Length; at += RowBytes)
                merged[BinaryPrimitives.ReadUInt16LittleEndian(source.AsSpan(at))] = source.AsSpan(at, RowBytes).ToArray();
        cmd.CommandText = $"INSERT INTO {table}({key},entries) VALUES({owner},$rows) ON CONFLICT({key}) DO UPDATE SET entries=excluded.entries";
        cmd.Parameters.AddWithValue("$rows", merged.Values.SelectMany(row => row).ToArray());
        cmd.ExecuteNonQuery();
        tx.Commit();
        return true;
    }
}
