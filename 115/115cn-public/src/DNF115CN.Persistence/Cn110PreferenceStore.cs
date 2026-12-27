#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

// Native CN1.1.0 account settings are shared by the account, not by its characters.
public sealed partial class Cn110PreferenceStore(SqliteConnectionFactory factory)
{
    public Cn110ChatShortcutStore ChatShortcuts { get; } = new(factory);

    private static (string Table, string Column, string? Slot) Location(string kind) => kind switch
    {
        "preset" => ("account_option_preset", "preset", "slot"),
        "emoticon" => ("account_emoticon_shortcut", "entries", "shortcut_set"),
        "gamepad-keys" => ("account_gamepad_setting", "key_state", null),
        "gamepad-options" => ("account_gamepad_setting", "options", null),
        "hidden" => ("account_community_setting", "hidden_channels", null),
        "message" => ("account_community_setting", "state_message", null),
        "scoped" => ("account_scoped_option", "entries", "option_group"),
        _ => throw new ArgumentException("Unknown preference kind", nameof(kind))
    };

    public byte[]? Read(long account, string kind, int slot = 0)
    {
        var (table, column, key) = Location(kind);
        using var db = factory.Open(); using var command = db.CreateCommand();
        command.CommandText = $"SELECT {column} FROM {table} WHERE account_id=$a" + (key == null ? "" : $" AND {key}=$s");
        command.Parameters.AddWithValue("$a", account); command.Parameters.AddWithValue("$s", slot);
        return command.ExecuteScalar() as byte[];
    }

