#nullable enable
using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class Cn110MoodStore(SqliteConnectionFactory factory)
{
    internal static void Migrate(SqliteConnection db, SqliteTransaction tx)
    {
        using var command = db.CreateCommand(); command.Transaction = tx;
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS account_mood_unlock(
                account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
                mood INTEGER NOT NULL CHECK(mood BETWEEN 1 AND 65535), PRIMARY KEY(account_id,mood));
            CREATE TABLE IF NOT EXISTS character_mood(
                character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,
                mood INTEGER NOT NULL CHECK(mood BETWEEN 1 AND 65535));
            """;
        command.ExecuteNonQuery();
    }

    public ushort[] Unlocked(long account, long character)
    {
        using var db = factory.Open(); using var command = db.CreateCommand();
        command.CommandText = "SELECT m.mood FROM account_mood_unlock m WHERE m.account_id=$a AND EXISTS(SELECT 1 FROM character WHERE account_id=$a AND character_id=$c) ORDER BY m.mood";
        command.Parameters.AddWithValue("$a", account); command.Parameters.AddWithValue("$c", character);
        using var reader = command.ExecuteReader(); var result = new List<ushort>();
        while (reader.Read()) result.Add(checked((ushort)reader.GetInt32(0)));
        return result.ToArray();
    }

    public ushort Selected(long account, long character)
    {
        using var db = factory.Open(); using var command = db.CreateCommand();
        command.CommandText = "SELECT m.mood FROM character_mood m JOIN character c USING(character_id) WHERE c.account_id=$a AND c.character_id=$c AND EXISTS(SELECT 1 FROM account_mood_unlock u WHERE u.account_id=$a AND u.mood=m.mood)";
        command.Parameters.AddWithValue("$a", account); command.Parameters.AddWithValue("$c", character);
        return command.ExecuteScalar() is long id ? checked((ushort)id) : (ushort)0;
    }

    public bool Select(long account, long character, ushort mood)
    {
        using var db = factory.Open(); using var tx = db.BeginTransaction(deferred: false);
        using var command = db.CreateCommand(); command.Transaction = tx;
        command.Parameters.AddWithValue("$a", account); command.Parameters.AddWithValue("$c", character); command.Parameters.AddWithValue("$m", mood);
        command.CommandText = "SELECT 1 FROM character WHERE account_id=$a AND character_id=$c AND ($m=0 OR EXISTS(SELECT 1 FROM account_mood_unlock WHERE account_id=$a AND mood=$m))";
        if (command.ExecuteScalar() == null) return false;
        command.CommandText = mood == 0
            ? "DELETE FROM character_mood WHERE character_id=$c"
            : "INSERT INTO character_mood(character_id,mood) VALUES($c,$m) ON CONFLICT(character_id) DO UPDATE SET mood=excluded.mood";
        command.ExecuteNonQuery(); tx.Commit(); return true;
    }

    // Runs within the existing item-use transaction, after replay lookup.
    internal static bool Unlock(SqliteConnection db, SqliteTransaction tx, long account, ushort mood)
    {
        if (mood == 0) return false;
        using var command = db.CreateCommand(); command.Transaction = tx;
        command.CommandText = "INSERT OR IGNORE INTO account_mood_unlock(account_id,mood) VALUES($a,$m)";
        command.Parameters.AddWithValue("$a", account); command.Parameters.AddWithValue("$m", mood);
        return command.ExecuteNonQuery() == 1;
    }

    public bool UseCollectedToy(long account, long character, uint item, string key, byte[] identity, InventoryUseCooldown cooldown)
    {
        using var db = factory.Open(); using var tx = db.BeginTransaction(deferred: false);
        using var command = db.CreateCommand(); command.Transaction = tx;
        command.Parameters.AddWithValue("$a", account); command.Parameters.AddWithValue("$c", character);
        command.Parameters.AddWithValue("$i", item); command.Parameters.AddWithValue("$k", key);
        command.Parameters.AddWithValue("$hash", SHA256.HashData(identity));
        command.CommandText = "SELECT 1 FROM character WHERE account_id=$a AND character_id=$c AND (EXISTS(SELECT 1 FROM character_skin WHERE character_id=$c AND skin_id=$i) OR EXISTS(SELECT 1 FROM account_skin WHERE account_id=$a AND skin_id=$i))";
        if (command.ExecuteScalar() == null) return false;
        // A repeated activation must not extend an expired disguise after reconnect/retry.
        command.CommandText = "SELECT 1 FROM character_item_use WHERE character_id=$c AND operation_key=$k";
        if (command.ExecuteScalar() != null) return false;
        command.Parameters.AddWithValue("$cooldown", cooldown.Key); command.Parameters.AddWithValue("$now", cooldown.NowMilliseconds);
        command.Parameters.AddWithValue("$until", cooldown.UntilMilliseconds);
        command.CommandText = "SELECT 1 FROM character_item_cooldown WHERE character_id=$c AND cooldown_key=$cooldown AND until_ms>$now";
        if (command.ExecuteScalar() != null) return false;
        command.CommandText = "INSERT INTO character_item_cooldown(character_id,cooldown_key,until_ms) VALUES($c,$cooldown,$until) ON CONFLICT(character_id,cooldown_key) DO UPDATE SET until_ms=excluded.until_ms";
        command.ExecuteNonQuery();
        command.CommandText = "INSERT INTO character_item_use(character_id,operation_key,request_hash,response) VALUES($c,$k,$hash,X'')";
        command.ExecuteNonQuery(); tx.Commit(); return true;
    }
}
