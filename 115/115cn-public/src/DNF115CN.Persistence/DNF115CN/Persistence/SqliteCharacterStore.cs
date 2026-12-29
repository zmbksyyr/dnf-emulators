using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class SqliteCharacterStore(SqliteConnectionFactory factory) : ICharacterStore, ICharacterProgressStore, ITutorialFlagStore, ICharacterLocationStore, ICharacterDeletionStore, ICharacterOrderStore
{
	internal const string Columns = "character_id, account_id, slot, name, name_bytes, job, growth, level, experience, tutorial_completed, awakening, town_id, area_id, town_x, town_y, town_state, equipment_slot_flags, odyssey_created, odyssey_graduated, creation_options, fixed_slot";

	public CharacterRecord? SetProgress(long account, long character, byte level, long experience)
	{
		if ((level < 1 || level > 150) ? true : false)
		{
			throw new ArgumentOutOfRangeException("level");
		}
		ArgumentOutOfRangeException.ThrowIfNegative(experience, "experience");
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.Transaction = sqliteTransaction;
		sqliteCommand.CommandText = "SELECT character_id, account_id, slot, name, name_bytes, job, growth, level, experience, tutorial_completed, awakening, town_id, area_id, town_x, town_y, town_state, equipment_slot_flags, odyssey_created, odyssey_graduated, creation_options, fixed_slot FROM character WHERE account_id=$account AND character_id=$id";
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$id", character);
		CharacterRecord characterRecord;
		using (SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader())
		{
			if (!sqliteDataReader.Read())
			{
				return null;
			}
			characterRecord = Read(sqliteDataReader);
		}
		sqliteCommand.CommandText = "UPDATE character SET level=$level, experience=$experience WHERE character_id=$id AND account_id=$account";
		sqliteCommand.Parameters.AddWithValue("$level", level);
		sqliteCommand.Parameters.AddWithValue("$experience", experience);
		if (sqliteCommand.ExecuteNonQuery() != 1)
		{
			return null;
		}
		sqliteTransaction.Commit();
		return characterRecord with
		{
			Level = level,
			Experience = experience
		};
	}

	public IReadOnlyList<byte> TutorialFlags(long accountId, long characterId)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT f.flag_index FROM character_tutorial_flag f JOIN character c USING(character_id) WHERE c.account_id=$account AND c.character_id=$character ORDER BY f.flag_index";
		sqliteCommand.Parameters.AddWithValue("$account", accountId);
		sqliteCommand.Parameters.AddWithValue("$character", characterId);
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		List<byte> list = new List<byte>();
		while (sqliteDataReader.Read())
		{
			list.Add(checked((byte)sqliteDataReader.GetInt32(0)));
		}
		return list;
	}

	public bool AddTutorialFlag(long accountId, long characterId, byte flag)
	{
		if (flag >= 101)
		{
			return false;
		}
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "INSERT OR IGNORE INTO character_tutorial_flag(character_id,flag_index) SELECT character_id,$flag FROM character WHERE character_id=$character AND account_id=$account";
		sqliteCommand.Parameters.AddWithValue("$account", accountId);
		sqliteCommand.Parameters.AddWithValue("$character", characterId);
		sqliteCommand.Parameters.AddWithValue("$flag", flag);
		return sqliteCommand.ExecuteNonQuery() == 1;
	}

	internal static CharacterRecord Read(SqliteDataReader reader)
	{
		return checked(new CharacterRecord(reader.GetInt64(0), reader.GetInt64(1), reader.GetInt32(2), reader.GetString(3), (byte[])reader[4], (byte)reader.GetInt32(5), (byte)reader.GetInt32(6), (byte)reader.GetInt32(7), reader.GetInt64(8), reader.GetBoolean(9), (byte)reader.GetInt32(10), (uint)reader.GetInt64(11), (uint)reader.GetInt64(12), (ushort)reader.GetInt32(13), (ushort)reader.GetInt32(14), (byte)reader.GetInt32(15), (byte)reader.GetInt32(16), reader.GetBoolean(17), reader.GetBoolean(18), (byte[])reader[19], (byte)reader.GetInt32(20)));
	}

	public bool SaveLocation(long accountId, long characterId, CharacterLocation location)
	{
		return SaveLocation(accountId, characterId, location, null);
	}

	public bool SaveLocation(long accountId, long characterId, CharacterLocation location, CharacterLocation? previousVillage)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.Transaction = sqliteTransaction;
		sqliteCommand.CommandText = "UPDATE character SET town_id=$town,area_id=$area,town_x=$x,town_y=$y,town_state=$state WHERE account_id=$account AND character_id=$character";
		sqliteCommand.Parameters.AddWithValue("$town", location.TownId);
		sqliteCommand.Parameters.AddWithValue("$area", location.AreaId);
		sqliteCommand.Parameters.AddWithValue("$x", location.X);
		sqliteCommand.Parameters.AddWithValue("$y", location.Y);
		sqliteCommand.Parameters.AddWithValue("$state", location.State);
		sqliteCommand.Parameters.AddWithValue("$account", accountId);
		sqliteCommand.Parameters.AddWithValue("$character", characterId);
		if (sqliteCommand.ExecuteNonQuery() != 1)
		{
			return false;
		}
		if (previousVillage.HasValue)
		{
			CharacterLocation valueOrDefault = previousVillage.GetValueOrDefault();
			sqliteCommand.CommandText = "INSERT INTO character_previous_village(character_id,town_id,area_id,x,y,state) VALUES($character,$town,$area,$x,$y,$state)\r\nON CONFLICT(character_id) DO UPDATE SET town_id=excluded.town_id,area_id=excluded.area_id,\r\n    x=excluded.x,y=excluded.y,state=excluded.state;";
			sqliteCommand.Parameters["$town"].Value = valueOrDefault.TownId;
			sqliteCommand.Parameters["$area"].Value = valueOrDefault.AreaId;
			sqliteCommand.Parameters["$x"].Value = valueOrDefault.X;
			sqliteCommand.Parameters["$y"].Value = valueOrDefault.Y;
			sqliteCommand.Parameters["$state"].Value = valueOrDefault.State;
			sqliteCommand.ExecuteNonQuery();
		}
		sqliteTransaction.Commit();
		return true;
	}

	public CharacterLocation? PreviousVillage(long accountId, long characterId)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT p.town_id,p.area_id,p.x,p.y,p.state FROM character_previous_village p\r\nJOIN character c USING(character_id) WHERE c.account_id=$account AND c.character_id=$character";
		sqliteCommand.Parameters.AddWithValue("$account", accountId);
		sqliteCommand.Parameters.AddWithValue("$character", characterId);
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		return sqliteDataReader.Read() ? new CharacterLocation?(checked(new CharacterLocation((uint)sqliteDataReader.GetInt64(0), (uint)sqliteDataReader.GetInt64(1), (ushort)sqliteDataReader.GetInt32(2), (ushort)sqliteDataReader.GetInt32(3), (byte)sqliteDataReader.GetInt32(4)))) : ((CharacterLocation?)null);
	}

	public CharacterRecord? AwardTutorialMonster(long account, long character, ushort monster, long experience)
	{
		return Award(account, character, $"tutorial:monster:{monster}", experience, complete: false);
	}

	public CharacterRecord? CompleteTutorial(long account, long character, long finalExperience)
	{
		return Award(account, character, "tutorial:complete", finalExperience, complete: true);
	}

	private CharacterRecord? Award(long account, long character, string key, long amount, bool complete)
	{
		ArgumentOutOfRangeException.ThrowIfNegative(amount, "amount");
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.Transaction = sqliteTransaction;
		sqliteCommand.CommandText = "SELECT character_id, account_id, slot, name, name_bytes, job, growth, level, experience, tutorial_completed, awakening, town_id, area_id, town_x, town_y, town_state, equipment_slot_flags, odyssey_created, odyssey_graduated, creation_options, fixed_slot FROM character WHERE account_id=$account AND character_id=$id";
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$id", character);
		CharacterRecord characterRecord;
		using (SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader())
		{
			if (!sqliteDataReader.Read())
			{
				return null;
			}
			characterRecord = Read(sqliteDataReader);
		}
		byte level = characterRecord.Level;
		if ((level < 1 || level > 2) ? true : false)
		{
			return null;
		}
		if (characterRecord.TutorialCompleted)
		{
			return characterRecord;
		}
		long num = (complete ? Math.Max(0L, amount - characterRecord.Experience) : amount);
		long num2 = checked(characterRecord.Experience + num);
		sqliteCommand.CommandText = "INSERT OR IGNORE INTO character_reward(character_id,event_key,experience) VALUES($id,$key,$delta)";
		sqliteCommand.Parameters.AddWithValue("$key", key);
		sqliteCommand.Parameters.AddWithValue("$delta", num);
		if (sqliteCommand.ExecuteNonQuery() == 0)
		{
			return characterRecord;
		}
		sqliteCommand.CommandText = "UPDATE character SET experience=$total, level=$level, tutorial_completed=$done WHERE character_id=$id AND account_id=$account";
		sqliteCommand.Parameters.AddWithValue("$total", num2);
		sqliteCommand.Parameters.AddWithValue("$level", complete ? 2 : characterRecord.Level);
		sqliteCommand.Parameters.AddWithValue("$done", complete ? 1 : 0);
		sqliteCommand.ExecuteNonQuery();
		sqliteTransaction.Commit();
		return characterRecord with
		{
			Experience = num2,
			Level = (byte)(complete ? 2 : characterRecord.Level),
			TutorialCompleted = complete
		};
	}

	public bool AcceptQuest(long account, long character, ushort quest, uint remaining)
	{
		if ((quest == 0 || quest == ushort.MaxValue) ? true : false)
		{
			throw new ArgumentOutOfRangeException("quest");
		}
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = """
            INSERT INTO character_quest(character_id,quest_id,remaining)
            SELECT character_id,$quest,$remaining FROM character
            WHERE character_id=$id AND account_id=$account AND level>=2 AND tutorial_completed=1
              AND NOT EXISTS(SELECT 1 FROM character_finished_quest WHERE character_id=$id AND quest_id=$quest)
              AND ($quest != 23146 OR NOT EXISTS(SELECT 1 FROM character_finished_quest f JOIN character c USING(character_id) WHERE c.account_id=$account AND f.quest_id=23146))
              AND NOT EXISTS(SELECT 1 FROM account_story_book b WHERE b.account_id=$account AND b.quest_id=$quest
                  AND (b.completed_at IS NOT NULL OR EXISTS(SELECT 1 FROM character_finished_quest f
                      JOIN character c USING(character_id) WHERE c.account_id=$account AND f.quest_id=$quest)))
              AND ((SELECT count(*) FROM character_quest WHERE character_id=$id)<30
                   OR EXISTS(SELECT 1 FROM character_quest WHERE character_id=$id AND quest_id=$quest))
            ON CONFLICT(character_id,quest_id) DO UPDATE SET remaining=character_quest.remaining
            """;
		sqliteCommand.Parameters.AddWithValue("$quest", quest);
		sqliteCommand.Parameters.AddWithValue("$remaining", remaining);
		sqliteCommand.Parameters.AddWithValue("$id", character);
		sqliteCommand.Parameters.AddWithValue("$account", account);
		return sqliteCommand.ExecuteNonQuery() == 1;
	}

	public IReadOnlyList<QuestRecord> ActiveQuests(long account, long character)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT q.quest_id,q.remaining FROM character_quest q JOIN character c USING(character_id) WHERE c.account_id=$account AND c.character_id=$id ORDER BY q.quest_id";
		sqliteCommand.Parameters.AddWithValue("$id", character);
		sqliteCommand.Parameters.AddWithValue("$account", account);
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		List<QuestRecord> list = new List<QuestRecord>();
		while (sqliteDataReader.Read())
		{
			list.Add(checked(new QuestRecord((ushort)sqliteDataReader.GetInt32(0), (uint)sqliteDataReader.GetInt64(1))));
		}
		return list;
	}

	public IReadOnlyList<CharacterRecord> List(long accountId)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT character_id, account_id, slot, name, name_bytes, job, growth, level, experience, tutorial_completed, awakening, town_id, area_id, town_x, town_y, town_state, equipment_slot_flags, odyssey_created, odyssey_graduated, creation_options, fixed_slot FROM character WHERE account_id=$account ORDER BY slot";
		sqliteCommand.Parameters.AddWithValue("$account", accountId);
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		List<CharacterRecord> list = new List<CharacterRecord>();
		while (sqliteDataReader.Read())
		{
			list.Add(Read(sqliteDataReader));
		}
		return list;
	}

	public CharacterRecord? Find(long accountId, long characterId)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT character_id, account_id, slot, name, name_bytes, job, growth, level, experience, tutorial_completed, awakening, town_id, area_id, town_x, town_y, town_state, equipment_slot_flags, odyssey_created, odyssey_graduated, creation_options, fixed_slot FROM character WHERE account_id=$account AND character_id=$id";
		sqliteCommand.Parameters.AddWithValue("$account", accountId);
		sqliteCommand.Parameters.AddWithValue("$id", characterId);
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		return sqliteDataReader.Read() ? Read(sqliteDataReader) : null;
	}

	public bool NameExists(string name)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT EXISTS(SELECT 1 FROM character WHERE name=$name) OR EXISTS(SELECT 1 FROM released_character_name WHERE name=$name AND reusable_at>unixepoch())";
		sqliteCommand.Parameters.AddWithValue("$name", name);
		return Convert.ToInt32(sqliteCommand.ExecuteScalar()) != 0;
	}

	public CharacterCreateResult Create(long accountId, string name, byte[] nameBytes, byte job, byte growth, int capacity)
	{
		return Create(accountId, name, nameBytes, job, growth, capacity, Array.Empty<byte>(), odyssey: false, 0, 0);
	}

	public CharacterCreateResult Create(long accountId, string name, byte[] nameBytes, byte job, byte growth, int capacity, byte[] creationOptions, bool odyssey, int maximumActive, int maximumMonthly, bool ignoreOdysseyLimits = false)
	{
		ArgumentNullException.ThrowIfNull(nameBytes, "nameBytes");
		bool flag = string.IsNullOrWhiteSpace(name) || name.Length > 12 || name.Any(char.IsControl);
		if (!flag)
		{
			int num = nameBytes.Length;
			bool flag2 = ((num < 1 || num > 12) ? true : false);
			flag = flag2;
		}
		bool flag3 = flag;
		if (!flag3)
		{
			bool flag2 = ((capacity < 1 || capacity > 1024) ? true : false);
			flag3 = flag2;
		}
		if (flag3 || creationOptions.Length > 32 || (odyssey && !ignoreOdysseyLimits && (maximumActive < 1 || maximumMonthly < 1)))
		{
			throw new ArgumentException("Invalid local character fields");
		}
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.Transaction = sqliteTransaction;
		DateTimeOffset now = DateTimeOffset.Now;
		if (odyssey && !ignoreOdysseyLimits)
		{
			sqliteCommand.Parameters.AddWithValue("$account", accountId);
			sqliteCommand.Parameters.AddWithValue("$month", now.ToString("yyyy-MM", CultureInfo.InvariantCulture));
			sqliteCommand.CommandText = "SELECT count(*) FROM character WHERE account_id=$account AND odyssey_created=1 AND odyssey_graduated=0";
			if (Convert.ToInt32(sqliteCommand.ExecuteScalar()) >= maximumActive)
			{
				return new CharacterCreateResult(CharacterCreateOutcome.SlotsFull, null);
			}
			sqliteCommand.CommandText = "SELECT count(*) FROM account_odyssey_creation WHERE account_id=$account AND month=$month";
			if (Convert.ToInt32(sqliteCommand.ExecuteScalar()) >= maximumMonthly)
			{
				return new CharacterCreateResult(CharacterCreateOutcome.SlotsFull, null);
			}
			sqliteCommand.Parameters.Clear();
		}
		sqliteCommand.CommandText = "SELECT EXISTS(SELECT 1 FROM character WHERE name=$name) OR EXISTS(SELECT 1 FROM released_character_name WHERE name=$name AND reusable_at>unixepoch())";
		sqliteCommand.Parameters.AddWithValue("$name", name);
		if (Convert.ToInt32(sqliteCommand.ExecuteScalar()) != 0)
		{
			return new CharacterCreateResult(CharacterCreateOutcome.NameTaken, null);
		}
		sqliteCommand.Parameters.Clear();
		sqliteCommand.CommandText = "SELECT slot FROM character WHERE account_id=$account ORDER BY slot";
		sqliteCommand.Parameters.AddWithValue("$account", accountId);
		HashSet<int> hashSet = new HashSet<int>();
		using (SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader())
		{
			while (sqliteDataReader.Read())
			{
				hashSet.Add(sqliteDataReader.GetInt32(0));
			}
		}
		int i;
		for (i = 0; hashSet.Contains(i); i++)
		{
		}
		if (i >= capacity)
		{
			return new CharacterCreateResult(CharacterCreateOutcome.SlotsFull, null);
		}
		sqliteCommand.CommandText = "INSERT INTO character(account_id,slot,name,name_bytes,job,growth,created_at,creation_options,odyssey_created,tutorial_completed)\r\nVALUES($account,$slot,$name,$bytes,$job,$growth,$time,$options,$odyssey,0) RETURNING character_id";
		sqliteCommand.Parameters.AddWithValue("$slot", i);
		sqliteCommand.Parameters.AddWithValue("$name", name);
		sqliteCommand.Parameters.AddWithValue("$bytes", nameBytes);
		sqliteCommand.Parameters.AddWithValue("$job", job);
		sqliteCommand.Parameters.AddWithValue("$growth", growth);
		sqliteCommand.Parameters.AddWithValue("$time", now.ToString("O"));
		sqliteCommand.Parameters.AddWithValue("$options", creationOptions);
		sqliteCommand.Parameters.AddWithValue("$odyssey", odyssey);
		long num2 = Convert.ToInt64(sqliteCommand.ExecuteScalar());
		if (odyssey)
		{
			sqliteCommand.Parameters.AddWithValue("$id", num2);
			sqliteCommand.Parameters.AddWithValue("$month", now.ToString("yyyy-MM", CultureInfo.InvariantCulture));
			sqliteCommand.CommandText = "INSERT INTO account_odyssey_creation(account_id,month,character_id) VALUES($account,$month,$id)";
			sqliteCommand.ExecuteNonQuery();
		}
        var created = new CharacterCreateResult(CharacterCreateOutcome.Created,
            new CharacterRecord(num2, accountId, i, name, nameBytes.ToArray(), job, growth, 1, 0L,
                TutorialCompleted: false, 0, 38u, 0u, 1677, 222, 5, 0, odyssey,
                OdysseyGraduated: false, creationOptions.ToArray(), 0));
        Cn110CharacterLifecycleReplayR143.CommitCreate(sqliteConnection, sqliteTransaction, created);
		sqliteTransaction.Commit();
        return created;
	}

	public CharacterDeletionResult? Delete(long accountId, byte[] exactName) => Delete(accountId, exactName, null, null);

    public CharacterDeletionResult? Delete(long accountId, byte[] exactName, long? expectedId, int? expectedSlot)
    {
		ArgumentNullException.ThrowIfNull(exactName, "exactName");
		int num = exactName.Length;
		if ((num < 1 || num > 12) ? true : false)
		{
			return null;
		}
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.Transaction = sqliteTransaction;
		sqliteCommand.CommandText = "SELECT character_id FROM character WHERE account_id=$account AND name_bytes=$name AND ($expectedId IS NULL OR character_id=$expectedId) AND ($expectedSlot IS NULL OR slot=$expectedSlot)";
        sqliteCommand.Parameters.AddWithValue("$expectedId", (object?)expectedId ?? DBNull.Value);
        sqliteCommand.Parameters.AddWithValue("$expectedSlot", (object?)expectedSlot ?? DBNull.Value);
		sqliteCommand.Parameters.AddWithValue("$account", accountId);
		sqliteCommand.Parameters.AddWithValue("$name", exactName);
		if (!(sqliteCommand.ExecuteScalar() is long num2))
		{
			return null;
		}
		sqliteCommand.Parameters.AddWithValue("$id", num2);
		sqliteCommand.CommandText = "SELECT EXISTS(SELECT 1 FROM special_dungeon_member m JOIN special_dungeon_run r USING(run_id) WHERE m.character_id=$id AND r.closed=0) OR EXISTS(SELECT 1 FROM cn110_material_market_r30 WHERE seller=$id)";
		if (Convert.ToInt32(sqliteCommand.ExecuteScalar()) != 0)
		{
			return null;
		}
        // R45: per-character grant provenance has no character FK; account storage is shared.
        // Remove only the deleted character's origin records in this same deletion transaction.
        // Keep account-scoped storage items and immutable operation receipts.
        // A deleted character cannot remain the account's representative; account friendships persist.
        sqliteCommand.CommandText = "UPDATE cn110_pal_profile SET representative=NULL WHERE account_id=$account AND representative=$id";
        sqliteCommand.ExecuteNonQuery();
        sqliteCommand.CommandText = "DELETE FROM storage_grant_origin WHERE account_id=$account AND character_id=$id";
        sqliteCommand.ExecuteNonQuery();
		sqliteCommand.CommandText = "DELETE FROM shop_purchase_limit WHERE account_id=$account AND scope_character=$id";
		sqliteCommand.ExecuteNonQuery();
		sqliteCommand.CommandText = "DELETE FROM character WHERE account_id=$account AND character_id=$id";
		if (sqliteCommand.ExecuteNonQuery() != 1)
		{
			throw new InvalidOperationException("Deletion ownership changed");
		}
		sqliteCommand.CommandText = "SELECT character_id, account_id, slot, name, name_bytes, job, growth, level, experience, tutorial_completed, awakening, town_id, area_id, town_x, town_y, town_state, equipment_slot_flags, odyssey_created, odyssey_graduated, creation_options, fixed_slot FROM character WHERE account_id=$account ORDER BY slot";
		List<CharacterRecord> list = new List<CharacterRecord>();
		using (SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader())
		{
			while (sqliteDataReader.Read())
			{
				list.Add(Read(sqliteDataReader));
			}
		}
		sqliteCommand.Parameters.AddWithValue("$slot", 0);
		for (int i = 0; i < list.Count; i++)
		{
			if (list[i].Slot != i)
			{
				sqliteCommand.CommandText = "UPDATE character SET slot=$slot WHERE account_id=$account AND character_id=$id";
				sqliteCommand.Parameters["$slot"].Value = i;
				sqliteCommand.Parameters["$id"].Value = list[i].Id;
				if (sqliteCommand.ExecuteNonQuery() != 1)
				{
					throw new InvalidOperationException("Roster changed during deletion");
				}
				list[i] = list[i] with
				{
					Slot = i
				};
			}
		}
        var deleted = new CharacterDeletionResult(num2, list);
        Cn110CharacterLifecycleReplayR143.CommitDelete(sqliteConnection, sqliteTransaction, accountId, deleted);
		sqliteTransaction.Commit();
        return deleted;
	}

	public CharacterRecord? CompleteOrdinaryDungeon(long account, long character, string run, uint dungeon, uint experience, byte level)
	{
		if (!Guid.TryParseExact(run, "N", out var _) || dungeon == 0 || level == 0)
		{
			throw new ArgumentException("Invalid ordinary run receipt");
		}
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.Transaction = sqliteTransaction;
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$id", character);
		sqliteCommand.Parameters.AddWithValue("$run", run);
		sqliteCommand.Parameters.AddWithValue("$dungeon", dungeon);
		sqliteCommand.CommandText = "SELECT character_id, account_id, slot, name, name_bytes, job, growth, level, experience, tutorial_completed, awakening, town_id, area_id, town_x, town_y, town_state, equipment_slot_flags, odyssey_created, odyssey_graduated, creation_options, fixed_slot FROM character WHERE character_id=$id AND account_id=$account";
		CharacterRecord characterRecord;
		using (SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader())
		{
			if (!sqliteDataReader.Read())
			{
				return null;
			}
			characterRecord = Read(sqliteDataReader);
		}
		sqliteCommand.CommandText = "SELECT dungeon_id FROM character_dungeon_run WHERE character_id=$id AND run_id=$run";
		if (sqliteCommand.ExecuteScalar() is long num)
		{
			if (num != dungeon)
			{
				throw new InvalidOperationException("Run receipt dungeon mismatch");
			}
			return characterRecord;
		}
		if (level < characterRecord.Level)
		{
			throw new ArgumentException("Dungeon reward cannot lower level");
		}
		long num2 = checked(characterRecord.Experience + experience);
		sqliteCommand.Parameters.AddWithValue("$total", num2);
		sqliteCommand.Parameters.AddWithValue("$level", level);
		sqliteCommand.Parameters.AddWithValue("$experience", experience);
		sqliteCommand.CommandText = "INSERT INTO character_dungeon_run(character_id,run_id,dungeon_id,experience) VALUES($id,$run,$dungeon,$experience);\nUPDATE character SET experience=$total,level=$level WHERE character_id=$id;";
		sqliteCommand.ExecuteNonQuery();
        factory.PlayTasks?.Record(sqliteConnection, sqliteTransaction, account, character, PlayGoalR28.Clear);
		sqliteTransaction.Commit();
		return characterRecord with
		{
			Experience = num2,
			Level = level
		};
	}

	public bool ChangeOrder(long accountId, CharacterOrderChange change, int capacity)
	{
		bool flag = ((capacity < 1 || capacity > 1024) ? true : false);
		if (flag || !Valid(change.Source) || !Valid(change.Target))
		{
			return false;
		}
		SqliteCommand command;
		List<CharacterRecord> original;
		using (SqliteConnection sqliteConnection = factory.Open())
		{
			using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
			command = sqliteConnection.CreateCommand();
			try
			{
				command.Transaction = sqliteTransaction;
				command.CommandText = "SELECT character_id, account_id, slot, name, name_bytes, job, growth, level, experience, tutorial_completed, awakening, town_id, area_id, town_x, town_y, town_state, equipment_slot_flags, odyssey_created, odyssey_graduated, creation_options, fixed_slot FROM character WHERE account_id=$account ORDER BY slot";
				command.Parameters.AddWithValue("$account", accountId);
				original = new List<CharacterRecord>();
				using (SqliteDataReader sqliteDataReader = command.ExecuteReader())
				{
					while (sqliteDataReader.Read())
					{
						original.Add(Read(sqliteDataReader));
					}
				}
				int num = Resolve(change.Source);
				int num2 = Resolve(change.Target);
				List<CharacterRecord> list;
				if (num < 0)
				{
					flag = false;
				}
				else
				{
					list = original.ToList();
					if (change.Swap)
					{
						if (num2 >= 0)
						{
							list[num] = original[num2] with
							{
								FixedSlot = original[num].FixedSlot
							};
							list[num2] = original[num] with
							{
								FixedSlot = original[num2].FixedSlot
							};
							goto IL_02b6;
						}
						flag = false;
					}
					else if (change.Target.Fixed)
					{
						if (num2 < 0 || num2 == num)
						{
							list[num] = original[num] with
							{
								FixedSlot = checked((byte)change.Target.Index)
							};
							goto IL_02b6;
						}
						flag = false;
					}
					else if (num2 < 0)
					{
						if (change.Source.Fixed && change.Target.Index == 0 && change.Before && !original.Any((CharacterRecord c) => c.FixedSlot == 0))
						{
							num2 = 0;
							goto IL_0289;
						}
						flag = false;
					}
					else
					{
						if (num != num2)
						{
							if (!change.Before)
							{
								num2++;
							}
							if (num < num2)
							{
								num2--;
							}
							goto IL_0289;
						}
						flag = true;
					}
				}
				goto end_IL_006f;
				IL_02b6:
				Dictionary<long, CharacterRecord> desired = list.Select((CharacterRecord c, int i) => c with
				{
					Slot = original[i].Slot
				}).ToDictionary((CharacterRecord c) => c.Id);
				CharacterRecord[] array = original.Where((CharacterRecord c) => c.Slot != desired[c.Id].Slot || c.FixedSlot != desired[c.Id].FixedSlot).ToArray();
				if (array.Length == 0)
				{
					flag = true;
				}
				else
				{
					Dictionary<long, int> dictionary = array.Where((CharacterRecord c) => c.Slot != desired[c.Id].Slot).ToDictionary((CharacterRecord c) => c.Id, (CharacterRecord c) => c.Slot);
					HashSet<int> occupied = original.Select((CharacterRecord c) => c.Slot).ToHashSet();
					int num3 = Enumerable.Range(0, 1024).FirstOrDefault((int s) => !occupied.Contains(s), -1);
					if (dictionary.Count > 0 && num3 < 0)
					{
						flag = false;
					}
					else
					{
						command.Parameters.AddWithValue("$id", 0L);
						command.Parameters.AddWithValue("$slot", 0);
						foreach (CharacterRecord item2 in array.Where((CharacterRecord c) => c.FixedSlot != 0))
						{
							Write(item2.Id, "fixed_slot", 0);
						}
						while (dictionary.Count > 0)
						{
							KeyValuePair<long, int> keyValuePair = dictionary.FirstOrDefault((KeyValuePair<long, int> p) => !occupied.Contains(desired[p.Key].Slot));
							bool flag2 = keyValuePair.Key == 0;
							KeyValuePair<long, int> keyValuePair2 = (flag2 ? dictionary.First() : keyValuePair);
							int num4 = (flag2 ? num3 : desired[keyValuePair2.Key].Slot);
							Write(keyValuePair2.Key, "slot", num4);
							occupied.Remove(keyValuePair2.Value);
							occupied.Add(num4);
							if (flag2)
							{
								dictionary[keyValuePair2.Key] = num4;
							}
							else
							{
								dictionary.Remove(keyValuePair2.Key);
							}
						}
						CharacterRecord[] array2 = array;
						foreach (CharacterRecord characterRecord in array2)
						{
							Write(characterRecord.Id, "fixed_slot", desired[characterRecord.Id].FixedSlot);
						}
						sqliteTransaction.Commit();
						flag = true;
					}
				}
				goto end_IL_006f;
				IL_0289:
				CharacterRecord item = original[num] with
				{
					FixedSlot = 0
				};
				list.RemoveAt(num);
				list.Insert(num2, item);
				goto IL_02b6;
				end_IL_006f:;
			}
			finally
			{
				if (command != null)
				{
					((IDisposable)command).Dispose();
				}
			}
		}
		return flag;
		int Resolve(CharacterPosition p)
		{
			return original.FindIndex((CharacterRecord c) => (!p.Fixed) ? (c.FixedSlot == 0 && c.Slot == p.Index) : (c.FixedSlot == p.Index));
		}
		bool Valid(CharacterPosition p)
		{
			if (!p.Fixed)
			{
				return p.Index < capacity;
			}
			if (p.Index != 0)
			{
				return p.Index <= Math.Min(capacity, 255);
			}
			return false;
		}
		void Write(long id, string assignment, int value)
		{
			command.CommandText = "UPDATE character SET " + assignment + "=$slot WHERE account_id=$account AND character_id=$id";
			command.Parameters["$id"].Value = id;
			command.Parameters["$slot"].Value = value;
			if (command.ExecuteNonQuery() != 1)
			{
				throw new InvalidOperationException("Character order ownership changed");
			}
		}
	}

	public IReadOnlyDictionary<ushort, byte> QuestAnswers(long account, long character)
	{
		checked
		{
			using SqliteConnection sqliteConnection = factory.Open();
			using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
			sqliteCommand.CommandText = "SELECT quest_id,answer FROM character_quest_answer WHERE character_id=$id AND EXISTS(SELECT 1 FROM character WHERE character_id=$id AND account_id=$account)";
			sqliteCommand.Parameters.AddWithValue("$id", character);
			sqliteCommand.Parameters.AddWithValue("$account", account);
			using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
			Dictionary<ushort, byte> dictionary = new Dictionary<ushort, byte>();
			while (sqliteDataReader.Read())
			{
				dictionary.Add((ushort)sqliteDataReader.GetInt32(0), (byte)sqliteDataReader.GetInt32(1));
			}
			return dictionary;
		}
	}

	public bool AnswerQuest(long account, long character, ushort quest, byte answer)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.Transaction = sqliteTransaction;
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$id", character);
		sqliteCommand.Parameters.AddWithValue("$quest", quest);
		sqliteCommand.Parameters.AddWithValue("$answer", answer);
		sqliteCommand.CommandText = "SELECT remaining FROM character_quest WHERE character_id=$id AND quest_id=$quest AND EXISTS(SELECT 1 FROM character WHERE character_id=$id AND account_id=$account)";
		if (!(sqliteCommand.ExecuteScalar() is long num))
		{
			return false;
		}
		sqliteCommand.CommandText = "SELECT answer FROM character_quest_answer WHERE character_id=$id AND quest_id=$quest";
		if (sqliteCommand.ExecuteScalar() is long num2)
		{
			return num == 0L && num2 == answer;
		}
		if (num != 1)
		{
			return false;
		}
		sqliteCommand.CommandText = "INSERT INTO character_quest_answer(character_id,quest_id,answer) VALUES($id,$quest,$answer); UPDATE character_quest SET remaining=0 WHERE character_id=$id AND quest_id=$quest;";
		sqliteCommand.ExecuteNonQuery();
		sqliteTransaction.Commit();
		return true;
	}

	public uint? RecordQuestFlagEvent(long account, long character, ushort quest, string eventKey, uint allowed, uint flag)
	{
		if (string.IsNullOrWhiteSpace(eventKey) || allowed == 0 || flag == 0 || (flag & ~allowed) != 0)
		{
			throw new ArgumentException("Invalid quest flag event");
		}
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.Transaction = sqliteTransaction;
		sqliteCommand.Parameters.AddWithValue("$id", character);
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$quest", quest);
		sqliteCommand.Parameters.AddWithValue("$event", eventKey);
		sqliteCommand.CommandText = "SELECT remaining FROM character_quest WHERE character_id=$id AND quest_id=$quest\r\nAND EXISTS(SELECT 1 FROM character WHERE character_id=$id AND account_id=$account)\r\nAND NOT EXISTS(SELECT 1 FROM character_finished_quest WHERE character_id=$id AND quest_id=$quest)";
		if (!(sqliteCommand.ExecuteScalar() is long num) || num < 0 || num > uint.MaxValue || ((uint)(int)num & ~allowed) != 0)
		{
			return null;
		}
		uint num2 = (uint)(int)num & ~flag;
		if (num2 == (uint)num)
		{
			return num2;
		}
		sqliteCommand.CommandText = "INSERT OR IGNORE INTO character_quest_event(character_id,quest_id,event_key) VALUES($id,$quest,$event)";
		if (sqliteCommand.ExecuteNonQuery() != 1)
		{
			return (uint)num;
		}
		sqliteCommand.Parameters.AddWithValue("$next", num2);
		sqliteCommand.Parameters.AddWithValue("$saved", num);
		sqliteCommand.CommandText = "UPDATE character_quest SET remaining=$next WHERE character_id=$id AND quest_id=$quest AND remaining=$saved";
		if (sqliteCommand.ExecuteNonQuery() != 1)
		{
			throw new InvalidOperationException("Quest progress ownership changed");
		}
		sqliteTransaction.Commit();
		return num2;
	}

	public bool AbandonQuest(long account, long character, ushort quest)
	{
		bool flag = ((quest == 0 || quest == ushort.MaxValue) ? true : false);
		if (flag)
		{
			return false;
		}
		using (SqliteConnection sqliteConnection = factory.Open())
		{
			using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
			using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
			sqliteCommand.Transaction = sqliteTransaction;
			sqliteCommand.Parameters.AddWithValue("$account", account);
			sqliteCommand.Parameters.AddWithValue("$id", character);
			sqliteCommand.Parameters.AddWithValue("$quest", quest);
			sqliteCommand.CommandText = "DELETE FROM character_quest WHERE character_id=$id AND quest_id=$quest\r\nAND EXISTS(SELECT 1 FROM character WHERE character_id=$id AND account_id=$account)\r\nAND NOT EXISTS(SELECT 1 FROM character_finished_quest WHERE character_id=$id AND quest_id=$quest)";
			if (sqliteCommand.ExecuteNonQuery() != 1)
			{
				flag = false;
			}
			else
			{
				sqliteCommand.CommandText = "DELETE FROM character_quest_answer WHERE character_id=$id AND quest_id=$quest";
				sqliteCommand.ExecuteNonQuery();
				sqliteTransaction.Commit();
				flag = true;
			}
		}
		return flag;
	}

	public uint? RecordQuestEvent(long account, long character, ushort quest, string eventKey, uint required)
	{
		if (string.IsNullOrWhiteSpace(eventKey) || required == 0)
		{
			throw new ArgumentException("Invalid quest event");
		}
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.Transaction = sqliteTransaction;
		sqliteCommand.Parameters.AddWithValue("$id", character);
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$quest", quest);
		sqliteCommand.Parameters.AddWithValue("$event", eventKey);
		sqliteCommand.CommandText = "SELECT remaining FROM character_quest WHERE character_id=$id AND quest_id=$quest\r\nAND EXISTS(SELECT 1 FROM character WHERE character_id=$id AND account_id=$account)";
		if (!(sqliteCommand.ExecuteScalar() is long num))
		{
			return null;
		}
		if (num == 0L)
		{
			return 0u;
		}
		sqliteCommand.CommandText = "INSERT OR IGNORE INTO character_quest_event(character_id,quest_id,event_key) VALUES($id,$quest,$event)";
		sqliteCommand.ExecuteNonQuery();
		sqliteCommand.CommandText = "SELECT count(*) FROM character_quest_event WHERE character_id=$id AND quest_id=$quest";
		long num2 = Convert.ToInt64(sqliteCommand.ExecuteScalar());
		uint num3 = (uint)Math.Max(0L, required - num2);
		sqliteCommand.Parameters.AddWithValue("$remaining", num3);
		sqliteCommand.CommandText = "UPDATE character_quest SET remaining=$remaining WHERE character_id=$id AND quest_id=$quest";
		sqliteCommand.ExecuteNonQuery();
		sqliteTransaction.Commit();
		return num3;
	}

	public CharacterRecord? CompleteQuestDungeon(long account, long character, ushort quest, uint experience, byte level)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.Transaction = sqliteTransaction;
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$id", character);
		sqliteCommand.Parameters.AddWithValue("$quest", quest);
		sqliteCommand.CommandText = "SELECT character_id, account_id, slot, name, name_bytes, job, growth, level, experience, tutorial_completed, awakening, town_id, area_id, town_x, town_y, town_state, equipment_slot_flags, odyssey_created, odyssey_graduated, creation_options, fixed_slot FROM character WHERE character_id=$id AND account_id=$account";
		CharacterRecord characterRecord;
		using (SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader())
		{
			if (!sqliteDataReader.Read())
			{
				return null;
			}
			characterRecord = Read(sqliteDataReader);
		}
		sqliteCommand.CommandText = "SELECT remaining FROM character_quest WHERE character_id=$id AND quest_id=$quest";
		if (!(sqliteCommand.ExecuteScalar() is long num))
		{
			return null;
		}
		if (num == 0L)
		{
			return characterRecord;
		}
		if (level < characterRecord.Level)
		{
			throw new ArgumentException("Dungeon reward cannot lower level");
		}
		long num2 = checked(characterRecord.Experience + experience);
		sqliteCommand.CommandText = "UPDATE character SET experience=$total,level=$level WHERE character_id=$id; UPDATE character_quest SET remaining=0 WHERE character_id=$id AND quest_id=$quest;";
		sqliteCommand.Parameters.AddWithValue("$total", num2);
		sqliteCommand.Parameters.AddWithValue("$level", level);
		sqliteCommand.ExecuteNonQuery();
		sqliteTransaction.Commit();
		return characterRecord with
		{
			Experience = num2,
			Level = level
		};
	}

	public IReadOnlyList<uint> CompletedQuests(long account, long character)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT f.quest_id FROM character_finished_quest f JOIN character c USING(character_id) WHERE c.account_id=$account AND c.character_id=$id UNION SELECT 23146 AS quest_id WHERE EXISTS(SELECT 1 FROM character_finished_quest f JOIN character c USING(character_id) WHERE c.account_id=$account AND f.quest_id=23146) AND EXISTS(SELECT 1 FROM character WHERE account_id=$account AND character_id=$id) UNION SELECT b.quest_id FROM account_story_book b WHERE b.account_id=$account AND b.completed_at IS NOT NULL AND EXISTS(SELECT 1 FROM character WHERE account_id=$account AND character_id=$id) ORDER BY quest_id";
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$id", character);
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		List<uint> list = new List<uint>();
		while (sqliteDataReader.Read())
		{
			list.Add(checked((uint)sqliteDataReader.GetInt32(0)));
		}
		return list;
	}

	public bool CompleteQuestObjective(long account, long character, ushort quest)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "UPDATE character_quest SET remaining=0 WHERE character_id=$id AND quest_id=$quest\r\nAND EXISTS(SELECT 1 FROM character WHERE character_id=$id AND account_id=$account)\r\nAND NOT EXISTS(SELECT 1 FROM character_finished_quest WHERE character_id=$id AND quest_id=$quest)";
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$id", character);
		sqliteCommand.Parameters.AddWithValue("$quest", quest);
		return sqliteCommand.ExecuteNonQuery() == 1;
	}

	public QuestFinishResult? FinishQuest(long account, long character, ushort quest, uint experience, byte level, byte[] response, IReadOnlyList<QuestRewardRecord> rewards)
	{
		return FinishQuest(account, character, quest, experience, level, response, rewards, Array.Empty<QuestItemConsumption>());
	}

	public QuestFinishResult? FinishQuest(long account, long character, ushort quest, uint experience, byte level, byte[] response, IReadOnlyList<QuestRewardRecord> rewards, IReadOnlyList<QuestItemConsumption> consumed)
	{
		return FinishQuest(account, character, quest, experience, level, response, rewards, consumed, Array.Empty<InventoryStackUpdate>(), 0);
	}

	public QuestFinishResult? FinishQuest(long account, long character, ushort quest, uint experience, byte level, byte[] response, IReadOnlyList<QuestRewardRecord> rewards, QuestMaterialConsumption consumed)
	{
		return FinishQuest(account, character, quest, experience, level, response, rewards, consumed.Items, Array.Empty<InventoryStackUpdate>(), 0, consumed.Shared);
	}

	public QuestFinishResult? FinishQuest(long account, long character, ushort quest, uint experience, byte level, byte[] response, IReadOnlyList<QuestRewardRecord> rewards, IReadOnlyList<QuestItemConsumption> consumed, IReadOnlyList<InventoryStackUpdate> updates, byte equipmentSlots = 0, IReadOnlyDictionary<uint, uint>? sharedCosts = null, Cn110ExpertJobGrant? expertJob = null, bool storyBook = false, long? expectedExperience = null)
	{
		if (sharedCosts != null && sharedCosts.Any((KeyValuePair<uint, uint> c) =>
		{
			bool flag3 = !SqliteAccountMaterialStore.Contains(c.Key);
			if (!flag3)
			{
				uint value = c.Value;
				bool flag4 = ((value > int.MaxValue || value == 0) ? true : false);
				flag3 = flag4;
			}
			return flag3;
		}))
		{
			throw new ArgumentException("Invalid shared quest material costs");
		}
		if ((equipmentSlots & -20) != 0)
		{
			throw new ArgumentException("Invalid equipment slot unlock");
		}
		if (consumed.Select((QuestItemConsumption c) => c.Expected.Instance).Distinct().Count() != consumed.Count || consumed.Any((QuestItemConsumption c) =>
		{
			if (c.Expected.Instance > 0)
			{
				if (c.Expected.Address.Space == 0 && c.Expected.Address.Slot >= 9)
				{
					goto IL_0075;
				}
				if (SqliteAccountCommonItemStore.IsAccountSpace(c.Expected.Address.Space))
				{
					short slot = c.Expected.Address.Slot;
					if (slot >= 0 && slot <= 49)
					{
						goto IL_0075;
					}
				}
			}
			goto IL_009b;
			IL_0075:
			byte[] remainingState2 = c.RemainingState;
			if (remainingState2 == null || remainingState2.Length != 0)
			{
				remainingState2 = c.RemainingState;
				if (remainingState2 != null)
				{
					return remainingState2.Length > 65536;
				}
				return false;
			}
			goto IL_009b;
			IL_009b:
			return true;
		}) || consumed.Select((QuestItemConsumption c) => c.Expected.Instance).Intersect(updates.Select((InventoryStackUpdate u) => u.Before.Instance)).Any())
		{
			throw new ArgumentException("Invalid material consumption plan");
		}
		InventoryStackUpdates.Validate(updates);
		bool flag = level == 0;
		if (!flag)
		{
			bool flag2 = ((quest == 0 || quest == ushort.MaxValue) ? true : false);
			flag = flag2;
		}
		if (flag || response.Length == 0 || rewards.Any((QuestRewardRecord r) =>
		{
			bool flag3 = r.State.Length != 13 || r.Gold < 0 || (r.Gold != 0L && r.Item != 0) || (r.Item == 0 && (object)r.Inventory != null);
			if (!flag3)
			{
				QuestInventoryGrant inventory2 = r.Inventory;
				bool flag4 = (object)inventory2 != null;
				if (flag4)
				{
					bool flag5 = inventory2.Address.Slot < 0;
					if (!flag5)
					{
						int num8 = inventory2.State.Length;
						bool flag6 = ((num8 > 65536 || num8 == 0) ? true : false);
						flag5 = flag6;
					}
					flag4 = flag5 || inventory2.Sockets.Length > 65536 || inventory2.Auxiliary.Length > 65536;
				}
				flag3 = flag4;
			}
			return flag3;
		}))
		{
			throw new ArgumentException("Invalid quest reward transaction");
		}
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.Transaction = sqliteTransaction;
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$id", character);
		sqliteCommand.Parameters.AddWithValue("$quest", quest);
		sqliteCommand.CommandText = "SELECT character_id, account_id, slot, name, name_bytes, job, growth, level, experience, tutorial_completed, awakening, town_id, area_id, town_x, town_y, town_state, equipment_slot_flags, odyssey_created, odyssey_graduated, creation_options, fixed_slot FROM character WHERE character_id=$id AND account_id=$account";
		CharacterRecord characterRecord;
		using (SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader())
		{
			if (!sqliteDataReader.Read())
			{
				return null;
			}
			characterRecord = Read(sqliteDataReader);
		}
		sqliteCommand.CommandText = "SELECT response FROM character_finished_quest WHERE character_id=$id AND quest_id=$quest";
		if (sqliteCommand.ExecuteScalar() is byte[] response2)
		{
			return new QuestFinishResult(characterRecord, response2, FirstDelivery: false);
        }
        if (quest == 23146)
        {
            sqliteCommand.CommandText = "SELECT 1 FROM character_finished_quest f JOIN character c USING(character_id) WHERE c.account_id=$account AND f.quest_id=23146 LIMIT 1";
            if (sqliteCommand.ExecuteScalar() != null) return null;
        }
        if (expectedExperience.HasValue && expectedExperience.Value != characterRecord.Experience) return null;
		sqliteCommand.CommandText = "SELECT remaining FROM character_quest WHERE character_id=$id AND quest_id=$quest";
		if (!(sqliteCommand.ExecuteScalar() is long num) || num != 0L)
		{
			return null;
		}
		if (!Cn110StoryBookStore.Complete(sqliteConnection, sqliteTransaction, account, character, quest, storyBook)) return null;
        if (sharedCosts != null && sharedCosts.Count > 0)
		{
			SqliteAccountMaterialStore.Normalize(sqliteConnection, sqliteTransaction, account);
			foreach (var (num4, num5) in sharedCosts)
			{
				using SqliteCommand sqliteCommand2 = sqliteConnection.CreateCommand();
				sqliteCommand2.Transaction = sqliteTransaction;
				sqliteCommand2.CommandText = "UPDATE account_material SET count=count-$cost WHERE account_id=$account AND item_id=$item AND count>=$cost";
				sqliteCommand2.Parameters.AddWithValue("$account", account);
				sqliteCommand2.Parameters.AddWithValue("$item", num4);
				sqliteCommand2.Parameters.AddWithValue("$cost", num5);
				if (sqliteCommand2.ExecuteNonQuery() != 1)
				{
					return null;
				}
			}
		}
		foreach (QuestItemConsumption item in consumed)
		{
			if (SqliteAccountCommonItemStore.IsAccountSpace(item.Expected.Address.Space))
			{
				if (!SqliteAccountCommonItemStore.Replace(sqliteConnection, sqliteTransaction, account, item.Expected, item.RemainingState))
				{
					return null;
				}
				continue;
			}
			using SqliteCommand sqliteCommand3 = sqliteConnection.CreateCommand();
			sqliteCommand3.Transaction = sqliteTransaction;
			sqliteCommand3.CommandText = ((item.RemainingState == null) ? "DELETE FROM character_item" : "UPDATE character_item SET state=$next") + " WHERE instance_id=$instance AND character_id=$id AND item_id=$item AND space=0 AND slot=$slot\r\n AND state=$state AND sockets=$sockets AND auxiliary=$auxiliary\r\n AND NOT EXISTS(SELECT 1 FROM character_item_appearance WHERE look_instance=$instance OR base_instance=$instance)";
			InventoryItemRecord expected = item.Expected;
			sqliteCommand3.Parameters.AddWithValue("$instance", expected.Instance);
			sqliteCommand3.Parameters.AddWithValue("$id", character);
			sqliteCommand3.Parameters.AddWithValue("$item", expected.Item);
			sqliteCommand3.Parameters.AddWithValue("$slot", expected.Address.Slot);
			sqliteCommand3.Parameters.AddWithValue("$state", expected.State);
			sqliteCommand3.Parameters.AddWithValue("$sockets", expected.Sockets);
			sqliteCommand3.Parameters.AddWithValue("$auxiliary", expected.Auxiliary);
			byte[] remainingState = item.RemainingState;
			if (remainingState != null)
			{
				sqliteCommand3.Parameters.AddWithValue("$next", remainingState);
			}
			if (sqliteCommand3.ExecuteNonQuery() != 1)
			{
				return null;
			}
		}
		if (!InventoryStackUpdates.Apply(sqliteConnection, sqliteTransaction, character, updates))
		{
			return null;
		}
		long num6 = checked(characterRecord.Experience + experience);
		if (level < characterRecord.Level)
		{
			throw new ArgumentException("Quest reward cannot lower character level");
		}
        if (expertJob != null)
        {
            if (rewards.Count != 0 || equipmentSlots != 0)
                throw new ArgumentException("Expert job completion cannot carry other reward rows");
            if (!Cn110ExpertJobStore.Grant(sqliteConnection, sqliteTransaction, character, expertJob)) return null;
        }
		sqliteCommand.CommandText = "INSERT INTO character_finished_quest(character_id,quest_id,response) VALUES($id,$quest,$response)";
		sqliteCommand.Parameters.AddWithValue("$response", response);
		sqliteCommand.ExecuteNonQuery();
        factory.PlayTasks?.Record(sqliteConnection, sqliteTransaction, account, character, PlayGoalR28.Quest);
		for (int num7 = 0; num7 < rewards.Count; num7++)
		{
			using SqliteCommand sqliteCommand4 = sqliteConnection.CreateCommand();
			sqliteCommand4.Transaction = sqliteTransaction;
			sqliteCommand4.CommandText = "INSERT INTO character_quest_reward(character_id,quest_id,ordinal,item_id,state) VALUES($id,$quest,$ordinal,$item,$state)";
			sqliteCommand4.Parameters.AddWithValue("$id", character);
			sqliteCommand4.Parameters.AddWithValue("$quest", quest);
			sqliteCommand4.Parameters.AddWithValue("$ordinal", num7);
			sqliteCommand4.Parameters.AddWithValue("$item", rewards[num7].Item);
			sqliteCommand4.Parameters.AddWithValue("$state", rewards[num7].State);
			sqliteCommand4.ExecuteNonQuery();
			QuestInventoryGrant inventory = rewards[num7].Inventory;
			if ((object)inventory != null)
			{
				string grantKey = ResolveQuestGrantKey(sqliteConnection, sqliteTransaction, character, quest, num7);
				using SqliteCommand sqliteCommand5 = sqliteConnection.CreateCommand();
				sqliteCommand5.Transaction = sqliteTransaction;
				sqliteCommand5.CommandText = "INSERT INTO character_item(character_id,grant_key,item_id,space,slot,state,sockets,auxiliary)\r\nVALUES($id,$key,$item,$space,$slot,$state,$sockets,$auxiliary)";
				sqliteCommand5.Parameters.AddWithValue("$id", character);
				sqliteCommand5.Parameters.AddWithValue("$key", grantKey);
				sqliteCommand5.Parameters.AddWithValue("$item", rewards[num7].Item);
				sqliteCommand5.Parameters.AddWithValue("$space", inventory.Address.Space);
				sqliteCommand5.Parameters.AddWithValue("$slot", inventory.Address.Slot);
				sqliteCommand5.Parameters.AddWithValue("$state", inventory.State);
				sqliteCommand5.Parameters.AddWithValue("$sockets", inventory.Sockets);
				sqliteCommand5.Parameters.AddWithValue("$auxiliary", inventory.Auxiliary);
				sqliteCommand5.ExecuteNonQuery();
			}
			if (rewards[num7].Gold > 0)
			{
				long rewardGold = Math.Min(rewards[num7].Gold, (long)uint.MaxValue);
				using SqliteCommand sqliteCommand6 = sqliteConnection.CreateCommand();
				sqliteCommand6.Transaction = sqliteTransaction;
				sqliteCommand6.CommandText = "INSERT INTO character_wallet(character_id,gold) VALUES($id,$gold) ON CONFLICT(character_id) DO UPDATE SET gold=MIN(4294967295,MIN(4294967295,MAX(0,gold))+$gold)";
				sqliteCommand6.Parameters.AddWithValue("$id", character);
				sqliteCommand6.Parameters.AddWithValue("$gold", rewardGold);
				sqliteCommand6.ExecuteNonQuery();
			}
		}
		SqliteOdysseyStore.ClearGmUncompleted(sqliteConnection, sqliteTransaction, character, quest);
		sqliteCommand.CommandText = "UPDATE character SET experience=$total,level=$level,equipment_slot_flags=equipment_slot_flags|$slots WHERE character_id=$id; DELETE FROM character_quest WHERE character_id=$id AND quest_id=$quest;";
		if (quest == 23146)
            sqliteCommand.CommandText += " DELETE FROM character_quest WHERE quest_id=23146 AND character_id IN (SELECT character_id FROM character WHERE account_id=$account);";
        sqliteCommand.Parameters.AddWithValue("$total", num6);
		sqliteCommand.Parameters.AddWithValue("$level", level);
		sqliteCommand.Parameters.AddWithValue("$slots", equipmentSlots);
		sqliteCommand.ExecuteNonQuery();
		SqliteAccountMaterialStore.Normalize(sqliteConnection, sqliteTransaction, account);
		sqliteTransaction.Commit();
		return new QuestFinishResult(characterRecord with
		{
			Experience = num6,
			Level = level,
			EquipmentSlots = (byte)(characterRecord.EquipmentSlots | equipmentSlots)
		}, response.ToArray(), FirstDelivery: true);
	}

	public QuestSkipResult? SkipQuests(long account, long character, Func<CharacterRecord, IReadOnlyList<uint>, IReadOnlyList<QuestRecord>, IReadOnlyList<ushort>> plan)
        => SkipQuests(account, character, (owner, completed, active, _) => plan(owner, completed, active));

    public QuestSkipResult? SkipQuests(long account, long character,
        Func<CharacterRecord, IReadOnlyList<uint>, IReadOnlyList<QuestRecord>, IReadOnlySet<ushort>, IReadOnlyList<ushort>> plan)
        => SkipQuestsWithMaterials(account, character, null, plan);

    public QuestSkipResult? SkipQuestsWithMaterials(long account, long character,
        Func<CharacterRecord, IReadOnlyList<uint>, IReadOnlyList<QuestRecord>, IReadOnlyList<ushort>, IReadOnlyList<InventoryItemRecord>, QuestSkipMaterialPlan?>? materials,
        Func<CharacterRecord, IReadOnlyList<uint>, IReadOnlyList<QuestRecord>, IReadOnlySet<ushort>, IReadOnlyList<ushort>> plan)
        => PlanQuestSkip(account, character, materials, plan, preview: false);

    // Read the same completed/active/sibling snapshot as the confirmation, with
    // no item allocation or write lock on the preview path.
    public IReadOnlyList<ushort>? PreviewQuestSkip(long account, long character,
        Func<CharacterRecord, IReadOnlyList<uint>, IReadOnlyList<QuestRecord>, IReadOnlySet<ushort>, IReadOnlyList<ushort>> plan)
        => PlanQuestSkip(account, character, null, plan, preview: true)?.Completed;

    private QuestSkipResult? PlanQuestSkip(long account, long character,
        Func<CharacterRecord, IReadOnlyList<uint>, IReadOnlyList<QuestRecord>, IReadOnlyList<ushort>, IReadOnlyList<InventoryItemRecord>, QuestSkipMaterialPlan?>? materials,
        Func<CharacterRecord, IReadOnlyList<uint>, IReadOnlyList<QuestRecord>, IReadOnlySet<ushort>, IReadOnlyList<ushort>> plan, bool preview)
	{
		checked
		{
			using SqliteConnection sqliteConnection = factory.Open();
			using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: preview);
			using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
			sqliteCommand.Transaction = sqliteTransaction;
			sqliteCommand.CommandText = "SELECT character_id, account_id, slot, name, name_bytes, job, growth, level, experience, tutorial_completed, awakening, town_id, area_id, town_x, town_y, town_state, equipment_slot_flags, odyssey_created, odyssey_graduated, creation_options, fixed_slot FROM character WHERE account_id=$account AND character_id=$id";
			sqliteCommand.Parameters.AddWithValue("$account", account);
			sqliteCommand.Parameters.AddWithValue("$id", character);
			CharacterRecord characterRecord;
			using (SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader())
			{
				if (!sqliteDataReader.Read())
				{
					return null;
				}
				characterRecord = Read(sqliteDataReader);
			}
			sqliteCommand.CommandText = "SELECT quest_id FROM character_finished_quest WHERE character_id=$id ORDER BY quest_id";
			List<uint> completed = new List<uint>();
			using (SqliteDataReader sqliteDataReader2 = sqliteCommand.ExecuteReader())
			{
				while (sqliteDataReader2.Read())
				{
					completed.Add((uint)sqliteDataReader2.GetInt64(0));
				}
			}
			sqliteCommand.CommandText = "SELECT quest_id,remaining FROM character_quest WHERE character_id=$id ORDER BY quest_id";
			List<QuestRecord> list = new List<QuestRecord>();
			using (SqliteDataReader sqliteDataReader3 = sqliteCommand.ExecuteReader())
			{
				while (sqliteDataReader3.Read())
				{
					list.Add(new QuestRecord((ushort)sqliteDataReader3.GetInt32(0), (uint)sqliteDataReader3.GetInt64(1)));
				}
			}
			var siblingHistory = new HashSet<ushort>();
            sqliteCommand.CommandText = "SELECT DISTINCT f.quest_id FROM character_finished_quest f JOIN character c USING(character_id) WHERE c.account_id=$account AND c.character_id<>$id AND f.quest_id BETWEEN 1 AND 65534";
            using (var reader = sqliteCommand.ExecuteReader())
                while (reader.Read()) siblingHistory.Add(checked((ushort)reader.GetInt32(0)));
            ushort[] array = (from id in plan(characterRecord, completed, list, siblingHistory).Distinct()
				where !completed.Contains(id)
				select id).ToArray();
			if (array.Any((ushort id) => (id == 0 || id == ushort.MaxValue) ? true : false))
			{
				throw new ArgumentException("Invalid quest skip plan");
			}
			if (preview || array.Length == 0)
			{
				return new QuestSkipResult(characterRecord, array);
			}
			bool inventoryChanged = false;
            if (materials != null)
            {
                var bag = SqliteInventoryStore.ReadPastQuestBag(sqliteConnection, sqliteTransaction, character);
                var grant = materials(characterRecord, completed, list, array, bag);
                if (grant == null || !SqliteInventoryStore.ApplyPastQuestMaterials(sqliteConnection, sqliteTransaction, character, array[0], grant)) return null;
                inventoryChanged = grant.Items.Length != 0 || grant.Updates.Length != 0;
            }
            SqliteParameter sqliteParameter = sqliteCommand.Parameters.Add("$quest", SqliteType.Integer);
			sqliteCommand.Parameters.AddWithValue("$response", Array.Empty<byte>());
			sqliteCommand.CommandText = "INSERT INTO character_finished_quest(character_id,quest_id,response) VALUES($id,$quest,$response);\r\nDELETE FROM character_quest WHERE character_id=$id AND quest_id=$quest;";
			ushort[] array2 = array;
			foreach (ushort num2 in array2)
			{
				sqliteParameter.Value = num2;
				sqliteCommand.ExecuteNonQuery();
			}
			sqliteTransaction.Commit();
			return new QuestSkipResult(characterRecord, array) { InventoryChanged = inventoryChanged };
		}
	}

	public DungeonSettlementResult? SettleDungeon(long account, long character, string run, uint dungeon, Func<CharacterRecord, long, DungeonExperienceGrant> calculate, IReadOnlyList<DungeonQuestProgress> quests, CreatureExperienceGrant? creature = null, AdventureCheckpoint? adventure = null, SubjugationProgress? subjugation = null) =>
        SettleTimedDungeon(null, account, character, run, dungeon, calculate, quests, creature, adventure, subjugation);

    public DungeonSettlementResult? SettleTimedDungeon(Cn110OrdinaryTime? timing, long account, long character, string run, uint dungeon, Func<CharacterRecord, long, DungeonExperienceGrant> calculate, IReadOnlyList<DungeonQuestProgress> quests, CreatureExperienceGrant? creature = null, AdventureCheckpoint? adventure = null, SubjugationProgress? subjugation = null)
	{
		if (!Guid.TryParseExact(run, "N", out var _) || dungeon == 0 || quests.Select((DungeonQuestProgress q) => q.Quest).Distinct().Count() != quests.Count || quests.Any((DungeonQuestProgress q) => q.Expected == 0 || q.Remaining >= q.Expected))
		{
			throw new ArgumentException("Invalid dungeon settlement plan");
		}
		SqliteAdventureStore.Validate(adventure);
		if ((object)adventure != null && (adventure.RunId != run || adventure.ExpectedRevision < 0 || adventure.Closed))
		{
			throw new ArgumentException("Settlement checkpoint must advance the same open run");
		}
		checked
		{
			using SqliteConnection sqliteConnection = factory.Open();
			using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
			using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
			sqliteCommand.Transaction = sqliteTransaction;
			sqliteCommand.Parameters.AddWithValue("$a", account);
			sqliteCommand.Parameters.AddWithValue("$c", character);
			sqliteCommand.Parameters.AddWithValue("$r", run);
			sqliteCommand.Parameters.AddWithValue("$d", dungeon);
			sqliteCommand.CommandText = "SELECT character_id, account_id, slot, name, name_bytes, job, growth, level, experience, tutorial_completed, awakening, town_id, area_id, town_x, town_y, town_state, equipment_slot_flags, odyssey_created, odyssey_graduated, creation_options, fixed_slot FROM character WHERE account_id=$a AND character_id=$c";
			CharacterRecord characterRecord;
			using (SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader())
			{
				if (!sqliteDataReader.Read())
				{
					return null;
				}
				characterRecord = Read(sqliteDataReader);
			}
			sqliteCommand.CommandText = "SELECT dungeon_id,experience FROM character_dungeon_run WHERE character_id=$c AND run_id=$r";
			using (SqliteDataReader sqliteDataReader2 = sqliteCommand.ExecuteReader())
			{
				if (sqliteDataReader2.Read())
				{
					if (sqliteDataReader2.GetInt64(0) != dungeon)
					{
						throw new InvalidOperationException("Run receipt dungeon mismatch");
					}
					return new DungeonSettlementResult(characterRecord, (uint)sqliteDataReader2.GetInt64(1), Applied: false);
				}
			}
			sqliteCommand.CommandText = "SELECT COALESCE(SUM(experience),0) FROM account_explorer_contribution WHERE account_id=$a";
			DungeonExperienceGrant dungeonExperienceGrant = calculate(characterRecord, Convert.ToInt64(sqliteCommand.ExecuteScalar()));
			if (dungeonExperienceGrant.Level < characterRecord.Level)
			{
				throw new ArgumentException("Settlement cannot lower level");
			}
			long num = characterRecord.Experience + dungeonExperienceGrant.Experience;
			foreach (DungeonQuestProgress quest in quests)
			{
				sqliteCommand.Parameters.AddWithValue("$q", quest.Quest);
				sqliteCommand.Parameters.AddWithValue("$old", quest.Expected);
				sqliteCommand.Parameters.AddWithValue("$next", quest.Remaining);
				sqliteCommand.CommandText = "UPDATE character_quest SET remaining=$next WHERE character_id=$c AND quest_id=$q AND remaining=$old";
				if (sqliteCommand.ExecuteNonQuery() != 1)
				{
					return null;
				}
				sqliteCommand.Parameters.RemoveAt("$q");
				sqliteCommand.Parameters.RemoveAt("$old");
				sqliteCommand.Parameters.RemoveAt("$next");
			}
			sqliteCommand.Parameters.AddWithValue("$e", dungeonExperienceGrant.Experience);
			sqliteCommand.Parameters.AddWithValue("$total", num);
			sqliteCommand.Parameters.AddWithValue("$level", dungeonExperienceGrant.Level);
			sqliteCommand.CommandText = "INSERT INTO character_dungeon_run(character_id,run_id,dungeon_id,experience) VALUES($c,$r,$d,$e);\r\nUPDATE character SET experience=$total,level=$level WHERE character_id=$c;";
			sqliteCommand.ExecuteNonQuery();
			timing?.Save(sqliteCommand);
            factory.PlayTasks?.Record(sqliteConnection, sqliteTransaction, account, character, PlayGoalR28.Clear, timing is { Milliseconds: >0 and <=180000 });
            if (timing != null && characterRecord.Level>=115)
                factory.PlayTasks?.RecordMist(sqliteConnection,sqliteTransaction,account,character,
                    FormattableString.Invariant($"dungeon:{dungeon}:{timing.Difficulty}"));
			if (subjugation != null)
            {
                if (!Cn110SubjugationStore.Advance(sqliteConnection, sqliteTransaction, account, character, subjugation)) return null;
                factory.PlayTasks?.RecordSubjugationMist(sqliteConnection, sqliteTransaction, account, character, subjugation);
            }
			if ((object)creature != null && !SqliteCreatureStore.Award(sqliteConnection, sqliteTransaction, account, character, creature))
			{
				return null;
			}
			if ((object)adventure != null && !SqliteAdventureStore.Apply(sqliteConnection, sqliteTransaction, character, adventure))
			{
				return null;
			}
			sqliteTransaction.Commit();
			return new DungeonSettlementResult(characterRecord with
			{
				Experience = num,
				Level = dungeonExperienceGrant.Level
			}, dungeonExperienceGrant.Experience, Applied: true);
		}
	}

	public CharacterRecord? RepairQuestExperience(long account, long character, Func<CharacterRecord, IReadOnlyList<uint>, IReadOnlyList<QuestRecord>, QuestExperienceAdjustment?> plan)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.Transaction = sqliteTransaction;
		sqliteCommand.CommandText = "SELECT character_id, account_id, slot, name, name_bytes, job, growth, level, experience, tutorial_completed, awakening, town_id, area_id, town_x, town_y, town_state, equipment_slot_flags, odyssey_created, odyssey_graduated, creation_options, fixed_slot FROM character WHERE account_id=$account AND character_id=$id";
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$id", character);
		CharacterRecord characterRecord;
		using (SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader())
		{
			if (!sqliteDataReader.Read())
			{
				return null;
			}
			characterRecord = Read(sqliteDataReader);
		}
		sqliteCommand.CommandText = "SELECT quest_id FROM character_finished_quest WHERE character_id=$id";
		List<uint> list = new List<uint>();
		QuestExperienceAdjustment adjustment;
		checked
		{
			using (SqliteDataReader sqliteDataReader2 = sqliteCommand.ExecuteReader())
			{
				while (sqliteDataReader2.Read())
				{
					list.Add((uint)sqliteDataReader2.GetInt64(0));
				}
			}
			sqliteCommand.CommandText = "SELECT quest_id,remaining FROM character_quest WHERE character_id=$id";
			List<QuestRecord> list2 = new List<QuestRecord>();
			using (SqliteDataReader sqliteDataReader3 = sqliteCommand.ExecuteReader())
			{
				while (sqliteDataReader3.Read())
				{
					list2.Add(new QuestRecord((ushort)sqliteDataReader3.GetInt32(0), (uint)sqliteDataReader3.GetInt64(1)));
				}
			}
			adjustment = plan(characterRecord, list, list2);
			if ((object)adjustment == null)
			{
				return characterRecord;
			}
			if (!list.Contains(adjustment.Previous) || list.Contains(adjustment.Next) || list2.Any((QuestRecord q) => q.Id == adjustment.Next) || adjustment.TotalExperience <= characterRecord.Experience || adjustment.Level <= characterRecord.Level)
			{
				throw new InvalidOperationException("Invalid quest experience adjustment");
			}
			sqliteCommand.CommandText = "INSERT OR IGNORE INTO character_reward(character_id,event_key,experience) VALUES($id,$key,$delta)";
			sqliteCommand.Parameters.AddWithValue("$key", $"story-handoff:v1:{adjustment.Next}");
		}
		sqliteCommand.Parameters.AddWithValue("$delta", adjustment.TotalExperience - characterRecord.Experience);
		if (sqliteCommand.ExecuteNonQuery() == 0)
		{
			return characterRecord;
		}
		sqliteCommand.CommandText = "UPDATE character SET experience=$total,level=$level WHERE character_id=$id AND account_id=$account";
		sqliteCommand.Parameters.AddWithValue("$total", adjustment.TotalExperience);
		sqliteCommand.Parameters.AddWithValue("$level", adjustment.Level);
		if (sqliteCommand.ExecuteNonQuery() != 1)
		{
			throw new InvalidOperationException("Quest experience ownership changed");
		}
		sqliteTransaction.Commit();
		return characterRecord with
		{
			Experience = adjustment.TotalExperience,
			Level = adjustment.Level
		};
	}

	private static string ResolveQuestGrantKey(SqliteConnection connection, SqliteTransaction transaction, long character, ushort quest, int ordinal)
	{
		string baseKey = $"quest:{quest}:{ordinal}";
		using SqliteCommand check = connection.CreateCommand();
		check.Transaction = transaction;
		check.CommandText = "SELECT 1 FROM character_item WHERE character_id=$id AND grant_key=$key";
		check.Parameters.AddWithValue("$id", character);
		check.Parameters.AddWithValue("$key", baseKey);
		if (check.ExecuteScalar() == null)
		{
			return baseKey;
		}
		for (int attempt = 1; attempt <= 1024; attempt++)
		{
			string candidate = $"{baseKey}:r{attempt}";
			check.Parameters["$key"].Value = candidate;
			if (check.ExecuteScalar() == null)
			{
				return candidate;
			}
		}
		return $"{baseKey}:r{Guid.NewGuid():N}";
	}
}
