using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using DNF115CN.Persistence;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

public sealed record Cn115CanonicalTitleEntry110(int Slot, uint ItemId)
{
    public int Category => Slot / Cn115TitleWire110Store.CategoryStride;

    public int Index => Slot % Cn115TitleWire110Store.CategoryStride;
}

public sealed record Cn115CanonicalTitleState110(int Slot, uint ItemId, byte[] State)
{
    public int Category => Slot / Cn115TitleWire110Store.CategoryStride;

    public int Index => Slot % Cn115TitleWire110Store.CategoryStride;
}

public sealed record Cn115TitleBookOwnedRow(int ItemId, long ObtainedAt, long Source, int? DisplaySlot, int? BookSlot);

public sealed record Cn115TitleMoveOutcome110(
    bool Applied,
    string Reason,
    bool SlotOccupied,
    int ItemId,
    int SourceSpace,
    int SourceSlot,
    int DestinationSpace,
    int DestinationSlot,
    int DisplaySlot,
    byte[]? ItemState = null)
{
    public static Cn115TitleMoveOutcome110 Reject(string reason, bool slotOccupied = false)
    {
        return new Cn115TitleMoveOutcome110(false, reason, slotOccupied, 0, 0, 0, 0, 0, -1);
    }
}

public sealed class Cn115TitleWire110Store
{
    private readonly record struct Row(long Instance, int Item, int Space, int Slot, byte[] State);

    public const byte BookSpace = 100;

    public const int CategoryStride = 4096;

    public const int MaxSlot = 32767;

    public const int DefaultDisplayCapacity = 10;

    private readonly SqliteConnectionFactory factory;

    private readonly ITitleCatalogCn115? titleCatalog;

    private readonly object gate = new();

    private bool migrated;

    public int Capacity { get; }

    public Cn115TitleWire110Store(
        SqliteConnectionFactory factory,
        int capacity = DefaultDisplayCapacity,
        ITitleCatalogCn115? titleCatalog = null)
    {
        this.factory = factory ?? throw new ArgumentNullException(nameof(factory));
        this.titleCatalog = titleCatalog;
        Capacity = Math.Clamp(capacity, 1, 64);
    }

    public static int BookSlot(int category, int index)
    {
        long value = (long)category * CategoryStride + index;
        return value is < 0 or > MaxSlot ? -1 : (int)value;
    }

