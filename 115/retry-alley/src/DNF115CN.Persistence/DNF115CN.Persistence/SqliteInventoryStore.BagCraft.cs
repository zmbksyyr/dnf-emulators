#nullable enable
using System.Collections.Generic;

namespace DNF115CN.Persistence;

public sealed partial class SqliteInventoryStore
{
    // A reversible recipe needs an instance revision, not a key derived from a stack's
    // current quantity. Read both from one owner-scoped SQLite snapshot. No writes here:
    // EnhanceOnce rechecks the original rows and advances the revision atomically.
    public (IReadOnlyList<InventoryItemRecord> Items, InventoryCraftRevision? Revision)
        ReadBagCraftState(long account, long character, short equipmentSlot)
    {
        using var db = factory.Open();
        using var tx = db.BeginTransaction(deferred: true);
        using var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = """
            SELECT instance_id,item_id,space,slot,state,sockets,auxiliary,fusion,avatar_suffix
            FROM character_item WHERE character_id=$id AND EXISTS(
                SELECT 1 FROM character WHERE character_id=$id AND account_id=$account)
            ORDER BY space,slot
            """;
        command.Parameters.AddWithValue("$id", character);
        command.Parameters.AddWithValue("$account", account);
        var items = new List<InventoryItemRecord>();
        long? target = null;
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                var row = Read(reader);
                items.Add(row);
                if (row.Address.Space == 0 && row.Address.Slot == equipmentSlot) target = row.Instance;
            }
        }
        var revision = target is long id ? new InventoryCraftRevision(id, CraftRevision(db, tx, character, id)) : null;
        tx.Commit();
        return (items, revision);
    }
}
