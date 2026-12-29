using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class SqliteArbitratorProgressStore(SqliteConnectionFactory factory)
{
	internal static void Migrate(SqliteConnection db, SqliteTransaction tx)
	{
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.CommandText = "CREATE TABLE character_arbitrator_progress(\n    character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,\n    revision INTEGER NOT NULL CHECK(revision>=0),\n    gauge INTEGER NOT NULL CHECK(gauge>=0),\n    safety INTEGER NOT NULL CHECK(safety>=0));";
		sqliteCommand.ExecuteNonQuery();
	}

	public SavedArbitratorProgress? Read(SpecialDungeonOwner owner)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT p.revision,p.gauge,p.safety FROM character c\nLEFT JOIN character_arbitrator_progress p USING(character_id)\nWHERE c.account_id=$a AND c.character_id=$c";
		sqliteCommand.Parameters.AddWithValue("$a", owner.Account);
		sqliteCommand.Parameters.AddWithValue("$c", owner.Character);
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		SavedArbitratorProgress? result;
		if (sqliteDataReader.Read())
		{
			result = (sqliteDataReader.IsDBNull(0) ? new SavedArbitratorProgress(-1L, 0, 0) : new SavedArbitratorProgress(sqliteDataReader.GetInt64(0), sqliteDataReader.GetInt32(1), sqliteDataReader.GetInt32(2)));
		}
		else
		{
			result = null;
		}
		return result;
	}

	internal static void Validate(ArbitratorProgressChange change)
	{
		if ((object)change.Expected == null || change.Expected.Revision < -1 || change.Expected.Revision == long.MaxValue || change.Expected.Gauge < 0 || change.Expected.Safety < 0 || (change.Expected.Revision == -1 && (change.Expected.Gauge != 0 || change.Expected.Safety != 0)) || change.MaximumGauge <= 0 || change.MaximumSafety <= 0 || change.Gauge < 0 || change.Gauge > change.MaximumGauge || change.Safety < 0 || change.Safety > change.MaximumSafety)
		{
			throw new ArgumentException("Invalid Arbitrator progress change");
		}
	}

	internal static bool Apply(SqliteConnection db, SqliteTransaction tx, SpecialDungeonOwner owner, ArbitratorProgressChange change)
	{
		Validate(change);
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.CommandText = ((change.Expected.Revision == -1) ? "INSERT INTO character_arbitrator_progress(character_id,revision,gauge,safety)\nSELECT character_id,0,$gauge,$safety FROM character WHERE account_id=$a AND character_id=$c\nON CONFLICT(character_id) DO NOTHING" : "UPDATE character_arbitrator_progress SET revision=revision+1,gauge=$gauge,safety=$safety\nWHERE character_id=$c AND revision=$rev AND gauge=$beforeGauge AND safety=$beforeSafety\nAND EXISTS(SELECT 1 FROM character WHERE account_id=$a AND character_id=$c)");
		sqliteCommand.Parameters.AddWithValue("$a", owner.Account);
		sqliteCommand.Parameters.AddWithValue("$c", owner.Character);
		sqliteCommand.Parameters.AddWithValue("$gauge", change.Gauge);
		sqliteCommand.Parameters.AddWithValue("$safety", change.Safety);
		sqliteCommand.Parameters.AddWithValue("$rev", change.Expected.Revision);
		sqliteCommand.Parameters.AddWithValue("$beforeGauge", change.Expected.Gauge);
		sqliteCommand.Parameters.AddWithValue("$beforeSafety", change.Expected.Safety);
		return sqliteCommand.ExecuteNonQuery() == 1;
	}
}
