using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class SqliteOdysseyStore(SqliteConnectionFactory factory)
{
	public OdysseyAccountStatus ReadAccount(long account, DateTimeOffset? now = null, int? limit = null)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.Transaction = sqliteTransaction;
		sqliteCommand.Parameters.AddWithValue("$a", account);
		sqliteCommand.Parameters.AddWithValue("$month", (now ?? DateTimeOffset.Now).ToString("yyyy-MM", CultureInfo.InvariantCulture));
		sqliteCommand.CommandText = "SELECT COUNT(*) FROM account_odyssey_creation WHERE account_id=$a AND month=$month";
		uint monthlyCreated = checked((uint)Convert.ToInt64(sqliteCommand.ExecuteScalar()));
		sqliteCommand.CommandText = "SELECT character_id, account_id, slot, name, name_bytes, job, growth, level, experience, tutorial_completed, awakening, town_id, area_id, town_x, town_y, town_state, equipment_slot_flags, odyssey_created, odyssey_graduated, creation_options, fixed_slot FROM character WHERE account_id=$a AND odyssey_created=1 AND odyssey_graduated=0 ORDER BY slot,character_id LIMIT $limit";
        sqliteCommand.Parameters.AddWithValue("$limit", limit is null ? -1 : Math.Max(0, limit.Value));
		List<CharacterRecord> list = new List<CharacterRecord>();
		using (SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader())
		{
			while (sqliteDataReader.Read())
			{
				list.Add(SqliteCharacterStore.Read(sqliteDataReader));
			}
		}
		sqliteTransaction.Commit();
		return new OdysseyAccountStatus(monthlyCreated, list.ToArray());
	}

	internal static void Migrate(SqliteConnection db, SqliteTransaction tx)
	{
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.CommandText = "ALTER TABLE character ADD COLUMN odyssey_created INTEGER NOT NULL DEFAULT 0 CHECK(odyssey_created IN (0,1));\r\nALTER TABLE character ADD COLUMN odyssey_graduated INTEGER NOT NULL DEFAULT 0 CHECK(odyssey_graduated IN (0,1));\r\nALTER TABLE character ADD COLUMN creation_options BLOB NOT NULL DEFAULT X'';\r\nCREATE TABLE account_odyssey_creation(\r\n    creation_id INTEGER PRIMARY KEY AUTOINCREMENT,\r\n    account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,\r\n    month TEXT NOT NULL,\r\n    character_id INTEGER REFERENCES character(character_id) ON DELETE SET NULL);\r\nCREATE TABLE character_odyssey_completed(\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    dungeon_id INTEGER NOT NULL CHECK(dungeon_id>0),\r\n    run_id TEXT NOT NULL,\r\n    source TEXT NOT NULL,\r\n    PRIMARY KEY(character_id,dungeon_id));\r\nCREATE TABLE character_odyssey_reward(\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    reward_key TEXT NOT NULL,\r\n    item_id INTEGER NOT NULL CHECK(item_id>0),\r\n    quantity INTEGER NOT NULL CHECK(quantity>0),\r\n    mail INTEGER NOT NULL CHECK(mail IN (0,1)),\r\n    equipment_grade INTEGER CHECK(equipment_grade BETWEEN 0 AND 4),\r\n    paid INTEGER NOT NULL DEFAULT 0 CHECK(paid IN (0,1)),\r\n    PRIMARY KEY(character_id,reward_key));";
		sqliteCommand.ExecuteNonQuery();
	}

	public OdysseyProgress? Read(long account, long character)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction();
		OdysseyProgress? result = Read(sqliteConnection, sqliteTransaction, account, character);
		sqliteTransaction.Commit();
		return result;
	}

	internal static OdysseyProgress? Read(SqliteConnection db, SqliteTransaction tx, long account, long character)
	{
		checked
		{
			using SqliteCommand sqliteCommand = db.CreateCommand();
			sqliteCommand.Transaction = tx;
			sqliteCommand.Parameters.AddWithValue("$a", account);
			sqliteCommand.Parameters.AddWithValue("$c", character);
			sqliteCommand.CommandText = "SELECT character_id, account_id, slot, name, name_bytes, job, growth, level, experience, tutorial_completed, awakening, town_id, area_id, town_x, town_y, town_state, equipment_slot_flags, odyssey_created, odyssey_graduated, creation_options, fixed_slot FROM character WHERE account_id=$a AND character_id=$c";
			CharacterRecord character2;
			using (SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader())
			{
				if (!sqliteDataReader.Read())
				{
					return null;
				}
				character2 = SqliteCharacterStore.Read(sqliteDataReader);
			}
			sqliteCommand.CommandText = "SELECT dungeon_id FROM character_odyssey_completed WHERE character_id=$c ORDER BY dungeon_id";
			List<uint> list = new List<uint>();
			using (SqliteDataReader sqliteDataReader2 = sqliteCommand.ExecuteReader())
			{
				while (sqliteDataReader2.Read())
				{
					list.Add((uint)sqliteDataReader2.GetInt64(0));
				}
			}
			sqliteCommand.CommandText = "SELECT reward_key,item_id,quantity,mail,equipment_grade FROM character_odyssey_reward WHERE character_id=$c AND paid=0 ORDER BY reward_key";
			List<OdysseyRewardDebt> list2 = new List<OdysseyRewardDebt>();
			using (SqliteDataReader sqliteDataReader3 = sqliteCommand.ExecuteReader())
			{
				while (sqliteDataReader3.Read())
				{
					list2.Add(new OdysseyRewardDebt(sqliteDataReader3.GetString(0), (uint)sqliteDataReader3.GetInt64(1), (uint)sqliteDataReader3.GetInt64(2), sqliteDataReader3.GetBoolean(3), sqliteDataReader3.IsDBNull(4) ? ((byte?)null) : new byte?(sqliteDataReader3.GetByte(4))));
				}
			}
			sqliteCommand.CommandText = "SELECT EXISTS(SELECT 1 FROM character_odyssey_reward WHERE character_id=$c AND reward_key LIKE 'create:%')";
			bool legacyCreationReward = Convert.ToInt32(sqliteCommand.ExecuteScalar()) != 0;
			return new OdysseyProgress(character2, list.ToArray(), list2.ToArray(), legacyCreationReward);
		}
	}

	public DungeonSettlementResult? Complete(long account, long character, string run, uint dungeon, string source, Func<OdysseyProgress, OdysseyGrowth> plan, IReadOnlyList<DungeonQuestProgress> quests)
	{
		if (!Guid.TryParseExact(run, "N", out var _) || dungeon == 0 || source.Length != 64)
		{
			throw new ArgumentException("Invalid Odyssey clear provenance");
		}
		checked
		{
			using SqliteConnection sqliteConnection = factory.Open();
			using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
			OdysseyProgress odysseyProgress = Read(sqliteConnection, sqliteTransaction, account, character);
			if ((object)odysseyProgress == null || !odysseyProgress.Character.IsOdyssey)
			{
				return null;
			}
			using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
			sqliteCommand.Transaction = sqliteTransaction;
			sqliteCommand.Parameters.AddWithValue("$c", character);
			sqliteCommand.Parameters.AddWithValue("$r", run);
			sqliteCommand.Parameters.AddWithValue("$d", dungeon);
			sqliteCommand.CommandText = "SELECT dungeon_id,experience FROM character_dungeon_run WHERE character_id=$c AND run_id=$r";
			using (SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader())
			{
				if (sqliteDataReader.Read())
				{
					if (sqliteDataReader.GetInt64(0) != dungeon)
					{
						throw new InvalidOperationException("Odyssey run receipt mismatch");
					}
					return new DungeonSettlementResult(odysseyProgress.Character, (uint)sqliteDataReader.GetInt64(1), Applied: false);
				}
			}
			OdysseyGrowth odysseyGrowth = plan(odysseyProgress);
			if (odysseyGrowth.Experience < odysseyProgress.Character.Experience || odysseyGrowth.Level < odysseyProgress.Character.Level)
			{
				throw new InvalidDataException("Odyssey progression cannot decrease");
			}
			uint num = (uint)(odysseyGrowth.Experience - odysseyProgress.Character.Experience);
			sqliteCommand.Parameters.AddWithValue("$exp", num);
			sqliteCommand.Parameters.AddWithValue("$source", source);
			sqliteCommand.CommandText = "INSERT INTO character_dungeon_run(character_id,run_id,dungeon_id,experience) VALUES($c,$r,$d,$exp);\r\nINSERT OR IGNORE INTO character_odyssey_completed(character_id,dungeon_id,run_id,source) VALUES($c,$d,$r,$source);";
			sqliteCommand.ExecuteNonQuery();
			foreach (DungeonQuestProgress quest in quests)
			{
				using SqliteCommand sqliteCommand2 = sqliteConnection.CreateCommand();
				sqliteCommand2.Transaction = sqliteTransaction;
				sqliteCommand2.CommandText = "UPDATE character_quest SET remaining=$n WHERE character_id=$c AND quest_id=$q AND remaining=$old";
				sqliteCommand2.Parameters.AddWithValue("$c", character);
				sqliteCommand2.Parameters.AddWithValue("$q", quest.Quest);
				sqliteCommand2.Parameters.AddWithValue("$n", quest.Remaining);
				sqliteCommand2.Parameters.AddWithValue("$old", quest.Expected);
				if (sqliteCommand2.ExecuteNonQuery() != 1)
				{
					return null;
				}
			}
			Apply(sqliteConnection, sqliteTransaction, odysseyProgress.Character, odysseyGrowth, graduate: false);
			sqliteTransaction.Commit();
			return new DungeonSettlementResult(odysseyProgress.Character with
			{
				Experience = odysseyGrowth.Experience,
				Level = odysseyGrowth.Level,
				Awakening = odysseyGrowth.Awakening,
				EquipmentSlots = odysseyGrowth.EquipmentSlots
			}, num, Applied: true);
		}
	}

	public CharacterRecord? Reconcile(long account, long character, Func<OdysseyProgress, OdysseyGrowth> plan, bool graduate)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
		OdysseyProgress odysseyProgress = Read(sqliteConnection, sqliteTransaction, account, character);
		if ((object)odysseyProgress == null)
		{
			return null;
		}
		if (!odysseyProgress.Character.CreatedAsOdyssey)
		{
			return odysseyProgress.Character;
		}
		OdysseyGrowth odysseyGrowth = plan(odysseyProgress);
		if (odysseyGrowth.Experience != odysseyProgress.Character.Experience || odysseyGrowth.Level != odysseyProgress.Character.Level)
		{
			throw new InvalidDataException("Login reconciliation cannot invent Odyssey EXP");
		}
		Apply(sqliteConnection, sqliteTransaction, odysseyProgress.Character, odysseyGrowth, graduate);
		sqliteTransaction.Commit();
		return odysseyProgress.Character with
		{
			Awakening = odysseyGrowth.Awakening,
			EquipmentSlots = odysseyGrowth.EquipmentSlots,
			OdysseyGraduated = (odysseyProgress.Character.OdysseyGraduated | graduate)
		};
	}

	private static void Apply(SqliteConnection db, SqliteTransaction tx, CharacterRecord current, OdysseyGrowth growth, bool graduate)
	{
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.Parameters.AddWithValue("$c", current.Id);
		sqliteCommand.Parameters.AddWithValue("$exp", growth.Experience);
		sqliteCommand.Parameters.AddWithValue("$level", growth.Level);
		sqliteCommand.Parameters.AddWithValue("$awake", growth.Awakening);
		sqliteCommand.Parameters.AddWithValue("$slots", growth.EquipmentSlots);
		sqliteCommand.Parameters.AddWithValue("$graduate", current.OdysseyGraduated | graduate);
		sqliteCommand.CommandText = "UPDATE character SET experience=$exp,level=$level,awakening=$awake,equipment_slot_flags=$slots,odyssey_graduated=$graduate WHERE character_id=$c";
		sqliteCommand.ExecuteNonQuery();
		if (growth.Level >= 1)
		{
			using SqliteCommand digestCommand = db.CreateCommand();
			digestCommand.Transaction = tx;
			digestCommand.Parameters.AddWithValue("$c", current.Id);
			digestCommand.Parameters.AddWithValue("$level", growth.Level);
			digestCommand.Parameters.AddWithValue("$digestNow", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
			digestCommand.CommandText = "INSERT INTO character_story_digest(character_id,last_level,updated_at) VALUES($c,$level,$digestNow) ON CONFLICT(character_id) DO UPDATE SET updated_at=CASE WHEN excluded.last_level>last_level THEN excluded.updated_at ELSE updated_at END, last_level=MAX(last_level,excluded.last_level)";
			digestCommand.ExecuteNonQuery();
		}
		HashSet<ushort> gmUncompleted = ReadGmUncompleted(db, tx, current.Id);
		foreach (ushort item in growth.ClearQuests.Distinct())
		{
			if (gmUncompleted.Contains(item))
			{
				continue;
			}
			sqliteCommand.Parameters.AddWithValue("$q", item);
			sqliteCommand.CommandText = "DELETE FROM character_quest WHERE character_id=$c AND quest_id=$q; INSERT OR IGNORE INTO character_finished_quest(character_id,quest_id,response) VALUES($c,$q,X'')";
			sqliteCommand.ExecuteNonQuery();
			sqliteCommand.Parameters.RemoveAt("$q");
		}
		OdysseyRewardDebt[] rewards = growth.Rewards;
		foreach (OdysseyRewardDebt odysseyRewardDebt in rewards)
		{
			if (string.IsNullOrWhiteSpace(odysseyRewardDebt.Key) || odysseyRewardDebt.Key.Length > 160 || odysseyRewardDebt.Item == 0 || odysseyRewardDebt.Count == 0)
			{
				throw new InvalidDataException("Invalid Odyssey reward debt");
			}
			sqliteCommand.Parameters.AddWithValue("$key", odysseyRewardDebt.Key);
			sqliteCommand.Parameters.AddWithValue("$item", odysseyRewardDebt.Item);
			sqliteCommand.Parameters.AddWithValue("$count", odysseyRewardDebt.Count);
			sqliteCommand.Parameters.AddWithValue("$mail", odysseyRewardDebt.Mail);
			sqliteCommand.Parameters.AddWithValue("$grade", ((object)odysseyRewardDebt.EquipmentGrade) ?? DBNull.Value);
			sqliteCommand.CommandText = "SELECT COUNT(*) FROM character_odyssey_reward WHERE character_id=$c AND reward_key=$key AND (item_id!=$item OR quantity!=$count OR mail!=$mail OR equipment_grade IS NOT $grade)";
			if (Convert.ToInt32(sqliteCommand.ExecuteScalar()) != 0)
			{
				throw new InvalidDataException("Odyssey reward source changed");
			}
			sqliteCommand.CommandText = "INSERT OR IGNORE INTO character_odyssey_reward(character_id,reward_key,item_id,quantity,mail,equipment_grade) VALUES($c,$key,$item,$count,$mail,$grade)";
			sqliteCommand.ExecuteNonQuery();
			string[] array = new string[5] { "$key", "$item", "$count", "$mail", "$grade" };
			foreach (string parameterName in array)
			{
				sqliteCommand.Parameters.RemoveAt(parameterName);
			}
		}
	}

	private static bool HasGmUncompletedTable(SqliteConnection db, SqliteTransaction tx)
	{
		using SqliteCommand cmd = db.CreateCommand();
		cmd.Transaction = tx;
		cmd.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name='character_odyssey_gm_uncompleted'";
		return cmd.ExecuteScalar() != null;
	}

	private static void EnsureGmUncompletedTable(SqliteConnection db, SqliteTransaction tx)
	{
		using SqliteCommand cmd = db.CreateCommand();
		cmd.Transaction = tx;
		cmd.CommandText = """
			CREATE TABLE IF NOT EXISTS character_odyssey_gm_uncompleted(
			    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
			    quest_id INTEGER NOT NULL CHECK(quest_id BETWEEN 1 AND 65534),
			    PRIMARY KEY(character_id, quest_id)
			);
			""";
		cmd.ExecuteNonQuery();
	}

	private static HashSet<ushort> ReadGmUncompleted(SqliteConnection db, SqliteTransaction tx, long character)
	{
		HashSet<ushort> result = new HashSet<ushort>();
		if (!HasGmUncompletedTable(db, tx))
		{
			return result;
		}
		using SqliteCommand cmd = db.CreateCommand();
		cmd.Transaction = tx;
		cmd.CommandText = "SELECT quest_id FROM character_odyssey_gm_uncompleted WHERE character_id=$c";
		cmd.Parameters.AddWithValue("$c", character);
		using SqliteDataReader reader = cmd.ExecuteReader();
		while (reader.Read())
		{
			result.Add(checked((ushort)reader.GetInt32(0)));
		}
		return result;
	}

	internal static void RecordGmUncompleted(SqliteConnection db, SqliteTransaction tx, long character, ushort quest)
	{
		EnsureGmUncompletedTable(db, tx);
		using SqliteCommand cmd = db.CreateCommand();
		cmd.Transaction = tx;
		cmd.CommandText = "INSERT OR IGNORE INTO character_odyssey_gm_uncompleted(character_id, quest_id) VALUES($c, $q)";
		cmd.Parameters.AddWithValue("$c", character);
		cmd.Parameters.AddWithValue("$q", quest);
		cmd.ExecuteNonQuery();
	}

	internal static void ClearGmUncompleted(SqliteConnection db, SqliteTransaction tx, long character, ushort quest)
	{
		if (!HasGmUncompletedTable(db, tx))
		{
			return;
		}
		using SqliteCommand cmd = db.CreateCommand();
		cmd.Transaction = tx;
		cmd.CommandText = "DELETE FROM character_odyssey_gm_uncompleted WHERE character_id=$c AND quest_id=$q";
		cmd.Parameters.AddWithValue("$c", character);
		cmd.Parameters.AddWithValue("$q", quest);
		cmd.ExecuteNonQuery();
	}
}
