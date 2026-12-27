using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed record ArmoryExtractionQuota(int Expected, int Count, int Maximum);

public sealed class Cn110ArmoryTransactions(SqliteConnectionFactory factory)
{
    public int Used(long account, long character)
    {
        using var db = factory.Open();
        using var tx = db.BeginTransaction(deferred: true);
        return Used(db, tx, account, character);
    }

    static int Used(SqliteConnection db, SqliteTransaction tx, long account, long character)
    {
        using var cmd = db.CreateCommand(); cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT COALESCE((SELECT count FROM special_dungeon_usage u WHERE u.character_id=c.character_id
              AND content='armory:delezie-extraction' AND period='lifetime' AND counter='extract' AND stage=-1),0)
            FROM character c WHERE c.account_id=$a AND c.character_id=$c
            """;
        cmd.Parameters.AddWithValue("$a", account); cmd.Parameters.AddWithValue("$c", character);
        return cmd.ExecuteScalar() is long value ? checked((int)value) : -1;
    }

    internal static bool Apply(SqliteConnection db, SqliteTransaction tx, long account, long character,
        ArmoryExtractionQuota? quota, IReadOnlyList<EquipmentMaterialConsumption>? vault, ushort initialCapacity)
    {
        if (quota != null)
        {
            if (quota.Expected < 0 || quota.Count <= 0 || quota.Maximum <= 0 ||
                (long)quota.Expected + quota.Count > quota.Maximum || Used(db, tx, account, character) != quota.Expected) return false;
            using var cmd = db.CreateCommand(); cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO special_dungeon_usage(character_id,content,period,counter,stage,count)
                VALUES($c,'armory:delezie-extraction','lifetime','extract',-1,$n)
                ON CONFLICT(character_id,content,period,counter,stage) DO UPDATE SET count=excluded.count
                """;
            cmd.Parameters.AddWithValue("$c", character); cmd.Parameters.AddWithValue("$n", quota.Expected + quota.Count);
            if (cmd.ExecuteNonQuery() != 1) return false;
        }
        if (vault == null) return true;
        if (vault.Count > 1024 || vault.Select(m => (m.Item.Address.Space, m.Item.Instance)).Distinct().Count() != vault.Count) return false;
        foreach (var material in vault)
        {
            var item = material.Item;
            if (item.Address.Space is not (2 or 12 or 49) || item.Address.Slot < 0 || item.State.Length != 212 ||
                item.Sockets.Length != 0 || item.Auxiliary.Length != 0 || item.Fusion is { Length: > 0 } ||
                BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(2)) != item.Item || material.Count == 0) return false;
            uint before = BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(6));
            if (material.Count > before) return false;
            using var cmd = db.CreateCommand(); cmd.Transaction = tx;
            cmd.Parameters.AddWithValue("$a", account); cmd.Parameters.AddWithValue("$c", character);
            cmd.Parameters.AddWithValue("$space", item.Address.Space); cmd.Parameters.AddWithValue("$slot", item.Address.Slot);
            cmd.CommandText = item.Address.Space == 12
                ? "SELECT capacity FROM account_storage WHERE account_id=$a"
                : "SELECT capacity FROM character_storage_capacity WHERE character_id=$c AND space=$space";
            long capacity = cmd.ExecuteScalar() is long saved ? saved : item.Address.Space == 12 ? 0 : initialCapacity;
            if (item.Address.Slot >= capacity) return false;
            string table = item.Address.Space == 12 ? "account_storage_item" : "character_item";
            string owner = item.Address.Space == 12 ? "account_id=$a" : "character_id=$c AND space=$space";
            byte[] after = item.State.ToArray(); BinaryPrimitives.WriteUInt32LittleEndian(after.AsSpan(6), before - material.Count);
            cmd.Parameters.AddWithValue("$after", after); cmd.Parameters.AddWithValue("$before", item.State);
            cmd.Parameters.AddWithValue("$id", item.Instance); cmd.Parameters.AddWithValue("$item", item.Item);
            cmd.CommandText = (before == material.Count ? $"DELETE FROM {table}" : $"UPDATE {table} SET state=$after") +
                $" WHERE {owner} AND instance_id=$id AND item_id=$item AND slot=$slot AND state=$before AND length(sockets)=0 AND length(auxiliary)=0 AND length(fusion)=0";
            if (cmd.ExecuteNonQuery() != 1) return false;
        }
        return true;
    }
}
