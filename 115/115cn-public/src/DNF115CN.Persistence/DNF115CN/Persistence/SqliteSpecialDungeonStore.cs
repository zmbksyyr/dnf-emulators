using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class SqliteSpecialDungeonStore(SqliteConnectionFactory factory)
{
	internal static void MigrateAccountUsage(SqliteConnection db, SqliteTransaction tx)
	{
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.CommandText = "CREATE TABLE special_dungeon_account_usage(\r\n    account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,\r\n    content TEXT NOT NULL, period TEXT NOT NULL, counter TEXT NOT NULL, stage INTEGER NOT NULL CHECK(stage>=-1),\r\n    count INTEGER NOT NULL CHECK(count>=0), PRIMARY KEY(account_id,content,period,counter,stage));";
		sqliteCommand.ExecuteNonQuery();
	}

	public int AccountUsage(long account, string content, string period, string counter, int stage)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT count FROM special_dungeon_account_usage\r\nWHERE account_id=$account AND content=$content AND period=$period AND counter=$counter AND stage=$stage";
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$content", content);
		sqliteCommand.Parameters.AddWithValue("$period", period);
		sqliteCommand.Parameters.AddWithValue("$counter", counter);
		sqliteCommand.Parameters.AddWithValue("$stage", stage);
		return Convert.ToInt32(sqliteCommand.ExecuteScalar() ?? ((object)0));
	}

	public void SaveMichaelaRuntimeR1800(string runId, string stateJson)
	{
		using SqliteConnection db = factory.Open();
		using SqliteCommand cmd = db.CreateCommand();
		cmd.CommandText = "CREATE TABLE IF NOT EXISTS cn110_michaela_runtime_r1800(run_id TEXT PRIMARY KEY, state_json TEXT NOT NULL); INSERT INTO cn110_michaela_runtime_r1800(run_id, state_json) VALUES($id, $json) ON CONFLICT(run_id) DO UPDATE SET state_json=excluded.state_json";
		cmd.Parameters.AddWithValue("$id", runId);
		cmd.Parameters.AddWithValue("$json", stateJson);
		cmd.ExecuteNonQuery();
	}

	public string? LoadMichaelaRuntimeR1800(string runId)
	{
		using SqliteConnection db = factory.Open();
		using SqliteCommand cmd = db.CreateCommand();
		cmd.CommandText = "CREATE TABLE IF NOT EXISTS cn110_michaela_runtime_r1800(run_id TEXT PRIMARY KEY, state_json TEXT NOT NULL); SELECT state_json FROM cn110_michaela_runtime_r1800 WHERE run_id=$id";
		cmd.Parameters.AddWithValue("$id", runId);
		return cmd.ExecuteScalar() as string;
	}

	public void DeleteMichaelaRuntimeR1800(string runId)
	{
		using SqliteConnection db = factory.Open();
		using SqliteCommand cmd = db.CreateCommand();
		cmd.CommandText = "CREATE TABLE IF NOT EXISTS cn110_michaela_runtime_r1800(run_id TEXT PRIMARY KEY, state_json TEXT NOT NULL); DELETE FROM cn110_michaela_runtime_r1800 WHERE run_id=$id";
		cmd.Parameters.AddWithValue("$id", runId);
		cmd.ExecuteNonQuery();
	}

	internal static void ValidateUpdate(SpecialDungeonCheckpoint? state)
	{
		bool flag = (object)state != null;
		if (flag)
		{
			bool flag2 = !Guid.TryParseExact(state.RunId, "N", out var result) || result == Guid.Empty || string.IsNullOrWhiteSpace(state.Content) || state.Content.Length > 80 || state.RulesHash.Length != 64 || state.RulesHash.Any((char c) => !Uri.IsHexDigit(c)) || state.ExpectedRevision < 0 || state.ExpectedRevision == long.MaxValue;
			if (!flag2)
			{
				int num = state.Payload.Length;
				bool flag3 = ((num > 2097152 || num == 0) ? true : false);
				flag2 = flag3;
			}
			flag = flag2 || state.Closed || state.ReleasedOwners.Count != 0;
		}
		if (flag)
		{
			throw new ArgumentException("Invalid existing special-dungeon checkpoint");
		}
	}

	internal static bool ApplyUpdate(SqliteConnection db, SqliteTransaction tx, long account, long character, SpecialDungeonCheckpoint state)
	{
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.CommandText = "UPDATE special_dungeon_run SET revision=revision+1,payload=$payload\r\nWHERE run_id=$run AND content=$content AND rules_hash=$hash AND revision=$revision AND closed=0\r\n  AND EXISTS(SELECT 1 FROM special_dungeon_member m JOIN character c ON c.character_id=m.character_id AND c.account_id=m.account_id\r\n    WHERE m.run_id=$run AND m.character_id=$character AND m.account_id=$account AND m.active=1)";
		sqliteCommand.Parameters.AddWithValue("$payload", state.Payload);
		sqliteCommand.Parameters.AddWithValue("$run", state.RunId);
		sqliteCommand.Parameters.AddWithValue("$content", state.Content);
		sqliteCommand.Parameters.AddWithValue("$hash", state.RulesHash);
		sqliteCommand.Parameters.AddWithValue("$revision", state.ExpectedRevision);
		sqliteCommand.Parameters.AddWithValue("$character", character);
		sqliteCommand.Parameters.AddWithValue("$account", account);
		return sqliteCommand.ExecuteNonQuery() == 1;
	}

	internal static void Migrate(SqliteConnection db, SqliteTransaction tx)
	{
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.CommandText = "CREATE TABLE special_dungeon_run(\r\n    run_id TEXT PRIMARY KEY, content TEXT NOT NULL, rules_hash TEXT NOT NULL CHECK(length(rules_hash)=64),\r\n    revision INTEGER NOT NULL CHECK(revision>=0), payload BLOB NOT NULL CHECK(length(payload) BETWEEN 1 AND 2097152),\r\n    closed INTEGER NOT NULL CHECK(closed IN (0,1)));\r\nCREATE TABLE special_dungeon_member(\r\n    run_id TEXT NOT NULL REFERENCES special_dungeon_run(run_id) ON DELETE CASCADE,\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,\r\n    active INTEGER NOT NULL CHECK(active IN (0,1)), PRIMARY KEY(run_id,character_id), UNIQUE(run_id,account_id));\r\nCREATE UNIQUE INDEX special_dungeon_active_character ON special_dungeon_member(character_id) WHERE active=1;\r\nCREATE TABLE special_dungeon_usage(\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    content TEXT NOT NULL, period TEXT NOT NULL, counter TEXT NOT NULL, stage INTEGER NOT NULL CHECK(stage>=-1),\r\n    count INTEGER NOT NULL CHECK(count>=0), PRIMARY KEY(character_id,content,period,counter,stage));\r\nCREATE TABLE special_dungeon_receipt(\r\n    run_id TEXT NOT NULL REFERENCES special_dungeon_run(run_id) ON DELETE CASCADE,\r\n    operation_key TEXT NOT NULL, request_hash BLOB NOT NULL CHECK(length(request_hash)=32),\r\n    revision INTEGER NOT NULL CHECK(revision>=0), response BLOB NOT NULL CHECK(length(response) BETWEEN 1 AND 2097152),\r\n    PRIMARY KEY(run_id,operation_key));";
		sqliteCommand.ExecuteNonQuery();
	}

	public SavedSpecialDungeon? Find(long account, long character, string? runId = null)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: true);
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.Transaction = sqliteTransaction;
		sqliteCommand.CommandText = "SELECT r.run_id,r.content,r.rules_hash,r.revision,r.payload,r.closed FROM special_dungeon_run r\r\nJOIN special_dungeon_member m USING(run_id) JOIN character c ON c.character_id=m.character_id AND c.account_id=m.account_id\r\nWHERE m.character_id=$character AND m.account_id=$account AND (($run IS NULL AND m.active=1) OR r.run_id=$run)";
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$character", character);
		sqliteCommand.Parameters.AddWithValue("$run", ((object)runId) ?? ((object)DBNull.Value));
		SavedSpecialDungeon savedSpecialDungeon;
		using (SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader())
		{
			if (!sqliteDataReader.Read())
			{
				return null;
			}
			savedSpecialDungeon = new SavedSpecialDungeon(sqliteDataReader.GetString(0), sqliteDataReader.GetString(1), sqliteDataReader.GetString(2), sqliteDataReader.GetInt64(3), (byte[])sqliteDataReader[4], sqliteDataReader.GetBoolean(5), Array.Empty<SpecialDungeonOwner>());
		}
		sqliteCommand.CommandText = "SELECT account_id,character_id FROM special_dungeon_member WHERE run_id=$id ORDER BY character_id";
		sqliteCommand.Parameters.AddWithValue("$id", savedSpecialDungeon.RunId);
		List<SpecialDungeonOwner> list = new List<SpecialDungeonOwner>();
		using (SqliteDataReader sqliteDataReader2 = sqliteCommand.ExecuteReader())
		{
			while (sqliteDataReader2.Read())
			{
				list.Add(new SpecialDungeonOwner(sqliteDataReader2.GetInt64(0), sqliteDataReader2.GetInt64(1)));
			}
		}
		sqliteTransaction.Commit();
		return savedSpecialDungeon with
		{
			Owners = list.ToArray()
		};
	}

	public SpecialDungeonCommitResult? FindReceipt(long account, long character, string runId, string key, byte[] identity)
	{
		bool flag = string.IsNullOrWhiteSpace(key) || key.Length > 128;
		if (!flag)
		{
			int num = identity.Length;
			bool flag2 = ((num > 65536 || num == 0) ? true : false);
			flag = flag2;
		}
		if (flag)
		{
			throw new ArgumentException("Invalid special dungeon request");
		}
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT r.request_hash,r.revision,r.response FROM special_dungeon_receipt r JOIN special_dungeon_member m USING(run_id)\r\nJOIN character c ON c.character_id=m.character_id AND c.account_id=m.account_id\r\nWHERE r.run_id=$run AND r.operation_key=$key AND m.character_id=$character AND m.account_id=$account";
		sqliteCommand.Parameters.AddWithValue("$run", runId);
		sqliteCommand.Parameters.AddWithValue("$key", key);
		sqliteCommand.Parameters.AddWithValue("$character", character);
		sqliteCommand.Parameters.AddWithValue("$account", account);
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		if (!sqliteDataReader.Read())
		{
			return null;
		}
		if (!((ReadOnlySpan<byte>)SHA256.HashData(identity).AsSpan()).SequenceEqual((ReadOnlySpan<byte>)(byte[])sqliteDataReader[0]))
		{
			throw new InvalidDataException("Special dungeon key belongs to a different request");
		}
		return new SpecialDungeonCommitResult(Replayed: true, sqliteDataReader.GetInt64(1), (byte[])sqliteDataReader[2]);
	}

	public int Usage(long account, long character, string content, string period, string counter, int stage)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT u.count FROM special_dungeon_usage u JOIN character c USING(character_id)\r\nWHERE c.account_id=$account AND u.character_id=$character AND content=$content AND period=$period AND counter=$counter AND stage=$stage";
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$character", character);
		sqliteCommand.Parameters.AddWithValue("$content", content);
		sqliteCommand.Parameters.AddWithValue("$period", period);
		sqliteCommand.Parameters.AddWithValue("$counter", counter);
		sqliteCommand.Parameters.AddWithValue("$stage", stage);
		return Convert.ToInt32(sqliteCommand.ExecuteScalar() ?? ((object)0));
	}

	public IReadOnlyList<byte[]> OwnedPayloads(long account, long character, string content)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT r.payload FROM special_dungeon_run r\r\nJOIN special_dungeon_member m USING(run_id)\r\nJOIN character c ON c.character_id=m.character_id AND c.account_id=m.account_id\r\nWHERE m.account_id=$account AND m.character_id=$character AND r.content=$content";
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$character", character);
		sqliteCommand.Parameters.AddWithValue("$content", content);
		List<byte[]> list = new List<byte[]>();
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		while (sqliteDataReader.Read())
		{
			list.Add((byte[])sqliteDataReader[0]);
		}
		return list;
	}
}
