using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class SqliteRosterBackgroundStore(SqliteConnectionFactory factory)
{
	public RosterBackgroundState Read(long account, long now)
	{
		checked
		{
			using SqliteConnection sqliteConnection = factory.Open();
			using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: true);
			using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
			sqliteCommand.Transaction = sqliteTransaction;
			sqliteCommand.CommandText = "SELECT 1 FROM account WHERE account_id=$a";
			sqliteCommand.Parameters.AddWithValue("$a", account);
			if (sqliteCommand.ExecuteScalar() == null)
			{
				throw new InvalidDataException("Unknown background account");
			}
			sqliteCommand.CommandText = "SELECT category,background_id,expires_at FROM account_roster_background_unlock WHERE account_id=$a AND (expires_at=0 OR expires_at>$now) ORDER BY category,background_id";
			sqliteCommand.Parameters.AddWithValue("$now", now);
			List<RosterBackgroundUnlock> list = new List<RosterBackgroundUnlock>();
			using (SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader())
			{
				while (sqliteDataReader.Read())
				{
					list.Add(new RosterBackgroundUnlock(new RosterBackgroundRecord((byte)sqliteDataReader.GetInt32(0), (ushort)sqliteDataReader.GetInt32(1)), sqliteDataReader.GetInt64(2), now));
				}
			}
			RosterBackgroundRecord[] array = (from _ in Enumerable.Range(0, 5)
				select new RosterBackgroundRecord(0, 0)).ToArray();
			sqliteCommand.CommandText = "SELECT page,category,background_id FROM account_roster_background WHERE account_id=$a ORDER BY page";
			using (SqliteDataReader sqliteDataReader2 = sqliteCommand.ExecuteReader())
			{
				while (sqliteDataReader2.Read())
				{
					RosterBackgroundRecord b = new RosterBackgroundRecord((byte)sqliteDataReader2.GetInt32(1), (ushort)sqliteDataReader2.GetInt32(2));
					if (b.Category == 0 || list.Any((RosterBackgroundUnlock x) => x.Background == b))
					{
						array[sqliteDataReader2.GetInt32(0)] = b;
					}
				}
			}
			sqliteTransaction.Commit();
			return new RosterBackgroundState(array, list.ToArray());
		}
	}

	public bool Select(long account, ushort page, RosterBackgroundRecord background, long now)
	{
		if (page >= 5 || background.Category > 1 || background.Id > 32767)
		{
			return false;
		}
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.Transaction = sqliteTransaction;
		sqliteCommand.Parameters.AddWithValue("$a", account);
		sqliteCommand.Parameters.AddWithValue("$g", background.Category);
		sqliteCommand.Parameters.AddWithValue("$i", background.Id);
		sqliteCommand.Parameters.AddWithValue("$p", page);
		sqliteCommand.Parameters.AddWithValue("$now", now);
		sqliteCommand.CommandText = "INSERT INTO account_roster_background(account_id,page,category,background_id)\r\nSELECT $a,$p,$g,$i WHERE EXISTS(SELECT 1 FROM account WHERE account_id=$a)\r\n    AND ($g=0 OR EXISTS(SELECT 1 FROM account_roster_background_unlock\r\n        WHERE account_id=$a AND category=$g AND background_id=$i AND (expires_at=0 OR expires_at>$now)))\r\nON CONFLICT(account_id,page) DO UPDATE SET category=excluded.category,background_id=excluded.background_id;";
		if (sqliteCommand.ExecuteNonQuery() != 1)
		{
			return false;
		}
		sqliteTransaction.Commit();
		return true;
	}

	internal static bool Unlock(SqliteConnection db, SqliteTransaction tx, long account, RosterBackgroundUnlock grant)
	{
		if (grant.Background.Category != 1 || grant.Background.Id > 32767 || grant.Now < 0 || (grant.ExpiresAt != 0L && (grant.ExpiresAt <= grant.Now || grant.ExpiresAt > int.MaxValue)))
		{
			throw new InvalidDataException("Invalid background authorization");
		}
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.CommandText = "INSERT INTO account_roster_background_unlock(account_id,category,background_id,expires_at)\r\nVALUES($a,$g,$i,$e) ON CONFLICT(account_id,category,background_id)\r\nDO UPDATE SET expires_at=excluded.expires_at WHERE expires_at>0 AND expires_at<=$now;";
		sqliteCommand.Parameters.AddWithValue("$a", account);
		sqliteCommand.Parameters.AddWithValue("$g", grant.Background.Category);
		sqliteCommand.Parameters.AddWithValue("$i", grant.Background.Id);
		sqliteCommand.Parameters.AddWithValue("$e", grant.ExpiresAt);
		sqliteCommand.Parameters.AddWithValue("$now", grant.Now);
		return sqliteCommand.ExecuteNonQuery() == 1;
	}

	internal static void Migrate(SqliteConnection db, SqliteTransaction tx)
	{
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.CommandText = "CREATE TABLE account_roster_background(\r\n    account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,\r\n    page INTEGER NOT NULL CHECK(page BETWEEN 0 AND 4),\r\n    category INTEGER NOT NULL CHECK(category IN (0,1)),\r\n    background_id INTEGER NOT NULL CHECK(background_id BETWEEN 0 AND 32767),\r\n    PRIMARY KEY(account_id,page));\r\nCREATE TABLE account_roster_background_unlock(\r\n    account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,\r\n    category INTEGER NOT NULL CHECK(category=1),\r\n    background_id INTEGER NOT NULL CHECK(background_id BETWEEN 0 AND 32767),\r\n    expires_at INTEGER NOT NULL CHECK(expires_at BETWEEN 0 AND 2147483647),\r\n    PRIMARY KEY(account_id,category,background_id));";
		sqliteCommand.ExecuteNonQuery();
	}
}
