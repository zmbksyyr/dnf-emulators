using System;
using System.Collections.Generic;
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
			+ "    updated_at INTEGER NOT NULL DEFAULT 0);";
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
		int[] slots = new int[4];
		for (int i = 0; i < coupons.Count && i < 4; i++)
		{
			slots[i] = coupons[i];
		}
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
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
}
