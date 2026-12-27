using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class SqlitePremiumStore(SqliteConnectionFactory factory)
{
	public PremiumState[] List(long account)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT premium_type,until_seconds FROM account_premium WHERE account_id=$account ORDER BY premium_type";
		sqliteCommand.Parameters.AddWithValue("$account", account);
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		List<PremiumState> list = new List<PremiumState>();
		while (sqliteDataReader.Read())
		{
			list.Add(new PremiumState(checked((byte)sqliteDataReader.GetInt32(0)), sqliteDataReader.GetInt64(1)));
		}
		return list.ToArray();
	}

	public void Extend(long account, IReadOnlyList<PremiumGrant> grants, long now)
	{
		Validate(grants, now);
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
		Apply(sqliteConnection, sqliteTransaction, account, grants, now);
		sqliteTransaction.Commit();
	}

	internal static void Validate(IReadOnlyList<PremiumGrant> grants, long now)
	{
		if (grants.Count > 255 || now < 0 || grants.Any((PremiumGrant g) => g.Type == 0 || g.Seconds <= 0) || grants.Select((PremiumGrant g) => g.Type).Distinct().Count() != grants.Count)
		{
			throw new ArgumentException("Invalid resolved premium grants");
		}
	}

	internal static void Apply(SqliteConnection connection, SqliteTransaction transaction, long account, IReadOnlyList<PremiumGrant> grants, long now)
	{
		using SqliteCommand sqliteCommand = connection.CreateCommand();
		sqliteCommand.Transaction = transaction;
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$type", 0);
		sqliteCommand.Parameters.AddWithValue("$until", 0L);
		foreach (PremiumGrant grant in grants)
		{
			sqliteCommand.Parameters["$type"].Value = grant.Type;
			sqliteCommand.CommandText = "SELECT until_seconds FROM account_premium WHERE account_id=$account AND premium_type=$type";
			long val = ((sqliteCommand.ExecuteScalar() is long num) ? num : 0);
			sqliteCommand.Parameters["$until"].Value = checked(Math.Max(now, val) + grant.Seconds);
			sqliteCommand.CommandText = "INSERT INTO account_premium(account_id,premium_type,until_seconds) VALUES($account,$type,$until) ON CONFLICT(account_id,premium_type) DO UPDATE SET until_seconds=$until";
			sqliteCommand.ExecuteNonQuery();
		}
	}
}
