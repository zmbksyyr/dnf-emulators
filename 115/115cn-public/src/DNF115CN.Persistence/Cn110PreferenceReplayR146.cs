#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

internal static class Cn110PreferenceReplayCursorR146
{
    private static readonly string Epoch = Guid.NewGuid().ToString("N");
    public const string Schema = """
        CREATE TABLE IF NOT EXISTS cn110_preference_replay_r146(
            account_id INTEGER NOT NULL, character_id INTEGER NOT NULL,
            family TEXT NOT NULL, slot INTEGER NOT NULL, entry_key INTEGER NOT NULL,
            epoch TEXT NOT NULL, authentication INTEGER NOT NULL, selection INTEGER NOT NULL,
            sequence INTEGER NOT NULL CHECK(sequence BETWEEN 0 AND 65535),
            fingerprint BLOB NOT NULL CHECK(length(fingerprint)=32), updated_at INTEGER NOT NULL,
            PRIMARY KEY(account_id,character_id,family,slot,entry_key));
        """;

    internal static void EnsureTables(SqliteConnection db)
    { using var q = db.CreateCommand(); q.CommandText = Schema; q.ExecuteNonQuery(); }

    internal static bool Accept(SqliteConnection db, SqliteTransaction tx, long account, long character,
        string family, int slot, int entryKey, long authentication, long selection, ushort sequence,
        ReadOnlySpan<byte> request, out bool apply)
    {
        if (family.Length is < 1 or > 40 || request.Length == 0) throw new InvalidDataException("Invalid preference replay identity");
        byte[] hash = SHA256.HashData(request); long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        using var q = db.CreateCommand(); q.Transaction = tx;
        q.Parameters.AddWithValue("$a", account); q.Parameters.AddWithValue("$c", character);
        q.Parameters.AddWithValue("$f", family); q.Parameters.AddWithValue("$slot", slot); q.Parameters.AddWithValue("$key", entryKey);
        q.CommandText = "SELECT epoch,authentication,selection,sequence,fingerprint FROM cn110_preference_replay_r146 WHERE account_id=$a AND character_id=$c AND family=$f AND slot=$slot AND entry_key=$key";
        using (var r = q.ExecuteReader()) if (r.Read())
        {
            string epoch = r.GetString(0); long auth = r.GetInt64(1), select = r.GetInt64(2);
            ushort prior = checked((ushort)r.GetInt32(3)); byte[] oldHash = (byte[])r[4]; r.Close();
            if (epoch == Epoch)
            {
                if (authentication < auth || (authentication == auth && selection < select)) { apply = false; return true; }
                if (authentication == auth && selection == select)
                {
                    if (sequence == prior) { apply = false; return CryptographicOperations.FixedTimeEquals(oldHash, hash); }
                    if (unchecked((ushort)(sequence - prior)) is not (> 0 and < 32768)) { apply = false; return true; }
                }
            }
        }
        q.Parameters.AddWithValue("$epoch", Epoch); q.Parameters.AddWithValue("$auth", authentication);
        q.Parameters.AddWithValue("$select", selection); q.Parameters.AddWithValue("$seq", sequence);
        q.Parameters.AddWithValue("$hash", hash); q.Parameters.AddWithValue("$now", now);
        q.CommandText = """
            INSERT INTO cn110_preference_replay_r146(account_id,character_id,family,slot,entry_key,epoch,authentication,selection,sequence,fingerprint,updated_at) VALUES($a,$c,$f,$slot,$key,$epoch,$auth,$select,$seq,$hash,$now)
            ON CONFLICT(account_id,character_id,family,slot,entry_key) DO UPDATE SET
              epoch=excluded.epoch,authentication=excluded.authentication,selection=excluded.selection,
              sequence=excluded.sequence,fingerprint=excluded.fingerprint,updated_at=excluded.updated_at
            """;
        q.ExecuteNonQuery(); apply = true; return true;
    }
}

