using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class SqliteCharacterStore(SqliteConnectionFactory factory) : ICharacterStore, ICharacterProgressStore, ITutorialFlagStore, ICharacterLocationStore, ICharacterDeletionStore, ICharacterOrderStore, ILeveledTutorialStateRepair
{
	public EndkeeperOmenDelivery? EndkeeperOmenDelivery { get; set; }
	internal const string Columns = "character_id, account_id, slot, name, name_bytes, job, growth, level, experience, tutorial_completed, awakening, town_id, area_id, town_x, town_y, town_state, equipment_slot_flags, odyssey_created, odyssey_graduated, creation_options, fixed_slot";
	private IReadOnlyDictionary<ushort, QuestCyclePolicy> questCyclePolicies = new Dictionary<ushort, QuestCyclePolicy>();
	private IReadOnlyDictionary<ushort, QuestAcceptanceGift> questGifts = new Dictionary<ushort, QuestAcceptanceGift>();

	public void ConfigureQuestGifts(IReadOnlyDictionary<ushort, QuestAcceptanceGift> gifts)
	{
		if (gifts.Any(x => x.Value.GroupScoped != serverGroupQuestIds.Contains(x.Key) || questCyclePolicies.ContainsKey(x.Key)))
			throw new System.IO.InvalidDataException("Invalid one-shot gift scope");
		questGifts = new Dictionary<ushort, QuestAcceptanceGift>(gifts);
	}

	private IReadOnlySet<ushort> serverGroupQuestIds = new HashSet<ushort>();
	private TimeSpan questCycleOffset = TimeSpan.FromHours(8.0);
	private TimeSpan questCycleReset = TimeSpan.FromHours(6.0);
	private TimeProvider questCycleClock = TimeProvider.System;

	public void ConfigureQuestCycles(IReadOnlyDictionary<ushort, QuestCyclePolicy> policies, int utcOffsetMinutes, int resetHour, TimeProvider? clock = null)
	{
		ArgumentNullException.ThrowIfNull(policies);
		if (utcOffsetMinutes is < -840 or > 840 || resetHour is < 0 or > 23)
		{
			throw new ArgumentOutOfRangeException(nameof(utcOffsetMinutes), "Invalid quest game-day clock");
		}
		questCyclePolicies = policies.ToDictionary();
		questCycleOffset = TimeSpan.FromMinutes(utcOffsetMinutes);
		questCycleReset = TimeSpan.FromHours(resetHour);
		questCycleClock = clock ?? TimeProvider.System;
		SeedLegacyDailyCompletions();
	}

	public void ConfigureServerGroupQuests(IReadOnlySet<ushort> questIds)
	{
		ArgumentNullException.ThrowIfNull(questIds);
		if (questIds.Any(static id => id == 0 || id == ushort.MaxValue)) throw new ArgumentException("Invalid server-group quest id", nameof(questIds));
		serverGroupQuestIds = questIds.ToHashSet();
	}

	private string CurrentQuestGameDay()
	{
		return (questCycleClock.GetUtcNow().ToOffset(questCycleOffset) - questCycleReset).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
	}

	private string PermanentCompletionGuard(ushort quest, string characterId = "$id", string accountId = "$account")
	{
		return questCyclePolicies.ContainsKey(quest)
			? string.Empty
			: $"AND NOT EXISTS(SELECT 1 FROM character_finished_quest WHERE character_id={characterId} AND quest_id=$quest) AND NOT EXISTS(SELECT 1 FROM account_finished_quest WHERE account_id={accountId} AND quest_id=$quest)";
	}

	private string DailyCycleGuard(ushort quest)
	{
		return questCyclePolicies.TryGetValue(quest, out QuestCyclePolicy? policy) && policy.Kind == QuestCycleKind.Daily
			? "AND cycle_key=$cycle"
			: string.Empty;
	}

	private static string? GetQuestCycleKey(SqliteConnection connection, SqliteTransaction transaction, long character, ushort quest)
	{
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = "SELECT cycle_key FROM character_quest WHERE character_id=$id AND quest_id=$quest";
		command.Parameters.AddWithValue("$id", character);
		command.Parameters.AddWithValue("$quest", quest);
		return command.ExecuteScalar() as string;
	}

	private void SeedLegacyDailyCompletions()
	{
		KeyValuePair<ushort, QuestCyclePolicy>[] policies = questCyclePolicies.ToArray();
		if (policies.Length == 0) return;
		string cycle = CurrentQuestGameDay();
		using SqliteConnection connection = factory.Open();
		using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
		foreach (var (quest, policy) in policies)
		{
			using (SqliteCommand active = connection.CreateCommand())
			{
				active.Transaction = transaction;
				active.CommandText = "UPDATE character_quest SET cycle_key=$cycle WHERE quest_id=$quest AND cycle_key IS NULL";
				active.Parameters.AddWithValue("$quest", quest);
				active.Parameters.AddWithValue("$cycle", policy.Kind == QuestCycleKind.Daily ? cycle : "legacy:" + questCycleClock.GetUtcNow().ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture));
				active.ExecuteNonQuery();
			}
			if (policy.Kind != QuestCycleKind.Daily) continue;
			if (policy.AccountScoped)
			{
				using SqliteCommand command = connection.CreateCommand();
				command.Transaction = transaction;
				command.CommandText = "INSERT OR IGNORE INTO account_quest_cycle_completion(account_id,quest_id,cycle_key,completed_by_character,response,completed_at)\r\nSELECT f.account_id,$quest,$cycle,0,f.response,$now FROM account_finished_quest f WHERE f.quest_id=$quest\r\nAND NOT EXISTS(SELECT 1 FROM account_quest_cycle_completion old WHERE old.account_id=f.account_id AND old.quest_id=$quest);\r\nINSERT OR IGNORE INTO account_quest_cycle_completion(account_id,quest_id,cycle_key,completed_by_character,response,completed_at)\r\nSELECT c.account_id,$quest,$cycle,c.character_id,f.response,$now FROM character_finished_quest f JOIN character c USING(character_id) WHERE f.quest_id=$quest\r\nAND NOT EXISTS(SELECT 1 FROM account_finished_quest old WHERE old.account_id=c.account_id AND old.quest_id=$quest)\r\nAND c.character_id=(SELECT MIN(c2.character_id) FROM character_finished_quest f2 JOIN character c2 USING(character_id) WHERE c2.account_id=c.account_id AND f2.quest_id=$quest)\r\nAND NOT EXISTS(SELECT 1 FROM account_quest_cycle_completion old WHERE old.account_id=c.account_id AND old.quest_id=$quest)";
				command.Parameters.AddWithValue("$quest", quest);
				command.Parameters.AddWithValue("$cycle", cycle);
				command.Parameters.AddWithValue("$now", questCycleClock.GetUtcNow().ToUnixTimeSeconds());
				command.ExecuteNonQuery();
			}
			else
			{
				using SqliteCommand command = connection.CreateCommand();
				command.Transaction = transaction;
				command.CommandText = "INSERT OR IGNORE INTO character_quest_cycle_completion(character_id,quest_id,cycle_key,response,completed_at)\r\nSELECT f.character_id,$quest,$cycle,f.response,$now FROM character_finished_quest f WHERE f.quest_id=$quest\r\nAND NOT EXISTS(SELECT 1 FROM character_quest_cycle_completion old WHERE old.character_id=f.character_id AND old.quest_id=$quest)";
				command.Parameters.AddWithValue("$quest", quest);
				command.Parameters.AddWithValue("$cycle", cycle);
				command.Parameters.AddWithValue("$now", questCycleClock.GetUtcNow().ToUnixTimeSeconds());
				command.ExecuteNonQuery();
			}
		}
		transaction.Commit();
	}

	public CharacterRecord? RepairLegacyTutorialGate(long accountId, long characterId)
	{
		using SqliteConnection connection = factory.Open();
		using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = "SELECT " + Columns + " FROM character WHERE account_id=$account AND character_id=$id";
		command.Parameters.AddWithValue("$account", accountId);
		command.Parameters.AddWithValue("$id", characterId);
		CharacterRecord character;
		using (SqliteDataReader reader = command.ExecuteReader())
		{
			if (!reader.Read())
			{
				return null;
			}
			character = Read(reader);
		}

		if (character.TutorialCompleted || character.Level <= 2 || character.CreatedAsOdyssey)
		{
			return character;
		}

		command.Parameters.Clear();
		command.CommandText = "UPDATE character SET tutorial_completed=1 WHERE account_id=$account AND character_id=$id AND level>2 AND tutorial_completed=0 AND odyssey_created=0";
		command.Parameters.AddWithValue("$account", accountId);
		command.Parameters.AddWithValue("$id", characterId);
		if (command.ExecuteNonQuery() != 1)
		{
			return character;
		}
		transaction.Commit();
		return character with { TutorialCompleted = true };
	}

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
		if (flag > 101)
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
		=> SaveLocationObserved(accountId,characterId,location,previousVillage,null);

#nullable enable
	public bool SaveLocationObserved(long accountId,long characterId,CharacterLocation location,CharacterLocation? previousVillage,
		Action<SqliteConnection,SqliteTransaction>? onSaved)