    public void EnsureSchema()
    {
        lock (gate)
        {
            if (migrated)
            {
                return;
            }
            using SqliteConnection connection = factory.Open();
            using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE IF NOT EXISTS cn115_character_title_book(
                    character_id INTEGER NOT NULL,
                    item_id      INTEGER NOT NULL CHECK(item_id > 0),
                    obtained_at  INTEGER NOT NULL,
                    source       INTEGER NOT NULL DEFAULT 0,
                    PRIMARY KEY(character_id, item_id)
                );
                CREATE TABLE IF NOT EXISTS cn115_character_title_slot(
                    character_id INTEGER NOT NULL,
                    slot_index   INTEGER NOT NULL CHECK(slot_index >= 0),
                    item_id      INTEGER NOT NULL CHECK(item_id > 0),
                    placed_at    INTEGER NOT NULL,
                    PRIMARY KEY(character_id, slot_index),
                    UNIQUE(character_id, item_id)
                );
                """;
            cmd.ExecuteNonQuery();
            migrated = true;
        }
    }

    public IReadOnlyList<Cn115CanonicalTitleEntry110> CanonicalBookEntries(long character)
    {
        return CanonicalBookStates(character).ConvertAll(static e => new Cn115CanonicalTitleEntry110(e.Slot, e.ItemId));
    }

    public List<Cn115CanonicalTitleState110> CanonicalBookStates(long character)
    {
        EnsureSchema();
        if (character <= 0)
        {
            return new List<Cn115CanonicalTitleState110>();
        }
        using SqliteConnection connection = factory.Open();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT slot, item_id, state FROM character_item WHERE character_id=$c AND space=$space ORDER BY slot, item_id";
        cmd.Parameters.AddWithValue("$c", character);
        cmd.Parameters.AddWithValue("$space", BookSpace);
        using SqliteDataReader reader = cmd.ExecuteReader();
        var list = new List<Cn115CanonicalTitleState110>();
        while (reader.Read())
        {
            int slot = reader.GetInt32(0);
            long itemId = reader.GetInt64(1);
            if (slot is >= 0 and <= MaxSlot && itemId is > 0 and <= uint.MaxValue)
            {
                byte[] state = reader.IsDBNull(2) ? Array.Empty<byte>() : (byte[])reader.GetValue(2);
                list.Add(new Cn115CanonicalTitleState110(slot, (uint)itemId, state));
            }
        }
        return list;
    }

    public IReadOnlyList<Cn115TitleBookOwnedRow> OwnedEntries(long character)
    {
        EnsureSchema();
        if (character <= 0)
        {
            return Array.Empty<Cn115TitleBookOwnedRow>();
        }
        using SqliteConnection connection = factory.Open();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT b.item_id, b.obtained_at, b.source, s.slot_index, i.slot
            FROM cn115_character_title_book b
            LEFT JOIN cn115_character_title_slot s
              ON s.character_id = b.character_id AND s.item_id = b.item_id
            LEFT JOIN character_item i
              ON i.character_id = b.character_id AND i.space = $space AND i.item_id = b.item_id
            WHERE b.character_id = $c
            ORDER BY COALESCE(s.slot_index, 999999), b.obtained_at, b.item_id
            """;
        cmd.Parameters.AddWithValue("$c", character);
        cmd.Parameters.AddWithValue("$space", BookSpace);
        using SqliteDataReader reader = cmd.ExecuteReader();
        var list = new List<Cn115TitleBookOwnedRow>();
        while (reader.Read())
        {
            list.Add(new Cn115TitleBookOwnedRow(
                reader.GetInt32(0),
                reader.GetInt64(1),
                reader.GetInt64(2),
                reader.IsDBNull(3) ? null : reader.GetInt32(3),
                reader.IsDBNull(4) ? null : reader.GetInt32(4)));
        }
        return list;
    }

    public int RestoreCatalogMappings(PvfTitleCollectionCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        EnsureSchema();
        int restored = 0;
        using SqliteConnection connection = factory.Open();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT item_id, slot FROM character_item WHERE space=$space ORDER BY slot, item_id";
        cmd.Parameters.AddWithValue("$space", BookSpace);
        using SqliteDataReader reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            int itemId = reader.GetInt32(0);
            int slot = reader.GetInt32(1);
            if (itemId > 0 && catalog.TryRestore((uint)itemId, slot / CategoryStride, slot % CategoryStride))
            {
                restored++;
            }
        }
        return restored;
    }

    public int PeekSourceItem(long account, long character, int space, int slot)
    {
        EnsureSchema();
        using SqliteConnection connection = factory.Open();
        using SqliteTransaction transaction = connection.BeginTransaction(deferred: true);
        if (!CharacterExists(connection, transaction, account, character))
        {
            return 0;
        }
        return ReadRow(connection, transaction, character, space, slot)?.Item ?? 0;
    }

