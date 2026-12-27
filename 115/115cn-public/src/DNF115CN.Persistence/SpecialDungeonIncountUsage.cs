using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class SqliteSpecialDungeonStore
{
	public int UsageByStage(long account, long character, string period, string counter, int stage)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = """
			SELECT COALESCE(SUM(u.count), 0)
			FROM special_dungeon_usage u
			JOIN character c USING(character_id)
			WHERE c.account_id=$account
			  AND u.character_id=$character
			  AND u.period=$period
			  AND u.counter=$counter
			  AND u.stage=$stage
			""";
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$character", character);
		sqliteCommand.Parameters.AddWithValue("$period", period);
		sqliteCommand.Parameters.AddWithValue("$counter", counter);
		sqliteCommand.Parameters.AddWithValue("$stage", stage);
		return Convert.ToInt32(sqliteCommand.ExecuteScalar() ?? 0);
	}

	public int UsageByStages(long account, long character, string period, string counter, IReadOnlyCollection<int> stages)
	{
		if (stages == null || stages.Count == 0)
		{
			return 0;
		}
		int[] distinct = stages.Distinct().ToArray();
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		string[] names = new string[distinct.Length];
		for (int i = 0; i < distinct.Length; i++)
		{
			names[i] = "$s" + i;
			sqliteCommand.Parameters.AddWithValue(names[i], distinct[i]);
		}
		sqliteCommand.CommandText = $"""
			SELECT COALESCE(SUM(u.count), 0)
			FROM special_dungeon_usage u
			JOIN character c USING(character_id)
			WHERE c.account_id=$account
			  AND u.character_id=$character
			  AND u.period=$period
			  AND u.counter=$counter
			  AND u.stage IN ({string.Join(",", names)})
			""";
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$character", character);
		sqliteCommand.Parameters.AddWithValue("$period", period);
		sqliteCommand.Parameters.AddWithValue("$counter", counter);
		return Convert.ToInt32(sqliteCommand.ExecuteScalar() ?? 0);
	}

	public int IncrementUsage(long account, long character, string content, string period, string counter, int stage, int delta = 1)
	{
		if (string.IsNullOrWhiteSpace(content) || string.IsNullOrWhiteSpace(period) || string.IsNullOrWhiteSpace(counter) || stage < -1 || delta <= 0)
		{
			throw new ArgumentException("Invalid special dungeon usage increment");
		}
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction tx = sqliteConnection.BeginTransaction();
		using (SqliteCommand check = sqliteConnection.CreateCommand())
		{
			check.Transaction = tx;
			check.CommandText = "SELECT 1 FROM character WHERE character_id=$character AND account_id=$account";
			check.Parameters.AddWithValue("$character", character);
			check.Parameters.AddWithValue("$account", account);
			if (check.ExecuteScalar() is null)
			{
				return 0;
			}
		}
		using (SqliteCommand upsert = sqliteConnection.CreateCommand())
		{
			upsert.Transaction = tx;
			upsert.CommandText = """
				INSERT INTO special_dungeon_usage(character_id, content, period, counter, stage, count)
				VALUES($character, $content, $period, $counter, $stage, $delta)
				ON CONFLICT(character_id, content, period, counter, stage)
				DO UPDATE SET count = count + excluded.count
				""";
			upsert.Parameters.AddWithValue("$character", character);
			upsert.Parameters.AddWithValue("$content", content);
			upsert.Parameters.AddWithValue("$period", period);
			upsert.Parameters.AddWithValue("$counter", counter);
			upsert.Parameters.AddWithValue("$stage", stage);
			upsert.Parameters.AddWithValue("$delta", delta);
			upsert.ExecuteNonQuery();
		}
		int result;
		using (SqliteCommand read = sqliteConnection.CreateCommand())
		{
			read.Transaction = tx;
			read.CommandText = """
				SELECT count FROM special_dungeon_usage
				WHERE character_id=$character AND content=$content AND period=$period AND counter=$counter AND stage=$stage
				""";
			read.Parameters.AddWithValue("$character", character);
			read.Parameters.AddWithValue("$content", content);
			read.Parameters.AddWithValue("$period", period);
			read.Parameters.AddWithValue("$counter", counter);
			read.Parameters.AddWithValue("$stage", stage);
			result = Convert.ToInt32(read.ExecuteScalar() ?? 0);
		}
		tx.Commit();
		return result;
	}
}