#nullable restore
	{
		using SqliteConnection connection = factory.Open();
		using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
		if (!WriteLocation(connection, transaction, accountId, characterId, location, previousVillage))
			return false;
		onSaved?.Invoke(connection,transaction);
		transaction.Commit();
		return true;
	}

	// A settled ordinary run can return directly without first issuing C72.
	// A channel with a transient town has no persistent location to update.
	public bool CloseSettlementAndSaveLocation(long accountId, long characterId, AdventureCheckpoint checkpoint, CharacterLocation? destination)
	{
		ArgumentNullException.ThrowIfNull(checkpoint);
		SqliteAdventureStore.Validate(checkpoint);
		if (!checkpoint.Closed || checkpoint.ExpectedRevision < 0)
			throw new ArgumentException("Closing an existing settlement requires its committed revision", nameof(checkpoint));
		using SqliteConnection connection = factory.Open();
		using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
		using SqliteCommand owner = connection.CreateCommand();
		owner.Transaction = transaction;
		owner.CommandText = "SELECT EXISTS(SELECT 1 FROM character WHERE account_id=$account AND character_id=$character)";
		owner.Parameters.AddWithValue("$account", accountId);
		owner.Parameters.AddWithValue("$character", characterId);
		if (Convert.ToInt32(owner.ExecuteScalar()) != 1)
			return false;
		// C72 may already have closed this exact snapshot. Never close a different
		// run, a newer card claim, or a stale snapshot with the same run id.
		if (!SqliteAdventureStore.Apply(connection, transaction, characterId, checkpoint)
			&& !(checkpoint.ExpectedRevision > 0 && SqliteAdventureStore.Matches(connection, transaction, characterId,
				checkpoint with { ExpectedRevision = checkpoint.ExpectedRevision - 1 })))
			return false;
		if (destination is CharacterLocation location && !WriteLocation(connection, transaction, accountId, characterId, location, null))
			return false;
		transaction.Commit();
		return true;
	}

	private static bool WriteLocation(SqliteConnection sqliteConnection, SqliteTransaction sqliteTransaction, long accountId, long characterId, CharacterLocation location, CharacterLocation? previousVillage)
	{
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
			sqliteCommand.CommandText = "INSERT INTO character_previous_village VALUES($character,$town,$area,$x,$y,$state)\r\nON CONFLICT(character_id) DO UPDATE SET town_id=excluded.town_id,area_id=excluded.area_id,\r\n    x=excluded.x,y=excluded.y,state=excluded.state;";
			sqliteCommand.Parameters["$town"].Value = valueOrDefault.TownId;
			sqliteCommand.Parameters["$area"].Value = valueOrDefault.AreaId;
			sqliteCommand.Parameters["$x"].Value = valueOrDefault.X;
			sqliteCommand.Parameters["$y"].Value = valueOrDefault.Y;
			sqliteCommand.Parameters["$state"].Value = valueOrDefault.State;
			sqliteCommand.ExecuteNonQuery();
		}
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
		=> AcceptQuestCore(account, character, null, quest, remaining);

	public bool AcceptQuest(long account, long character, byte serverGroup, ushort quest, uint remaining)
		=> AcceptQuestCore(account, character, serverGroup, quest, remaining);

	private bool AcceptQuestCore(long account, long character, byte? serverGroup, ushort quest, uint remaining)
	{
		if ((quest == 0 || quest == ushort.MaxValue) ? true : false)
		{
			throw new ArgumentOutOfRangeException("quest");
		}
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction transaction = sqliteConnection.BeginTransaction(deferred: false);
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.Transaction = transaction;
		string currentCycle = CurrentQuestGameDay();
		QuestCyclePolicy? cyclePolicy = questCyclePolicies.GetValueOrDefault(quest);
		string? cycleKey = cyclePolicy?.Kind switch
		{
			QuestCycleKind.Daily => currentCycle,
			QuestCycleKind.Repeatable => Guid.NewGuid().ToString("N"),
			_ => null
		};
		if (cyclePolicy?.Kind == QuestCycleKind.Daily)
		{
			using SqliteCommand expire = sqliteConnection.CreateCommand();
			expire.Transaction = transaction;
			expire.CommandText = "DELETE FROM character_quest WHERE character_id=$id AND quest_id=$quest AND cycle_key IS NOT $cycle; DELETE FROM character_quest_answer WHERE character_id=$id AND quest_id=$quest AND NOT EXISTS(SELECT 1 FROM character_quest WHERE character_id=$id AND quest_id=$quest); DELETE FROM character_quest_event WHERE character_id=$id AND quest_id=$quest AND NOT EXISTS(SELECT 1 FROM character_quest WHERE character_id=$id AND quest_id=$quest)";
			expire.Parameters.AddWithValue("$id", character);
			expire.Parameters.AddWithValue("$quest", quest);
			expire.Parameters.AddWithValue("$cycle", cycleKey!);
			expire.ExecuteNonQuery();
		}
		// ActiveQuests hides past daily rows, but the persisted capacity check counts them.
		// Retire only other expired daily tasks; retain the target's existing cycle policy.
		RetireOtherExpiredDailyQuests(sqliteConnection, transaction, account, character, quest, currentCycle);
		if (serverGroup.HasValue)
			RetireOtherExpiredGroupDailyQuests(sqliteConnection, transaction, account, character, serverGroup.Value, quest, currentCycle);
		// C31 receives one combined active list for this channel/server group.
		// Keep legacy non-channel callers unscoped; never count another group.
		string scopedCount = serverGroup.HasValue
			? " + (SELECT count(*) FROM server_group_quest_active WHERE character_id=$id AND account_id=$account AND server_group=$group)"
			: "";
		string completedGuard = cyclePolicy switch
		{
			{ Kind: QuestCycleKind.Daily, AccountScoped: true } => "AND NOT EXISTS(SELECT 1 FROM account_quest_cycle_completion WHERE account_id=$account AND quest_id=$quest AND cycle_key=$cycle)",
			{ Kind: QuestCycleKind.Daily } => "AND NOT EXISTS(SELECT 1 FROM character_quest_cycle_completion WHERE character_id=$id AND quest_id=$quest AND cycle_key=$cycle)",
			{ Kind: QuestCycleKind.Repeatable } => "",
			_ => "AND NOT EXISTS(SELECT 1 FROM character_finished_quest WHERE character_id=$id AND quest_id=$quest) AND NOT EXISTS(SELECT 1 FROM account_finished_quest WHERE account_id=$account AND quest_id=$quest)"
		};
		sqliteCommand.CommandText = $"INSERT INTO character_quest(character_id,quest_id,remaining,cycle_key)\r\nSELECT character_id,$quest,$remaining,$cycle FROM character\r\nWHERE character_id=$id AND account_id=$account AND level>=2 AND tutorial_completed=1\r\n{completedGuard}\r\nAND ((SELECT count(*) FROM character_quest WHERE character_id=$id){scopedCount}<30\r\n    OR EXISTS(SELECT 1 FROM character_quest WHERE character_id=$id AND quest_id=$quest))\r\nON CONFLICT(character_id,quest_id) DO UPDATE SET remaining=character_quest.remaining";
		if (serverGroup.HasValue) sqliteCommand.Parameters.AddWithValue("$group", serverGroup.Value);
		sqliteCommand.Parameters.AddWithValue("$quest", quest);
		sqliteCommand.Parameters.AddWithValue("$remaining", remaining);
		sqliteCommand.Parameters.AddWithValue("$cycle", (object?)cycleKey ?? DBNull.Value);
		sqliteCommand.Parameters.AddWithValue("$id", character);
		sqliteCommand.Parameters.AddWithValue("$account", account);
		bool accepted = sqliteCommand.ExecuteNonQuery() == 1;
		if (accepted && questGifts.TryGetValue(quest, out var gift))
			accepted = gift.Apply(sqliteConnection, transaction, account, character, quest, null);
		if (accepted) transaction.Commit();
		return accepted;
	}

	private void RetireOtherExpiredDailyQuests(SqliteConnection connection, SqliteTransaction transaction, long account, long character, ushort targetQuest, string cycle)
	{
		using SqliteCommand query = connection.CreateCommand();
		query.Transaction = transaction;
		query.CommandText = "SELECT q.quest_id FROM character_quest q JOIN character c USING(character_id) WHERE c.character_id=$id AND c.account_id=$account AND c.level>=2 AND c.tutorial_completed=1 AND q.quest_id<>$target AND q.cycle_key IS NOT $cycle";
		query.Parameters.AddWithValue("$id", character);
		query.Parameters.AddWithValue("$account", account);
		query.Parameters.AddWithValue("$target", targetQuest);
		query.Parameters.AddWithValue("$cycle", cycle);
		List<ushort> expired = new();
		using (SqliteDataReader reader = query.ExecuteReader())
		{
			while (reader.Read())
			{
				ushort id = checked((ushort)reader.GetInt32(0));
				if (questCyclePolicies.TryGetValue(id, out QuestCyclePolicy? policy) && policy.Kind == QuestCycleKind.Daily)
					expired.Add(id);
			}
		}
		foreach (ushort id in expired)
		{
			using SqliteCommand retire = connection.CreateCommand();
			retire.Transaction = transaction;
			retire.CommandText = "DELETE FROM character_quest_answer WHERE character_id=$id AND quest_id=$quest; DELETE FROM character_quest_event WHERE character_id=$id AND quest_id=$quest; DELETE FROM character_quest WHERE character_id=$id AND quest_id=$quest";
			retire.Parameters.AddWithValue("$id", character);
			retire.Parameters.AddWithValue("$quest", id);
			retire.ExecuteNonQuery();
		}
	}

	public IReadOnlyList<QuestRecord> ActiveQuests(long account, long character)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT q.quest_id,q.remaining,q.cycle_key FROM character_quest q JOIN character c USING(character_id) WHERE c.account_id=$account AND c.character_id=$id ORDER BY q.quest_id";
		sqliteCommand.Parameters.AddWithValue("$id", character);
		sqliteCommand.Parameters.AddWithValue("$account", account);
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		List<QuestRecord> list = new List<QuestRecord>();
		while (sqliteDataReader.Read())
		{
			ushort id = checked((ushort)sqliteDataReader.GetInt32(0));
			if (serverGroupQuestIds.Contains(id)) continue;
			string? cycleKey = sqliteDataReader.IsDBNull(2) ? null : sqliteDataReader.GetString(2);
			if (questCyclePolicies.TryGetValue(id, out QuestCyclePolicy? policy) && policy.Kind == QuestCycleKind.Daily && cycleKey != CurrentQuestGameDay()) continue;
			list.Add(checked(new QuestRecord(id, (uint)sqliteDataReader.GetInt64(1), cycleKey)));
		}
		return list;
	}

	public IReadOnlyList<QuestRecord> PersistedQuestRows(long account, long character)
	{
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT q.quest_id,q.remaining,q.cycle_key FROM character_quest q JOIN character c USING(character_id) WHERE c.account_id=$account AND c.character_id=$id ORDER BY q.quest_id";
		command.Parameters.AddWithValue("$account", account);
		command.Parameters.AddWithValue("$id", character);
		using SqliteDataReader reader = command.ExecuteReader();
		List<QuestRecord> rows = new List<QuestRecord>();
		while (reader.Read())
		{
			string? cycleKey = reader.IsDBNull(2) ? null : reader.GetString(2);
			rows.Add(new QuestRecord(checked((ushort)reader.GetInt32(0)), checked((uint)reader.GetInt64(1)), cycleKey));
		}
		return rows;
	}

	public bool AcceptGroupQuest(long account, long character, byte serverGroup, ushort quest, uint remaining)
	{
		ValidateGroupQuest(quest);
		AdoptLegacyGroupQuests(account, character, serverGroup, quest);
		using SqliteConnection connection = factory.Open();
		using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		QuestCyclePolicy? policy = questCyclePolicies.GetValueOrDefault(quest);
		string currentCycle = CurrentQuestGameDay();
		string? cycleKey = policy?.Kind switch
		{
			QuestCycleKind.Daily => currentCycle,
			QuestCycleKind.Repeatable => Guid.NewGuid().ToString("N"),
			_ => null
		};
		if (policy?.Kind == QuestCycleKind.Daily)
		{
			using SqliteCommand reset = connection.CreateCommand();
			reset.Transaction = transaction;
			reset.CommandText = "DELETE FROM server_group_quest_active WHERE server_group=$group AND account_id=$account AND character_id=$id AND quest_id=$quest AND cycle_key IS NOT $cycle";
			reset.Parameters.AddWithValue("$group", serverGroup);
			reset.Parameters.AddWithValue("$account", account);
			reset.Parameters.AddWithValue("$id", character);
			reset.Parameters.AddWithValue("$quest", quest);
			reset.Parameters.AddWithValue("$cycle", currentCycle);
			reset.ExecuteNonQuery();
			reset.CommandText = "DELETE FROM server_group_quest_answer WHERE server_group=$group AND character_id=$id AND quest_id=$quest AND NOT EXISTS(SELECT 1 FROM server_group_quest_active WHERE server_group=$group AND character_id=$id AND quest_id=$quest); DELETE FROM server_group_quest_event WHERE server_group=$group AND character_id=$id AND quest_id=$quest AND NOT EXISTS(SELECT 1 FROM server_group_quest_active WHERE server_group=$group AND character_id=$id AND quest_id=$quest); DELETE FROM character_quest_answer WHERE character_id=$id AND quest_id=$quest AND EXISTS(SELECT 1 FROM character_quest WHERE character_id=$id AND quest_id=$quest AND cycle_key IS NOT $cycle); DELETE FROM character_quest_event WHERE character_id=$id AND quest_id=$quest AND EXISTS(SELECT 1 FROM character_quest WHERE character_id=$id AND quest_id=$quest AND cycle_key IS NOT $cycle); DELETE FROM character_quest WHERE character_id=$id AND quest_id=$quest AND cycle_key IS NOT $cycle";
			reset.ExecuteNonQuery();
		}
		RetireOtherExpiredDailyQuests(connection, transaction, account, character, quest, currentCycle);
		RetireOtherExpiredGroupDailyQuests(connection, transaction, account, character, serverGroup, quest, currentCycle);
		string completionGuard = GroupQuestCompletionGuard(policy);
		command.CommandText = $"INSERT INTO server_group_quest_active(server_group,account_id,character_id,quest_id,remaining,cycle_key)\r\nSELECT $group,$account,character_id,$quest,$remaining,$cycle FROM character\r\nWHERE character_id=$id AND account_id=$account AND level>=2 AND tutorial_completed=1\r\n{completionGuard}\r\nAND ((SELECT count(*) FROM character_quest WHERE character_id=$id)+(SELECT count(*) FROM server_group_quest_active WHERE character_id=$id AND server_group=$group)<30\r\n    OR EXISTS(SELECT 1 FROM server_group_quest_active WHERE character_id=$id AND server_group=$group AND quest_id=$quest))\r\nON CONFLICT(server_group,character_id,quest_id) DO UPDATE SET remaining=server_group_quest_active.remaining";
		command.Parameters.AddWithValue("$group", serverGroup);
		command.Parameters.AddWithValue("$account", account);
		command.Parameters.AddWithValue("$id", character);
		command.Parameters.AddWithValue("$quest", quest);
		command.Parameters.AddWithValue("$remaining", remaining);
		command.Parameters.AddWithValue("$cycle", (object?)cycleKey ?? DBNull.Value);
		bool accepted = command.ExecuteNonQuery() == 1;
		if (accepted && questGifts.TryGetValue(quest, out var gift))
			accepted = gift.Apply(connection, transaction, account, character, quest, serverGroup);
		if (accepted) transaction.Commit();
		return accepted;
	}

	private void RetireOtherExpiredGroupDailyQuests(SqliteConnection connection, SqliteTransaction transaction, long account, long character, byte serverGroup, ushort targetQuest, string cycle)
	{
		using SqliteCommand query = connection.CreateCommand();
		query.Transaction = transaction;
		query.CommandText = "SELECT q.quest_id FROM server_group_quest_active q WHERE q.server_group=$group AND q.account_id=$account AND q.character_id=$id AND q.quest_id<>$target AND q.cycle_key IS NOT $cycle";
		query.Parameters.AddWithValue("$group", serverGroup);
		query.Parameters.AddWithValue("$account", account);
		query.Parameters.AddWithValue("$id", character);
		query.Parameters.AddWithValue("$target", targetQuest);
		query.Parameters.AddWithValue("$cycle", cycle);
		List<ushort> expired = new();
		using (SqliteDataReader reader = query.ExecuteReader())
		{
			while (reader.Read())
			{
				ushort id = checked((ushort)reader.GetInt32(0));
				if (questCyclePolicies.TryGetValue(id, out QuestCyclePolicy? policy) && policy.Kind == QuestCycleKind.Daily)
					expired.Add(id);
			}
		}
		foreach (ushort id in expired)
		{
			using SqliteCommand retire = connection.CreateCommand();
			retire.Transaction = transaction;
			retire.CommandText = "DELETE FROM server_group_quest_answer WHERE server_group=$group AND character_id=$id AND quest_id=$quest; DELETE FROM server_group_quest_event WHERE server_group=$group AND character_id=$id AND quest_id=$quest; DELETE FROM server_group_quest_active WHERE server_group=$group AND account_id=$account AND character_id=$id AND quest_id=$quest";
			retire.Parameters.AddWithValue("$group", serverGroup);
			retire.Parameters.AddWithValue("$account", account);
			retire.Parameters.AddWithValue("$id", character);
			retire.Parameters.AddWithValue("$quest", id);
			retire.ExecuteNonQuery();
		}
	}

	public bool AbandonGroupQuest(long account, long character, byte serverGroup, ushort quest)
	{
		ValidateGroupQuest(quest);
		AdoptLegacyGroupQuests(account, character, serverGroup, quest);
		using SqliteConnection connection = factory.Open();
		using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = "DELETE FROM server_group_quest_active WHERE server_group=$group AND account_id=$account AND character_id=$id AND quest_id=$quest; DELETE FROM server_group_quest_answer WHERE server_group=$group AND character_id=$id AND quest_id=$quest; DELETE FROM server_group_quest_event WHERE server_group=$group AND character_id=$id AND quest_id=$quest;";
		command.Parameters.AddWithValue("$group", serverGroup);
		command.Parameters.AddWithValue("$account", account);
		command.Parameters.AddWithValue("$id", character);
		command.Parameters.AddWithValue("$quest", quest);
		bool deleted = command.ExecuteNonQuery() > 0;
		transaction.Commit();
		return deleted;
	}

	public IReadOnlyList<QuestRecord> ActiveGroupQuests(long account, long character, byte serverGroup)
	{
		// Compatibility write: an old unscoped active task binds once to the first selected
		// server group. Its progress and children move together, never as a fake read projection.
		AdoptLegacyGroupQuests(account, character, serverGroup);
		return ReadBoundActiveGroupQuests(account, character, serverGroup);
	}

	/// <summary>Reads current scoped progress without adopting any legacy attempt.</summary>
	public IReadOnlyList<QuestRecord> ReadBoundActiveGroupQuests(long account, long character, byte serverGroup)
	{
		List<QuestRecord> result = ActiveQuests(account, character).ToList();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT q.quest_id,q.remaining,q.cycle_key FROM server_group_quest_active q WHERE q.server_group=$group AND q.account_id=$account AND q.character_id=$id ORDER BY q.quest_id";
		command.Parameters.AddWithValue("$group", serverGroup);
		command.Parameters.AddWithValue("$account", account);
		command.Parameters.AddWithValue("$id", character);
		using SqliteDataReader reader = command.ExecuteReader();
		while (reader.Read())
		{
			ushort id = checked((ushort)reader.GetInt32(0));
			string? cycleKey = reader.IsDBNull(2) ? null : reader.GetString(2);
			if (questCyclePolicies.TryGetValue(id, out QuestCyclePolicy? policy) && policy.Kind == QuestCycleKind.Daily && cycleKey != CurrentQuestGameDay()) continue;
			result.Add(new QuestRecord(id, checked((uint)reader.GetInt64(1)), cycleKey));
		}
		return result.OrderBy(static q => q.Id).ToArray();
	}

	public IReadOnlyList<uint> CompletedGroupQuests(long account, long character, byte serverGroup)
	{
		HashSet<uint> completed = CompletedQuests(account, character).Where(id => id > ushort.MaxValue || !serverGroupQuestIds.Contains((ushort)id)).ToHashSet();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT quest_id FROM character_finished_quest WHERE character_id=$character UNION SELECT quest_id FROM account_finished_quest WHERE account_id=$account AND EXISTS(SELECT 1 FROM character WHERE character_id=$character AND account_id=$account)";
		command.Parameters.AddWithValue("$character", character);
		command.Parameters.AddWithValue("$account", account);
		using (SqliteDataReader legacyReader = command.ExecuteReader())
		{
			while (legacyReader.Read())
			{
				uint id = checked((uint)legacyReader.GetInt32(0));
				if (id <= ushort.MaxValue && serverGroupQuestIds.Contains((ushort)id)
					&& (!questCyclePolicies.TryGetValue((ushort)id, out QuestCyclePolicy? policy) || policy.Kind == QuestCycleKind.Repeatable)) completed.Add(id);
			}
		}
		command.Parameters.Clear();
		string currentCycle = CurrentQuestGameDay();
		command.CommandText = "SELECT quest_id,cycle_key FROM character_quest_cycle_completion WHERE character_id=$character UNION SELECT quest_id,cycle_key FROM account_quest_cycle_completion WHERE account_id=$account";
		command.Parameters.AddWithValue("$character", character);
		command.Parameters.AddWithValue("$account", account);
		using (SqliteDataReader legacyCycleReader = command.ExecuteReader())
		{
			while (legacyCycleReader.Read())
			{
				uint id = checked((uint)legacyCycleReader.GetInt32(0));
				string cycle = legacyCycleReader.GetString(1);
				if (id <= ushort.MaxValue && serverGroupQuestIds.Contains((ushort)id)
					&& (cycle == currentCycle || questCyclePolicies.TryGetValue((ushort)id, out QuestCyclePolicy? policy) && policy.Kind == QuestCycleKind.Repeatable)) completed.Add(id);
			}
		}
		command.Parameters.Clear();
		command.CommandText = "SELECT quest_id,cycle_key FROM server_group_quest_completion WHERE server_group=$group AND account_id=$account AND EXISTS(SELECT 1 FROM character WHERE character_id=$character AND account_id=$account) ORDER BY quest_id,completed_at";
		command.Parameters.AddWithValue("$group", serverGroup);
		command.Parameters.AddWithValue("$account", account);
		command.Parameters.AddWithValue("$character", character);
		using SqliteDataReader reader = command.ExecuteReader();
		while (reader.Read())
		{
			ushort id = checked((ushort)reader.GetInt32(0));
			string cycle = reader.GetString(1);
			if (cycle.Length == 0 || cycle == currentCycle || questCyclePolicies.TryGetValue(id, out QuestCyclePolicy? policy) && policy.Kind == QuestCycleKind.Repeatable)
				completed.Add(id);
		}
		return completed.Order().ToArray();
	}

	public bool CompleteGroupQuestObjective(long account, long character, byte serverGroup, ushort quest)
	{
		ValidateGroupQuest(quest);
		AdoptLegacyGroupQuests(account, character, serverGroup, quest);
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		string dailyGuard = questCyclePolicies.TryGetValue(quest, out QuestCyclePolicy? policy) && policy.Kind == QuestCycleKind.Daily
			? "AND cycle_key=$cycle"
			: string.Empty;
		command.CommandText = $"UPDATE server_group_quest_active SET remaining=0 WHERE server_group=$group AND account_id=$account AND character_id=$id AND quest_id=$quest {dailyGuard}";
		command.Parameters.AddWithValue("$group", serverGroup);
		command.Parameters.AddWithValue("$account", account);
		command.Parameters.AddWithValue("$id", character);
		command.Parameters.AddWithValue("$quest", quest);
		if (dailyGuard.Length != 0) command.Parameters.AddWithValue("$cycle", CurrentQuestGameDay());
		return command.ExecuteNonQuery() == 1;
	}

	public QuestFinishResult? FinishGroupQuest(long account, long character, byte serverGroup, ushort quest, uint experience, byte level, byte[] response, IReadOnlyList<QuestRewardRecord> rewards, IReadOnlyList<QuestItemConsumption>? consumed = null, IReadOnlyList<InventoryStackUpdate>? updates = null, byte equipmentSlots = 0, IReadOnlyDictionary<uint, uint>? sharedCosts = null, int? expertJob = null, CreatureEvolutionChange? evolution = null)
	{
		ValidateGroupQuest(quest);
		ArgumentNullException.ThrowIfNull(response);
		ArgumentNullException.ThrowIfNull(rewards);
		consumed ??= Array.Empty<QuestItemConsumption>();
		updates ??= Array.Empty<InventoryStackUpdate>();
		sharedCosts ??= new Dictionary<uint, uint>();
		if (sharedCosts.Any(static c => !SqliteAccountMaterialStore.Contains(c.Key) || c.Value == 0 || c.Value > int.MaxValue))
			throw new ArgumentException("Invalid shared quest material costs");
		if ((equipmentSlots & -20) != 0) throw new ArgumentException("Invalid equipment slot unlock");
		if (expertJob is < 1 or > 4 || expertJob.HasValue && rewards.Count != 0) throw new ArgumentOutOfRangeException(nameof(expertJob), "Expert job completion cannot carry reward rows");
		if (evolution != null && (evolution.Instance <= 0 || evolution.SourceItem == 0 || evolution.OutputItem == 0 || evolution.SourceItem == evolution.OutputItem || evolution.SourceState.Length != 212 || evolution.OutputState.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(evolution.SourceState.AsSpan(2)) != evolution.SourceItem || BinaryPrimitives.ReadUInt32LittleEndian(evolution.OutputState.AsSpan(2)) != evolution.OutputItem))
			throw new ArgumentException("Invalid creature evolution transaction");
		if (consumed.Select(static c => c.Expected.Instance).Distinct().Count() != consumed.Count || consumed.Any(static c => c.Expected.Instance <= 0 || c.Expected.Address.Space != 0 && !SqliteAccountCommonItemStore.IsAccountSpace(c.Expected.Address.Space) || c.Expected.Address.Space == 0 && c.Expected.Address.Slot < 9 || c.RemainingState != null && c.RemainingState.Length > 65536) || consumed.Select(static c => c.Expected.Instance).Intersect(updates.Select(static u => u.Before.Instance)).Any())
			throw new ArgumentException("Invalid group quest material consumption plan");
		InventoryStackUpdates.Validate(updates);
		if (response.Length == 0 || level == 0 || rewards.Count > 256 || rewards.Any(static reward => reward.State.Length != 13 || reward.Gold < 0 || reward.Gold != 0 && reward.Item != 0 || reward.Item == 0 && reward.Inventory != null))
			throw new ArgumentException("Invalid group quest finish transaction");
		AdoptLegacyGroupQuests(account, character, serverGroup, quest);
		using SqliteConnection connection = factory.Open();
		using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = "SELECT " + Columns + " FROM character WHERE character_id=$id AND account_id=$account";
		command.Parameters.AddWithValue("$account", account);
		command.Parameters.AddWithValue("$id", character);
		CharacterRecord? characterRecord;
		using (SqliteDataReader reader = command.ExecuteReader()) characterRecord = reader.Read() ? Read(reader) : null;
		if (characterRecord == null) return null;
		if (level < characterRecord.Level) throw new ArgumentException("Quest reward cannot lower character level");
		QuestCyclePolicy? cyclePolicy = questCyclePolicies.GetValueOrDefault(quest);
		string? cycleKey = null;
		bool hasActiveAttempt = false;
		command.CommandText = "SELECT cycle_key,remaining FROM server_group_quest_active WHERE server_group=$group AND account_id=$account AND character_id=$id AND quest_id=$quest";
		command.Parameters.AddWithValue("$group", serverGroup);
		command.Parameters.AddWithValue("$quest", quest);
		using (SqliteDataReader active = command.ExecuteReader())
		{
			if (active.Read())
			{
				hasActiveAttempt = true;
				cycleKey = active.IsDBNull(0) ? null : active.GetString(0);
				if (active.GetInt64(1) != 0 || cycleKey == null && cyclePolicy?.Kind == QuestCycleKind.Daily || cyclePolicy?.Kind == QuestCycleKind.Daily && cycleKey != CurrentQuestGameDay()) return null;
			}
		}
		cycleKey ??= cyclePolicy?.Kind == QuestCycleKind.Daily ? CurrentQuestGameDay() : string.Empty;
		command.Parameters.AddWithValue("$cycle", cycleKey);
		command.CommandText = cyclePolicy?.Kind == QuestCycleKind.Repeatable && cycleKey.Length == 0
			? "SELECT response FROM server_group_quest_completion WHERE server_group=$group AND account_id=$account AND quest_id=$quest ORDER BY completed_at DESC LIMIT 1"
			: "SELECT response FROM server_group_quest_completion WHERE server_group=$group AND account_id=$account AND quest_id=$quest AND cycle_key=$cycle";
		if (command.ExecuteScalar() is byte[] priorResponse)
			return new QuestFinishResult(characterRecord, priorResponse, FirstDelivery: false);
		if (!hasActiveAttempt)
		{
			// CompletedGroupQuests already exposes these old receipts. Match that fallback
			// here as a replay only; do not invent a group receipt or apply caller rewards.
			command.CommandText = cyclePolicy?.Kind == QuestCycleKind.Daily
				? "SELECT response FROM character_quest_cycle_completion WHERE character_id=$id AND quest_id=$quest AND cycle_key=$cycle UNION ALL SELECT response FROM account_quest_cycle_completion WHERE account_id=$account AND quest_id=$quest AND cycle_key=$cycle LIMIT 1"
				: "SELECT response FROM character_finished_quest WHERE character_id=$id AND quest_id=$quest UNION ALL SELECT response FROM account_finished_quest WHERE account_id=$account AND quest_id=$quest LIMIT 1";
			if (command.ExecuteScalar() is byte[] legacyResponse)
				return new QuestFinishResult(characterRecord, legacyResponse, FirstDelivery: false);
			if (cyclePolicy?.Kind == QuestCycleKind.Repeatable)
			{
				command.CommandText = "SELECT response FROM character_quest_cycle_completion WHERE character_id=$id AND quest_id=$quest UNION ALL SELECT response FROM account_quest_cycle_completion WHERE account_id=$account AND quest_id=$quest LIMIT 1";
				if (command.ExecuteScalar() is byte[] legacyCycleResponse)
					return new QuestFinishResult(characterRecord, legacyCycleResponse, FirstDelivery: false);
			}
			return null;
		}
		if (sharedCosts.Count > 0)
		{
			SqliteAccountMaterialStore.Normalize(connection, transaction, account);
			foreach (var (item, cost) in sharedCosts)
			{
				using SqliteCommand debit = connection.CreateCommand();
				debit.Transaction = transaction;
				debit.CommandText = "UPDATE account_material SET count=count-$cost WHERE account_id=$account AND item_id=$item AND count>=$cost";
				debit.Parameters.AddWithValue("$account", account);
				debit.Parameters.AddWithValue("$item", item);
				debit.Parameters.AddWithValue("$cost", cost);
				if (debit.ExecuteNonQuery() != 1) return null;
			}
		}
		foreach (QuestItemConsumption material in consumed)
		{
			if (SqliteAccountCommonItemStore.IsAccountSpace(material.Expected.Address.Space))
			{
				if (!SqliteAccountCommonItemStore.Replace(connection, transaction, account, material.Expected, material.RemainingState)) return null;
				continue;
			}
			using SqliteCommand consume = connection.CreateCommand();
			consume.Transaction = transaction;
			consume.CommandText = (material.RemainingState == null ? "DELETE FROM character_item" : "UPDATE character_item SET state=$next") + " WHERE instance_id=$instance AND character_id=$id AND item_id=$item AND space=0 AND slot=$slot AND state=$state AND sockets=$sockets AND auxiliary=$auxiliary AND NOT EXISTS(SELECT 1 FROM character_item_appearance WHERE look_instance=$instance OR base_instance=$instance)";
			consume.Parameters.AddWithValue("$instance", material.Expected.Instance);
			consume.Parameters.AddWithValue("$id", character);
			consume.Parameters.AddWithValue("$item", material.Expected.Item);
			consume.Parameters.AddWithValue("$slot", material.Expected.Address.Slot);
			consume.Parameters.AddWithValue("$state", material.Expected.State);
			consume.Parameters.AddWithValue("$sockets", material.Expected.Sockets);
			consume.Parameters.AddWithValue("$auxiliary", material.Expected.Auxiliary);
			if (material.RemainingState != null) consume.Parameters.AddWithValue("$next", material.RemainingState);
			if (consume.ExecuteNonQuery() != 1) return null;
		}
		if (!InventoryStackUpdates.Apply(connection, transaction, character, updates)) return null;
		if (evolution != null)
		{
			using SqliteCommand evolutionItem = connection.CreateCommand();
			evolutionItem.Transaction = transaction;
			evolutionItem.CommandText = "UPDATE character_item SET item_id=$output,state=$after WHERE character_id=$id AND instance_id=$instance AND item_id=$source AND state=$before AND NOT EXISTS(SELECT 1 FROM character_item_appearance WHERE base_instance=$instance OR look_instance=$instance)";
			evolutionItem.Parameters.AddWithValue("$id", character);
			evolutionItem.Parameters.AddWithValue("$instance", evolution.Instance);
			evolutionItem.Parameters.AddWithValue("$source", evolution.SourceItem);
			evolutionItem.Parameters.AddWithValue("$output", evolution.OutputItem);
			evolutionItem.Parameters.AddWithValue("$before", evolution.SourceState);
			evolutionItem.Parameters.AddWithValue("$after", evolution.OutputState);
			if (evolutionItem.ExecuteNonQuery() != 1) return null;
			using SqliteCommand evolutionState = connection.CreateCommand();
			evolutionState.Transaction = transaction;
			evolutionState.CommandText = "UPDATE item_creature SET item_id=$output,experience=$experience WHERE account_id=$account AND instance_id=$instance AND item_id=$source";
			evolutionState.Parameters.AddWithValue("$account", account);
			evolutionState.Parameters.AddWithValue("$instance", evolution.Instance);
			evolutionState.Parameters.AddWithValue("$source", evolution.SourceItem);
			evolutionState.Parameters.AddWithValue("$output", evolution.OutputItem);
			evolutionState.Parameters.AddWithValue("$experience", evolution.OutputExperience);
			if (evolutionState.ExecuteNonQuery() != 1) return null;
		}
		long totalExperience = checked(characterRecord.Experience + experience);
		command.CommandText = "INSERT INTO server_group_quest_completion(server_group,account_id,quest_id,cycle_key,completed_by_character,response,completed_at) VALUES($group,$account,$quest,$cycle,$id,$response,$now) ON CONFLICT(server_group,account_id,quest_id,cycle_key) DO NOTHING";
		command.Parameters.AddWithValue("$response", response);
		command.Parameters.AddWithValue("$now", questCycleClock.GetUtcNow().ToUnixTimeSeconds());
		if (command.ExecuteNonQuery() != 1) return null;
		for (int ordinal = 0; ordinal < rewards.Count; ordinal++)
		{
			QuestRewardRecord reward = rewards[ordinal];
			using SqliteCommand saveReward = connection.CreateCommand();
			saveReward.Transaction = transaction;
			saveReward.CommandText = "INSERT INTO server_group_quest_reward(server_group,character_id,quest_id,cycle_key,ordinal,item_id,state) VALUES($group,$id,$quest,$cycle,$ordinal,$item,$state)";
			saveReward.Parameters.AddWithValue("$group", serverGroup);
			saveReward.Parameters.AddWithValue("$id", character);
			saveReward.Parameters.AddWithValue("$quest", quest);
			saveReward.Parameters.AddWithValue("$cycle", cycleKey);
			saveReward.Parameters.AddWithValue("$ordinal", ordinal);
			saveReward.Parameters.AddWithValue("$item", reward.Item);
			saveReward.Parameters.AddWithValue("$state", reward.State);
			saveReward.ExecuteNonQuery();
			if (reward.Inventory is QuestInventoryGrant inventory)
			{
				using SqliteCommand grant = connection.CreateCommand();
				grant.Transaction = transaction;
				grant.CommandText = "INSERT INTO character_item(character_id,grant_key,item_id,space,slot,state,sockets,auxiliary) VALUES($id,$key,$item,$space,$slot,$state,$sockets,$auxiliary)";
				grant.Parameters.AddWithValue("$id", character);
				grant.Parameters.AddWithValue("$key", $"group-quest:{serverGroup}:{quest}:{cycleKey}:{ordinal}");
				grant.Parameters.AddWithValue("$item", reward.Item);
				grant.Parameters.AddWithValue("$space", inventory.Address.Space);
				grant.Parameters.AddWithValue("$slot", inventory.Address.Slot);
				grant.Parameters.AddWithValue("$state", inventory.State);
				grant.Parameters.AddWithValue("$sockets", inventory.Sockets);
				grant.Parameters.AddWithValue("$auxiliary", inventory.Auxiliary);
				grant.ExecuteNonQuery();
			}
			if (reward.Gold > 0)
			{
				using SqliteCommand gold = connection.CreateCommand();
				gold.Transaction = transaction;
				gold.CommandText = "INSERT INTO character_wallet(character_id,gold) VALUES($id,$gold) ON CONFLICT(character_id) DO UPDATE SET gold=gold+$gold";
				gold.Parameters.AddWithValue("$id", character);
				gold.Parameters.AddWithValue("$gold", reward.Gold);
				gold.ExecuteNonQuery();
			}
		}
		if (expertJob is int grantedExpertJob)
		{
			using SqliteCommand expert = connection.CreateCommand();
			expert.Transaction = transaction;
			expert.CommandText = "INSERT INTO character_expert_job(character_id,job,level,experience,updated_at) VALUES($id,$job,1,0,$now) ON CONFLICT(character_id) DO UPDATE SET level=MAX(character_expert_job.level,excluded.level),updated_at=excluded.updated_at WHERE character_expert_job.job=excluded.job";
			expert.Parameters.AddWithValue("$id", character);
			expert.Parameters.AddWithValue("$job", grantedExpertJob);
			expert.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
			if (expert.ExecuteNonQuery() != 1) return null;
		}
		command.CommandText = "UPDATE character SET experience=$experience,level=$level,equipment_slot_flags=equipment_slot_flags|$slots WHERE character_id=$id; DELETE FROM server_group_quest_active WHERE server_group=$group AND account_id=$account AND quest_id=$quest; DELETE FROM server_group_quest_answer WHERE server_group=$group AND quest_id=$quest AND character_id IN(SELECT character_id FROM character WHERE account_id=$account); DELETE FROM server_group_quest_event WHERE server_group=$group AND quest_id=$quest AND character_id IN(SELECT character_id FROM character WHERE account_id=$account)";
		command.Parameters.AddWithValue("$experience", totalExperience);
		command.Parameters.AddWithValue("$level", level);
		command.Parameters.AddWithValue("$slots", equipmentSlots);
		command.ExecuteNonQuery();
		SqliteAccountMaterialStore.Normalize(connection, transaction, account);
		transaction.Commit();
		return new QuestFinishResult(characterRecord with { Experience = totalExperience, Level = level, EquipmentSlots = (byte)(characterRecord.EquipmentSlots | equipmentSlots) }, response.ToArray(), FirstDelivery: true);
	}

	public IReadOnlyDictionary<ushort, byte> GroupQuestAnswers(long account, long character, byte serverGroup)
	{
		AdoptLegacyGroupQuests(account, character, serverGroup);
		return ReadBoundGroupQuestAnswers(account, character, serverGroup);
	}

	public IReadOnlyDictionary<ushort, byte> ReadBoundGroupQuestAnswers(long account, long character, byte serverGroup)
	{
		Dictionary<ushort, byte> answers = QuestAnswers(account, character).Where(pair => !serverGroupQuestIds.Contains(pair.Key)).ToDictionary(static pair => pair.Key, static pair => pair.Value);
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT quest_id,answer FROM server_group_quest_answer WHERE server_group=$group AND character_id=$id AND EXISTS(SELECT 1 FROM character WHERE character_id=$id AND account_id=$account)";
		command.Parameters.AddWithValue("$group", serverGroup);
		command.Parameters.AddWithValue("$id", character);
		command.Parameters.AddWithValue("$account", account);
		using SqliteDataReader reader = command.ExecuteReader();
		while (reader.Read()) answers[checked((ushort)reader.GetInt32(0))] = checked((byte)reader.GetInt32(1));
		return answers;
	}

	public bool AnswerGroupQuest(long account, long character, byte serverGroup, ushort quest, byte answer)
	{
		ValidateGroupQuest(quest);
		AdoptLegacyGroupQuests(account, character, serverGroup, quest);
		using SqliteConnection connection = factory.Open();
		using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = "SELECT remaining FROM server_group_quest_active WHERE server_group=$group AND account_id=$account AND character_id=$id AND quest_id=$quest";
		command.Parameters.AddWithValue("$group", serverGroup);
		command.Parameters.AddWithValue("$account", account);
		command.Parameters.AddWithValue("$id", character);
		command.Parameters.AddWithValue("$quest", quest);
		if (command.ExecuteScalar() is not long remaining) return false;
		command.Parameters.AddWithValue("$answer", answer);
		command.CommandText = "SELECT answer FROM server_group_quest_answer WHERE server_group=$group AND character_id=$id AND quest_id=$quest";
		if (command.ExecuteScalar() is long prior) return remaining == 0 && prior == answer;
		if (remaining != 1) return false;
		command.CommandText = "INSERT INTO server_group_quest_answer(server_group,character_id,quest_id,answer) VALUES($group,$id,$quest,$answer); UPDATE server_group_quest_active SET remaining=0 WHERE server_group=$group AND character_id=$id AND quest_id=$quest AND remaining=1";
		command.ExecuteNonQuery();
		transaction.Commit();
		return true;
	}

	public uint? RecordGroupQuestEvent(long account, long character, byte serverGroup, ushort quest, string eventKey, uint required)
	{
		ValidateGroupQuest(quest);
		if (string.IsNullOrWhiteSpace(eventKey) || required == 0) throw new ArgumentException("Invalid quest event");
		AdoptLegacyGroupQuests(account, character, serverGroup, quest);
		using SqliteConnection connection = factory.Open();
		using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = "SELECT remaining,cycle_key FROM server_group_quest_active WHERE server_group=$group AND account_id=$account AND character_id=$id AND quest_id=$quest";
		command.Parameters.AddWithValue("$group", serverGroup);
		command.Parameters.AddWithValue("$account", account);
		command.Parameters.AddWithValue("$id", character);
		command.Parameters.AddWithValue("$quest", quest);
		uint remaining;
		using (SqliteDataReader reader = command.ExecuteReader())
		{
			if (!reader.Read()) return null;
			remaining = checked((uint)reader.GetInt64(0));
			string? cycle = reader.IsDBNull(1) ? null : reader.GetString(1);
			if (questCyclePolicies.TryGetValue(quest, out QuestCyclePolicy? policy) && policy.Kind == QuestCycleKind.Daily && cycle != CurrentQuestGameDay()) return null;
		}
		if (remaining == 0) return 0;
		command.Parameters.AddWithValue("$event", eventKey);
		command.CommandText = "INSERT OR IGNORE INTO server_group_quest_event(server_group,character_id,quest_id,event_key) VALUES($group,$id,$quest,$event)";
		if (command.ExecuteNonQuery() != 1) return remaining;
		uint next = remaining - 1;
		command.Parameters.AddWithValue("$next", next);
		command.Parameters.AddWithValue("$old", remaining);
		command.CommandText = "UPDATE server_group_quest_active SET remaining=$next WHERE server_group=$group AND account_id=$account AND character_id=$id AND quest_id=$quest AND remaining=$old";
		if (command.ExecuteNonQuery() != 1) throw new InvalidOperationException("Group quest progress ownership changed");
		transaction.Commit();
		return next;
	}

	public uint? RecordGroupQuestFlagEvent(long account, long character, byte serverGroup, ushort quest, string eventKey, uint allowed, uint flag)
	{
		ValidateGroupQuest(quest);
		if (string.IsNullOrWhiteSpace(eventKey) || allowed == 0 || flag == 0 || (flag & ~allowed) != 0) throw new ArgumentException("Invalid group quest flag event");
		AdoptLegacyGroupQuests(account, character, serverGroup, quest);
		using SqliteConnection connection = factory.Open();
		using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = "SELECT remaining,cycle_key FROM server_group_quest_active WHERE server_group=$group AND account_id=$account AND character_id=$id AND quest_id=$quest";
		command.Parameters.AddWithValue("$group", serverGroup);
		command.Parameters.AddWithValue("$account", account);
		command.Parameters.AddWithValue("$id", character);
		command.Parameters.AddWithValue("$quest", quest);
		uint remaining;
		using (SqliteDataReader reader = command.ExecuteReader())
		{
			if (!reader.Read()) return null;
			remaining = checked((uint)reader.GetInt64(0));
			string? cycle = reader.IsDBNull(1) ? null : reader.GetString(1);
			if (questCyclePolicies.TryGetValue(quest, out QuestCyclePolicy? policy) && policy.Kind == QuestCycleKind.Daily && cycle != CurrentQuestGameDay()) return null;
		}
		if ((remaining & ~allowed) != 0) return null;
		uint next = remaining & ~flag;
		if (next == remaining) return next;
		command.Parameters.AddWithValue("$event", eventKey);
		command.CommandText = "INSERT OR IGNORE INTO server_group_quest_event(server_group,character_id,quest_id,event_key) VALUES($group,$id,$quest,$event)";
		if (command.ExecuteNonQuery() != 1) return remaining;
		command.Parameters.AddWithValue("$next", next);
		command.Parameters.AddWithValue("$old", remaining);
		command.CommandText = "UPDATE server_group_quest_active SET remaining=$next WHERE server_group=$group AND account_id=$account AND character_id=$id AND quest_id=$quest AND remaining=$old";
		if (command.ExecuteNonQuery() != 1) throw new InvalidOperationException("Group quest progress ownership changed");
		transaction.Commit();
		return next;
	}

	private static string GroupQuestCompletionGuard(QuestCyclePolicy? policy)
	{
		return policy?.Kind switch
		{
			QuestCycleKind.Daily => "AND NOT EXISTS(SELECT 1 FROM server_group_quest_completion WHERE server_group=$group AND account_id=$account AND quest_id=$quest AND cycle_key=$cycle) AND NOT EXISTS(SELECT 1 FROM account_quest_cycle_completion WHERE account_id=$account AND quest_id=$quest AND cycle_key=$cycle) AND NOT EXISTS(SELECT 1 FROM character_quest_cycle_completion old JOIN character c USING(character_id) WHERE c.account_id=$account AND old.quest_id=$quest AND old.cycle_key=$cycle)",
			QuestCycleKind.Repeatable => string.Empty,
			_ => "AND NOT EXISTS(SELECT 1 FROM server_group_quest_completion WHERE server_group=$group AND account_id=$account AND quest_id=$quest AND cycle_key='') AND NOT EXISTS(SELECT 1 FROM account_finished_quest WHERE account_id=$account AND quest_id=$quest) AND NOT EXISTS(SELECT 1 FROM character_finished_quest old JOIN character c USING(character_id) WHERE c.account_id=$account AND old.quest_id=$quest)"
		};
	}

	private void AdoptLegacyGroupQuests(long account, long character, byte serverGroup, ushort? onlyQuest = null)
	{
		if (serverGroupQuestIds.Count == 0) return;
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.Parameters.AddWithValue("$account", account);
		command.Parameters.AddWithValue("$id", character);
		command.Parameters.AddWithValue("$only", onlyQuest.GetValueOrDefault());
		command.CommandText = "SELECT q.quest_id FROM character_quest q JOIN character c USING(character_id) WHERE c.account_id=$account AND c.character_id=$id AND ($only=0 OR q.quest_id=$only)";
		List<ushort> candidates = new List<ushort>();
		using (SqliteDataReader reader = command.ExecuteReader())
		{
			while (reader.Read())
			{
				ushort id = checked((ushort)reader.GetInt32(0));
				if (serverGroupQuestIds.Contains(id)) candidates.Add(id);
			}
		}
		if (candidates.Count == 0) return;
		// The immediate transaction owns the actual source rows before copying children.
		// A concurrent connection selecting another group must re-read after this commit.
		using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
		command.Transaction = transaction;
		command.Parameters.AddWithValue("$group", serverGroup);
		command.Parameters.AddWithValue("$quest", 0);
		command.Parameters.AddWithValue("$remaining", 0L);
		command.Parameters.AddWithValue("$cycle", DBNull.Value);
		foreach (ushort quest in candidates)
		{
			command.Parameters["$quest"].Value = quest;
			command.CommandText = "SELECT q.remaining,q.cycle_key FROM character_quest q JOIN character c USING(character_id) WHERE c.account_id=$account AND c.character_id=$id AND q.quest_id=$quest";
			long remaining;
			string? cycle;
			using (SqliteDataReader reader = command.ExecuteReader())
			{
				if (!reader.Read()) continue;
				remaining = reader.GetInt64(0);
				cycle = reader.IsDBNull(1) ? null : reader.GetString(1);
			}
			QuestCyclePolicy? policy = questCyclePolicies.GetValueOrDefault(quest);
			if (policy?.Kind == QuestCycleKind.Daily && cycle != CurrentQuestGameDay()) continue;
			command.Parameters["$cycle"].Value = (object?)cycle ?? DBNull.Value;
			command.CommandText = "SELECT 1 FROM character WHERE account_id=$account AND character_id=$id " + GroupQuestCompletionGuard(policy);
			if (command.ExecuteScalar() == null) continue;
			command.CommandText = "SELECT 1 FROM server_group_quest_active WHERE character_id=$id AND quest_id=$quest LIMIT 1";
			if (command.ExecuteScalar() != null)
				throw new InvalidOperationException("Legacy group quest conflicts with an existing scoped attempt; progress was not moved");
			command.Parameters["$remaining"].Value = remaining;
			command.CommandText = "INSERT INTO server_group_quest_active(server_group,account_id,character_id,quest_id,remaining,cycle_key) VALUES($group,$account,$id,$quest,$remaining,$cycle)";
			command.ExecuteNonQuery();
			command.CommandText = "INSERT INTO server_group_quest_answer(server_group,character_id,quest_id,answer) SELECT $group,character_id,quest_id,answer FROM character_quest_answer WHERE character_id=$id AND quest_id=$quest; INSERT INTO server_group_quest_event(server_group,character_id,quest_id,event_key) SELECT $group,character_id,quest_id,event_key FROM character_quest_event WHERE character_id=$id AND quest_id=$quest; DELETE FROM character_quest_answer WHERE character_id=$id AND quest_id=$quest; DELETE FROM character_quest_event WHERE character_id=$id AND quest_id=$quest";
			command.ExecuteNonQuery();
			command.CommandText = "DELETE FROM character_quest WHERE character_id=$id AND quest_id=$quest";
			if (command.ExecuteNonQuery() != 1) throw new InvalidOperationException("Legacy group quest ownership changed");
		}
		transaction.Commit();
	}

	private void ValidateGroupQuest(ushort quest)
	{
		if (quest == 0 || quest == ushort.MaxValue || !serverGroupQuestIds.Contains(quest)) throw new ArgumentOutOfRangeException(nameof(quest), "Quest is not configured as server-group-scoped");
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

	/// <summary>
	/// 放弃副职业：删除该角色的 <c>character_expert_job</c> 行（C2S 239 空体请求的落库侧）。
	/// 返回是否确实删掉了一行。
	/// </summary>
	public bool DeleteExpertJob(long accountId, long characterId)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "DELETE FROM character_expert_job WHERE character_id=$id AND EXISTS(SELECT 1 FROM character c WHERE c.character_id=$id AND c.account_id=$account)";
		sqliteCommand.Parameters.AddWithValue("$account", accountId);
		sqliteCommand.Parameters.AddWithValue("$id", characterId);
		return sqliteCommand.ExecuteNonQuery() > 0;
	}

	/// <summary>
	/// Applies current-PVF abandon rules and captures the post-debit wallet in one
	/// writer transaction. Selection checks bracket all durable changes.
	/// </summary>
	public ExpertJobAbandonResult AbandonExpertJobWithBalance(long accountId, long characterId,
		Func<byte, ExpertJobAbandonRules?> resolveRules, Action? ensureCurrentSelection = null)
	{
		ArgumentNullException.ThrowIfNull(resolveRules);
		using SqliteConnection connection = factory.Open();
		using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
		ensureCurrentSelection?.Invoke();
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.Parameters.AddWithValue("$account", accountId);
		command.Parameters.AddWithValue("$id", characterId);
		command.CommandText = "SELECT COALESCE(w.gold,0),e.job FROM character c LEFT JOIN character_wallet w USING(character_id) LEFT JOIN character_expert_job e USING(character_id) WHERE c.account_id=$account AND c.character_id=$id";
		uint gold;
		byte? job;
		using (SqliteDataReader reader = command.ExecuteReader())
		{
			if (!reader.Read()) return new(ExpertJobAbandonStatus.NotOwned);
			gold = checked((uint)reader.GetInt64(0));
			job = reader.IsDBNull(1) ? null : checked((byte)reader.GetInt32(1));
		}
		if (!job.HasValue)
		{
			ensureCurrentSelection?.Invoke();
			transaction.Commit();
			return new(ExpertJobAbandonStatus.AlreadyAbsent, gold);
		}
		ExpertJobAbandonRules? rules = resolveRules(job.Value);
		if (rules is null || rules.Cost == 0) return new(ExpertJobAbandonStatus.RulesUnavailable, gold);
		if (gold < rules.Cost) return new(ExpertJobAbandonStatus.InsufficientGold, gold, rules.Cost);
		bool HasTable(string table)
		{
			command.CommandText = "SELECT count(*) FROM sqlite_master WHERE type='table' AND name=$table";
			command.Parameters.AddWithValue("$table", table);
			bool exists = Convert.ToInt32(command.ExecuteScalar()) != 0;
			command.Parameters.RemoveAt("$table");
			return exists;
		}
		bool shops = HasTable("cn115_expert_shop");
		if (shops)
		{
			command.CommandText = "SELECT count(*) FROM cn115_expert_shop WHERE character_id=$id AND is_open<>0";
			if (Convert.ToInt32(command.ExecuteScalar()) != 0) return new(ExpertJobAbandonStatus.ShopOpen, gold, rules.Cost);
		}
		command.Parameters.AddWithValue("$cost", rules.Cost);
		command.CommandText = "UPDATE character_wallet SET gold=gold-$cost WHERE character_id=$id AND gold>=$cost";
		if (command.ExecuteNonQuery() != 1) return new(ExpertJobAbandonStatus.InsufficientGold, gold, rules.Cost);
		command.CommandText = "DELETE FROM character_expert_job WHERE character_id=$id";
		if (command.ExecuteNonQuery() != 1) throw new System.IO.InvalidDataException("Profession changed inside the abandon writer transaction");
		command.Parameters.AddWithValue("$quest", 0);
		string[] attemptTables = new[] { "character_quest_event", "server_group_quest_active", "server_group_quest_answer", "server_group_quest_event" }.Where(HasTable).ToArray();
		foreach (uint quest in rules.ClearQuestIds.Distinct())
		{
			command.Parameters["$quest"].Value = quest;
			command.CommandText = "DELETE FROM character_quest WHERE character_id=$id AND quest_id=$quest; DELETE FROM character_finished_quest WHERE character_id=$id AND quest_id=$quest; DELETE FROM character_quest_answer WHERE character_id=$id AND quest_id=$quest";
			command.ExecuteNonQuery();
            foreach (string table in attemptTables)
            {
                command.CommandText = "DELETE FROM " + table + " WHERE character_id=$id AND quest_id=$quest";
                command.ExecuteNonQuery();
            }
		}
		command.Parameters.RemoveAt("$quest");
		command.Parameters.AddWithValue("$item", 0);
		foreach (uint item in rules.DeleteItemIds.Distinct())
		{
			command.Parameters["$item"].Value = item;
			command.CommandText = "DELETE FROM character_item WHERE character_id=$id AND item_id=$item";
			command.ExecuteNonQuery();
		}
		command.Parameters.RemoveAt("$item");
		var removedSkills = rules.SkillIds.ToHashSet();
		if (removedSkills.Count != 0)
		{
			command.CommandText = "SELECT state FROM character_skill_state WHERE character_id=$id";
			if (command.ExecuteScalar() is string state)
			{
				SkillPageRecord[] pages = System.Text.Json.JsonSerializer.Deserialize<SkillPageRecord[]>(state)
					?? throw new System.IO.InvalidDataException("Invalid saved abandon skill state");
				byte[] ClearOptions(byte[] bytes, int width)
				{
					byte[] result = bytes.ToArray();
					if (result.Length % width != 0) throw new System.IO.InvalidDataException("Invalid saved skill options");
					for (int i = 0; i < result.Length; i += width)
						if (removedSkills.Contains(BinaryPrimitives.ReadUInt16LittleEndian(result.AsSpan(i, 2))))
						{
							Array.Clear(result, i, width);
							result[i + 2] = 3;
							result[i + width - 1] = width == 8 ? (byte)1 : (byte)2;
						}
					return result;
				}
				pages = pages.Select(page => page with
				{
					Skills = page.Skills.Where(skill => !removedSkills.Contains(skill.Id)).ToArray(),
					Enhancement = ClearOptions(page.Enhancement, 7),
					Evolution = ClearOptions(page.Evolution, 8),
					Commands = page.Commands?.Where(pair => !removedSkills.Contains(pair.Key)).ToDictionary(pair => pair.Key, pair => pair.Value),
					Combos = page.Combos?.Where(pair => !removedSkills.Contains(pair.Key)).ToDictionary(pair => pair.Key,
						pair => pair.Value.Where(id => !removedSkills.Contains(id)).ToArray())
				}).ToArray();
				command.Parameters.AddWithValue("$state", System.Text.Json.JsonSerializer.Serialize(pages));
				command.CommandText = "UPDATE character_skill_state SET state=$state WHERE character_id=$id";
				command.ExecuteNonQuery();
				command.Parameters.RemoveAt("$state");
			}
			command.Parameters.AddWithValue("$skill", 0);
			foreach (ushort skill in removedSkills)
			{
				command.Parameters["$skill"].Value = skill;
				command.CommandText = "DELETE FROM character_skill_slot WHERE character_id=$id AND skill_id=$skill";
				command.ExecuteNonQuery();
			}
			command.Parameters.RemoveAt("$skill");
		}
		// Operation receipts remain historical. Only current profession runtime rows are removed.
		foreach (string table in new[] { "cn115_expert_machine", "cn115_expert_shop", "cn115_expert_shop_owner" })
			if (HasTable(table))
			{
				command.CommandText = "DELETE FROM " + table + " WHERE character_id=$id";
				command.ExecuteNonQuery();
			}
		ensureCurrentSelection?.Invoke();
		transaction.Commit();
		return new(ExpertJobAbandonStatus.Applied, gold - rules.Cost, rules.Cost);
	}
	/// <summary>
	/// Reads the character's persisted expert-job state for account-scoped login
	/// and character projections. A missing row means no expert job is unlocked.
	/// </summary>
	public CharacterExpertJobRecord? FindExpertJob(long accountId, long characterId)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT e.character_id,e.job,e.level,e.experience,e.updated_at FROM character_expert_job e JOIN character c USING(character_id) WHERE c.account_id=$account AND c.character_id=$id";
		sqliteCommand.Parameters.AddWithValue("$account", accountId);
		sqliteCommand.Parameters.AddWithValue("$id", characterId);
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		if (!sqliteDataReader.Read())
		{
			return null;
		}
		return checked(new CharacterExpertJobRecord(
			sqliteDataReader.GetInt64(0),
			(byte)sqliteDataReader.GetInt32(1),
			(byte)sqliteDataReader.GetInt32(2),
			sqliteDataReader.GetInt64(3),
			sqliteDataReader.GetInt64(4)));
	}

	public bool NameExists(string name)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT EXISTS(SELECT 1 FROM character WHERE name=$name COLLATE NOCASE UNION ALL SELECT 1 FROM released_character_name WHERE name=$name COLLATE NOCASE AND reusable_at>unixepoch())";
		sqliteCommand.Parameters.AddWithValue("$name", name);
		return Convert.ToInt32(sqliteCommand.ExecuteScalar()) != 0;
	}

	public CharacterCreateResult Create(long accountId, string name, byte[] nameBytes, byte job, byte growth, int capacity)
	{
		return Create(accountId, name, nameBytes, job, growth, capacity, Array.Empty<byte>(), odyssey: false, 0, 0);
	}

	public CharacterCreateResult Create(long accountId, string name, byte[] nameBytes, byte job, byte growth, int capacity, byte[] creationOptions, bool odyssey, int maximumActive, int maximumMonthly)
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
		if (flag3 || creationOptions.Length > 32 || (odyssey && (maximumActive < 1 || maximumMonthly < 1)))
		{
			throw new ArgumentException("Invalid local character fields");
		}
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.Transaction = sqliteTransaction;
		DateTimeOffset now = DateTimeOffset.Now;
		if (odyssey)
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
		sqliteCommand.CommandText = "SELECT EXISTS(SELECT 1 FROM character WHERE name=$name COLLATE NOCASE UNION ALL SELECT 1 FROM released_character_name WHERE name=$name COLLATE NOCASE AND reusable_at>unixepoch())";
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
		if (hashSet.Count >= capacity || i >= capacity)
		{
			return new CharacterCreateResult(CharacterCreateOutcome.SlotsFull, null) { RosterCapacityReached = true };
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
		sqliteTransaction.Commit();
		return new CharacterCreateResult(CharacterCreateOutcome.Created, new CharacterRecord(num2, accountId, i, name, nameBytes.ToArray(), job, growth, 1, 0L, TutorialCompleted: false, 0, 38u, 0u, 1677, 222, 5, 0, odyssey, OdysseyGraduated: false, creationOptions.ToArray(), 0));
	}

	public CharacterDeletionResult? Delete(long accountId, byte[] exactName) => DeleteCore(accountId, null, exactName);

	public CharacterDeletionResult? Delete(long accountId, int expectedSlot, byte[] exactName)
	{
		if (expectedSlot < 0 || expectedSlot >= 1024) return null;
		return DeleteCore(accountId, expectedSlot, exactName);
	}

	private CharacterDeletionResult? DeleteCore(long accountId, int? expectedSlot, byte[] exactName)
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
		sqliteCommand.CommandText = "SELECT character_id FROM character WHERE account_id=$account AND name_bytes=$name AND ($expectedSlot IS NULL OR slot=$expectedSlot)";
		sqliteCommand.Parameters.AddWithValue("$account", accountId);
		sqliteCommand.Parameters.AddWithValue("$name", exactName);
		sqliteCommand.Parameters.AddWithValue("$expectedSlot", (object?)expectedSlot ?? DBNull.Value);
		if (!(sqliteCommand.ExecuteScalar() is long num2))
		{
			return null;
		}
		sqliteCommand.Parameters.AddWithValue("$id", num2);
		sqliteCommand.CommandText = "SELECT EXISTS(SELECT 1 FROM special_dungeon_member m JOIN special_dungeon_run r USING(run_id) WHERE m.character_id=$id AND r.closed=0)";
		if (Convert.ToInt32(sqliteCommand.ExecuteScalar()) != 0)
		{
			return null;
		}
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
				list[i] = list[i]with
				{
					Slot = i
				};
			}
		}
		sqliteTransaction.Commit();
		return new CharacterDeletionResult(num2, list);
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
							list[num] = original[num2]with
							{
								FixedSlot = original[num].FixedSlot
							};
							list[num2] = original[num]with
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
							list[num] = original[num]with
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
							bool num4 = keyValuePair.Key == 0;
							KeyValuePair<long, int> keyValuePair2 = (num4 ? dictionary.First() : keyValuePair);
							int num5 = (num4 ? num3 : desired[keyValuePair2.Key].Slot);
							Write(keyValuePair2.Key, "slot", num5);
							occupied.Remove(keyValuePair2.Value);
							occupied.Add(num5);
							if (num4)
							{
								dictionary[keyValuePair2.Key] = num5;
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
				CharacterRecord item = original[num]with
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
		sqliteCommand.CommandText = "SELECT remaining FROM character_quest WHERE character_id=$id AND quest_id=$quest AND EXISTS(SELECT 1 FROM character WHERE character_id=$id AND account_id=$account)\r\n" + DailyCycleGuard(quest);
		if (DailyCycleGuard(quest).Length != 0) sqliteCommand.Parameters.AddWithValue("$cycle", CurrentQuestGameDay());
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
		sqliteCommand.CommandText = "INSERT INTO character_quest_answer VALUES($id,$quest,$answer); UPDATE character_quest SET remaining=0 WHERE character_id=$id AND quest_id=$quest\r\n" + DailyCycleGuard(quest) + ";";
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
		sqliteCommand.CommandText = "SELECT remaining FROM character_quest WHERE character_id=$id AND quest_id=$quest\r\nAND EXISTS(SELECT 1 FROM character WHERE character_id=$id AND account_id=$account)\r\n" + PermanentCompletionGuard(quest) + "\r\n" + DailyCycleGuard(quest);
		if (DailyCycleGuard(quest).Length != 0) sqliteCommand.Parameters.AddWithValue("$cycle", CurrentQuestGameDay());
		if (!(sqliteCommand.ExecuteScalar() is long num) || num < 0 || num > uint.MaxValue || ((uint)(int)num & ~allowed) != 0)
		{
			return null;
		}
		if (questCyclePolicies.TryGetValue(quest, out QuestCyclePolicy? cyclePolicy)
			&& cyclePolicy.Kind == QuestCycleKind.Daily
			&& !string.Equals(GetQuestCycleKey(sqliteConnection, sqliteTransaction, character, quest), CurrentQuestGameDay(), StringComparison.Ordinal))
		{
			return null;
		}
		uint num2 = (uint)(int)num & ~flag;
		if (num2 == (uint)num)
		{
			return num2;
		}
		sqliteCommand.CommandText = "INSERT OR IGNORE INTO character_quest_event VALUES($id,$quest,$event)";
		if (sqliteCommand.ExecuteNonQuery() != 1)
		{
			return (uint)num;
		}
		sqliteCommand.Parameters.AddWithValue("$next", num2);
		sqliteCommand.Parameters.AddWithValue("$saved", num);
		sqliteCommand.CommandText = "UPDATE character_quest SET remaining=$next WHERE character_id=$id AND quest_id=$quest AND remaining=$saved\r\n" + DailyCycleGuard(quest);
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
			sqliteCommand.CommandText = "DELETE FROM character_quest WHERE character_id=$id AND quest_id=$quest\r\nAND EXISTS(SELECT 1 FROM character WHERE character_id=$id AND account_id=$account)\r\n" + PermanentCompletionGuard(quest);
			if (sqliteCommand.ExecuteNonQuery() != 1)
			{
				flag = false;
			}
			else
			{
				sqliteCommand.CommandText = "DELETE FROM character_quest_answer WHERE character_id=$id AND quest_id=$quest";
				sqliteCommand.ExecuteNonQuery();
				sqliteCommand.CommandText = "DELETE FROM character_quest_event WHERE character_id=$id AND quest_id=$quest";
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
		sqliteCommand.CommandText = "SELECT remaining FROM character_quest WHERE character_id=$id AND quest_id=$quest\r\nAND EXISTS(SELECT 1 FROM character WHERE character_id=$id AND account_id=$account)\r\n" + PermanentCompletionGuard(quest) + "\r\n" + DailyCycleGuard(quest);
		if (DailyCycleGuard(quest).Length != 0) sqliteCommand.Parameters.AddWithValue("$cycle", CurrentQuestGameDay());
		if (!(sqliteCommand.ExecuteScalar() is long num))
		{
			return null;
		}
		if (questCyclePolicies.TryGetValue(quest, out QuestCyclePolicy? cyclePolicy)
			&& cyclePolicy.Kind == QuestCycleKind.Daily
			&& !string.Equals(GetQuestCycleKey(sqliteConnection, sqliteTransaction, character, quest), CurrentQuestGameDay(), StringComparison.Ordinal))
		{
			return null;
		}
		if (num == 0L)
		{
			return 0u;
		}
		sqliteCommand.CommandText = "INSERT OR IGNORE INTO character_quest_event VALUES($id,$quest,$event)";
		sqliteCommand.ExecuteNonQuery();
		sqliteCommand.CommandText = "SELECT count(*) FROM character_quest_event WHERE character_id=$id AND quest_id=$quest";
		long num2 = Convert.ToInt64(sqliteCommand.ExecuteScalar());
		uint num3 = (uint)Math.Max(0L, required - num2);
		sqliteCommand.Parameters.AddWithValue("$remaining", num3);
		sqliteCommand.CommandText = "UPDATE character_quest SET remaining=$remaining WHERE character_id=$id AND quest_id=$quest\r\n" + DailyCycleGuard(quest);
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
		if (questCyclePolicies.TryGetValue(quest, out QuestCyclePolicy? cyclePolicy)
			&& cyclePolicy.Kind == QuestCycleKind.Daily
			&& !string.Equals(GetQuestCycleKey(sqliteConnection, sqliteTransaction, character, quest), CurrentQuestGameDay(), StringComparison.Ordinal))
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
		sqliteCommand.CommandText = "UPDATE character SET experience=$total,level=$level WHERE character_id=$id; UPDATE character_quest SET remaining=0 WHERE character_id=$id AND quest_id=$quest" + DailyCycleGuard(quest) + ";";
		if (DailyCycleGuard(quest).Length != 0) sqliteCommand.Parameters.AddWithValue("$cycle", CurrentQuestGameDay());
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
		sqliteCommand.CommandText = "SELECT f.quest_id FROM character_finished_quest f JOIN character c USING(character_id) WHERE c.account_id=$account AND c.character_id=$id\r\nUNION SELECT quest_id FROM account_finished_quest WHERE account_id=$account\r\nAND EXISTS(SELECT 1 FROM character WHERE character_id=$id AND account_id=$account)";
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$id", character);
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		HashSet<uint> completed = new HashSet<uint>();
		while (sqliteDataReader.Read())
		{
			uint id = checked((uint)sqliteDataReader.GetInt32(0));
			if (id <= ushort.MaxValue && serverGroupQuestIds.Contains((ushort)id)) continue;
			if (id > ushort.MaxValue || !questCyclePolicies.TryGetValue((ushort)id, out QuestCyclePolicy? legacyPolicy))
			{
				completed.Add(id);
			}
			else if (legacyPolicy.Kind == QuestCycleKind.Repeatable)
			{
				completed.Add(id);
			}
		}
		sqliteDataReader.Close();
		sqliteCommand.Parameters.Clear();
		sqliteCommand.CommandText = "SELECT quest_id FROM character_quest_cycle_completion WHERE character_id=$id AND cycle_key=$cycle\r\nUNION SELECT quest_id FROM account_quest_cycle_completion WHERE account_id=$account AND cycle_key=$cycle";
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$id", character);
		sqliteCommand.Parameters.AddWithValue("$cycle", CurrentQuestGameDay());
		using (SqliteDataReader cycleReader = sqliteCommand.ExecuteReader())
		{
			while (cycleReader.Read()) completed.Add(checked((uint)cycleReader.GetInt32(0)));
		}
		sqliteDataReader.Close();
		sqliteCommand.Parameters.Clear();
		sqliteCommand.CommandText = "SELECT quest_id FROM character_quest_cycle_completion WHERE character_id=$id UNION SELECT quest_id FROM account_quest_cycle_completion WHERE account_id=$account";
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$id", character);
		using (SqliteDataReader repeatReader = sqliteCommand.ExecuteReader())
		{
			while (repeatReader.Read())
			{
				uint id = checked((uint)repeatReader.GetInt32(0));
				if (id <= ushort.MaxValue && questCyclePolicies.TryGetValue((ushort)id, out QuestCyclePolicy? policy) && policy.Kind == QuestCycleKind.Repeatable)
				{
					completed.Add(id);
				}
			}
		}
		return completed.Order().ToArray();
	}

	/// <summary>Stores an account-shared completed quest after the caller has classified it from PVF.</summary>
	public bool CompleteAccountQuest(long account, long character, ushort quest, byte[] response)
	{
		if (quest == 0 || quest == ushort.MaxValue) throw new ArgumentOutOfRangeException(nameof(quest));
		ArgumentNullException.ThrowIfNull(response);
		using SqliteConnection connection = factory.Open();
		using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = "INSERT INTO account_finished_quest(account_id,quest_id,response)\r\nSELECT $account,$quest,$response WHERE EXISTS(SELECT 1 FROM character WHERE character_id=$character AND account_id=$account)\r\nON CONFLICT(account_id,quest_id) DO NOTHING";
		command.Parameters.AddWithValue("$account", account);
		command.Parameters.AddWithValue("$character", character);
		command.Parameters.AddWithValue("$quest", quest);
		command.Parameters.AddWithValue("$response", response);
		bool applied = command.ExecuteNonQuery() == 1;
		transaction.Commit();
		return applied;
	}

	public bool CompleteQuestObjective(long account, long character, ushort quest)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "UPDATE character_quest SET remaining=0 WHERE character_id=$id AND quest_id=$quest\r\nAND EXISTS(SELECT 1 FROM character WHERE character_id=$id AND account_id=$account)\r\n" + PermanentCompletionGuard(quest) + "\r\n" + DailyCycleGuard(quest);
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$id", character);
		sqliteCommand.Parameters.AddWithValue("$quest", quest);
		if (DailyCycleGuard(quest).Length != 0) sqliteCommand.Parameters.AddWithValue("$cycle", CurrentQuestGameDay());
		return sqliteCommand.ExecuteNonQuery() == 1;
	}

	private static void ClearAccountQuestState(SqliteConnection connection, SqliteTransaction transaction, long account, ushort quest)
	{
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = "DELETE FROM character_quest WHERE quest_id=$quest AND character_id IN(SELECT character_id FROM character WHERE account_id=$account);\r\nDELETE FROM character_quest_answer WHERE quest_id=$quest AND character_id IN(SELECT character_id FROM character WHERE account_id=$account);\r\nDELETE FROM character_quest_event WHERE quest_id=$quest AND character_id IN(SELECT character_id FROM character WHERE account_id=$account)";
		command.Parameters.AddWithValue("$account", account);
		command.Parameters.AddWithValue("$quest", quest);
		command.ExecuteNonQuery();
	}

	public QuestFinishResult? FinishQuest(long account, long character, ushort quest, uint experience, byte level, byte[] response, IReadOnlyList<QuestRewardRecord> rewards, bool accountScoped = false)
	{
		return FinishQuest(account, character, quest, experience, level, response, rewards, Array.Empty<QuestItemConsumption>(), Array.Empty<InventoryStackUpdate>(), accountScoped: accountScoped);
	}

	public QuestFinishResult? FinishQuest(long account, long character, ushort quest, uint experience, byte level, byte[] response, IReadOnlyList<QuestRewardRecord> rewards, IReadOnlyList<QuestItemConsumption> consumed)
	{
		return FinishQuest(account, character, quest, experience, level, response, rewards, consumed, Array.Empty<InventoryStackUpdate>(), 0);
	}

	public QuestFinishResult? FinishQuest(long account, long character, ushort quest, uint experience, byte level, byte[] response, IReadOnlyList<QuestRewardRecord> rewards, QuestMaterialConsumption consumed)
	{
		return FinishQuest(account, character, quest, experience, level, response, rewards, consumed.Items, Array.Empty<InventoryStackUpdate>(), 0, consumed.Shared);
	}

	public QuestFinishResult? FinishQuest(long account, long character, ushort quest, uint experience, byte level, byte[] response, IReadOnlyList<QuestRewardRecord> rewards, IReadOnlyList<QuestItemConsumption> consumed, IReadOnlyList<InventoryStackUpdate> updates, byte equipmentSlots = 0, IReadOnlyDictionary<uint, uint>? sharedCosts = null, int? expertJob = null, CreatureEvolutionChange? evolution = null, bool accountScoped = false, QuestItemFinishUse? itemUse = null)
		=> FinishQuestCore(account, character, quest, experience, level, response, rewards, consumed, updates,
			out _, equipmentSlots, sharedCosts, expertJob, evolution, accountScoped, itemUse);

	// Dedicated narrow result for C507; the existing quest method still returns its original quest response.
	public InventoryUseResult? FinishQuestItem(long account, long character, ushort quest, uint experience, byte level,
		byte[] response, QuestItemConsumption consumed, byte equipmentSlots, QuestItemFinishUse itemUse)
	{
		ArgumentNullException.ThrowIfNull(itemUse);
		_ = FinishQuestCore(account, character, quest, experience, level, response, Array.Empty<QuestRewardRecord>(),
			new[] { consumed }, Array.Empty<InventoryStackUpdate>(), out var receipt, equipmentSlots, itemUse: itemUse);
		return receipt;
	}

	private QuestFinishResult? FinishQuestCore(long account, long character, ushort quest, uint experience, byte level,
		byte[] response, IReadOnlyList<QuestRewardRecord> rewards, IReadOnlyList<QuestItemConsumption> consumed,
		IReadOnlyList<InventoryStackUpdate> updates, out InventoryUseResult? itemReceipt, byte equipmentSlots = 0,
		IReadOnlyDictionary<uint, uint>? sharedCosts = null, int? expertJob = null, CreatureEvolutionChange? evolution = null,
		bool accountScoped = false, QuestItemFinishUse? itemUse = null)
	{
		itemReceipt = null;
		if (itemUse != null)
		{
			QuestItemFinishTransaction.Validate(itemUse, account, character, consumed);
            if (itemUse.AdditionalTargets.Any(t => t.Quest == quest || questCyclePolicies.ContainsKey(t.Quest)
                || serverGroupQuestIds.Contains(t.Quest) || t.AccountScoped))
                throw new ArgumentException("Additional quest-item targets require distinct permanent character-scoped quests");
			if (accountScoped || questCyclePolicies.ContainsKey(quest) || serverGroupQuestIds.Contains(quest))
				throw new ArgumentException("Quest-item completion requires a permanent character-scoped quest");
		}
		if (sharedCosts != null && sharedCosts.Any(delegate(KeyValuePair<uint, uint> c)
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
		if (expertJob is < 1 or > 4)
		{
			throw new ArgumentOutOfRangeException(nameof(expertJob), "Expert job must be 1..4");
		}
		if (expertJob.HasValue && rewards.Count != 0)
		{
			throw new ArgumentException("Expert job completion cannot carry reward rows");
		}
		if (evolution != null)
		{
			if (evolution.Instance <= 0 || evolution.SourceItem == 0 || evolution.OutputItem == 0 || evolution.SourceItem == evolution.OutputItem
				|| evolution.SourceState.Length != 212 || evolution.OutputState.Length != 212
				|| BinaryPrimitives.ReadUInt32LittleEndian(evolution.SourceState.AsSpan(2)) != evolution.SourceItem
				|| BinaryPrimitives.ReadUInt32LittleEndian(evolution.OutputState.AsSpan(2)) != evolution.OutputItem)
			{
				throw new ArgumentException("Invalid creature evolution transaction");
			}
		}
		if (consumed.Select((QuestItemConsumption c) => c.Expected.Instance).Distinct().Count() != consumed.Count || consumed.Any(delegate(QuestItemConsumption c)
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
		if (flag || response.Length == 0 || rewards.Any(delegate(QuestRewardRecord r)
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
		if (itemUse != null)
		{
			if (!QuestItemFinishTransaction.Prepare(sqliteConnection, sqliteTransaction, account, character, quest, characterRecord, itemUse, out byte[]? replay))
				return null;
            if (replay != null)
            {
                itemReceipt = new InventoryUseResult(Replayed: true, replay);
                return new QuestFinishResult(characterRecord, response.ToArray(), FirstDelivery: false);
            }
		}
		QuestCyclePolicy? cyclePolicy = questCyclePolicies.GetValueOrDefault(quest);
		string? cycleKey = null;
		if (cyclePolicy != null)
		{
			sqliteCommand.CommandText = "SELECT cycle_key,remaining FROM character_quest WHERE character_id=$id AND quest_id=$quest";
			using (SqliteDataReader activeReader = sqliteCommand.ExecuteReader())
			{
				if (activeReader.Read())
				{
					cycleKey = activeReader.IsDBNull(0) ? null : activeReader.GetString(0);
					if (cycleKey == null || activeReader.GetInt64(1) != 0) return null;
					if (cyclePolicy.Kind == QuestCycleKind.Daily && cycleKey != CurrentQuestGameDay()) return null;
				}
			}
			if (cycleKey == null && cyclePolicy.Kind == QuestCycleKind.Daily) cycleKey = CurrentQuestGameDay();
			if (cycleKey == null)
			{
				sqliteCommand.CommandText = cyclePolicy.AccountScoped
					? "SELECT response FROM account_quest_cycle_completion WHERE account_id=$account AND quest_id=$quest ORDER BY completed_at DESC LIMIT 1"
					: "SELECT response FROM character_quest_cycle_completion WHERE character_id=$id AND quest_id=$quest ORDER BY completed_at DESC LIMIT 1";
				if (sqliteCommand.ExecuteScalar() is byte[])
				{
					return new QuestFinishResult(characterRecord, response.ToArray(), FirstDelivery: false);
				}
				return null;
			}
			sqliteCommand.CommandText = cyclePolicy.AccountScoped
				? "SELECT response FROM account_quest_cycle_completion WHERE account_id=$account AND quest_id=$quest AND cycle_key=$cycle"
				: "SELECT response FROM character_quest_cycle_completion WHERE character_id=$id AND quest_id=$quest AND cycle_key=$cycle";
			sqliteCommand.Parameters.AddWithValue("$cycle", cycleKey);
			if (sqliteCommand.ExecuteScalar() is byte[])
			{
				return new QuestFinishResult(characterRecord, response.ToArray(), FirstDelivery: false);
			}
			sqliteCommand.CommandText = "SELECT cycle_key FROM character_quest WHERE character_id=$id AND quest_id=$quest";
			if (!string.Equals(sqliteCommand.ExecuteScalar() as string, cycleKey, StringComparison.Ordinal)) return null;
		}
		sqliteCommand.CommandText = "SELECT response FROM character_finished_quest WHERE character_id=$id AND quest_id=$quest";
		if (cyclePolicy == null && sqliteCommand.ExecuteScalar() is byte[] characterResponse)
		{
			if (accountScoped)
			{
				using SqliteCommand accountCompletion = sqliteConnection.CreateCommand();
				accountCompletion.Transaction = sqliteTransaction;
				accountCompletion.CommandText = "INSERT INTO account_finished_quest(account_id,quest_id,response) VALUES($account,$quest,$response) ON CONFLICT(account_id,quest_id) DO NOTHING";
				accountCompletion.Parameters.AddWithValue("$account", account);
				accountCompletion.Parameters.AddWithValue("$quest", quest);
				accountCompletion.Parameters.AddWithValue("$response", characterResponse);
				accountCompletion.ExecuteNonQuery();
				sqliteTransaction.Commit();
			}
			return new QuestFinishResult(characterRecord, characterResponse, FirstDelivery: false);
		}
		sqliteCommand.CommandText = "SELECT response FROM account_finished_quest WHERE account_id=$account AND quest_id=$quest";
		if (cyclePolicy == null && sqliteCommand.ExecuteScalar() is byte[] accountResponse)
		{
			if (accountScoped)
			{
				using SqliteCommand projectCompletion = sqliteConnection.CreateCommand();
				projectCompletion.Transaction = sqliteTransaction;
				projectCompletion.CommandText = "INSERT INTO character_finished_quest(character_id,quest_id,response) VALUES($id,$quest,$response) ON CONFLICT(character_id,quest_id) DO NOTHING; DELETE FROM character_quest WHERE character_id=$id AND quest_id=$quest";
				projectCompletion.Parameters.AddWithValue("$id", character);
				projectCompletion.Parameters.AddWithValue("$quest", quest);
				projectCompletion.Parameters.AddWithValue("$response", response);
				projectCompletion.ExecuteNonQuery();
				ClearAccountQuestState(sqliteConnection, sqliteTransaction, account, quest);
				sqliteTransaction.Commit();
				return new QuestFinishResult(characterRecord, response.ToArray(), FirstDelivery: false);
			}
			return new QuestFinishResult(characterRecord, accountResponse, FirstDelivery: false);
		}
		sqliteCommand.CommandText = "SELECT remaining FROM character_quest WHERE character_id=$id AND quest_id=$quest";
		if (!(sqliteCommand.ExecuteScalar() is long num) || num != 0L)
		{
			return null;
		}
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
		if (evolution != null)
		{
			using SqliteCommand evolutionItem = sqliteConnection.CreateCommand();
			evolutionItem.Transaction = sqliteTransaction;
			evolutionItem.CommandText = "UPDATE character_item SET item_id=$output,state=$after WHERE character_id=$id AND instance_id=$instance AND item_id=$source AND state=$before AND NOT EXISTS(SELECT 1 FROM character_item_appearance WHERE base_instance=$instance OR look_instance=$instance)";
			evolutionItem.Parameters.AddWithValue("$id", character);
			evolutionItem.Parameters.AddWithValue("$instance", evolution.Instance);
			evolutionItem.Parameters.AddWithValue("$source", evolution.SourceItem);
			evolutionItem.Parameters.AddWithValue("$output", evolution.OutputItem);
			evolutionItem.Parameters.AddWithValue("$before", evolution.SourceState);
			evolutionItem.Parameters.AddWithValue("$after", evolution.OutputState);
			if (evolutionItem.ExecuteNonQuery() != 1)
			{
				return null;
			}
			using SqliteCommand evolutionState = sqliteConnection.CreateCommand();
			evolutionState.Transaction = sqliteTransaction;
			evolutionState.CommandText = "UPDATE item_creature SET item_id=$output,experience=$experience WHERE account_id=$account AND instance_id=$instance AND item_id=$source";
			evolutionState.Parameters.AddWithValue("$account", account);
			evolutionState.Parameters.AddWithValue("$instance", evolution.Instance);
			evolutionState.Parameters.AddWithValue("$source", evolution.SourceItem);
			evolutionState.Parameters.AddWithValue("$output", evolution.OutputItem);
			evolutionState.Parameters.AddWithValue("$experience", evolution.OutputExperience);
			if (evolutionState.ExecuteNonQuery() != 1)
			{
				return null;
			}
		}
		long num6 = checked(characterRecord.Experience + experience);
		if (level < characterRecord.Level)
		{
			throw new ArgumentException("Quest reward cannot lower character level");
		}
		if (cyclePolicy == null)
		{
			sqliteCommand.CommandText = "INSERT INTO character_finished_quest(character_id,quest_id,response) VALUES($id,$quest,$response)";
			sqliteCommand.Parameters.AddWithValue("$response", response);
			sqliteCommand.ExecuteNonQuery();
		}
		else if (cyclePolicy.AccountScoped)
		{
			using SqliteCommand cycleCompletion = sqliteConnection.CreateCommand();
			cycleCompletion.Transaction = sqliteTransaction;
			cycleCompletion.CommandText = "INSERT INTO account_quest_cycle_completion(account_id,quest_id,cycle_key,completed_by_character,response,completed_at) VALUES($account,$quest,$cycle,$id,$response,$now)";
			cycleCompletion.Parameters.AddWithValue("$account", account);
			cycleCompletion.Parameters.AddWithValue("$quest", quest);
			cycleCompletion.Parameters.AddWithValue("$cycle", cycleKey!);
			cycleCompletion.Parameters.AddWithValue("$id", character);
			cycleCompletion.Parameters.AddWithValue("$response", response);
			cycleCompletion.Parameters.AddWithValue("$now", questCycleClock.GetUtcNow().ToUnixTimeSeconds());
			cycleCompletion.ExecuteNonQuery();
		}
		else
		{
			using SqliteCommand cycleCompletion = sqliteConnection.CreateCommand();
			cycleCompletion.Transaction = sqliteTransaction;
			cycleCompletion.CommandText = "INSERT INTO character_quest_cycle_completion(character_id,quest_id,cycle_key,response,completed_at) VALUES($id,$quest,$cycle,$response,$now)";
			cycleCompletion.Parameters.AddWithValue("$id", character);
			cycleCompletion.Parameters.AddWithValue("$quest", quest);
			cycleCompletion.Parameters.AddWithValue("$cycle", cycleKey!);
			cycleCompletion.Parameters.AddWithValue("$response", response);
			cycleCompletion.Parameters.AddWithValue("$now", questCycleClock.GetUtcNow().ToUnixTimeSeconds());
			cycleCompletion.ExecuteNonQuery();
		}
		if (cyclePolicy == null && accountScoped)
		{
			using SqliteCommand accountCompletion = sqliteConnection.CreateCommand();
			accountCompletion.Transaction = sqliteTransaction;
			accountCompletion.CommandText = "INSERT INTO account_finished_quest(account_id,quest_id,response) VALUES($account,$quest,$response)";
			accountCompletion.Parameters.AddWithValue("$account", account);
			accountCompletion.Parameters.AddWithValue("$quest", quest);
			accountCompletion.Parameters.AddWithValue("$response", response);
			accountCompletion.ExecuteNonQuery();
			ClearAccountQuestState(sqliteConnection, sqliteTransaction, account, quest);
		}
		else if (cyclePolicy?.AccountScoped == true)
		{
			ClearAccountQuestState(sqliteConnection, sqliteTransaction, account, quest);
		}
		for (int num7 = 0; num7 < rewards.Count; num7++)
		{
			using SqliteCommand sqliteCommand4 = sqliteConnection.CreateCommand();
			sqliteCommand4.Transaction = sqliteTransaction;
			sqliteCommand4.CommandText = (cyclePolicy == null)
				? "INSERT INTO character_quest_reward VALUES($id,$quest,$ordinal,$item,$state)"
				: "INSERT INTO character_quest_cycle_reward(character_id,quest_id,cycle_key,ordinal,item_id,state) VALUES($id,$quest,$cycle,$ordinal,$item,$state)";
			sqliteCommand4.Parameters.AddWithValue("$id", character);
			sqliteCommand4.Parameters.AddWithValue("$quest", quest);
			sqliteCommand4.Parameters.AddWithValue("$ordinal", num7);
			sqliteCommand4.Parameters.AddWithValue("$item", rewards[num7].Item);
			sqliteCommand4.Parameters.AddWithValue("$state", rewards[num7].State);
			if (cyclePolicy != null) sqliteCommand4.Parameters.AddWithValue("$cycle", cycleKey!);
			sqliteCommand4.ExecuteNonQuery();
			QuestInventoryGrant inventory = rewards[num7].Inventory;
			if ((object)inventory != null)
			{
				using SqliteCommand sqliteCommand5 = sqliteConnection.CreateCommand();
				sqliteCommand5.Transaction = sqliteTransaction;
				sqliteCommand5.CommandText = "INSERT INTO character_item(character_id,grant_key,item_id,space,slot,state,sockets,auxiliary)\r\nVALUES($id,$key,$item,$space,$slot,$state,$sockets,$auxiliary)";
				sqliteCommand5.Parameters.AddWithValue("$id", character);
				sqliteCommand5.Parameters.AddWithValue("$key", cyclePolicy == null ? $"quest:{quest}:{num7}" : $"quest:{quest}:{cycleKey}:{num7}");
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
				using SqliteCommand sqliteCommand6 = sqliteConnection.CreateCommand();
				sqliteCommand6.Transaction = sqliteTransaction;
				sqliteCommand6.CommandText = "INSERT INTO character_wallet(character_id,gold) VALUES($id,$gold) ON CONFLICT(character_id) DO UPDATE SET gold=gold+$gold";
				sqliteCommand6.Parameters.AddWithValue("$id", character);
				sqliteCommand6.Parameters.AddWithValue("$gold", rewards[num7].Gold);
				sqliteCommand6.ExecuteNonQuery();
			}
		}
		if (expertJob is int grantedExpertJob)
		{
			using SqliteCommand expertCommand = sqliteConnection.CreateCommand();
			expertCommand.Transaction = sqliteTransaction;
			expertCommand.CommandText = "INSERT INTO character_expert_job(character_id,job,level,experience,updated_at) VALUES($id,$job,1,0,$now) ON CONFLICT(character_id) DO UPDATE SET level=MAX(character_expert_job.level,excluded.level),updated_at=excluded.updated_at WHERE character_expert_job.job=excluded.job";
			expertCommand.Parameters.AddWithValue("$id", character);
			expertCommand.Parameters.AddWithValue("$job", grantedExpertJob);
			expertCommand.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
			if (expertCommand.ExecuteNonQuery() != 1)
			{
				// A character has one authored expert-job slot. A different job is not an upgrade;
				// roll the entire quest completion back rather than silently switching professions.
				return null;
			}
		}
		sqliteCommand.CommandText = "UPDATE character SET experience=$total,level=$level,equipment_slot_flags=equipment_slot_flags|$slots WHERE character_id=$id; DELETE FROM character_quest WHERE character_id=$id AND quest_id=$quest; DELETE FROM character_quest_answer WHERE character_id=$id AND quest_id=$quest; DELETE FROM character_quest_event WHERE character_id=$id AND quest_id=$quest;";
		sqliteCommand.Parameters.AddWithValue("$total", num6);
		sqliteCommand.Parameters.AddWithValue("$level", level);
		sqliteCommand.Parameters.AddWithValue("$slots", equipmentSlots);
		sqliteCommand.ExecuteNonQuery();
		InventoryUseResult? stagedReceipt = null;
		if (itemUse != null)
        {
            QuestItemFinishTransaction.CompleteAdditional(sqliteConnection, sqliteTransaction, character, itemUse);
            byte[] receipt = QuestItemFinishTransaction.Record(sqliteConnection, sqliteTransaction, character, itemUse);
            stagedReceipt = new InventoryUseResult(Replayed: false, receipt);
        }
		SqliteAccountMaterialStore.Normalize(sqliteConnection, sqliteTransaction, account);
        itemUse?.ValidateNewUse?.Invoke();
        itemUse?.EnsureCurrentSelection?.Invoke();
		sqliteTransaction.Commit();
		itemReceipt = stagedReceipt;
		return new QuestFinishResult(characterRecord with
		{
			Experience = num6,
			Level = level,
			EquipmentSlots = (byte)(characterRecord.EquipmentSlots | equipmentSlots)
		}, response.ToArray(), FirstDelivery: true);
	}

	public QuestSkipResult? SkipQuests(long account, long character, Func<CharacterRecord, IReadOnlyList<uint>, IReadOnlyList<QuestRecord>, IReadOnlyList<ushort>> plan, byte? serverGroup = null, Func<ushort, bool>? accountScoped = null, Func<ushort, byte[]>? completionResponse = null, Action? ensureCurrentSelection = null)
	{
		ArgumentNullException.ThrowIfNull(plan);
		ensureCurrentSelection?.Invoke();
		using SqliteConnection connection = factory.Open();
		using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.Parameters.AddWithValue("$account", account);
		command.Parameters.AddWithValue("$id", character);
		command.Parameters.AddWithValue("$group", (object?)serverGroup ?? DBNull.Value);
		command.CommandText = "SELECT " + Columns + " FROM character WHERE account_id=$account AND character_id=$id";
		CharacterRecord row;
		using (SqliteDataReader reader = command.ExecuteReader())
		{
			if (!reader.Read()) return null;
			row = Read(reader);
		}

		// Read every planning input under the same immediate transaction. In particular,
		// do not call ActiveGroupQuests here: its legacy adoption commits separately.
		string gameDay = CurrentQuestGameDay();
		HashSet<uint> completed = new HashSet<uint>();
		command.CommandText = "SELECT quest_id,NULL FROM character_finished_quest WHERE character_id=$id UNION ALL SELECT quest_id,NULL FROM account_finished_quest WHERE account_id=$account UNION ALL SELECT quest_id,cycle_key FROM character_quest_cycle_completion WHERE character_id=$id UNION ALL SELECT quest_id,cycle_key FROM account_quest_cycle_completion WHERE account_id=$account";
		using (SqliteDataReader reader = command.ExecuteReader())
		{
			while (reader.Read())
			{
				uint quest = checked((uint)reader.GetInt64(0));
				if (quest <= ushort.MaxValue && serverGroupQuestIds.Contains((ushort)quest) && !serverGroup.HasValue) continue;
				QuestCyclePolicy? policy = quest <= ushort.MaxValue ? questCyclePolicies.GetValueOrDefault((ushort)quest) : null;
				string? cycle = reader.IsDBNull(1) ? null : reader.GetString(1);
				if (policy?.Kind == QuestCycleKind.Daily && cycle != gameDay) continue;
				completed.Add(quest);
			}
		}
		if (serverGroup.HasValue)
		{
			command.CommandText = "SELECT quest_id,cycle_key FROM server_group_quest_completion WHERE server_group=$group AND account_id=$account";
			using (SqliteDataReader reader = command.ExecuteReader())
			{
				while (reader.Read())
				{
					ushort quest = checked((ushort)reader.GetInt32(0));
					if (!serverGroupQuestIds.Contains(quest)) continue;
					string cycle = reader.GetString(1);
					if (cycle.Length == 0 || cycle == gameDay || questCyclePolicies.GetValueOrDefault(quest)?.Kind == QuestCycleKind.Repeatable) completed.Add(quest);
				}
			}
			// Match GroupQuestCompletionGuard's legacy account-wide fallback without
			// converting it into a receipt for any particular server group.
			command.CommandText = "SELECT f.quest_id FROM character_finished_quest f JOIN character c USING(character_id) WHERE c.account_id=$account";
			using SqliteDataReader legacy = command.ExecuteReader();
			while (legacy.Read())
			{
				uint legacyQuest = checked((uint)legacy.GetInt64(0));
				if (legacyQuest < ushort.MaxValue && serverGroupQuestIds.Contains((ushort)legacyQuest) && !questCyclePolicies.ContainsKey((ushort)legacyQuest)) completed.Add(legacyQuest);
			}
		}

		List<QuestRecord> active = new List<QuestRecord>();
		HashSet<ushort> legacyGroupRows = new HashSet<ushort>();
		command.CommandText = "SELECT quest_id,remaining,cycle_key FROM character_quest WHERE character_id=$id ORDER BY quest_id";
		using (SqliteDataReader reader = command.ExecuteReader())
		{
			while (reader.Read())
			{
				ushort quest = checked((ushort)reader.GetInt32(0));
				if (serverGroupQuestIds.Contains(quest))
				{
					if (!serverGroup.HasValue) continue;
					legacyGroupRows.Add(quest);
				}
				string? cycle = reader.IsDBNull(2) ? null : reader.GetString(2);
				if (questCyclePolicies.GetValueOrDefault(quest)?.Kind == QuestCycleKind.Daily && cycle != gameDay) continue;
				active.Add(new QuestRecord(quest, checked((uint)reader.GetInt64(1)), cycle));
			}
		}
		if (serverGroup.HasValue)
		{
			command.CommandText = "SELECT quest_id,remaining,cycle_key FROM server_group_quest_active WHERE server_group=$group AND account_id=$account AND character_id=$id ORDER BY quest_id";
			using SqliteDataReader reader = command.ExecuteReader();
			while (reader.Read())
			{
				ushort quest = checked((ushort)reader.GetInt32(0));
				if (!serverGroupQuestIds.Contains(quest)) continue;
				string? cycle = reader.IsDBNull(2) ? null : reader.GetString(2);
				if (questCyclePolicies.GetValueOrDefault(quest)?.Kind == QuestCycleKind.Daily && cycle != gameDay) continue;
				active.Add(new QuestRecord(quest, checked((uint)reader.GetInt64(1)), cycle));
			}
		}
		ushort[] requested = (plan(row, completed.Order().ToArray(), active.OrderBy(static q => q.Id).ToArray())
			?? throw new ArgumentException("Invalid null quest skip plan", nameof(plan))).Distinct().ToArray();
		// Past-story skipping is permanent only. Daily/repeatable attempts need their
		// normal cycle receipt, and group IDs must never fall back to a character row.
		if (requested.Any(id => id == 0 || id == ushort.MaxValue || questCyclePolicies.ContainsKey(id) || serverGroupQuestIds.Contains(id) && !serverGroup.HasValue))
			throw new ArgumentException("Invalid or unsupported quest skip plan", nameof(plan));
		ushort[] pending = requested.Where(id => !completed.Contains(id)).ToArray();
		if (pending.Length == 0)
		{
			ensureCurrentSelection?.Invoke();
			return new QuestSkipResult(row, Array.Empty<ushort>());
		}
		// Evaluate classification before the first write, so a faulty classifier cannot
		// leave an earlier quest committed. The caller supplies PVF's permanent scope.
		HashSet<ushort> accountQuests = pending.Where(id => !serverGroupQuestIds.Contains(id) && accountScoped?.Invoke(id) == true).ToHashSet();
		Dictionary<ushort, byte[]> responses = pending.Where(id => serverGroupQuestIds.Contains(id) || accountQuests.Contains(id))
			.ToDictionary(id => id, id => completionResponse?.Invoke(id)?.ToArray() ?? throw new ArgumentException("Scoped quest skip requires a replay response", nameof(completionResponse)));
		if (responses.Values.Any(static response => response.Length == 0)) throw new ArgumentException("Empty quest skip replay response", nameof(completionResponse));
		command.Parameters.AddWithValue("$quest", 0);
		command.Parameters.AddWithValue("$response", Array.Empty<byte>());
		command.Parameters.AddWithValue("$now", questCycleClock.GetUtcNow().ToUnixTimeSeconds());
		foreach (ushort quest in pending)
		{
			command.Parameters["$quest"].Value = quest;
			command.Parameters["$response"].Value = responses.GetValueOrDefault(quest) ?? Array.Empty<byte>();
			if (serverGroupQuestIds.Contains(quest))
			{
				if (legacyGroupRows.Contains(quest))
				{
					command.CommandText = "SELECT 1 FROM server_group_quest_active WHERE character_id=$id AND quest_id=$quest LIMIT 1";
					if (command.ExecuteScalar() != null) throw new ArgumentException("Legacy group quest conflicts with an existing scoped attempt", nameof(plan));
				}
				command.CommandText = "INSERT INTO server_group_quest_completion(server_group,account_id,quest_id,cycle_key,completed_by_character,response,completed_at) VALUES($group,$account,$quest,'',$id,$response,$now); DELETE FROM server_group_quest_active WHERE server_group=$group AND account_id=$account AND quest_id=$quest; DELETE FROM server_group_quest_answer WHERE server_group=$group AND quest_id=$quest AND character_id IN(SELECT character_id FROM character WHERE account_id=$account); DELETE FROM server_group_quest_event WHERE server_group=$group AND quest_id=$quest AND character_id IN(SELECT character_id FROM character WHERE account_id=$account)";
				command.ExecuteNonQuery();
				if (legacyGroupRows.Contains(quest)) ClearAccountQuestState(connection, transaction, account, quest);
			}
			else if (accountQuests.Contains(quest))
			{
				command.CommandText = "INSERT INTO account_finished_quest(account_id,quest_id,response) VALUES($account,$quest,$response)";
				command.ExecuteNonQuery();
				ClearAccountQuestState(connection, transaction, account, quest);
			}
			else
			{
				command.CommandText = "INSERT INTO character_finished_quest(character_id,quest_id,response) VALUES($id,$quest,X''); DELETE FROM character_quest WHERE character_id=$id AND quest_id=$quest; DELETE FROM character_quest_answer WHERE character_id=$id AND quest_id=$quest; DELETE FROM character_quest_event WHERE character_id=$id AND quest_id=$quest";
				command.ExecuteNonQuery();
			}
		}
		ensureCurrentSelection?.Invoke();
		transaction.Commit();
		return new QuestSkipResult(row, pending);
	}

    public Action<SqliteConnection,SqliteTransaction,long,long,string,int>? WeeklyChallengeProjection { get; set; }
    public Action<SqliteConnection,SqliteTransaction,long,long,string,uint,byte>? WeeklySpecialProjection { get; set; }

    public Action<SqliteConnection,SqliteTransaction,long,long,string,uint>? EpicClearProjection { get; set; }

    public Func<SqliteWindowActivityStore.Session,long,string,uint,bool,bool>? GuildClearProjection { get; set; }

	public DungeonSettlementResult? SettleDungeon(long account, long character, string run, uint dungeon, Func<CharacterRecord, long, DungeonExperienceGrant> calculate, IReadOnlyList<DungeonQuestProgress> quests, CreatureExperienceGrant? creature = null, AdventureCheckpoint? adventure = null, byte? serverGroup = null, IReadOnlyList<ActivityStateGrant>? activityProgress = null, long activityNowUnix = 0, bool guildCoinEligible = false, byte? weeklySpecialDifficulty = null)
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
		if (serverGroup.HasValue) AdoptLegacyGroupQuests(account, character, serverGroup.Value);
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
				bool groupQuest = serverGroup.HasValue && serverGroupQuestIds.Contains(quest.Quest);
				if (groupQuest) sqliteCommand.Parameters.AddWithValue("$group", serverGroup!.Value);
				sqliteCommand.CommandText = groupQuest
					? "UPDATE server_group_quest_active SET remaining=$next WHERE server_group=$group AND character_id=$c AND quest_id=$q AND remaining=$old"
					: "UPDATE character_quest SET remaining=$next WHERE character_id=$c AND quest_id=$q AND remaining=$old";
				if (sqliteCommand.ExecuteNonQuery() != 1)
				{
					return null;
				}
				sqliteCommand.Parameters.RemoveAt("$q");
				sqliteCommand.Parameters.RemoveAt("$old");
				sqliteCommand.Parameters.RemoveAt("$next");
				if (groupQuest) sqliteCommand.Parameters.RemoveAt("$group");
			}
			sqliteCommand.Parameters.AddWithValue("$e", dungeonExperienceGrant.Experience);
			sqliteCommand.Parameters.AddWithValue("$total", num);
			sqliteCommand.Parameters.AddWithValue("$level", dungeonExperienceGrant.Level);
			sqliteCommand.CommandText = "INSERT INTO character_dungeon_run(character_id,run_id,dungeon_id,experience) VALUES($c,$r,$d,$e);\r\nUPDATE character SET experience=$total,level=$level WHERE character_id=$c;";
			sqliteCommand.ExecuteNonQuery();
			if (!new SqliteWindowActivityStore.Session(sqliteConnection,sqliteTransaction,character).SettleOmen(run,dungeon,EndkeeperOmenDelivery))return null;
            if (dungeon is >= WeeklyChallengeEntry.First and <= WeeklyChallengeEntry.Last)
            {
                if (adventure == null || adventure.RunId != run || adventure.ExpectedRevision < 0 ||
                    !WeeklyChallengeEntry.Clear(sqliteConnection,sqliteTransaction,account,character,run,dungeon,out int week,out string chain)) return null;
                if (dungeon == WeeklyChallengeEntry.Last)
                {
                    if (WeeklyChallengeProjection == null) return null;
                    WeeklyChallengeProjection(sqliteConnection,sqliteTransaction,account,character,chain,week);
                }
                adventure = adventure with { Closed = true };
            }
            if (weeklySpecialDifficulty is byte specialDifficulty)
                WeeklySpecialProjection?.Invoke(sqliteConnection,sqliteTransaction,account,character,run,dungeon,specialDifficulty);
            EpicClearProjection?.Invoke(sqliteConnection,sqliteTransaction,account,character,run,dungeon);
            if (GuildClearProjection is { } guildClear && !guildClear(new SqliteWindowActivityStore.Session(sqliteConnection,sqliteTransaction,character),account,run,dungeon,guildCoinEligible)) return null;
            if ((object)creature != null && !SqliteCreatureStore.Award(sqliteConnection, sqliteTransaction, account, character, creature))
			{
				return null;
			}
            // A cardless weekly run has no subsequent card confirmation. Apply still checks
            // character, run, open state and expected revision inside this same transaction.
            if (adventure != null && dungeon is 400000900u or 400000901u or 8523u or 100000003u or 400000096u or 9650u or 100000199u)
                adventure = adventure with { Closed = true };
            // A tuning clear has no later card acceptance. Close the exact initial paid checkpoint
            // inside the clear transaction, so reselect cannot restore an already settled boss room.
            if (dungeon == 100005068u)
            {
                if (adventure == null) return null;
                sqliteCommand.CommandText = "SELECT 1 FROM ordinary_room_fatigue_receipt WHERE character_id=$c AND run_id=$r AND room=0 AND layer=-1 AND cost=8";
                if (sqliteCommand.ExecuteScalar() == null) return null;
                adventure = adventure with { Closed = true };
            }
            // The normal Endkeeper has no card page to close later. Only close the existing paid/free
            // admission for this exact run, in the same transaction as the clear receipt and omen.
            if (adventure != null && dungeon == 100005014u)
            {
                sqliteCommand.CommandText = "SELECT 1 FROM endkeeper_admission WHERE character_id=$c AND run_id=$r AND dungeon_id=$d AND item_id=10362429 AND omen_required=1";
                if (sqliteCommand.ExecuteScalar() == null) return null;
                adventure = adventure with { Closed = true };
            }
			if ((object)adventure != null && !SqliteAdventureStore.Apply(sqliteConnection, sqliteTransaction, character, adventure))
			{
				return null;
			}
			if (activityProgress != null)
			{
				long now = activityNowUnix > 0 ? activityNowUnix : DateTimeOffset.UtcNow.ToUnixTimeSeconds();
				foreach (ActivityStateGrant grant in activityProgress)
				{
					if (!SqliteActivityEventStore.Apply(sqliteConnection, sqliteTransaction, account, grant, now))
					{
						return null;
					}
				}
			}
			sqliteTransaction.Commit();
			return new DungeonSettlementResult(characterRecord with
			{
				Experience = num,
				Level = dungeonExperienceGrant.Level
			}, dungeonExperienceGrant.Experience, Applied: true);
		}
	}

	public DungeonSettlementResult? SettleGroupDungeon(long account, long character, byte serverGroup, string run, uint dungeon, Func<CharacterRecord, long, DungeonExperienceGrant> calculate, IReadOnlyList<DungeonQuestProgress> quests, CreatureExperienceGrant? creature = null, AdventureCheckpoint? adventure = null)
	{
		return SettleDungeon(account, character, run, dungeon, calculate, quests, creature, adventure, serverGroup);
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
}
