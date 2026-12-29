using System;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class SqliteNpcFavorStore(SqliteConnectionFactory factory)
{
	internal static void Migrate(SqliteConnection connection, SqliteTransaction transaction)
	{
		using SqliteCommand sqliteCommand = connection.CreateCommand();
		sqliteCommand.Transaction = transaction;
		sqliteCommand.CommandText = "CREATE TABLE character_npc_favor(\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    npc_id INTEGER NOT NULL CHECK(npc_id BETWEEN 1 AND 2147483647),\r\n    point INTEGER NOT NULL CHECK(point BETWEEN 0 AND 2147483647),\r\n    gift_day INTEGER NOT NULL CHECK(gift_day>=0),\r\n    daily_count INTEGER NOT NULL CHECK(daily_count BETWEEN 0 AND 255),\r\n    colors BLOB NOT NULL CHECK(length(colors)=4),\r\n    revision INTEGER NOT NULL CHECK(revision>0),\r\n    PRIMARY KEY(character_id,npc_id));";
		sqliteCommand.ExecuteNonQuery();
	}

	public IReadOnlyList<NpcFavorRecord> List(long account, long character)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT npc_id,point,gift_day,daily_count,colors,revision FROM character_npc_favor f\r\nJOIN character c USING(character_id) WHERE c.account_id=$account AND c.character_id=$character ORDER BY npc_id";
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$character", character);
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		List<NpcFavorRecord> list = new List<NpcFavorRecord>();
		while (sqliteDataReader.Read())
		{
			list.Add(checked(new NpcFavorRecord((uint)sqliteDataReader.GetInt64(0), (uint)sqliteDataReader.GetInt64(1), sqliteDataReader.GetInt32(2), (byte)sqliteDataReader.GetInt32(3), (byte[])sqliteDataReader[4], sqliteDataReader.GetInt64(5))));
		}
		return list;
	}

	internal static void Validate(NpcFavorChange change)
	{
		if (Valid(change.After))
		{
			NpcFavorRecord before = change.Before;
			if (((object)before == null || (Valid(before) && before.Npc == change.After.Npc && before.GiftDay <= change.After.GiftDay)) && change.After.Revision == checked((change.Before?.Revision ?? 0) + 1))
			{
				return;
			}
		}
		throw new ArgumentException("Invalid NPC favor checkpoint");
		static bool Valid(NpcFavorRecord row)
		{
			uint npc = row.Npc;
			if (npc != 0 && npc <= int.MaxValue && row.Point <= int.MaxValue && row.GiftDay >= 0 && row.Colors.Length == 4)
			{
				return row.Revision > 0;
			}
			return false;
		}
	}

	internal static bool Apply(SqliteConnection connection, SqliteTransaction transaction, long character, NpcFavorChange change)
	{
		using SqliteCommand sqliteCommand = connection.CreateCommand();
		sqliteCommand.Transaction = transaction;
		sqliteCommand.Parameters.AddWithValue("$character", character);
		sqliteCommand.Parameters.AddWithValue("$npc", change.After.Npc);
		sqliteCommand.Parameters.AddWithValue("$point", change.After.Point);
		sqliteCommand.Parameters.AddWithValue("$day", change.After.GiftDay);
		sqliteCommand.Parameters.AddWithValue("$count", change.After.DailyCount);
		sqliteCommand.Parameters.AddWithValue("$colors", change.After.Colors);
		sqliteCommand.Parameters.AddWithValue("$revision", change.After.Revision);
		NpcFavorRecord before = change.Before;
		if ((object)before != null)
		{
			sqliteCommand.Parameters.AddWithValue("$beforePoint", before.Point);
			sqliteCommand.Parameters.AddWithValue("$beforeDay", before.GiftDay);
			sqliteCommand.Parameters.AddWithValue("$beforeCount", before.DailyCount);
			sqliteCommand.Parameters.AddWithValue("$beforeColors", before.Colors);
			sqliteCommand.Parameters.AddWithValue("$beforeRevision", before.Revision);
			sqliteCommand.CommandText = "UPDATE character_npc_favor SET point=$point,gift_day=$day,daily_count=$count,colors=$colors,revision=$revision\r\nWHERE character_id=$character AND npc_id=$npc AND point=$beforePoint AND gift_day=$beforeDay\r\n    AND daily_count=$beforeCount AND colors=$beforeColors AND revision=$beforeRevision";
		}
		else
		{
			sqliteCommand.CommandText = "INSERT OR IGNORE INTO character_npc_favor(character_id,npc_id,point,gift_day,daily_count,colors,revision) VALUES($character,$npc,$point,$day,$count,$colors,$revision)";
		}
		return sqliteCommand.ExecuteNonQuery() == 1;
	}
}
