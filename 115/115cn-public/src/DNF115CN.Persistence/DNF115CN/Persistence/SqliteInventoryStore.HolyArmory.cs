using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed record HolyArmoryChange(int ExpectedSet, int NewSet, IReadOnlyList<uint> BaseItems,
    IReadOnlyList<InventoryItemRecord> Worn);

public sealed partial class SqliteInventoryStore
{
    // C2474 and holy C2260 validate the entire worn set, including slots not being
    // replaced. The game layer checks PVF membership, costs and permitted targets.
    private static bool ApplyHolyArmory(SqliteConnection db, SqliteTransaction tx, long account, long character,
        HolyArmoryChange change, IReadOnlyList<ArmoryChange> stock)
    {
        if (change.ExpectedSet != 0 && !HolySet(change.ExpectedSet) ||
            !HolySet(change.NewSet) || change.Worn.Count != 11 ||
            HolyBaseItems(change.BaseItems) is not { } bases || stock.Any(row => bases.Contains(row.Item)))
            return false;

        var worn = change.Worn.OrderBy(row => row.Address.Slot).ToArray();
        using var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = $"""
            SELECT {Columns} FROM character_item
            WHERE character_id=$character AND space=3 AND (slot BETWEEN 14 AND 23 OR slot=25)
            ORDER BY slot
            """;
        command.Parameters.AddWithValue("$character", character);
        using (var rows = command.ExecuteReader())
        {
            foreach (var before in worn)
            {
                if (!rows.Read()) return false;
                var item = Read(rows);
                if (item.Instance != before.Instance || item.Item != before.Item || item.Address != before.Address ||
                    item.State.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(2)) != item.Item ||
                    !item.State.AsSpan().SequenceEqual(before.State) || !item.Sockets.AsSpan().SequenceEqual(before.Sockets) ||
                    !item.Auxiliary.AsSpan().SequenceEqual(before.Auxiliary) || !item.Fusion.AsSpan().SequenceEqual(before.Fusion) ||
                    item.AvatarSuffix != before.AvatarSuffix ||
                    change.ExpectedSet == 0 && item.Address.Slot <= 18 && bases.Contains(item.Item))
                    return false;
            }
            if (rows.Read()) return false;
        }
        return WriteHolyArmory(db, tx, account, character, change.ExpectedSet, change.NewSet, bases);
    }

    // N2610 may repair an existing unlock, never create one. Re-read the same five
    // slots under the write lock before trusting the caller's PVF-derived set.
    public bool ReconcileHolyArmory(long account, long character, int expectedSet, int newSet,
        IReadOnlyList<uint> baseItems, IReadOnlyList<(ItemAddress Address, uint Item)> equipped)
    {
        if (!HolySet(expectedSet) || !HolySet(newSet) || equipped.Count > 5 ||
            HolyBaseItems(baseItems) is not { } bases) return false;
        if (expectedSet != newSet && (equipped.Count != 5 || equipped.Any(i => !bases.Contains(i.Item)) ||
            equipped.Select(i => i.Item).Distinct().Count() != 5)) return false;

        using var db = factory.Open();
        using var tx = db.BeginTransaction(deferred: false);
        var view = ReadArmoryEquipment(db, tx, account, character);
        if (view.Set != expectedSet ||
            !view.Equipped.OrderBy(i => i.Address.Slot).SequenceEqual(equipped.OrderBy(i => i.Address.Slot)) ||
            !WriteHolyArmory(db, tx, account, character, expectedSet, newSet, bases)) return false;
        tx.Commit();
        return true;
    }

    private static bool HolySet(int set) => set is >= 16201 and <= 16212;

    private static HashSet<uint>? HolyBaseItems(IReadOnlyList<uint> items)
    {
        if (items.Count != 132) return null;
        var bases = items.ToHashSet();
        return bases.Count == 132 && bases.All(i => i is > 0 and <= int.MaxValue) ? bases : null;
    }

    private static bool WriteHolyArmory(SqliteConnection db, SqliteTransaction tx, long account, long character,
        int expectedSet, int newSet, HashSet<uint> missing)
    {
        using var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = """
            UPDATE character_armory_state SET holy_part_set=$next
            WHERE character_id=$character AND initialized=1 AND holy_part_set=$expected
              AND EXISTS (SELECT 1 FROM character WHERE character_id=$character AND account_id=$account AND level>=115)
            """;
        command.Parameters.AddWithValue("$account", account);
        command.Parameters.AddWithValue("$character", character);
        command.Parameters.AddWithValue("$next", newSet);
        command.Parameters.AddWithValue("$expected", expectedSet);
        if (command.ExecuteNonQuery() != 1) return false;

        // A permanent base piece is a floor, not a new grant on each switch.
        // Ignore every positive quantity (including legacy stock above one).
        command.CommandText = "SELECT item_id FROM character_armory_item WHERE character_id=$character AND quantity>0";
        using (var rows = command.ExecuteReader())
            while (rows.Read()) missing.Remove(checked((uint)rows.GetInt64(0)));
        return AddArmory(db, tx, character, missing.Select(id => new ArmoryAddition(id, 1, 1)).ToArray());
    }
}