public sealed partial class Cn110PreferenceStore
{
    public static void EnsureReplayTablesR146(SqliteConnection db) => Cn110PreferenceReplayCursorR146.EnsureTables(db);

    public bool SaveStableR146(long account, long character, string kind, int slot, byte[] value,
        long authentication, long selection, ushort sequence)
    {
        Validate(kind, slot, value); var (table, column, key) = Location(kind);
        using var db = factory.Open(); using var tx = db.BeginTransaction(deferred: false);
        using var owner = db.CreateCommand(); owner.Transaction = tx;
        owner.CommandText = "SELECT 1 FROM character WHERE account_id=$a AND character_id=$c";
        owner.Parameters.AddWithValue("$a", account); owner.Parameters.AddWithValue("$c", character);
        if (owner.ExecuteScalar() == null) return false;
        if (!Cn110PreferenceReplayCursorR146.Accept(db, tx, account, 0, kind, slot, 0,
                authentication, selection, sequence, value, out bool apply)) return false;
        if (apply)
        {
            using var q = db.CreateCommand(); q.Transaction = tx;
            q.Parameters.AddWithValue("$a", account); q.Parameters.AddWithValue("$s", slot); q.Parameters.AddWithValue("$v", value);
            q.CommandText = key == null
                ? $"INSERT INTO {table}(account_id,{column}) VALUES($a,$v) ON CONFLICT(account_id) DO UPDATE SET {column}=excluded.{column}"
                : $"INSERT INTO {table}(account_id,{key},{column}) VALUES($a,$s,$v) ON CONFLICT(account_id,{key}) DO UPDATE SET {column}=excluded.{column}";
            q.ExecuteNonQuery();
        }
        tx.Commit(); return true;
    }

    public bool SaveScopedStableR146(long account, long character, byte group, byte[][] rows,
        long authentication, long selection, ushort sequence)
    {
        int width = Width(group); if (width == 0 || rows.Any(r => r.Length != width)) return false;
        using var db = factory.Open(); using var tx = db.BeginTransaction(deferred: false);
        using var q = db.CreateCommand(); q.Transaction = tx;
        q.Parameters.AddWithValue("$a", account); q.Parameters.AddWithValue("$c", character);
        q.CommandText = "SELECT 1 FROM character WHERE account_id=$a AND character_id=$c";
        if (q.ExecuteScalar() == null) return false;
        var accepted = new List<byte[]>();
        foreach (byte[] row in rows)
        {
            int key = BinaryPrimitives.ReadUInt16LittleEndian(row);
            if (!Cn110PreferenceReplayCursorR146.Accept(db, tx, account, 0, "scoped", group, key,
                    authentication, selection, sequence, row, out bool apply)) return false;
            if (apply) accepted.Add(row);
        }
        if (accepted.Count != 0)
        {
            q.Parameters.AddWithValue("$g", group); q.CommandText = "SELECT entries FROM account_scoped_option WHERE account_id=$a AND option_group=$g";
            byte[] previous = UsableScopedRows(group, q.ExecuteScalar() as byte[] ?? []);
            var merged = new SortedDictionary<ushort, byte[]>();
            foreach (var source in previous.Chunk(width).Concat(accepted)) merged[BinaryPrimitives.ReadUInt16LittleEndian(source)] = source;
            byte[] value = merged.Values.SelectMany(v => v).ToArray(); Validate("scoped", group, value);
            q.Parameters.AddWithValue("$v", value);
            q.CommandText = "INSERT INTO account_scoped_option(account_id,option_group,entries) VALUES($a,$g,$v) ON CONFLICT(account_id,option_group) DO UPDATE SET entries=excluded.entries";
            q.ExecuteNonQuery();
        }
        else if (rows.Length == 0)
        {
            q.Parameters.AddWithValue("$g", group);
            q.Parameters.AddWithValue("$v", Array.Empty<byte>());
            q.CommandText = "INSERT OR IGNORE INTO account_scoped_option(account_id,option_group,entries) VALUES($a,$g,$v)";
            q.ExecuteNonQuery();
        }
        tx.Commit(); return true;
    }
}