    // All account notifications for one login represent the same SQLite read snapshot.
    public Dictionary<(string Kind, int Slot), byte[]> ReadAccountSnapshot(long account)
    {
        using var db = factory.Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            SELECT 'preset',slot,preset FROM account_option_preset WHERE account_id=$a
            UNION ALL SELECT 'emoticon',shortcut_set,entries FROM account_emoticon_shortcut WHERE account_id=$a
            UNION ALL SELECT 'gamepad-keys',0,key_state FROM account_gamepad_setting WHERE account_id=$a
            UNION ALL SELECT 'gamepad-options',0,options FROM account_gamepad_setting WHERE account_id=$a
            UNION ALL SELECT 'hidden',0,hidden_channels FROM account_community_setting WHERE account_id=$a
            UNION ALL SELECT 'scoped',option_group,entries FROM account_scoped_option WHERE account_id=$a
            """;
        command.Parameters.AddWithValue("$a", account);
        using var reader = command.ExecuteReader();
        var result = new Dictionary<(string, int), byte[]>();
        while (reader.Read())
        {
            if (reader[2] is not byte[] value) continue;
            string kind = reader.GetString(0);
            int slot = reader.GetInt32(1);
            if (kind == "scoped") value = UsableScopedRows(slot, value);
            else
            {
                try { Validate(kind, slot, value); }
                catch (InvalidDataException) { continue; }
            }
            result.Add((kind, slot), value);
        }
        return result;
    }

    // Single transaction checks ownership, merges sparse maps, and updates one field only.
    public bool Save(long account, long character, string kind, int slot, byte[] value)
    {
        Validate(kind, slot, value);
        var (table, column, key) = Location(kind);
        using var db = factory.Open(); using var tx = db.BeginTransaction(deferred: false);
        using var command = db.CreateCommand(); command.Transaction = tx;
        command.Parameters.AddWithValue("$a", account); command.Parameters.AddWithValue("$c", character);
        command.Parameters.AddWithValue("$s", slot);
        command.CommandText = "SELECT 1 FROM character WHERE account_id=$a AND character_id=$c";
        if (command.ExecuteScalar() == null) return false;
        if (kind == "scoped")
        {
            command.CommandText = "SELECT entries FROM account_scoped_option WHERE account_id=$a AND option_group=$s";
            byte[] previous = UsableScopedRows(slot, command.ExecuteScalar() as byte[] ?? []);
            int width = Width(slot); var rows = new SortedDictionary<ushort, byte[]>();
            foreach (var data in new[] { previous, value })
                for (int at = 0; at < data.Length; at += width)
                    rows[BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at))] = data.AsSpan(at, width).ToArray();
            value = rows.Values.SelectMany(row => row).ToArray();
            Validate(kind, slot, value);
        }
        command.Parameters.AddWithValue("$v", value);
        command.CommandText = key == null
            ? $"INSERT INTO {table}(account_id,{column}) VALUES($a,$v) ON CONFLICT(account_id) DO UPDATE SET {column}=excluded.{column}"
            : $"INSERT INTO {table}(account_id,{key},{column}) VALUES($a,$s,$v) ON CONFLICT(account_id,{key}) DO UPDATE SET {column}=excluded.{column}";
        command.ExecuteNonQuery(); tx.Commit(); return true;
    }

    // Old saves can satisfy SQLite's byte-length check while containing obsolete slot numbers.
    // Keep the last complete value for each supported slot, matching the sparse-update merge.
    private static byte[] UsableScopedRows(int group, byte[] value)
    {
        int width = Width(group), capacity = Capacity(group);
        if (width == 0) return [];
        var rows = new SortedDictionary<ushort, byte[]>();
        for (int at = 0; at + width <= value.Length; at += width)
        {
            ushort key = BinaryPrimitives.ReadUInt16LittleEndian(value.AsSpan(at));
            if (key < capacity) rows[key] = value.AsSpan(at, width).ToArray();
        }
        return rows.Values.SelectMany(row => row).ToArray();
    }

    public static int Capacity(int group) => group switch
    { 2 => 90, 8 => 144, 14 or 15 => 3, 16 or 17 => 7, 18 => 6, 24 or 26 => 1, 25 => 18, _ => 0 };
    public static int Width(int group) => group switch { 2 => 6, 8 => 24, _ when Capacity(group) > 0 => 4, _ => 0 };

    private static void Validate(string kind, int slot, byte[] value)
    {
        bool valid = kind switch
        {
            "preset" => slot is >= 0 and < 5 && value.Length == 1050,
            "emoticon" => slot is 0 or 1 && value.Length <= 6375 && value.Length % 25 == 0,
            "gamepad-keys" => value.Length == 1401,
            "gamepad-options" => value.Length == 10,
            "hidden" => value.Length == 100,
            "message" => value.Length <= 31,
            "scoped" => Width(slot) > 0 && value.Length % Width(slot) == 0 && value.Length / Width(slot) <= Capacity(slot),
            _ => false
        };
        if (!valid) throw new InvalidDataException("Invalid preference payload");
        if (kind == "hidden")
        {
            var channels = new HashSet<short>();
            for (int at = 0; at < value.Length; at += 2)
            {
                short channel = BinaryPrimitives.ReadInt16LittleEndian(value.AsSpan(at));
                if (channel != -1 && !channels.Add(channel)) throw new InvalidDataException("Repeated hidden channel");
            }
        }
        if (kind == "scoped")
        {
            var seen = new HashSet<ushort>();
            for (int at = 0; at < value.Length; at += Width(slot))
            {
                ushort index = BinaryPrimitives.ReadUInt16LittleEndian(value.AsSpan(at));
                if (index >= Capacity(slot) || !seen.Add(index)) throw new InvalidDataException("Invalid preference map key");
            }
        }
    }

    public KeyValuePair<ushort, byte>[] ReadGuides(long account, long character)
    {
        using var db = factory.Open(); using var command = db.CreateCommand();
        command.CommandText = "SELECT g.skill,g.shown FROM character_skill_guide g JOIN character c USING(character_id) WHERE c.account_id=$a AND c.character_id=$c ORDER BY g.skill";
        command.Parameters.AddWithValue("$a", account); command.Parameters.AddWithValue("$c", character);
        using var reader = command.ExecuteReader(); var rows = new List<KeyValuePair<ushort, byte>>();
        while (reader.Read()) rows.Add(new(checked((ushort)reader.GetInt32(0)), checked((byte)reader.GetInt32(1))));
        return rows.ToArray();
    }

    public bool SaveGuides(long account, long character, IReadOnlyDictionary<ushort, byte> increments)
    {
        if (increments.Count is < 1 or > 255 || increments.Any(row => row.Value == 0)) throw new InvalidDataException("Invalid skill guide entries");
        using var db = factory.Open(); using var tx = db.BeginTransaction(deferred: false);
        using var command = db.CreateCommand(); command.Transaction = tx;
        command.Parameters.AddWithValue("$a", account); command.Parameters.AddWithValue("$c", character);
        command.CommandText = "SELECT 1 FROM character WHERE account_id=$a AND character_id=$c";
        if (command.ExecuteScalar() == null) return false;
        command.CommandText = "SELECT skill FROM character_skill_guide WHERE character_id=$c";
        var ids = new HashSet<ushort>();
        using (var reader = command.ExecuteReader()) while (reader.Read()) ids.Add(checked((ushort)reader.GetInt32(0)));
        ids.UnionWith(increments.Keys); if (ids.Count > 255) return false;
        command.CommandText = "INSERT INTO character_skill_guide(character_id,skill,shown) VALUES($c,$s,MIN(5,$v)) ON CONFLICT(character_id,skill) DO UPDATE SET shown=MIN(5,shown+excluded.shown)";
        command.Parameters.AddWithValue("$s", 0); command.Parameters.AddWithValue("$v", 0);
        foreach (var row in increments)
        {
            command.Parameters["$s"].Value = row.Key; command.Parameters["$v"].Value = row.Value;
            command.ExecuteNonQuery();
        }
        tx.Commit(); return true;
    }

    internal static void Migrate(SqliteConnection db, SqliteTransaction tx)
    {
        using var command = db.CreateCommand(); command.Transaction = tx;
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS account_community_setting(
                account_id INTEGER PRIMARY KEY REFERENCES account(account_id) ON DELETE CASCADE,
                hidden_channels BLOB CHECK(hidden_channels IS NULL OR (typeof(hidden_channels)='blob' AND length(hidden_channels)=100)),
                state_message BLOB CHECK(state_message IS NULL OR (typeof(state_message)='blob' AND length(state_message)<=31)));
            CREATE TABLE IF NOT EXISTS account_gamepad_setting(
                account_id INTEGER PRIMARY KEY REFERENCES account(account_id) ON DELETE CASCADE,
                key_state BLOB CHECK(key_state IS NULL OR (typeof(key_state)='blob' AND length(key_state)=1401)),
                options BLOB CHECK(options IS NULL OR (typeof(options)='blob' AND length(options)=10)));
            CREATE TABLE IF NOT EXISTS account_emoticon_shortcut(
                account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
                shortcut_set INTEGER NOT NULL CHECK(shortcut_set IN(0,1)),
                entries BLOB NOT NULL CHECK(typeof(entries)='blob' AND length(entries)%25=0 AND length(entries)<=6375),
                PRIMARY KEY(account_id,shortcut_set));
            CREATE TABLE IF NOT EXISTS account_option_preset(
                account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
                slot INTEGER NOT NULL CHECK(slot BETWEEN 0 AND 4),
                preset BLOB NOT NULL CHECK(typeof(preset)='blob' AND length(preset)=1050), PRIMARY KEY(account_id,slot));
            CREATE TABLE IF NOT EXISTS account_scoped_option(
                account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
                option_group INTEGER NOT NULL CHECK(option_group IN(2,8,14,15,16,17,18,24,25,26)),
                entries BLOB NOT NULL CHECK(typeof(entries)='blob' AND CASE option_group
                    WHEN 2 THEN length(entries)%6=0 AND length(entries)<=540
                    WHEN 8 THEN length(entries)%24=0 AND length(entries)<=3456
                    ELSE length(entries)%4=0 AND length(entries)<=CASE option_group
                        WHEN 14 THEN 12 WHEN 15 THEN 12 WHEN 16 THEN 28 WHEN 17 THEN 28
                        WHEN 18 THEN 24 WHEN 25 THEN 72 ELSE 4 END END), PRIMARY KEY(account_id,option_group));
            CREATE TABLE IF NOT EXISTS character_skill_guide(
                character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
                skill INTEGER NOT NULL CHECK(skill BETWEEN 0 AND 65535),
                shown INTEGER NOT NULL CHECK(shown BETWEEN 1 AND 255), PRIMARY KEY(character_id,skill)) WITHOUT ROWID;
            """;
        command.ExecuteNonQuery();
    }
}
