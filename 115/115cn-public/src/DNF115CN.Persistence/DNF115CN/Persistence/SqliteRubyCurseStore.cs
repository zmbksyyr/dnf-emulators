using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class SqliteRubyCurseStore(SqliteConnectionFactory factory)
{
	internal static void Migrate(SqliteConnection db, SqliteTransaction tx)
	{
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.CommandText = "CREATE TABLE account_ruby_curse(\n    account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,\n    period TEXT NOT NULL, revision INTEGER NOT NULL CHECK(revision>=0),\n    payload BLOB NOT NULL CHECK(length(payload) BETWEEN 1 AND 2097152),\n    PRIMARY KEY(account_id,period));";
		sqliteCommand.ExecuteNonQuery();
	}

	public SavedRubyCurseAccount? Read(SpecialDungeonOwner owner, string period)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT r.revision,r.payload FROM character c\nLEFT JOIN account_ruby_curse r ON r.account_id=c.account_id AND r.period=$p\nWHERE c.account_id=$a AND c.character_id=$c";
		sqliteCommand.Parameters.AddWithValue("$a", owner.Account);
		sqliteCommand.Parameters.AddWithValue("$c", owner.Character);
		sqliteCommand.Parameters.AddWithValue("$p", period);
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		SavedRubyCurseAccount? result;
		if (sqliteDataReader.Read())
		{
			result = (sqliteDataReader.IsDBNull(0) ? new SavedRubyCurseAccount(-1L, Array.Empty<byte>()) : new SavedRubyCurseAccount(sqliteDataReader.GetInt64(0), (byte[])sqliteDataReader[1]));
		}
		else
		{
			result = null;
		}
		return result;
	}

	internal static bool Apply(SqliteConnection db, SqliteTransaction tx, long account, RubyCurseAccountChange change)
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
			throw new ArgumentException("Invalid Ruby account checkpoint");
		}
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.CommandText = ((change.ExpectedRevision < 0) ? "INSERT INTO account_ruby_curse(account_id,period,revision,payload) VALUES($a,$p,0,$data)\nON CONFLICT(account_id,period) DO NOTHING" : "UPDATE account_ruby_curse SET revision=revision+1,payload=$data\nWHERE account_id=$a AND period=$p AND revision=$before");
		sqliteCommand.Parameters.AddWithValue("$a", account);
		sqliteCommand.Parameters.AddWithValue("$p", change.Period);
		sqliteCommand.Parameters.AddWithValue("$data", change.Payload);
		sqliteCommand.Parameters.AddWithValue("$before", change.ExpectedRevision);
		return sqliteCommand.ExecuteNonQuery() == 1;
	}
}
