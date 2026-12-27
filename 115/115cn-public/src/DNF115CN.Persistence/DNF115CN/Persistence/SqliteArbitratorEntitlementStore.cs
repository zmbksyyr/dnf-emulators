using System;
using System.Linq;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class SqliteArbitratorEntitlementStore(SqliteConnectionFactory factory)
{
	internal static void Migrate(SqliteConnection db, SqliteTransaction tx)
	{
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.CommandText = "CREATE TABLE account_arbitrator_entitlement (\n    account_id INTEGER PRIMARY KEY REFERENCES account(account_id) ON DELETE CASCADE,\n    contract_until INTEGER NOT NULL CHECK(contract_until BETWEEN 0 AND 253402300799),\n    pc_room_until INTEGER NOT NULL CHECK(pc_room_until BETWEEN 0 AND 253402300799),\n    arad_pass_until INTEGER NOT NULL CHECK(arad_pass_until BETWEEN 0 AND 253402300799),\n    stone_reduction INTEGER NOT NULL CHECK(stone_reduction >= 0),\n    revision INTEGER NOT NULL CHECK(revision > 0));\nCREATE TABLE account_arbitrator_entitlement_audit (\n    account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,\n    revision INTEGER NOT NULL, before_json TEXT NOT NULL, after_json TEXT NOT NULL,\n    created_at TEXT NOT NULL, PRIMARY KEY(account_id,revision));";
		sqliteCommand.ExecuteNonQuery();
	}

	public ArbitratorEntitlements Read(long account)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction tx = sqliteConnection.BeginTransaction();
		return Read(sqliteConnection, tx, account);
	}

	private static ArbitratorEntitlements Read(SqliteConnection db, SqliteTransaction tx, long account)
	{
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.CommandText = "SELECT 1 FROM account WHERE account_id=$account";
		if (sqliteCommand.ExecuteScalar() == null)
		{
			throw new ArgumentException("账号不存在。");
		}
		sqliteCommand.CommandText = "SELECT contract_until,pc_room_until,arad_pass_until,stone_reduction,revision FROM account_arbitrator_entitlement WHERE account_id=$account";
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		return sqliteDataReader.Read() ? new ArbitratorEntitlements(sqliteDataReader.GetInt64(0), sqliteDataReader.GetInt64(1), sqliteDataReader.GetInt64(2), sqliteDataReader.GetInt32(3), sqliteDataReader.GetInt64(4)) : new ArbitratorEntitlements(0L, 0L, 0L, 0, 0L);
	}

	public ArbitratorEntitlements Save(long account, ArbitratorEntitlements request, int maximumReduction)
	{
		bool flag = new long[3] { request.ContractUntil, request.PcRoomUntil, request.AradPassUntil }.Any((long v) => (v < 0 || v > 253402300799L) ? true : false) || request.ContractStoneReduction < 0 || request.ContractStoneReduction > maximumReduction;
		if (!flag)
		{
			long revision = request.Revision;
			bool flag2 = ((revision < 0 || revision == long.MaxValue) ? true : false);
			flag = flag2;
		}
		if (flag)
		{
			throw new ArgumentException("资格有效期、雾核减免或修订号无效。");
		}
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction();
		ArbitratorEntitlements arbitratorEntitlements = Read(sqliteConnection, sqliteTransaction, account);
		if (arbitratorEntitlements.Revision != request.Revision)
		{
			throw new InvalidOperationException("资格已变化，请重新读取后保存。");
		}
		ArbitratorEntitlements arbitratorEntitlements2 = request with
		{
			Revision = checked(arbitratorEntitlements.Revision + 1)
		};
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.Transaction = sqliteTransaction;
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$contract", arbitratorEntitlements2.ContractUntil);
		sqliteCommand.Parameters.AddWithValue("$pc", arbitratorEntitlements2.PcRoomUntil);
		sqliteCommand.Parameters.AddWithValue("$pass", arbitratorEntitlements2.AradPassUntil);
		sqliteCommand.Parameters.AddWithValue("$discount", arbitratorEntitlements2.ContractStoneReduction);
		sqliteCommand.Parameters.AddWithValue("$revision", arbitratorEntitlements2.Revision);
		sqliteCommand.Parameters.AddWithValue("$before", JsonSerializer.Serialize(arbitratorEntitlements));
		sqliteCommand.Parameters.AddWithValue("$after", JsonSerializer.Serialize(arbitratorEntitlements2));
		sqliteCommand.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
		sqliteCommand.CommandText = "INSERT INTO account_arbitrator_entitlement(account_id,contract_until,pc_room_until,arad_pass_until,stone_reduction,revision) VALUES($account,$contract,$pc,$pass,$discount,$revision)\nON CONFLICT(account_id) DO UPDATE SET contract_until=$contract,pc_room_until=$pc,arad_pass_until=$pass,stone_reduction=$discount,revision=$revision;\nINSERT INTO account_arbitrator_entitlement_audit(account_id,revision,before_json,after_json,created_at) VALUES($account,$revision,$before,$after,$now);";
		sqliteCommand.ExecuteNonQuery();
		sqliteTransaction.Commit();
		return arbitratorEntitlements2;
	}
}
