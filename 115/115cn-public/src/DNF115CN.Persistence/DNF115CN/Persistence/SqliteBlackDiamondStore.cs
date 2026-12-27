using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class SqliteBlackDiamondStore(SqliteConnectionFactory factory)
{
	public long Until(long account)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT until_seconds FROM account_black_diamond WHERE account_id=$a";
		sqliteCommand.Parameters.AddWithValue("$a", account);
		return Convert.ToInt64(sqliteCommand.ExecuteScalar() ?? ((object)0L));
	}

	internal static void Extend(SqliteConnection db, SqliteTransaction tx, long account, BlackDiamondExtension extension)
	{
		bool flag = extension.NowSeconds <= 0;
		if (!flag)
		{
			long seconds = extension.Seconds;
			bool flag2 = ((seconds <= 0 || seconds > 315360000) ? true : false);
			flag = flag2;
		}
		if (flag)
		{
			throw new ArgumentException("Invalid Black Diamond duration");
		}
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.Parameters.AddWithValue("$a", account);
		sqliteCommand.CommandText = "SELECT until_seconds FROM account_black_diamond WHERE account_id=$a";
		long num = checked(Math.Max(extension.NowSeconds, Convert.ToInt64(sqliteCommand.ExecuteScalar() ?? ((object)0L))) + extension.Seconds);
		DateTimeOffset.FromUnixTimeSeconds(num);
		sqliteCommand.Parameters.AddWithValue("$until", num);
		sqliteCommand.CommandText = "INSERT INTO account_black_diamond(account_id,until_seconds) VALUES($a,$until) ON CONFLICT(account_id) DO UPDATE SET until_seconds=$until";
		sqliteCommand.ExecuteNonQuery();
	}

	internal static void Migrate(SqliteConnection db, SqliteTransaction tx)
	{
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.CommandText = "CREATE TABLE account_black_diamond(\n    account_id INTEGER PRIMARY KEY REFERENCES account(account_id) ON DELETE CASCADE,\n    until_seconds INTEGER NOT NULL CHECK(until_seconds>0));\nALTER TABLE character_fatigue ADD COLUMN bonus_used INTEGER NOT NULL DEFAULT 0 CHECK(bonus_used BETWEEN 0 AND used);";
		sqliteCommand.ExecuteNonQuery();
	}
}
