using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

/// <summary>
/// 1.1.0 Endkeeper of Order「调律征兆」进度：[coupon1..4] 为当前持有征兆物品 ID（0 表示空槽），
/// free_entry_clears 为连续通关计数，first_omen_obtained 为首次征兆是否已获得。
/// </summary>
public sealed record EndkeeperProgressRecord(int[] Coupons, int FreeEntryClears, bool FirstOmenObtained);

public sealed class SqliteEndkeeperProgressStore(SqliteConnectionFactory factory)
{
	internal static void EnsureTables(SqliteConnection db)
	{
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.CommandText = "CREATE TABLE IF NOT EXISTS character_endkeeper_progress(\n"
			+ "    character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,\n"
			+ "    coupon1 INTEGER NOT NULL DEFAULT 0,\n"
			+ "    coupon2 INTEGER NOT NULL DEFAULT 0,\n"
			+ "    coupon3 INTEGER NOT NULL DEFAULT 0,\n"
			+ "    coupon4 INTEGER NOT NULL DEFAULT 0,\n"
			+ "    free_entry_clears INTEGER NOT NULL DEFAULT 0,\n"
			+ "    first_omen_obtained INTEGER NOT NULL DEFAULT 0,\n"
			+ "    updated_at INTEGER NOT NULL DEFAULT 0);"
			+ """
			CREATE TABLE IF NOT EXISTS character_endkeeper_pending(
			    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
			    grant_key TEXT NOT NULL,
			    item_id INTEGER NOT NULL CHECK(item_id > 0),
			    PRIMARY KEY(character_id, grant_key));
			""";
		sqliteCommand.ExecuteNonQuery();
	}

