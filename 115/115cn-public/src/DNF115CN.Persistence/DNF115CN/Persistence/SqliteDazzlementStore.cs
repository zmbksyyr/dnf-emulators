using System;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class SqliteDazzlementStore(SqliteConnectionFactory factory)
{
	internal static void Migrate(SqliteConnection db, SqliteTransaction tx)
	{
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.CommandText = "CREATE TABLE character_dazzlement(\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\n    period TEXT NOT NULL, revision INTEGER NOT NULL CHECK(revision>=0),\n    payload BLOB NOT NULL CHECK(length(payload) BETWEEN 1 AND 2097152),\n    PRIMARY KEY(character_id,period));";
		sqliteCommand.ExecuteNonQuery();
	}

	public SavedDazzlement? Read(SpecialDungeonOwner owner, string period)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT r.revision,r.payload FROM character c\nLEFT JOIN character_dazzlement r ON r.character_id=c.character_id AND r.period=$p\nWHERE c.account_id=$a AND c.character_id=$c";
		sqliteCommand.Parameters.AddWithValue("$a", owner.Account);
		sqliteCommand.Parameters.AddWithValue("$c", owner.Character);
		sqliteCommand.Parameters.AddWithValue("$p", period);
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		SavedDazzlement? result;
		if (sqliteDataReader.Read())
		{
			result = (sqliteDataReader.IsDBNull(0) ? new SavedDazzlement(-1L, Array.Empty<byte>()) : new SavedDazzlement(sqliteDataReader.GetInt64(0), (byte[])sqliteDataReader[1]));
		}
		else
		{
			result = null;
		}
		return result;
	}

	public string[] Periods(SpecialDungeonOwner owner)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT r.period FROM character_dazzlement r JOIN character c USING(character_id) WHERE c.account_id=$a AND c.character_id=$c ORDER BY r.period";
		sqliteCommand.Parameters.AddWithValue("$a", owner.Account);
		sqliteCommand.Parameters.AddWithValue("$c", owner.Character);
		List<string> list = new List<string>();
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		while (sqliteDataReader.Read())
		{
			list.Add(sqliteDataReader.GetString(0));
		}
		return list.ToArray();
	}

	internal static bool Apply(SqliteConnection db, SqliteTransaction tx, SpecialDungeonOwner owner, DazzlementChange change)
	{
		bool flag = string.IsNullOrWhiteSpace(change.Period) || change.Period.Length > 64 || change.ExpectedRevision < -1 || change.ExpectedRevision == long.MaxValue;
		if (!flag)
		{
			int num = change.Payload.Length;
			bool flag2 = ((num > 2097152 || num == 0) ? true : false);
			flag = flag2;
		}
		if (flag)
		{
			throw new ArgumentException("Invalid Dazzlement checkpoint");
		}
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.CommandText = ((change.ExpectedRevision < 0) ? "INSERT INTO character_dazzlement(character_id,period,revision,payload)\nSELECT character_id,$p,0,$data FROM character WHERE character_id=$c AND account_id=$a\nON CONFLICT(character_id,period) DO NOTHING" : "UPDATE character_dazzlement SET revision=revision+1,payload=$data\nWHERE character_id=$c AND period=$p AND revision=$before\n  AND EXISTS(SELECT 1 FROM character WHERE character_id=$c AND account_id=$a)");
		sqliteCommand.Parameters.AddWithValue("$a", owner.Account);
		sqliteCommand.Parameters.AddWithValue("$c", owner.Character);
		sqliteCommand.Parameters.AddWithValue("$p", change.Period);
		sqliteCommand.Parameters.AddWithValue("$data", change.Payload);
		sqliteCommand.Parameters.AddWithValue("$before", change.ExpectedRevision);
		return sqliteCommand.ExecuteNonQuery() == 1;
	}
}
