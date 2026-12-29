using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class SqliteWatcherGaugeStore(SqliteConnectionFactory factory)
{
	internal static void Migrate(SqliteConnection db, SqliteTransaction tx)
	{
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.CommandText = "CREATE TABLE character_watcher_gauge(\n    character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,\n    revision INTEGER NOT NULL CHECK(revision>=0),\n    gauge INTEGER NOT NULL CHECK(gauge>=0));";
		sqliteCommand.ExecuteNonQuery();
	}

	public SavedWatcherGauge? Read(SpecialDungeonOwner owner)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT g.revision,g.gauge FROM character c\nLEFT JOIN character_watcher_gauge g USING(character_id)\nWHERE c.account_id=$a AND c.character_id=$c";
		sqliteCommand.Parameters.AddWithValue("$a", owner.Account);
		sqliteCommand.Parameters.AddWithValue("$c", owner.Character);
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		SavedWatcherGauge? result;
		if (sqliteDataReader.Read())
		{
			result = (sqliteDataReader.IsDBNull(0) ? new SavedWatcherGauge(-1L, 0) : new SavedWatcherGauge(sqliteDataReader.GetInt64(0), sqliteDataReader.GetInt32(1)));
		}
		else
		{
			result = null;
		}
		return result;
	}

	internal static void Validate(WatcherGaugeChange change)
	{
		if ((object)change.Expected == null || change.Expected.Revision < -1 || change.Expected.Revision == long.MaxValue || change.Expected.Gauge < 0 || (change.Expected.Revision == -1 && change.Expected.Gauge != 0) || change.Maximum <= 0 || change.Gauge < 0 || change.Gauge > change.Maximum)
		{
			throw new ArgumentException("Invalid Watcher gauge change");
		}
	}

	internal static bool Apply(SqliteConnection db, SqliteTransaction tx, SpecialDungeonOwner owner, WatcherGaugeChange change)
	{
		Validate(change);
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.CommandText = ((change.Expected.Revision == -1) ? "INSERT INTO character_watcher_gauge(character_id,revision,gauge)\nSELECT character_id,0,$next FROM character WHERE account_id=$a AND character_id=$c\nON CONFLICT(character_id) DO NOTHING" : "UPDATE character_watcher_gauge SET revision=revision+1,gauge=$next\nWHERE character_id=$c AND revision=$rev AND gauge=$before\nAND EXISTS(SELECT 1 FROM character WHERE account_id=$a AND character_id=$c)");
		sqliteCommand.Parameters.AddWithValue("$a", owner.Account);
		sqliteCommand.Parameters.AddWithValue("$c", owner.Character);
		sqliteCommand.Parameters.AddWithValue("$next", change.Gauge);
		sqliteCommand.Parameters.AddWithValue("$rev", change.Expected.Revision);
		sqliteCommand.Parameters.AddWithValue("$before", change.Expected.Gauge);
		return sqliteCommand.ExecuteNonQuery() == 1;
	}
}
