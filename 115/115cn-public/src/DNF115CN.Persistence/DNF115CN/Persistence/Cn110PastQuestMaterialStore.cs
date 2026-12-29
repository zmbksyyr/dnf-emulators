using System;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed record QuestSkipMaterialPlan(CashShopDelivery[] Items, InventoryStackUpdate[] Updates);

public sealed partial class SqliteInventoryStore
{
    internal static List<InventoryItemRecord> ReadPastQuestBag(SqliteConnection db, SqliteTransaction tx, long character)
    {
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT instance_id,item_id,space,slot,state,sockets,auxiliary,fusion,avatar_suffix
            FROM character_item WHERE character_id=$id AND space=0 ORDER BY slot
            """;
        cmd.Parameters.AddWithValue("$id", character);
        var bag = new List<InventoryItemRecord>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) bag.Add(Read(reader));
        return bag;
    }

    internal static bool ApplyPastQuestMaterials(SqliteConnection db, SqliteTransaction tx,
        long character, ushort firstQuest, QuestSkipMaterialPlan materials)
    {
        InventoryStackUpdates.Validate(materials.Updates);
        if (!InventoryStackUpdates.Apply(db, tx, character, materials.Updates)) return false;
        for (int index = 0; index < materials.Items.Length; index++)
        {
            var item = materials.Items[index];
            if (item.Address.Space != 0 || item.Address.Slot < 9 || item.State.Length != 212)
                throw new ArgumentException("Invalid past quest material destination");
            using var cmd = db.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO character_item(character_id,grant_key,item_id,space,slot,state,sockets,auxiliary)
                VALUES ($id,$key,$item,0,$slot,$state,$sockets,$aux)
                """;
            cmd.Parameters.AddWithValue("$id", character);
            cmd.Parameters.AddWithValue("$key", $"past-quest:{firstQuest}:{index}");
            cmd.Parameters.AddWithValue("$item", item.Item);
            cmd.Parameters.AddWithValue("$slot", item.Address.Slot);
            cmd.Parameters.AddWithValue("$state", item.State);
            cmd.Parameters.AddWithValue("$sockets", item.Sockets);
            cmd.Parameters.AddWithValue("$aux", item.Auxiliary);
            cmd.ExecuteNonQuery();
        }
        return true;
    }
}
