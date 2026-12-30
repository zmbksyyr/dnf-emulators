#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed record PlayerDrop(string Receipt, MailAttachment Attachment);

public sealed partial class SqliteInventoryStore
{
    internal static void EnsurePlayerDrops(SqliteConnection connection)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS character_player_drop(
                character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
                receipt TEXT NOT NULL, attachment BLOB NOT NULL,
                PRIMARY KEY(character_id,receipt));
            """;
        cmd.ExecuteNonQuery();
    }

    // Room objects are volatile. Only this escrow can authorize a pickup or a return.
    public bool ReserveDrop(CharacterRecord owner, PlayerDrop drop, InventoryItemRecord? before, bool equipment)
    {
        var item = drop.Attachment;
        if (!drop.Receipt.StartsWith("ordinary:player:", StringComparison.Ordinal) || drop.Receipt.Length > 160 ||
            item.State.Length != 212 || item.Item <= 2 || item.Quantity is 0 or > int.MaxValue ||
            BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(2)) != item.Item ||
            item.Fusion != null || item.AvatarSuffix != 0 ||
            (equipment ? item.Quantity != 1 : BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(6)) != item.Quantity))
            return false;
        using var connection = factory.Open();
        using var tx = connection.BeginTransaction(deferred: false);
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.Parameters.AddWithValue("$id", owner.Id);
        cmd.Parameters.AddWithValue("$a", owner.AccountId);
        cmd.Parameters.AddWithValue("$key", drop.Receipt);
        cmd.Parameters.AddWithValue("$payload", JsonSerializer.SerializeToUtf8Bytes(item));
        cmd.CommandText = """
            INSERT INTO character_player_drop(character_id,receipt,attachment)
            SELECT $id,$key,$payload WHERE EXISTS(SELECT 1 FROM character WHERE character_id=$id AND account_id=$a)
            AND NOT EXISTS(SELECT 1 FROM character_inventory_grant WHERE character_id=$id AND grant_key=$key)
            AND (SELECT COUNT(*) FROM character_player_drop WHERE character_id=$id)<100
            ON CONFLICT DO NOTHING
            """;
        if (cmd.ExecuteNonQuery() != 1) return false;
        cmd.Parameters.AddWithValue("$item", item.Item);
        cmd.Parameters.AddWithValue("$count", (long)item.Quantity);
        if (before == null)
        {
            if (!SqliteAccountMaterialStore.Contains(item.Item) || equipment) return false;
            cmd.CommandText = "UPDATE account_material SET count=count-$count WHERE account_id=$a AND item_id=$item AND count>=$count";
        }
        else
        {
            if (before.State.Length != 212 || before.Item != item.Item || before.Fusion is { Length: > 0 } ||
                before.AvatarSuffix != 0 || SqliteAccountMaterialStore.Contains(item.Item) ||
                !before.Sockets.AsSpan().SequenceEqual(item.Sockets) || !before.Auxiliary.AsSpan().SequenceEqual(item.Auxiliary))
                return false;
            var expected = (byte[])before.State.Clone();
            if (!equipment) BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(6), item.Quantity);
            if (!expected.AsSpan().SequenceEqual(item.State)) return false;
            uint count = equipment ? 1u : BinaryPrimitives.ReadUInt32LittleEndian(before.State.AsSpan(6));
            if (count < item.Quantity) return false;
            cmd.Parameters.AddWithValue("$instance", before.Instance);
            cmd.Parameters.AddWithValue("$space", before.Address.Space);
            cmd.Parameters.AddWithValue("$slot", before.Address.Slot);
            cmd.Parameters.AddWithValue("$old", before.State);
            cmd.Parameters.AddWithValue("$sockets", before.Sockets);
            cmd.Parameters.AddWithValue("$aux", before.Auxiliary);
            string action = "DELETE FROM character_item";
            if (count > item.Quantity)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(6), count - item.Quantity);
                cmd.Parameters.AddWithValue("$left", expected);
                action = "UPDATE character_item SET state=$left";
            }
            cmd.CommandText = action + """
                 WHERE character_id=$id AND instance_id=$instance AND space=$space AND slot=$slot AND item_id=$item
                AND state=$old AND sockets=$sockets AND auxiliary=$aux AND COALESCE(length(fusion),0)=0 AND avatar_suffix=0
                AND NOT EXISTS(SELECT 1 FROM character_item_appearance WHERE base_instance=$instance OR look_instance=$instance)
                """;
        }
        if (cmd.ExecuteNonQuery() != 1) return false;
        tx.Commit();
        return true;
    }

    public List<PlayerDrop> PendingDrops(CharacterRecord owner)
    {
        using var connection = factory.Open();
        using var cmd = connection.CreateCommand();
        cmd.Parameters.AddWithValue("$id", owner.Id);
        cmd.Parameters.AddWithValue("$a", owner.AccountId);
        cmd.CommandText = """
            SELECT receipt,attachment FROM character_player_drop JOIN character USING(character_id)
            WHERE character_id=$id AND account_id=$a ORDER BY receipt
            """;
        using var rows = cmd.ExecuteReader();
        List<PlayerDrop> result = [];
        while (rows.Read())
            result.Add(new(rows.GetString(0), JsonSerializer.Deserialize<MailAttachment>((byte[])rows[1])!));
        return result;
    }

    private static bool TakeDrop(SqliteCommand cmd, PlayerDrop drop)
    {
        cmd.Parameters.AddWithValue("$payload", JsonSerializer.SerializeToUtf8Bytes(drop.Attachment));
        cmd.CommandText = "DELETE FROM character_player_drop WHERE character_id=$id AND receipt=$key AND attachment=$payload";
        return cmd.ExecuteNonQuery() == 1;
    }

    public bool ReturnSharedDrop(CharacterRecord owner, PlayerDrop drop)
    {
        if (!SqliteAccountMaterialStore.Contains(drop.Attachment.Item)) return false;
        using var connection = factory.Open();
        using var tx = connection.BeginTransaction(deferred: false);
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.Parameters.AddWithValue("$id", owner.Id);
        cmd.Parameters.AddWithValue("$a", owner.AccountId);
        cmd.Parameters.AddWithValue("$key", drop.Receipt);
        if (!TakeDrop(cmd, drop)) return false;
        cmd.Parameters.AddWithValue("$item", drop.Attachment.Item);
        cmd.Parameters.AddWithValue("$count", (long)drop.Attachment.Quantity);
        cmd.CommandText = """
            INSERT INTO account_material(account_id,item_id,count)
            SELECT $a,$item,$count WHERE EXISTS(SELECT 1 FROM character WHERE character_id=$id AND account_id=$a)
            ON CONFLICT(account_id,item_id) DO UPDATE SET count=count+$count WHERE count<=2147483647-$count
            """;
        if (cmd.ExecuteNonQuery() != 1) return false;
        cmd.CommandText = "INSERT INTO character_inventory_grant(character_id,grant_key) VALUES($id,$key)";
        cmd.ExecuteNonQuery();
        tx.Commit();
        return true;
    }
}
