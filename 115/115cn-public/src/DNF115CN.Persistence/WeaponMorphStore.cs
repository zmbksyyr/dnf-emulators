// 改编自高木《插件管理器》1.4.0 随附修复，来源与使用范围见 1229-来源.md。
#nullable enable
using System;
using System.Buffers.Binary;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public enum MorphResult { Rejected, Bag, Mail, Registered }
public enum MorphDelivery { Product, AccountProduct, Register }

public sealed partial class SqliteInventoryStore
{
    // Instance IDs are pinned to the original selection; never retry by looking up the new occupant of a slot.
    public MorphResult CraftWeaponAppearance(long account, long character, long weapon, long mold,
        short first, short last, long now, Func<InventoryItemRecord, InventoryItemRecord, MailAttachment?> resolve)
    {
        return CraftAppearance(account, character, weapon, mold, 0, 0, first, last, now, resolve);
    }

    public MorphResult CraftWithBagMold(long account, long character, long weapon,
        short materialFirst, short materialLast, short first, short last, long now,
        Func<InventoryItemRecord, InventoryItemRecord, MailAttachment?> resolve,
        Func<InventoryItemRecord, InventoryItemRecord, MailAttachment, MorphDelivery>? delivery = null) =>
        CraftAppearance(account, character, weapon, null, materialFirst, materialLast, first, last, now, resolve, delivery);

    private MorphResult CraftAppearance(long account, long character, long weapon, long? selected,
        short materialFirst, short materialLast, short first, short last, long now,
        Func<InventoryItemRecord, InventoryItemRecord, MailAttachment?> resolve,
        Func<InventoryItemRecord, InventoryItemRecord, MailAttachment, MorphDelivery>? delivery = null)
    {
        if (weapon <= 0 || selected is <= 0 || weapon == selected || first < 0 || last < first ||
            materialFirst < 0 || materialLast < materialFirst) return MorphResult.Rejected;
        using var db = factory.Open();
        using var tx = db.BeginTransaction(deferred: false);
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.Parameters.AddWithValue("$c", character);
        cmd.Parameters.AddWithValue("$a", account);
        cmd.Parameters.AddWithValue("$w", weapon);
        cmd.Parameters.AddWithValue("$selected", (object?)selected ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$lo", materialFirst);
        cmd.Parameters.AddWithValue("$hi", materialLast);
        cmd.CommandText = """
            SELECT instance_id,item_id,space,slot,state,sockets,auxiliary,fusion,avatar_suffix
            FROM character_item WHERE character_id=$c AND space=0
            AND (instance_id=$w OR instance_id=$selected OR ($selected IS NULL AND slot BETWEEN $lo AND $hi))
            AND EXISTS(SELECT 1 FROM character WHERE character_id=$c AND account_id=$a)
            ORDER BY (instance_id=$w) DESC, slot
            """;
        InventoryItemRecord? material = null;
        MailAttachment? product = null;
        InventoryItemRecord source;
        uint count = 0;
        using (var reader = cmd.ExecuteReader())
        {
            if (!reader.Read() || reader.GetInt64(0) != weapon) return MorphResult.Rejected;
            source = Read(reader);
            while (reader.Read())
            {
                var candidate = Read(reader);
                if (candidate.State.Length != 212) continue;
                count = BinaryPrimitives.ReadUInt32LittleEndian(candidate.State.AsSpan(6));
                if (count == 0 || count > int.MaxValue) continue;
                product = resolve(source, candidate);
                if (product == null) continue;
                material = candidate;
                break;
            }
        }
        if (material == null || product == null || product.Quantity != 1 || product.State.Length != 212 ||
            BinaryPrimitives.ReadUInt32LittleEndian(product.State.AsSpan(2)) != product.Item ||
            BinaryPrimitives.ReadUInt32LittleEndian(product.State.AsSpan(6)) != 1) return MorphResult.Rejected;

        var mode = delivery?.Invoke(source, material, product) ?? MorphDelivery.Product;
        if (mode is MorphDelivery.AccountProduct or MorphDelivery.Register)
        {
            // Old characters can own this look even if account_skin has not been populated.
            cmd.Parameters.AddWithValue("$skin", source.Item);
            cmd.CommandText = """
                SELECT 1 FROM character_skin s JOIN character c USING(character_id)
                WHERE c.account_id=$a AND s.skin_id=$skin
                UNION ALL SELECT 1 FROM account_skin WHERE account_id=$a AND skin_id=$skin LIMIT 1
                """;
            if (cmd.ExecuteScalar() != null) return MorphResult.Rejected;
            if (mode == MorphDelivery.Register && !SqliteSkinStore.Unlock(db, tx, account, character,
                    new SkinUnlock(source.Item, AccountWide: true))) return MorphResult.Rejected;
        }

        cmd.Parameters.AddWithValue("$m", material.Instance);
        cmd.CommandText = "DELETE FROM character_item WHERE character_id=$c AND instance_id=$w";
        if (cmd.ExecuteNonQuery() != 1) return MorphResult.Rejected;
        cmd.CommandText = "DELETE FROM character_item WHERE character_id=$c AND instance_id=$m";
        if (count > 1)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(material.State.AsSpan(6), count - 1);
            cmd.Parameters.AddWithValue("$remaining", material.State);
            cmd.CommandText = "UPDATE character_item SET state=$remaining WHERE character_id=$c AND instance_id=$m";
        }
        if (cmd.ExecuteNonQuery() != 1) return MorphResult.Rejected;

        if (mode == MorphDelivery.Register)
        {
            tx.Commit();
            return MorphResult.Registered;
        }

        cmd.Parameters.AddWithValue("$first", first);
        cmd.Parameters.AddWithValue("$last", last);
        cmd.CommandText = "SELECT slot FROM character_item WHERE character_id=$c AND space=0 AND slot BETWEEN $first AND $last ORDER BY slot";
        int slot = first;
        using (var reader = cmd.ExecuteReader())
            while (reader.Read() && reader.GetInt32(0) == slot) slot++;
        if (slot <= last)
        {
            byte[] state = (byte[])product.State.Clone();
            BinaryPrimitives.WriteInt16LittleEndian(state, (short)slot);
            cmd.Parameters.AddWithValue("$slot", slot);
            cmd.Parameters.AddWithValue("$state", state);
            cmd.Parameters.AddWithValue("$item", product.Item);
            cmd.Parameters.AddWithValue("$key", $"weapon-morph:{weapon}");
            cmd.CommandText = """
                INSERT INTO character_item(character_id,grant_key,item_id,space,slot,state,sockets,auxiliary)
                VALUES($c,$key,$item,0,$slot,$state,X'',X'')
                ON CONFLICT(character_id,space,slot) DO NOTHING
                """;
            if (cmd.ExecuteNonQuery() == 1)
            {
                tx.Commit();
                return MorphResult.Bag;
            }
        }
        // Only capacity/placement failures are recoverable. A database error must abort the entire transaction.
        if (!QueueMail(db, tx, account, character, Guid.NewGuid(), "林纳斯", [product], now, checked(now + 30L * 86400)))
            return MorphResult.Rejected;
        tx.Commit();
        return MorphResult.Mail;
    }
}
