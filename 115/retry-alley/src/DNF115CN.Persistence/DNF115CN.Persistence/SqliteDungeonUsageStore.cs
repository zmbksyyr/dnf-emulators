using System;
using System.IO;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class SqliteDungeonUsageStore(SqliteConnectionFactory factory)
{
	internal static void Migrate(SqliteConnection db, SqliteTransaction tx)
	{
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.CommandText = "CREATE TABLE character_dungeon_usage (\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\n    scope TEXT NOT NULL, dungeon_id INTEGER NOT NULL CHECK(dungeon_id>0), rule_id TEXT,\n    revive_limit INTEGER CHECK(revive_limit BETWEEN 0 AND 9999),\n    potion_limit INTEGER CHECK(potion_limit BETWEEN 0 AND 9999),\n    revives INTEGER NOT NULL DEFAULT 0 CHECK(revives BETWEEN 0 AND 2147483647),\n    potions INTEGER NOT NULL DEFAULT 0 CHECK(potions BETWEEN 0 AND 2147483647),\n    PRIMARY KEY(character_id,scope,dungeon_id));";
		sqliteCommand.ExecuteNonQuery();
	}

	public DungeonUsageSnapshot Capture(long account, long character, string scope, uint dungeon, Func<DungeonUsagePolicy> policy)
	{
		Validate(new DungeonUsageDebit(scope, dungeon, Revive: false));
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.Transaction = sqliteTransaction;
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$character", character);
		sqliteCommand.Parameters.AddWithValue("$scope", scope);
		sqliteCommand.Parameters.AddWithValue("$dungeon", dungeon);
		sqliteCommand.CommandText = "SELECT u.rule_id,u.revive_limit,u.potion_limit,u.revives,u.potions FROM character_dungeon_usage u\nJOIN character c USING(character_id)\nWHERE c.account_id=$account AND c.character_id=$character AND u.scope=$scope AND u.dungeon_id=$dungeon";
		using (SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader())
		{
			if (sqliteDataReader.Read())
			{
				return new DungeonUsageSnapshot(scope, dungeon, new DungeonUsagePolicy(sqliteDataReader.IsDBNull(0) ? ((Guid?)null) : new Guid?(Guid.Parse(sqliteDataReader.GetString(0))), sqliteDataReader.IsDBNull(1) ? ((int?)null) : new int?(sqliteDataReader.GetInt32(1)), sqliteDataReader.IsDBNull(2) ? ((int?)null) : new int?(sqliteDataReader.GetInt32(2))), sqliteDataReader.GetInt32(3), sqliteDataReader.GetInt32(4));
			}
		}
		DungeonUsagePolicy dungeonUsagePolicy = policy();
		int? reviveLimit = dungeonUsagePolicy.ReviveLimit;
		bool flag;
		if (reviveLimit.HasValue)
		{
			int valueOrDefault = reviveLimit.GetValueOrDefault();
			if (valueOrDefault < 0 || valueOrDefault > 9999)
			{
				flag = true;
				goto IL_017f;
			}
		}
		flag = false;
		goto IL_017f;
		IL_01bb:
		bool flag2;
		if (flag2)
		{
			throw new ArgumentException("Invalid frozen dungeon allowance");
		}
		sqliteCommand.Parameters.AddWithValue("$rule", ((object)dungeonUsagePolicy.RuleId?.ToString("N")) ?? ((object)DBNull.Value));
		sqliteCommand.Parameters.AddWithValue("$revive", ((object)dungeonUsagePolicy.ReviveLimit) ?? DBNull.Value);
		sqliteCommand.Parameters.AddWithValue("$potion", ((object)dungeonUsagePolicy.PotionLimit) ?? DBNull.Value);
		sqliteCommand.CommandText = "INSERT INTO character_dungeon_usage(character_id,scope,dungeon_id,rule_id,revive_limit,potion_limit)\nSELECT character_id,$scope,$dungeon,$rule,$revive,$potion FROM character\nWHERE character_id=$character AND account_id=$account";
		if (sqliteCommand.ExecuteNonQuery() != 1)
		{
			throw new InvalidDataException("Dungeon allowance character is not owned");
		}
		sqliteTransaction.Commit();
		return new DungeonUsageSnapshot(scope, dungeon, dungeonUsagePolicy, 0, 0);
		IL_017f:
		flag2 = flag;
		bool flag3;
		if (!flag2)
		{
			int? potionLimit = dungeonUsagePolicy.PotionLimit;
			if (potionLimit.HasValue)
			{
				int valueOrDefault2 = potionLimit.GetValueOrDefault();
				if (valueOrDefault2 < 0 || valueOrDefault2 > 9999)
				{
					flag3 = true;
					goto IL_01b7;
				}
			}
			flag3 = false;
			goto IL_01b7;
		}
		goto IL_01bb;
		IL_01b7:
		flag2 = flag3;
		goto IL_01bb;
	}

	internal static void Validate(DungeonUsageDebit debit)
	{
		bool flag = string.IsNullOrWhiteSpace(debit.Scope) || debit.Scope.Length > 128;
		if (!flag)
		{
			uint dungeon = debit.Dungeon;
			bool flag2 = ((dungeon == 0 || dungeon == uint.MaxValue) ? true : false);
			flag = flag2;
		}
		if (flag)
		{
			throw new ArgumentException("Invalid dungeon allowance identity");
		}
	}

	internal static bool Apply(SqliteConnection db, SqliteTransaction tx, long account, long character, DungeonUsageDebit debit)
	{
		Validate(debit);
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$character", character);
		sqliteCommand.Parameters.AddWithValue("$scope", debit.Scope);
		sqliteCommand.Parameters.AddWithValue("$dungeon", debit.Dungeon);
		string value = (debit.Revive ? "revives" : "potions");
		string value2 = (debit.Revive ? "revive_limit" : "potion_limit");
		sqliteCommand.CommandText = $"UPDATE character_dungeon_usage SET {value}=min({value}+1,2147483647)\nWHERE character_id=$character AND scope=$scope AND dungeon_id=$dungeon\nAND ({value2} IS NULL OR {value}<{value2})\nAND EXISTS(SELECT 1 FROM character WHERE character_id=$character AND account_id=$account)";
		return sqliteCommand.ExecuteNonQuery() == 1;
	}
}