public sealed partial class SqliteCharacterOptionStore
{
    public bool SaveStableR146(long account, long character, byte group, IReadOnlyList<ClientSettingRecord> rows,
        long authentication, long selection, ushort sequence)
    {
        if (group == 0 || rows.Count is 0 or > 256 || rows.Select(r => r.Key).Distinct().Count() != rows.Count) return false;
        using var db = factory.Open(); using var tx = db.BeginTransaction(deferred: false);
        using var q = db.CreateCommand(); q.Transaction = tx;
        q.Parameters.AddWithValue("$a", account); q.Parameters.AddWithValue("$c", character);
        q.CommandText = "SELECT 1 FROM character WHERE account_id=$a AND character_id=$c";
        if (q.ExecuteScalar() == null) return false;
        q.Parameters.AddWithValue("$g", group); q.Parameters.AddWithValue("$k", 0); q.Parameters.AddWithValue("$v", 0);
        foreach (var row in rows)
        {
            byte[] body = new byte[4]; BinaryPrimitives.WriteUInt16LittleEndian(body, checked((ushort)row.Key)); BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2), checked((ushort)row.Value));
            if (!Cn110PreferenceReplayCursorR146.Accept(db, tx, account, character, "scoped", group, row.Key,
                    authentication, selection, sequence, body, out bool apply)) return false;
            if (!apply) continue;
            q.Parameters["$k"].Value = row.Key; q.Parameters["$v"].Value = row.Value;
            q.CommandText = "INSERT INTO character_client_option(character_id,option_group,option_key,option_value) VALUES($c,$g,$k,$v) ON CONFLICT(character_id,option_group,option_key) DO UPDATE SET option_value=excluded.option_value";
            q.ExecuteNonQuery();
        }
        tx.Commit(); return true;
    }
}

public sealed partial class Cn110ChatShortcutStore
{
    public bool SaveStableR146(long account, long character, byte scope, byte[] updates,
        long authentication, long selection, ushort sequence)
    {
        if (scope > 1) return false; Validate(updates);
        using var db = factory.Open(); using var tx = db.BeginTransaction(deferred: false);
        using var q = db.CreateCommand(); q.Transaction = tx;
        q.Parameters.AddWithValue("$a", account); q.Parameters.AddWithValue("$c", character);
        q.CommandText = "SELECT 1 FROM character WHERE account_id=$a AND character_id=$c";
        if (q.ExecuteScalar() == null) return false;
        var accepted = new List<byte[]>();
        foreach (byte[] row in updates.Chunk(RowBytes))
        {
            int key = BinaryPrimitives.ReadUInt16LittleEndian(row);
            if (!Cn110PreferenceReplayCursorR146.Accept(db, tx, account, scope == 1 ? 0 : character,
                    "chat-shortcut", scope, key, authentication, selection, sequence, row, out bool apply)) return false;
            if (apply) accepted.Add(row);
        }
        if (accepted.Count != 0)
        {
            var (table, keyColumn, owner) = scope == 1 ? ("account_chat_shortcut", "account_id", "$a") : ("character_chat_shortcut", "character_id", "$c");
            q.CommandText = $"SELECT entries FROM {table} WHERE {keyColumn}={owner}";
            byte[] previous = q.ExecuteScalar() as byte[] ?? []; var merged = new SortedDictionary<ushort, byte[]>();
            foreach (byte[] row in previous.Chunk(RowBytes).Where(r => r.Length == RowBytes).Concat(accepted)) merged[BinaryPrimitives.ReadUInt16LittleEndian(row)] = row;
            q.Parameters.AddWithValue("$rows", merged.Values.SelectMany(r => r).ToArray());
            q.CommandText = $"INSERT INTO {table}({keyColumn},entries) VALUES({owner},$rows) ON CONFLICT({keyColumn}) DO UPDATE SET entries=excluded.entries";
            q.ExecuteNonQuery();
        }
        tx.Commit(); return true;
    }
}
