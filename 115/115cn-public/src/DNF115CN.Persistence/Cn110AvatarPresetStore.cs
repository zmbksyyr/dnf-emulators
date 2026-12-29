#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed record AvatarPresetState(byte Capacity, byte Active, long Revision);
public sealed record AvatarPresetBinding(byte Position, long MainInstance, long? AppearanceInstance);
public sealed record AvatarPresetExpansion(AvatarPresetState Expected, byte Target, byte InitialCount = 1);
public sealed record AvatarPresetPage(byte Index, byte[] Name, AvatarPresetBinding[] Bindings);
public sealed record AvatarPresetSnapshot(AvatarPresetState State, AvatarPresetPage[] Pages);

public sealed partial class Cn110AvatarPresetStore(SqliteConnectionFactory factory, byte initialCount = 1)
{
    internal static void Migrate(SqliteConnection db, SqliteTransaction tx)
    {
        using var command = db.CreateCommand(); command.Transaction = tx;
        // Reviewed structural schema, not an executable import of the reference SQL.
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS character_avatar_presets(character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,
                capacity INTEGER NOT NULL CHECK(capacity BETWEEN 1 AND 10),active INTEGER NOT NULL CHECK(active=255 OR active>=0 AND active<capacity),revision INTEGER NOT NULL CHECK(revision>=0));
            CREATE TABLE IF NOT EXISTS character_avatar_preset_name(character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
                preset INTEGER NOT NULL CHECK(preset BETWEEN 0 AND 9),name BLOB NOT NULL CHECK(length(name) BETWEEN 1 AND 64),PRIMARY KEY(character_id,preset));
            CREATE TABLE IF NOT EXISTS character_avatar_preset_item(character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
                preset INTEGER NOT NULL CHECK(preset BETWEEN 0 AND 9),position INTEGER NOT NULL CHECK(position BETWEEN 0 AND 11),
                main_instance INTEGER NOT NULL REFERENCES character_item(instance_id) ON DELETE CASCADE,
                appearance_instance INTEGER REFERENCES character_item(instance_id) ON DELETE SET NULL,
                PRIMARY KEY(character_id,preset,position),UNIQUE(character_id,preset,main_instance),UNIQUE(character_id,preset,appearance_instance),CHECK(main_instance<>appearance_instance));
            """;
        command.ExecuteNonQuery();
    }

    public AvatarPresetSnapshot? Read(long account, long character)
    {
        using var db = factory.Open(); using var tx = db.BeginTransaction();
        var state = ReadState(db, tx, account, character, initialCount); if (state == null) return null;
        var pages = new List<AvatarPresetPage>();
        for (byte page = 0; page < state.Capacity; page++)
        {
            using var command = db.CreateCommand(); command.Transaction = tx;
            command.Parameters.AddWithValue("$c", character); command.Parameters.AddWithValue("$p", page);
            command.CommandText = "SELECT name FROM character_avatar_preset_name WHERE character_id=$c AND preset=$p";
            byte[] name = command.ExecuteScalar() as byte[] ?? [];
            command.CommandText = "SELECT position,main_instance,appearance_instance FROM character_avatar_preset_item WHERE character_id=$c AND preset=$p ORDER BY position";
            var bindings = new List<AvatarPresetBinding>(); using (var reader = command.ExecuteReader())
                while (reader.Read()) bindings.Add(new(checked((byte)reader.GetInt64(0)), reader.GetInt64(1), reader.IsDBNull(2) ? null : reader.GetInt64(2)));
            pages.Add(new(page, name, bindings.ToArray()));
        }
        tx.Commit(); return new(state, pages.ToArray());
    }

    internal static AvatarPresetState? ReadState(SqliteConnection db, SqliteTransaction tx, long account, long character, byte initial)
    {
        if (initial is < 1 or > 10) throw new ArgumentException("Invalid initial preset capacity");
        using var command = db.CreateCommand(); command.Transaction = tx;
        command.CommandText = "SELECT COALESCE(p.capacity,$i),COALESCE(p.active,255),COALESCE(p.revision,0) FROM character c LEFT JOIN character_avatar_presets p USING(character_id) WHERE c.account_id=$a AND c.character_id=$c";
        command.Parameters.AddWithValue("$a", account); command.Parameters.AddWithValue("$c", character); command.Parameters.AddWithValue("$i", initial);
        using var reader = command.ExecuteReader(); return reader.Read() ? new(checked((byte)reader.GetInt64(0)), checked((byte)reader.GetInt64(1)), reader.GetInt64(2)) : null;
    }

    internal static bool Expand(SqliteConnection db, SqliteTransaction tx, long account, long character, AvatarPresetExpansion grant)
    {
        if (grant.Target != grant.Expected.Capacity + 1 || grant.Target > 10) throw new InvalidDataException("Invalid preset expansion");
        var state = ReadState(db, tx, account, character, grant.InitialCount);
        if (state != grant.Expected) return false;
        WriteState(db, tx, character, state with { Capacity = grant.Target, Revision = checked(state.Revision + 1) }); return true;
    }

    // One transaction validates owner, replay identity, expected revision and all
    // inventory instances before replacing a page or swapping names/bindings/active.
    public InventoryUseResult? Change(long account, long character, string key, byte[] request, AvatarPresetState expected,
        byte page, byte[] response, byte[]? name = null, byte? swap = null, AvatarPresetBinding[]? bindings = null,
        IReadOnlyList<InventoryItemRecord>? expectedItems = null, bool reset = false)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Length > 128 || request.Length is < 1 or > 65536 || response.Length is < 1 or > 65536 ||
            (name != null ? 1 : 0) + (swap != null ? 1 : 0) + (bindings != null ? 1 : 0) + (reset ? 1 : 0) != 1 ||
            name is { Length: < 1 or > 64 } || name?.Contains((byte)0) == true || page >= expected.Capacity ||
            swap is byte swapIndex && (swapIndex >= expected.Capacity || swapIndex == page)) throw new InvalidDataException("Invalid preset edit");
        if (bindings != null && (bindings.Length > 12 || bindings.Select(x => x.Position).Distinct().Count() != bindings.Length ||
            bindings.Any(x => x.Position > 11 || x.MainInstance <= 0 || x.AppearanceInstance == x.MainInstance) ||
            bindings.SelectMany(x => x.AppearanceInstance is long appearance ? new[] { x.MainInstance, appearance } : new[] { x.MainInstance }).Distinct().Count() !=
                bindings.Sum(x => x.AppearanceInstance == null ? 1 : 2))) throw new InvalidDataException("Duplicate or invalid preset binding");
        byte[] hash = SHA256.HashData(request);
        using var db = factory.Open(); using var tx = db.BeginTransaction(deferred: false);
        var state = ReadState(db, tx, account, character, initialCount); if (state == null) return null;
        using var command = db.CreateCommand(); command.Transaction = tx;
        command.Parameters.AddWithValue("$c", character); command.Parameters.AddWithValue("$p", page); command.Parameters.AddWithValue("$k", key);
        command.CommandText = "SELECT request_hash,response FROM character_item_use WHERE character_id=$c AND operation_key=$k";
        using (var reader = command.ExecuteReader())
            if (reader.Read()) return hash.AsSpan().SequenceEqual((byte[])reader[0]) ? new(true, (byte[])reader[1]) : null;
        if (state != expected) return null;
        if (bindings != null)
        {
            var required = bindings.SelectMany(x => x.AppearanceInstance is long appearance ? new[] { x.MainInstance, appearance } : new[] { x.MainInstance }).ToHashSet();
            if (expectedItems == null || !required.SetEquals(expectedItems.Select(x => x.Instance))) return null;
            foreach (var item in expectedItems)
            {
                using var check = db.CreateCommand(); check.Transaction = tx;
                check.CommandText = "SELECT 1 FROM character_item WHERE character_id=$c AND instance_id=$id AND item_id=$item AND space=$space AND slot=$slot AND state=$state AND sockets=$sockets AND auxiliary=$aux AND fusion=$fusion AND avatar_suffix=$suffix";
                check.Parameters.AddWithValue("$c", character); check.Parameters.AddWithValue("$id", item.Instance); check.Parameters.AddWithValue("$item", (long)item.Item);
                check.Parameters.AddWithValue("$space", item.Address.Space); check.Parameters.AddWithValue("$slot", item.Address.Slot); check.Parameters.AddWithValue("$state", item.State);
                check.Parameters.AddWithValue("$sockets", item.Sockets); check.Parameters.AddWithValue("$aux", item.Auxiliary); check.Parameters.AddWithValue("$fusion", item.Fusion ?? Array.Empty<byte>());
                check.Parameters.AddWithValue("$suffix", (long)item.AvatarSuffix); if (check.ExecuteScalar() == null) return null;
            }
            command.CommandText = "DELETE FROM character_avatar_preset_item WHERE character_id=$c AND preset=$p"; command.ExecuteNonQuery();
            foreach (var binding in bindings) InsertBinding(db, tx, character, page, binding);
        }
        else if (reset)
        {
            command.CommandText = "SELECT EXISTS(SELECT 1 FROM character_avatar_preset_item WHERE character_id=$c AND preset=$p) OR EXISTS(SELECT 1 FROM character_avatar_preset_name WHERE character_id=$c AND preset=$p)";
            if (Convert.ToInt32(command.ExecuteScalar()) == 0) return null;
            command.CommandText = "DELETE FROM character_avatar_preset_item WHERE character_id=$c AND preset=$p; DELETE FROM character_avatar_preset_name WHERE character_id=$c AND preset=$p";
            command.ExecuteNonQuery();
        }
        else if (name != null)
        {
            command.Parameters.AddWithValue("$n", name);
            command.CommandText = "INSERT INTO character_avatar_preset_name(character_id,preset,name) VALUES($c,$p,$n) ON CONFLICT(character_id,preset) DO UPDATE SET name=excluded.name"; command.ExecuteNonQuery();
        }
        else if (swap is byte other)
        {
            command.Parameters.AddWithValue("$o", other);
            command.CommandText = "SELECT preset,name FROM character_avatar_preset_name WHERE character_id=$c AND preset IN ($p,$o)";
            var names = new List<(byte Page, byte[] Name)>(); using (var reader = command.ExecuteReader()) while (reader.Read()) names.Add((checked((byte)reader.GetInt64(0)), (byte[])reader[1]));
            command.CommandText = "SELECT preset,position,main_instance,appearance_instance FROM character_avatar_preset_item WHERE character_id=$c AND preset IN ($p,$o)";
            var rows = new List<(byte Page, AvatarPresetBinding Binding)>(); using (var reader = command.ExecuteReader()) while (reader.Read()) rows.Add((checked((byte)reader.GetInt64(0)), new(checked((byte)reader.GetInt64(1)), reader.GetInt64(2), reader.IsDBNull(3) ? null : reader.GetInt64(3))));
            command.CommandText = "DELETE FROM character_avatar_preset_name WHERE character_id=$c AND preset IN ($p,$o); DELETE FROM character_avatar_preset_item WHERE character_id=$c AND preset IN ($p,$o)"; command.ExecuteNonQuery();
            foreach (var row in names)
            {
                using var insert = db.CreateCommand(); insert.Transaction = tx; insert.CommandText = "INSERT INTO character_avatar_preset_name(character_id,preset,name) VALUES($c,$p,$n)";
                insert.Parameters.AddWithValue("$c", character); insert.Parameters.AddWithValue("$p", row.Page == page ? other : page); insert.Parameters.AddWithValue("$n", row.Name); insert.ExecuteNonQuery();
            }
            foreach (var row in rows) InsertBinding(db, tx, character, row.Page == page ? other : page, row.Binding);
            state = state with { Active = state.Active == page ? other : state.Active == other ? page : state.Active };
        }
        WriteState(db, tx, character, state with { Revision = checked(state.Revision + 1) });
        command.Parameters.AddWithValue("$h", hash); command.Parameters.AddWithValue("$r", response);
        command.CommandText = "INSERT INTO character_item_use(character_id,operation_key,request_hash,response) VALUES($c,$k,$h,$r)"; command.ExecuteNonQuery(); tx.Commit(); return new(false, (byte[])response.Clone());
    }

    static void InsertBinding(SqliteConnection db, SqliteTransaction tx, long character, byte page, AvatarPresetBinding row)
    {
        using var command = db.CreateCommand(); command.Transaction = tx; command.CommandText = "INSERT INTO character_avatar_preset_item(character_id,preset,position,main_instance,appearance_instance) VALUES($c,$p,$pos,$main,$appearance)";
        command.Parameters.AddWithValue("$c", character); command.Parameters.AddWithValue("$p", page); command.Parameters.AddWithValue("$pos", row.Position);
        command.Parameters.AddWithValue("$main", row.MainInstance); command.Parameters.AddWithValue("$appearance", (object?)row.AppearanceInstance ?? DBNull.Value); command.ExecuteNonQuery();
    }

    static void WriteState(SqliteConnection db, SqliteTransaction tx, long character, AvatarPresetState state)
    {
        using var command = db.CreateCommand(); command.Transaction = tx;
        command.CommandText = "INSERT INTO character_avatar_presets(character_id,capacity,active,revision) VALUES($c,$cap,$active,$rev) ON CONFLICT(character_id) DO UPDATE SET capacity=excluded.capacity,active=excluded.active,revision=excluded.revision";
        command.Parameters.AddWithValue("$c", character); command.Parameters.AddWithValue("$cap", state.Capacity); command.Parameters.AddWithValue("$active", state.Active); command.Parameters.AddWithValue("$rev", state.Revision); command.ExecuteNonQuery();
    }
}