    public Cn115TitleMoveOutcome110 IntoBook(
        long account,
        long character,
        int space,
        int slot,
        int category,
        int index,
        long now,
        bool allowEquipSource = false)
    {
        EnsureSchema();
        int targetBookSlot = BookSlot(category, index);
        if (targetBookSlot < 0)
        {
            return Cn115TitleMoveOutcome110.Reject($"book slot for category={category} index={index} is outside 0..{MaxSlot}");
        }
        if (!allowEquipSource && space == 3)
        {
            return Cn115TitleMoveOutcome110.Reject("equip space=3 source is disabled");
        }

        using SqliteConnection connection = factory.Open();
        using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
        if (!CharacterExists(connection, transaction, account, character))
        {
            transaction.Rollback();
            return Cn115TitleMoveOutcome110.Reject("identity");
        }
        Row? sourceRow = ReadRow(connection, transaction, character, space, slot);
        if (!sourceRow.HasValue)
        {
            transaction.Rollback();
            return Cn115TitleMoveOutcome110.Reject($"no character_item row at space={space} slot={slot}");
        }
        if (!IsTitleSource(sourceRow.Value.Item, out string reason))
        {
            transaction.Rollback();
            return Cn115TitleMoveOutcome110.Reject(reason);
        }
        Row? existingBookRow = ReadRow(connection, transaction, character, BookSpace, targetBookSlot);
        if (existingBookRow.HasValue && existingBookRow.Value.Instance != sourceRow.Value.Instance)
        {
            transaction.Rollback();
            return Cn115TitleMoveOutcome110.Reject(
                $"book slot {targetBookSlot} (category={category} index={index}) already holds item {existingBookRow.Value.Item}",
                slotOccupied: true);
        }
        if (!existingBookRow.HasValue && RelocateRow(connection, transaction, character, sourceRow.Value, BookSpace, targetBookSlot) != 1)
        {
            transaction.Rollback();
            return Cn115TitleMoveOutcome110.Reject("relocation-race");
        }

        long sourceEncoded = (long)(((ulong)(uint)space << 16) | (uint)(slot & 0xFFFF));
        int insertedBookRows;
        using (SqliteCommand cmd = connection.CreateCommand())
        {
            cmd.Transaction = transaction;
            cmd.CommandText = """
                INSERT INTO cn115_character_title_book(character_id, item_id, obtained_at, source)
                VALUES($c, $i, $now, $s)
                ON CONFLICT(character_id, item_id) DO NOTHING
                """;
            cmd.Parameters.AddWithValue("$c", character);
            cmd.Parameters.AddWithValue("$i", sourceRow.Value.Item);
            cmd.Parameters.AddWithValue("$now", now);
            cmd.Parameters.AddWithValue("$s", sourceEncoded);
            insertedBookRows = cmd.ExecuteNonQuery();
        }

        int displaySlot = CompatDisplaySlot(connection, transaction, character, sourceRow.Value.Item);
        if (displaySlot >= 0)
        {
            using (SqliteCommand del = connection.CreateCommand())
            {
                del.Transaction = transaction;
                del.CommandText = "DELETE FROM cn115_character_title_slot WHERE character_id=$c AND (slot_index=$slot OR item_id=$i)";
                del.Parameters.AddWithValue("$c", character);
                del.Parameters.AddWithValue("$slot", displaySlot);
                del.Parameters.AddWithValue("$i", sourceRow.Value.Item);
                del.ExecuteNonQuery();
            }
            using SqliteCommand ins = connection.CreateCommand();
            ins.Transaction = transaction;
            ins.CommandText = "INSERT INTO cn115_character_title_slot(character_id, slot_index, item_id, placed_at) VALUES($c, $slot, $i, $now)";
            ins.Parameters.AddWithValue("$c", character);
            ins.Parameters.AddWithValue("$slot", displaySlot);
            ins.Parameters.AddWithValue("$i", sourceRow.Value.Item);
            ins.Parameters.AddWithValue("$now", now);
            ins.ExecuteNonQuery();
        }

        transaction.Commit();
        return new Cn115TitleMoveOutcome110(
            Applied: true,
            Reason: insertedBookRows > 0 ? "moved+granted" : "moved",
            SlotOccupied: false,
            ItemId: sourceRow.Value.Item,
            SourceSpace: space,
            SourceSlot: slot,
            DestinationSpace: BookSpace,
            DestinationSlot: targetBookSlot,
            DisplaySlot: displaySlot);
    }

