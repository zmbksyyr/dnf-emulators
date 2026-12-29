#nullable enable
using System;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class Cn110GoldCarryStore(SqliteConnectionFactory factory)
{
    internal static void Migrate(SqliteConnection db, SqliteTransaction tx)
    {
        using var command = db.CreateCommand(); command.Transaction = tx;
        command.CommandText = "CREATE TABLE IF NOT EXISTS character_gold_carry(character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,tier INTEGER NOT NULL CHECK(tier BETWEEN 1 AND 16))";
        command.ExecuteNonQuery();
    }

    public byte? Tier(long account, long character)
    {
        using var db = factory.Open(); using var command = db.CreateCommand();
        command.CommandText = "SELECT COALESCE(g.tier,0) FROM character c LEFT JOIN character_gold_carry g USING(character_id) WHERE c.account_id=$a AND c.character_id=$c";
        command.Parameters.AddWithValue("$a", account); command.Parameters.AddWithValue("$c", character);
        return command.ExecuteScalar() is long tier ? checked((byte)tier) : null;
    }

    // Shares the existing item-use receipt table, as the native initialized schema
    // has no separate gold-carry receipt table. Wallet, tier and receipt commit once.
    public InventoryUseResult? Expand(long account, long character, string key, byte target, int cost, byte[] response)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Length > 128 || target is < 1 or > 16 || cost < 1 || response.Length is < 1 or > 128)
            throw new ArgumentException("Invalid gold carry expansion");
        byte[] hash = SHA256.HashData(new byte[] { target });
        using var db = factory.Open(); using var tx = db.BeginTransaction(deferred: false);
        using var command = db.CreateCommand(); command.Transaction = tx;
        command.Parameters.AddWithValue("$a", account); command.Parameters.AddWithValue("$c", character);
        command.Parameters.AddWithValue("$k", key); command.Parameters.AddWithValue("$t", target); command.Parameters.AddWithValue("$fee", cost);
        command.CommandText = "SELECT 1 FROM character WHERE account_id=$a AND character_id=$c AND level>=60";
        if (command.ExecuteScalar() == null) return null;
        command.CommandText = "SELECT request_hash,response FROM character_item_use WHERE character_id=$c AND operation_key=$k";
        using (var reader = command.ExecuteReader())
            if (reader.Read()) return hash.AsSpan().SequenceEqual((byte[])reader[0]) ? new(true, (byte[])reader[1]) : null;
        command.CommandText = "SELECT COALESCE((SELECT tier FROM character_gold_carry WHERE character_id=$c),0)";
        if (Convert.ToInt32(command.ExecuteScalar()) + 1 != target) return null;
        command.CommandText = "UPDATE character_wallet SET gold=gold-$fee WHERE character_id=$c AND gold>=$fee";
        if (command.ExecuteNonQuery() != 1) return null;
        command.CommandText = "INSERT INTO character_gold_carry(character_id,tier) VALUES($c,$t) ON CONFLICT(character_id) DO UPDATE SET tier=excluded.tier";
        command.ExecuteNonQuery(); command.Parameters.AddWithValue("$h", hash); command.Parameters.AddWithValue("$r", response);
        command.CommandText = "INSERT INTO character_item_use(character_id,operation_key,request_hash,response) VALUES($c,$k,$h,$r)";
        command.ExecuteNonQuery(); tx.Commit(); return new(false, (byte[])response.Clone());
    }
}
