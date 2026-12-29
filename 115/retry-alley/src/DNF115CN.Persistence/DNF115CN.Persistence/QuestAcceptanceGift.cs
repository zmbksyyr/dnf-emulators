#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed record QuestGiftPlan(CashShopDelivery[] NewItems, InventoryStackUpdate[] Updates);

// Only one-shot, single-unit gifts have an authored contract on this baseline.
public sealed record QuestAcceptanceGift(uint Item, bool GroupScoped,
    Func<IReadOnlyList<InventoryItemRecord>, QuestGiftPlan?> Plan)
{
    internal static void Migrate(SqliteConnection db, SqliteTransaction tx, bool create)
    {
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        if (create)
        {
            cmd.CommandText = """
                CREATE TABLE quest_acceptance_gift(
                    account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
                    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
                    scope_group INTEGER NOT NULL CHECK(scope_group BETWEEN -1 AND 255),
                    quest_id INTEGER NOT NULL CHECK(quest_id BETWEEN 1 AND 65534),
                    item_id INTEGER NOT NULL CHECK(item_id>0),
                    PRIMARY KEY(character_id,scope_group,quest_id));
                CREATE UNIQUE INDEX quest_acceptance_gift_group ON quest_acceptance_gift(account_id,scope_group,quest_id)
                    WHERE scope_group>=0;
                """;
            cmd.ExecuteNonQuery();
        }
        cmd.CommandText = """
            SELECT (SELECT count(*) FROM pragma_table_info('quest_acceptance_gift')
                WHERE name IN ('account_id','character_id','scope_group','quest_id','item_id'))=5
            AND EXISTS (SELECT 1 FROM pragma_index_list('quest_acceptance_gift')
                WHERE name='quest_acceptance_gift_group' AND [unique]=1 AND partial=1);
            """;
        if (Convert.ToInt32(cmd.ExecuteScalar()) != 1) throw new InvalidDataException("Incomplete V109 gift ledger");
    }

    internal bool Apply(SqliteConnection db, SqliteTransaction tx, long account, long character,
        ushort quest, byte? group)
    {
        if (GroupScoped != group.HasValue) return false;
        int scope = group.HasValue ? group.Value : -1;
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.Parameters.AddWithValue("$a", account);
        cmd.Parameters.AddWithValue("$c", character);
        cmd.Parameters.AddWithValue("$g", scope);
        cmd.Parameters.AddWithValue("$q", quest);
        cmd.Parameters.AddWithValue("$item", Item);
        cmd.CommandText = """
            SELECT character_id,item_id FROM quest_acceptance_gift
            WHERE account_id=$a AND scope_group=$g AND quest_id=$q AND ($g>=0 OR character_id=$c);
            """;
        using (var r = cmd.ExecuteReader())
            if (r.Read()) return r.GetInt64(0) == character && r.GetInt64(1) == Item;

        // The writer lock is held from acceptance to grant. A full bag must roll back both.
        cmd.CommandText = "SELECT instance_id,item_id,space,slot,state,sockets,auxiliary FROM character_item WHERE character_id=$c ORDER BY space,slot";
        List<InventoryItemRecord> stored = new();
        using (var r = cmd.ExecuteReader())
            while (r.Read()) stored.Add(new(r.GetInt64(0), checked((uint)r.GetInt64(1)),
                new ItemAddress(r.GetByte(2),r.GetInt16(3)),(byte[])r[4],(byte[])r[5],(byte[])r[6]));
        var plan = Plan(stored);
        if (plan == null || plan.NewItems.Length + plan.Updates.Length != 1) return false;
        if (plan.Updates.Length == 1)
        {
            var u = plan.Updates[0];
            InventoryStackUpdates.Validate(plan.Updates);
            if (u.Before.Item != Item || BinaryPrimitives.ReadUInt32LittleEndian(u.After.AsSpan(6)) -
                BinaryPrimitives.ReadUInt32LittleEndian(u.Before.State.AsSpan(6)) != 1 ||
                !InventoryStackUpdates.Apply(db,tx,character,plan.Updates)) return false;
        }
        else
        {
            var g = plan.NewItems[0];
            if (g.Item != Item || g.State.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(g.State.AsSpan(2)) != Item ||
                BinaryPrimitives.ReadUInt32LittleEndian(g.State.AsSpan(6)) != 1) return false;
            cmd.CommandText = """
                INSERT INTO character_item(character_id,grant_key,item_id,space,slot,state,sockets,auxiliary)
                VALUES($c,$key,$item,$space,$slot,$state,$sockets,$aux);
                """;
            cmd.Parameters.AddWithValue("$key", $"quest-accept:{scope}:{quest}");
            cmd.Parameters.AddWithValue("$space",g.Address.Space);
            cmd.Parameters.AddWithValue("$slot",g.Address.Slot);
            cmd.Parameters.AddWithValue("$state",g.State);
            cmd.Parameters.AddWithValue("$sockets",g.Sockets);
            cmd.Parameters.AddWithValue("$aux",g.Auxiliary);
            if (cmd.ExecuteNonQuery()!=1) return false;
        }
        cmd.CommandText = "INSERT INTO quest_acceptance_gift(account_id,character_id,scope_group,quest_id,item_id) VALUES($a,$c,$g,$q,$item)";
        return cmd.ExecuteNonQuery()==1;
    }
}
