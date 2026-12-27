using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class SqliteDevilContractStore(SqliteConnectionFactory factory)
{
	internal static void Migrate(SqliteConnection connection, SqliteTransaction transaction)
	{
		using SqliteCommand sqliteCommand = connection.CreateCommand();
		sqliteCommand.Transaction = transaction;
		sqliteCommand.CommandText = "CREATE TABLE account_devil_contract(\n    account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,\n    slot INTEGER NOT NULL CHECK(slot BETWEEN 0 AND 7),\n    until_seconds INTEGER NOT NULL CHECK(until_seconds BETWEEN 0 AND 2147483647),\n    PRIMARY KEY(account_id,slot));\nCREATE TABLE character_devil_usage(\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\n    slot INTEGER NOT NULL CHECK(slot BETWEEN 0 AND 7),\n    day INTEGER NOT NULL, used INTEGER NOT NULL CHECK(used BETWEEN 0 AND 255),\n    PRIMARY KEY(character_id,slot));";
		sqliteCommand.ExecuteNonQuery();
	}

	public DevilContractState[] List(long account, long character, int day)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT p.slot,p.until_seconds,CASE WHEN u.day>=$day THEN u.used ELSE 0 END\nFROM account_devil_contract p JOIN character c ON c.account_id=p.account_id AND c.character_id=$character\nLEFT JOIN character_devil_usage u ON u.character_id=c.character_id AND u.slot=p.slot\nWHERE p.account_id=$account ORDER BY p.slot";
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$character", character);
		sqliteCommand.Parameters.AddWithValue("$day", day);
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		List<DevilContractState> list = new List<DevilContractState>();
		while (sqliteDataReader.Read())
		{
			list.Add(new DevilContractState(checked((byte)sqliteDataReader.GetInt32(0)), sqliteDataReader.GetInt64(1), sqliteDataReader.GetInt32(2)));
		}
		return list.ToArray();
	}

	public bool DeliverHelpers(long account, long character, DevilContractUse use, IReadOnlyList<MailAttachment> attachments, long expires)
	{
		if (use.Slot != 2 || use.Limit != 1)
		{
			throw new ArgumentException("Invalid daily helper delivery");
		}
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
		if (!Consume(sqliteConnection, sqliteTransaction, account, character, use))
		{
			return false;
		}
		Guid mailReq = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"devil-helper:{account}:{character}:{use.Slot}:{use.Day}")).AsSpan(0, 16));
		if (!SqliteInventoryStore.QueueMail(sqliteConnection, sqliteTransaction, account, character, mailReq, "任务助手", attachments, use.NowSeconds, expires))
		{
			return false;
		}
		sqliteTransaction.Commit();
		return true;
	}

	internal static void Validate(IReadOnlyList<DevilContractGrant> grants, long now)
	{
		if (now < 0 || grants.Count > 8 || grants.Any((DevilContractGrant g) => g.Slot > 7 || g.Seconds <= 0) || grants.Select((DevilContractGrant g) => g.Slot).Distinct().Count() != grants.Count)
		{
			throw new ArgumentException("Invalid devil contract grants");
		}
	}

	internal static void Apply(SqliteConnection connection, SqliteTransaction transaction, long account, IReadOnlyList<DevilContractGrant> grants, long now)
	{
		foreach (DevilContractGrant grant in grants)
		{
			using SqliteCommand sqliteCommand = connection.CreateCommand();
			sqliteCommand.Transaction = transaction;
			sqliteCommand.Parameters.AddWithValue("$account", account);
			sqliteCommand.Parameters.AddWithValue("$slot", grant.Slot);
			sqliteCommand.CommandText = "SELECT until_seconds FROM account_devil_contract WHERE account_id=$account AND slot=$slot";
			long num = checked(Math.Max(now, (sqliteCommand.ExecuteScalar() is long num2) ? num2 : 0) + grant.Seconds);
			if (num > int.MaxValue)
			{
				throw new InvalidDataException("Devil contract expiry exceeds the client time range");
			}
			sqliteCommand.Parameters.AddWithValue("$until", num);
			sqliteCommand.CommandText = "INSERT INTO account_devil_contract(account_id,slot,until_seconds) VALUES($account,$slot,$until) ON CONFLICT(account_id,slot) DO UPDATE SET until_seconds=$until";
			sqliteCommand.ExecuteNonQuery();
		}
	}

	internal static void Validate(DevilContractUse use)
	{
		bool flag = use.Slot > 7 || use.Day < 0;
		if (!flag)
		{
			int limit = use.Limit;
			bool flag2 = ((limit < 1 || limit > 255) ? true : false);
			flag = flag2;
		}
		if (flag || use.NowSeconds < 0)
		{
			throw new ArgumentException("Invalid devil contract usage");
		}
	}

	internal static bool Consume(SqliteConnection connection, SqliteTransaction transaction, long account, long character, DevilContractUse use)
	{
		Validate(use);
		using SqliteCommand sqliteCommand = connection.CreateCommand();
		sqliteCommand.Transaction = transaction;
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$character", character);
		sqliteCommand.Parameters.AddWithValue("$slot", use.Slot);
		sqliteCommand.Parameters.AddWithValue("$now", use.NowSeconds);
		sqliteCommand.CommandText = "SELECT COUNT(*) FROM account_devil_contract p JOIN character c ON c.account_id=p.account_id\nWHERE p.account_id=$account AND c.character_id=$character AND p.slot=$slot AND p.until_seconds>$now";
		if (Convert.ToInt32(sqliteCommand.ExecuteScalar()) != 1)
		{
			return false;
		}
		sqliteCommand.Parameters.AddWithValue("$day", use.Day);
		sqliteCommand.Parameters.AddWithValue("$limit", use.Limit);
		sqliteCommand.CommandText = "INSERT INTO character_devil_usage(character_id,slot,day,used) VALUES($character,$slot,$day,1)\nON CONFLICT(character_id,slot) DO UPDATE SET day=$day,used=CASE WHEN day<$day THEN 1 ELSE used+1 END\nWHERE day<$day OR (day=$day AND used<$limit)";
		return sqliteCommand.ExecuteNonQuery() == 1;
	}
}