    public Cn115TitleMoveOutcome110 OutOfBook(
        long account,
        long character,
        int space,
        int slot,
        int category,
        int index,
        long now)
    {
        EnsureSchema();
        int bookSlot = BookSlot(category, index);
        if (bookSlot < 0)
        {
            return Cn115TitleMoveOutcome110.Reject($"book slot for category={category} index={index} is outside 0..{MaxSlot}");
        }

        using SqliteConnection connection = factory.Open();
        using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
        if (!CharacterExists(connection, transaction, account, character))
        {
            transaction.Rollback();
            return Cn115TitleMoveOutcome110.Reject("identity");
        }
        Row? bookRow = ReadRow(connection, transaction, character, BookSpace, bookSlot);
        if (!bookRow.HasValue)
        {
            transaction.Rollback();
            return Cn115TitleMoveOutcome110.Reject($"no book row at space={BookSpace} slot={bookSlot}");
        }

        int destSlot = slot;
        if (space == 0)
        {
            int bagLastSlot = EffectiveBagLastSlot(connection, transaction, character);
            if (destSlot > bagLastSlot)
            {
                destSlot = FirstEmptyBagSlot(connection, transaction, character, bagLastSlot);
                if (destSlot < 9)
                {
                    transaction.Rollback();
                    return Cn115TitleMoveOutcome110.Reject($"requested bag slot={slot} exceeds capacity {bagLastSlot} and no valid bag slot is free");
                }
            }
        }
        Row? occupiedDest = ReadRow(connection, transaction, character, space, destSlot);
        if (occupiedDest.HasValue)
        {
            transaction.Rollback();
            return Cn115TitleMoveOutcome110.Reject($"destination space={space} slot={destSlot} already holds item {occupiedDest.Value.Item}", slotOccupied: true);
        }
        if (RelocateRow(connection, transaction, character, bookRow.Value, space, destSlot) != 1)
        {
            transaction.Rollback();
            return Cn115TitleMoveOutcome110.Reject("relocation-race");
        }

        using (SqliteCommand del = connection.CreateCommand())
        {
            del.Transaction = transaction;
            del.CommandText = "DELETE FROM cn115_character_title_slot WHERE character_id=$c AND item_id=$i";
            del.Parameters.AddWithValue("$c", character);
            del.Parameters.AddWithValue("$i", bookRow.Value.Item);
            del.ExecuteNonQuery();
        }

        transaction.Commit();
        byte[]? restoredState = null;
        if (bookRow.Value.State.Length == 212)
        {
            restoredState = (byte[])bookRow.Value.State.Clone();
            BinaryPrimitives.WriteInt16LittleEndian(restoredState, (short)destSlot);
        }
        return new Cn115TitleMoveOutcome110(
            Applied: true,
            Reason: "moved-out",
            SlotOccupied: false,
            ItemId: bookRow.Value.Item,
            SourceSpace: BookSpace,
            SourceSlot: bookSlot,
            DestinationSpace: space,
            DestinationSlot: destSlot,
            DisplaySlot: -1,
            ItemState: restoredState);
    }

    private bool IsTitleSource(int itemId, out string reason)
    {
        if (titleCatalog == null)
        {
            reason = string.Empty;
            return itemId > 0;
        }
        try
        {
            if (!titleCatalog.Available)
            {
                reason = "title catalog unavailable; source item not applied";
                return false;
            }
            if (titleCatalog.Find(itemId) == null)
            {
                reason = $"source item {itemId} is not a PVF title";
                return false;
            }
            reason = string.Empty;
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            reason = "title catalog unavailable: " + ex.GetType().Name;
            return false;
        }
    }

