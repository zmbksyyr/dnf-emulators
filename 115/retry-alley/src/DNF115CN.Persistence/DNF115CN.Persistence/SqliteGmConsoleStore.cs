using System.Collections.Generic;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class SqliteGmConsoleStore(SqliteConnectionFactory factory)
{
	private const int MaxRows = 2000;

	public IReadOnlyList<GmAccountSummary> Accounts()
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = $"SELECT a.account_id,a.account_name,a.created_at,a.last_login,a.disabled,\n       (SELECT COUNT(*) FROM character c WHERE c.account_id=a.account_id),\n       COALESCE((SELECT balance FROM account_cash h WHERE h.account_id=a.account_id),0)\nFROM account a ORDER BY a.account_id LIMIT {2000}";
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		List<GmAccountSummary> list = new List<GmAccountSummary>();
		while (sqliteDataReader.Read())
		{
			list.Add(new GmAccountSummary(sqliteDataReader.GetInt64(0), sqliteDataReader.GetString(1), sqliteDataReader.GetString(2), sqliteDataReader.IsDBNull(3) ? null : sqliteDataReader.GetString(3), sqliteDataReader.GetInt32(4) != 0, sqliteDataReader.GetInt32(5), sqliteDataReader.GetInt64(6)));
		}
		return list;
	}

	public IReadOnlyList<GmCharacterSummary> Characters(long accountId, long now) => ReadCharacters(accountId, now, null);

    private IReadOnlyList<GmCharacterSummary> ReadCharacters(long accountId, long now, long? target)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = $"SELECT c.character_id,c.account_id,a.account_name,c.slot,c.name,c.job,c.growth,c.level,\n       c.experience,c.tutorial_completed,\n       COALESCE((SELECT gold FROM character_wallet w WHERE w.character_id=c.character_id),0),\n       COALESCE((SELECT expansion FROM character_inventory_capacity i WHERE i.character_id=c.character_id),0),\n       (SELECT COUNT(*) FROM character_item t WHERE t.character_id=c.character_id),\n       (SELECT COUNT(*) FROM character_mail m WHERE m.character_id=c.character_id AND m.status=0 AND m.expires_at>$now),\n       (SELECT COUNT(*) FROM character_quest q WHERE q.character_id=c.character_id),\n       (SELECT COUNT(*) FROM character_finished_quest f WHERE f.character_id=c.character_id)\nFROM character c JOIN account a USING(account_id)\nWHERE ($account<0 OR c.account_id=$account) AND ($target IS NULL OR c.character_id=$target)\nORDER BY c.account_id,c.slot,c.character_id LIMIT {2000}";
		sqliteCommand.Parameters.AddWithValue("$target", (object?)target ?? System.DBNull.Value);
        sqliteCommand.Parameters.AddWithValue("$account", accountId);
		sqliteCommand.Parameters.AddWithValue("$now", now);
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		List<GmCharacterSummary> list = new List<GmCharacterSummary>();
		while (sqliteDataReader.Read())
		{
			list.Add(checked(new GmCharacterSummary(sqliteDataReader.GetInt64(0), sqliteDataReader.GetInt64(1), sqliteDataReader.GetString(2), sqliteDataReader.GetInt32(3), sqliteDataReader.GetString(4), (byte)sqliteDataReader.GetInt32(5), (byte)sqliteDataReader.GetInt32(6), (byte)sqliteDataReader.GetInt32(7), sqliteDataReader.GetInt64(8), sqliteDataReader.GetInt32(9) != 0, sqliteDataReader.GetInt64(10), sqliteDataReader.GetInt32(11), sqliteDataReader.GetInt32(12), sqliteDataReader.GetInt32(13), sqliteDataReader.GetInt32(14), sqliteDataReader.GetInt32(15))));
		}
		return list;
	}

	public GmCharacterSummary? Character(long accountId, long characterId, long now)
	{
		return ReadCharacters(accountId, now, characterId).SingleOrDefault();
	}
}
