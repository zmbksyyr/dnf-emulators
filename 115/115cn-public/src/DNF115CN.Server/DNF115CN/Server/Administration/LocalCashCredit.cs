using System;
using System.IO;
using DNF115CN.Persistence;
using DNF115CN.Persistence.Model;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Server.Administration;

public static class LocalCashCredit
{
	public static CashShopResult Apply(string databasePath, string accountName, int amount, string key)
	{
		if (!File.Exists(databasePath))
		{
			throw new FileNotFoundException("Player database must already exist", databasePath);
		}
		if (amount <= 0 || string.IsNullOrWhiteSpace(key) || key.Length > 128)
		{
			throw new ArgumentException("Invalid cash credit amount or receipt key");
		}
		SqliteConnectionFactory sqliteConnectionFactory = new SqliteConnectionFactory(databasePath);
		AccountRecord accountRecord = new SqliteAccountStore(sqliteConnectionFactory).FindAccount(accountName) ?? throw new InvalidOperationException("Local account not found; no account was created");
		if (accountRecord.Disabled)
		{
			throw new InvalidOperationException("Account is disabled");
		}
		string text = Path.Combine(Path.GetDirectoryName(sqliteConnectionFactory.DatabasePath), "backups");
		Directory.CreateDirectory(text);
		string dataSource = Path.Combine(text, $"before-cash-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.db");
		using (SqliteConnection sqliteConnection = sqliteConnectionFactory.Open())
		{
			using SqliteConnection sqliteConnection2 = new SqliteConnection(new SqliteConnectionStringBuilder
			{
				DataSource = dataSource,
				Pooling = false
			}.ToString());
			sqliteConnection2.Open();
			sqliteConnection.BackupDatabase(sqliteConnection2);
		}
		new SqliteBootstrapStore(sqliteConnectionFactory).Migrate();
		return new SqliteCashShopStore(sqliteConnectionFactory).CreditOnce(accountRecord.AccountId, key, amount);
	}
}