    private int CompatDisplaySlot(SqliteConnection connection, SqliteTransaction transaction, long character, int itemId)
    {
        var used = new HashSet<int>();
        using (SqliteCommand cmd = connection.CreateCommand())
        {
            cmd.Transaction = transaction;
            cmd.CommandText = "SELECT slot_index, item_id FROM cn115_character_title_slot WHERE character_id=$c";
            cmd.Parameters.AddWithValue("$c", character);
            using SqliteDataReader reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                int slotIndex = reader.GetInt32(0);
                if (reader.GetInt32(1) == itemId && slotIndex >= 0 && slotIndex < Capacity)
                {
                    return slotIndex;
                }
                used.Add(slotIndex);
            }
        }
        for (int i = 0; i < Capacity; i++)
        {
            if (!used.Contains(i))
            {
                return i;
            }
        }
        return -1;
    }

    private static int EffectiveBagLastSlot(SqliteConnection connection, SqliteTransaction transaction, long character)
    {
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = """
            SELECT COALESCE((SELECT expansion FROM character_inventory_capacity WHERE character_id=$c), 0),
                   COALESCE((SELECT MAX(slot) FROM character_item WHERE character_id=$c AND space=0), 0)
            """;
        cmd.Parameters.AddWithValue("$c", character);
        using SqliteDataReader reader = cmd.ExecuteReader();
        if (!reader.Read())
        {
            return 64;
        }
        int expansion = Convert.ToInt32(reader.GetValue(0), CultureInfo.InvariantCulture);
        int maxExisting = Convert.ToInt32(reader.GetValue(1), CultureInfo.InvariantCulture);
        if (expansion is < 0 or > 24 || expansion % 8 != 0)
        {
            expansion = 0;
        }
        return Math.Min(MaxSlot, Math.Max(64 + expansion, maxExisting));
    }

    private static int FirstEmptyBagSlot(SqliteConnection connection, SqliteTransaction transaction, long character, int bagLastSlot)
    {
        var occupied = new HashSet<int>();
        using (SqliteCommand cmd = connection.CreateCommand())
        {
            cmd.Transaction = transaction;
            cmd.CommandText = "SELECT slot FROM character_item WHERE character_id=$c AND space=0 AND slot BETWEEN 9 AND $last";
            cmd.Parameters.AddWithValue("$c", character);
            cmd.Parameters.AddWithValue("$last", bagLastSlot);
            using SqliteDataReader reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                occupied.Add(reader.GetInt32(0));
            }
        }
        for (int s = 9; s <= bagLastSlot; s++)
        {
            if (!occupied.Contains(s))
            {
                return s;
            }
        }
        return -1;
    }

    private static Row? ReadRow(SqliteConnection connection, SqliteTransaction transaction, long character, int space, int slot)
    {
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = "SELECT instance_id, item_id, state FROM character_item WHERE character_id=$c AND space=$space AND slot=$slot";
        cmd.Parameters.AddWithValue("$c", character);
        cmd.Parameters.AddWithValue("$space", space);
        cmd.Parameters.AddWithValue("$slot", slot);
        using SqliteDataReader reader = cmd.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }
        return new Row(reader.GetInt64(0), reader.GetInt32(1), space, slot, (byte[])reader.GetValue(2));
    }

    private static int RelocateRow(SqliteConnection connection, SqliteTransaction transaction, long character, Row row, int space, int slot)
    {
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        if (row.State.Length >= 2)
        {
            byte[] nextState = (byte[])row.State.Clone();
            BinaryPrimitives.WriteInt16LittleEndian(nextState, (short)slot);
            cmd.CommandText = """
                UPDATE character_item SET space=$space, slot=$slot, state=$next
                WHERE character_id=$c AND instance_id=$instance AND item_id=$item
                  AND space=$oldSpace AND slot=$oldSlot AND state=$old
                  AND NOT EXISTS(SELECT 1 FROM character_item WHERE character_id=$c AND space=$space AND slot=$slot)
                """;
            cmd.Parameters.AddWithValue("$next", nextState);
            cmd.Parameters.AddWithValue("$old", row.State);
        }
        else
        {
            cmd.CommandText = """
                UPDATE character_item SET space=$space, slot=$slot
                WHERE character_id=$c AND instance_id=$instance AND item_id=$item
                  AND space=$oldSpace AND slot=$oldSlot
                  AND NOT EXISTS(SELECT 1 FROM character_item WHERE character_id=$c AND space=$space AND slot=$slot)
                """;
        }
        cmd.Parameters.AddWithValue("$space", space);
        cmd.Parameters.AddWithValue("$slot", slot);
        cmd.Parameters.AddWithValue("$c", character);
        cmd.Parameters.AddWithValue("$instance", row.Instance);
        cmd.Parameters.AddWithValue("$item", row.Item);
        cmd.Parameters.AddWithValue("$oldSpace", row.Space);
        cmd.Parameters.AddWithValue("$oldSlot", row.Slot);
        return cmd.ExecuteNonQuery();
    }

    private static bool CharacterExists(SqliteConnection connection, SqliteTransaction transaction, long account, long character)
    {
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = "SELECT EXISTS(SELECT 1 FROM character WHERE character_id=$c AND account_id=$a)";
        cmd.Parameters.AddWithValue("$c", character);
        cmd.Parameters.AddWithValue("$a", account);
        return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) == 1;
    }
}
