using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class SqliteAsrahanLibraryProgressStore(SqliteConnectionFactory factory)
{
	internal static void Migrate(SqliteConnection db, SqliteTransaction tx)
	{
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.CommandText = "CREATE TABLE character_asrahan_library_progress(\r\n    character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,\r\n    revision INTEGER NOT NULL CHECK(revision>=0),\r\n    records INTEGER NOT NULL CHECK(records>=0),\r\n    primeval INTEGER NOT NULL CHECK(primeval>=0));";
		sqliteCommand.ExecuteNonQuery();
	}

	public SavedAsrahanLibraryProgress? Read(SpecialDungeonOwner owner)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT p.revision,p.records,p.primeval FROM character c\r\nLEFT JOIN character_asrahan_library_progress p USING(character_id)\r\nWHERE c.account_id=$a AND c.character_id=$c";
		sqliteCommand.Parameters.AddWithValue("$a", owner.Account);
		sqliteCommand.Parameters.AddWithValue("$c", owner.Character);
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		SavedAsrahanLibraryProgress? result;
		if (sqliteDataReader.Read())
		{
			result = (sqliteDataReader.IsDBNull(0) ? new SavedAsrahanLibraryProgress(-1L, 0, 0) : new SavedAsrahanLibraryProgress(sqliteDataReader.GetInt64(0), sqliteDataReader.GetInt32(1), sqliteDataReader.GetInt32(2)));
		}
		else
		{
			result = null;
		}
		return result;
	}

	internal static void Validate(AsrahanLibraryProgressChange change)
	{
		if ((object)change.Expected == null || change.Expected.Revision < -1 || change.Expected.Revision == long.MaxValue || change.Expected.Records < 0 || change.Expected.Primeval < 0 || (change.Expected.Revision == -1 && (change.Expected.Records != 0 || change.Expected.Primeval != 0)) || change.MaximumRecords <= 0 || change.MaximumPrimeval <= 0 || change.Expected.Records > change.MaximumRecords || change.Expected.Primeval > change.MaximumPrimeval || change.Records < 0 || change.Records > change.MaximumRecords || change.Primeval < 0 || change.Primeval > change.MaximumPrimeval)
		{
			throw new ArgumentException("Invalid AsrahanLibrary progress change");
		}
	}

	internal static bool Apply(SqliteConnection db, SqliteTransaction tx, SpecialDungeonOwner owner, AsrahanLibraryProgressChange change)
	{
		Validate(change);
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.CommandText = ((change.Expected.Revision == -1) ? "INSERT INTO character_asrahan_library_progress(character_id,revision,records,primeval)\r\nSELECT character_id,0,$records,$primeval FROM character WHERE account_id=$a AND character_id=$c\r\nON CONFLICT(character_id) DO NOTHING" : "UPDATE character_asrahan_library_progress SET revision=revision+1,records=$records,primeval=$primeval\r\nWHERE character_id=$c AND revision=$rev AND records=$beforeRecords AND primeval=$beforePrimeval\r\nAND EXISTS(SELECT 1 FROM character WHERE account_id=$a AND character_id=$c)");
		sqliteCommand.Parameters.AddWithValue("$a", owner.Account);
		sqliteCommand.Parameters.AddWithValue("$c", owner.Character);
		sqliteCommand.Parameters.AddWithValue("$records", change.Records);
		sqliteCommand.Parameters.AddWithValue("$primeval", change.Primeval);
		sqliteCommand.Parameters.AddWithValue("$rev", change.Expected.Revision);
		sqliteCommand.Parameters.AddWithValue("$beforeRecords", change.Expected.Records);
		sqliteCommand.Parameters.AddWithValue("$beforePrimeval", change.Expected.Primeval);
		return sqliteCommand.ExecuteNonQuery() == 1;
	}
}