	public EndkeeperProgressRecord Load(long account, long character)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT p.coupon1,p.coupon2,p.coupon3,p.coupon4,p.free_entry_clears,p.first_omen_obtained\n"
			+ "FROM character c LEFT JOIN character_endkeeper_progress p USING(character_id)\n"
			+ "WHERE c.account_id=$a AND c.character_id=$c";
		sqliteCommand.Parameters.AddWithValue("$a", account);
		sqliteCommand.Parameters.AddWithValue("$c", character);
		using SqliteDataReader reader = sqliteCommand.ExecuteReader();
		if (!reader.Read() || reader.IsDBNull(0))
		{
			return new EndkeeperProgressRecord(Array.Empty<int>(), 0, false);
		}
		List<int> coupons = new(4);
		for (int i = 0; i < 4; i++)
		{
			int value = reader.GetInt32(i);
			if (value <= 0) break;
			if (coupons.Contains(value)) break;
			coupons.Add(value);
		}
		return new EndkeeperProgressRecord(coupons.ToArray(), Math.Max(0, reader.GetInt32(4)), reader.GetInt32(5) != 0);
	}

	public bool Save(long account, long character, IReadOnlyList<int> coupons, int freeEntryClears, bool firstOmenObtained)
	{
		using SqliteConnection db = factory.Open();
		return Save(db, null, account, character, coupons, freeEntryClears, firstOmenObtained);
	}

	private static bool Save(SqliteConnection db, SqliteTransaction? tx, long account, long character,
		IReadOnlyList<int> coupons, int freeEntryClears, bool firstOmenObtained)
	{
		int[] slots = new int[4];
		for (int i = 0; i < coupons.Count && i < 4; i++)
		{
			slots[i] = coupons[i];
		}
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.CommandText = "INSERT INTO character_endkeeper_progress(character_id,coupon1,coupon2,coupon3,coupon4,free_entry_clears,first_omen_obtained,updated_at)\n"
			+ "SELECT character_id,$c1,$c2,$c3,$c4,$count,$first,$ts FROM character WHERE account_id=$a AND character_id=$c\n"
			+ "ON CONFLICT(character_id) DO UPDATE SET coupon1=excluded.coupon1,coupon2=excluded.coupon2,coupon3=excluded.coupon3,coupon4=excluded.coupon4,\n"
			+ "free_entry_clears=excluded.free_entry_clears,first_omen_obtained=excluded.first_omen_obtained,updated_at=excluded.updated_at";
		sqliteCommand.Parameters.AddWithValue("$a", account);
		sqliteCommand.Parameters.AddWithValue("$c", character);
		sqliteCommand.Parameters.AddWithValue("$c1", slots[0]);
		sqliteCommand.Parameters.AddWithValue("$c2", slots[1]);
		sqliteCommand.Parameters.AddWithValue("$c3", slots[2]);
		sqliteCommand.Parameters.AddWithValue("$c4", slots[3]);
		sqliteCommand.Parameters.AddWithValue("$count", Math.Max(0, freeEntryClears));
		sqliteCommand.Parameters.AddWithValue("$first", firstOmenObtained ? 1 : 0);
		sqliteCommand.Parameters.AddWithValue("$ts", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
		return sqliteCommand.ExecuteNonQuery() == 1;
	}

	// Commit the new coupon state, the run receipt and the obligations together. Inventory
	// and mail keep their original per-item receipts, including receipts from older saves.
	public bool CommitClear(long account, long character, string runKey, int previousClears,
		IReadOnlyList<int> after, bool firstOmenObtained, IReadOnlyList<int> rewards)
	{
		if (string.IsNullOrWhiteSpace(runKey) || runKey.Length > 80 || previousClears < 0 ||
			after.Count > 4 || rewards.Count > 4 || after.Concat(rewards).Any(id => id <= 0))
			return false;
		using var db = factory.Open();
		using var tx = db.BeginTransaction(deferred: false);
		using var cmd = db.CreateCommand();
		cmd.Transaction = tx;
		cmd.Parameters.AddWithValue("$a", account);
		cmd.Parameters.AddWithValue("$c", character);
		cmd.Parameters.AddWithValue("$receipt", $"ordinary:endkeeper-omen-commit:{runKey}");
		cmd.CommandText = """
			SELECT coalesce(p.free_entry_clears,0)
			FROM character c LEFT JOIN character_endkeeper_progress p USING(character_id)
			WHERE c.account_id=$a AND c.character_id=$c
			""";
		if (cmd.ExecuteScalar() is not long current) return false;
		cmd.CommandText = "SELECT 1 FROM character_inventory_grant WHERE character_id=$c AND grant_key=$receipt";
		if (cmd.ExecuteScalar() != null) return true;
		// A previous build may already have written progress but not the final run receipt.
		// Never reset a later counter or issue the superseded roll again.
		if (current < previousClears) return false;
		if (current == previousClears)
		{
			if (!Save(db, tx, account, character, after, checked(previousClears + 1), firstOmenObtained)) return false;
			cmd.CommandText = """
				INSERT INTO character_endkeeper_pending(character_id, grant_key, item_id)
				SELECT $c,$key,$item WHERE NOT EXISTS(
				    SELECT 1 FROM character_inventory_grant WHERE character_id=$c AND grant_key=$key)
				""";
			var key = cmd.Parameters.Add("$key", SqliteType.Text);
			var item = cmd.Parameters.Add("$item", SqliteType.Integer);
			for (int i = 0; i < rewards.Count; i++)
			{
				key.Value = $"ordinary:endkeeper-omen:{runKey}:{i}:{rewards[i]}";
				item.Value = rewards[i];
				cmd.ExecuteNonQuery();
			}
		}
		cmd.CommandText = "INSERT INTO character_inventory_grant(character_id,grant_key) VALUES($c,$receipt)";
		cmd.ExecuteNonQuery();
		tx.Commit();
		return true;
	}

	// Never hold a writer transaction while the normal inventory service plans delivery.
	// A crash after delivery leaves the original grant receipt; the next pass removes the
	// pending row without giving the item a second time.
	public int DeliverPending(long account, long character, Func<int, string, bool> deliver)
	{
		var pending = new List<(int Item, string Key)>();
		using var db = factory.Open();
		using var cmd = db.CreateCommand();
		cmd.Parameters.AddWithValue("$a", account);
		cmd.Parameters.AddWithValue("$c", character);
		cmd.CommandText = """
			SELECT p.item_id,p.grant_key, EXISTS (
			    SELECT 1 FROM character_inventory_grant g WHERE g.character_id=$c AND g.grant_key=p.grant_key)
			FROM character_endkeeper_pending p
			JOIN character c USING(character_id)
			WHERE c.account_id=$a AND p.character_id=$c
			ORDER BY p.rowid LIMIT 16
			""";
		using (var rows = cmd.ExecuteReader())
		{
			if (!rows.HasRows) return 0;
			while (rows.Read())
				if (rows.GetInt32(2) == 0) pending.Add((rows.GetInt32(0), rows.GetString(1)));
		}
		int granted = 0;
		foreach (var row in pending)
			if (deliver(row.Item, row.Key)) granted++;
		cmd.CommandText = """
			DELETE FROM character_endkeeper_pending
			WHERE character_id=$c AND EXISTS(SELECT 1 FROM character WHERE account_id=$a AND character_id=$c)
			  AND EXISTS(SELECT 1 FROM character_inventory_grant g
			             WHERE g.character_id=$c AND g.grant_key=character_endkeeper_pending.grant_key)
			""";
		cmd.ExecuteNonQuery();
		return granted;
	}
}
