using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class SqliteSkillStore(SqliteConnectionFactory factory)
{
	public SkillPageRecord[]? Saved(long account, long character)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT s.state FROM character c LEFT JOIN character_skill_state s USING(character_id) WHERE c.account_id=$account AND c.character_id=$id";
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$id", character);
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		if (!sqliteDataReader.Read())
		{
			throw new InvalidDataException("Skill character is not owned");
		}
		return sqliteDataReader.IsDBNull(0) ? null : JsonSerializer.Deserialize<SkillPageRecord[]>(sqliteDataReader.GetString(0));
	}

	public (int Sp, int Customization) GmBonus(long account, long character)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT b.sp,b.customization FROM character_gm_bonus b JOIN character c USING(character_id) WHERE c.account_id=$account AND c.character_id=$id";
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$id", character);
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		return sqliteDataReader.Read() ? (Sp: sqliteDataReader.GetInt32(0), Customization: sqliteDataReader.GetInt32(1)) : (Sp: 0, Customization: 0);
	}

	/// <summary>
	/// Pure read-only skill load (deferred read transaction, zero SQLite write lock).
	/// Returns saved JSON skill pages if persisted, otherwise legacy character_skill_slot rows for in-memory initialization.
	/// </summary>
	public (CharacterRecord Character, SkillPageRecord[]? Saved, SkillSlotRecord[] LegacySlots) ReadReadOnly(long account, long character)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: true);
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.Transaction = sqliteTransaction;
		sqliteCommand.Parameters.AddWithValue("$id", character);
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.CommandText = "SELECT character_id, account_id, slot, name, name_bytes, job, growth, level, experience, tutorial_completed, awakening, town_id, area_id, town_x, town_y, town_state, equipment_slot_flags, odyssey_created, odyssey_graduated, creation_options, fixed_slot FROM character WHERE character_id=$id AND account_id=$account";
		CharacterRecord characterRecord;
		using (SqliteDataReader reader = sqliteCommand.ExecuteReader())
		{
			if (!reader.Read())
			{
				throw new InvalidDataException("Skill character is not owned");
			}
			characterRecord = SqliteCharacterStore.Read(reader);
		}
		sqliteCommand.CommandText = "SELECT state FROM character_skill_state WHERE character_id=$id";
		string? text = sqliteCommand.ExecuteScalar() as string;
		if (text != null)
		{
			SkillPageRecord[] parsed = JsonSerializer.Deserialize<SkillPageRecord[]>(text) ?? throw new InvalidDataException("Invalid saved skill state");
			return (characterRecord, parsed, Array.Empty<SkillSlotRecord>());
		}
		sqliteCommand.CommandText = "SELECT page,slot,skill_id FROM character_skill_slot WHERE character_id=$id ORDER BY page,slot";
		List<SkillSlotRecord> legacy = new List<SkillSlotRecord>();
		using (SqliteDataReader reader2 = sqliteCommand.ExecuteReader())
		{
			while (reader2.Read())
			{
				legacy.Add(new SkillSlotRecord((byte)reader2.GetInt32(0), (byte)reader2.GetInt32(1), (ushort)reader2.GetInt32(2)));
			}
		}
		return (characterRecord, null, legacy.ToArray());
	}

	public SkillPageRecord[] Change(long account, long character, Func<SkillSlotRecord[], SkillPageRecord[]> initialize, Func<SkillPageRecord[], SkillPageRecord[]> update)
	{
		return ChangeCharacter(account, character, (CharacterRecord _, SkillSlotRecord[] slots) => initialize(slots), (CharacterRecord owned, SkillPageRecord[] pages) => (Awakening: owned.Awakening, Pages: update(pages))).Pages;
	}

	public CharacterSkillsRecord ChangeCharacter(long account, long character, Func<CharacterRecord, SkillSlotRecord[], SkillPageRecord[]> initialize, Func<CharacterRecord, SkillPageRecord[], (byte Awakening, SkillPageRecord[] Pages)> update)
        => ChangeCharacter(account, character, initialize, update, null);

	public CharacterSkillsRecord ChangeCharacter(long account, long character, Func<CharacterRecord, SkillSlotRecord[], SkillPageRecord[]> initialize, Func<CharacterRecord, SkillPageRecord[], (byte Awakening, SkillPageRecord[] Pages)> update, Func<CharacterRecord, uint, bool>? firstAwakeningQuest)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.Transaction = sqliteTransaction;
		sqliteCommand.Parameters.AddWithValue("$id", character);
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.CommandText = "SELECT character_id, account_id, slot, name, name_bytes, job, growth, level, experience, tutorial_completed, awakening, town_id, area_id, town_x, town_y, town_state, equipment_slot_flags, odyssey_created, odyssey_graduated, creation_options, fixed_slot FROM character WHERE character_id=$id AND account_id=$account";
		CharacterRecord characterRecord;
		using (SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader())
		{
			if (!sqliteDataReader.Read())
			{
				throw new InvalidDataException("Skill character is not owned");
			}
			characterRecord = SqliteCharacterStore.Read(sqliteDataReader);
		}
		sqliteCommand.CommandText = "SELECT state FROM character_skill_state WHERE character_id=$id";
		string text = sqliteCommand.ExecuteScalar() as string;
		SkillPageRecord[] arg;
		if (text != null)
		{
			arg = JsonSerializer.Deserialize<SkillPageRecord[]>(text) ?? throw new InvalidDataException("Invalid saved skill state");
		}
		else
		{
			sqliteCommand.CommandText = "SELECT page,slot,skill_id FROM character_skill_slot WHERE character_id=$id ORDER BY page,slot";
			List<SkillSlotRecord> list = new List<SkillSlotRecord>();
			using (SqliteDataReader sqliteDataReader2 = sqliteCommand.ExecuteReader())
			{
				while (sqliteDataReader2.Read())
				{
					list.Add(new SkillSlotRecord((byte)sqliteDataReader2.GetInt32(0), (byte)sqliteDataReader2.GetInt32(1), (ushort)sqliteDataReader2.GetInt32(2)));
				}
			}
			arg = initialize(characterRecord, list.ToArray());
		}
		var (b, array) = update(characterRecord, arg);
		if (b > 3 || b < characterRecord.Awakening || b > characterRecord.Awakening + 1)
		{
			throw new InvalidDataException("Invalid awakening transition");
		}
        if (characterRecord.Awakening == 0 && b == 1 && firstAwakeningQuest != null)
        {
            sqliteCommand.CommandText = "SELECT quest_id FROM character_finished_quest WHERE character_id=$id";
            using var completed = sqliteCommand.ExecuteReader();
            bool eligible = false;
            while (!eligible && completed.Read())
                eligible = firstAwakeningQuest(characterRecord, checked((uint)completed.GetInt64(0)));
            if (!eligible)
                throw new InvalidDataException("First awakening story prerequisite is not met");
        }
		if (array.Length != 2 || array.Any((SkillPageRecord p) => p.EquipmentSkillSlots is { Length: not 80 } || p.EquipmentSkillCommands is { Length: not 80 } || (p.SkillSwitches != null && p.SkillSwitches.Length != 20) || p.Skills.Length > 204 || p.Enhancement.Length != 21 || p.Evolution.Length < 40 || p.Evolution.Length > 1632 || p.Evolution.Length % 8 != 0 || p.Skills.Any((LearnedSkillRecord s) => s.Id == 0 || s.Level == 0 || s.Slot > 203) || p.Skills.Select((LearnedSkillRecord s) => s.Slot).Distinct().Count() != p.Skills.Length || p.Skills.Select((LearnedSkillRecord s) => s.Id).Distinct().Count() != p.Skills.Length || (p.Preset != null && p.Preset.Length != 14) || (p.Commands != null && (p.Commands.Count > 255 || p.Commands.Any((KeyValuePair<ushort, byte[]> c) => c.Key == 0 || c.Value == null || c.Value.Length > 255))) || (p.Combos != null && (p.Combos.Count > 255 || p.Combos.Any((KeyValuePair<ushort, ushort[]> c) =>
		{
			ushort key = c.Key;
			bool flag = ((key > 32767 || key == 0) ? true : false);
			return flag || c.Value == null || c.Value.Length > 255 || c.Value.Any((ushort id) => (id > 32767 || id == 0) ? true : false);
		})))))
		{
			throw new InvalidDataException("Invalid skill aggregate");
		}
		if (b != characterRecord.Awakening)
		{
			sqliteCommand.CommandText = "UPDATE character SET awakening=$awakening WHERE character_id=$id AND account_id=$account";
			sqliteCommand.Parameters.AddWithValue("$awakening", b);
			sqliteCommand.ExecuteNonQuery();
		}
		string text2 = JsonSerializer.Serialize(array);
		if (text != text2)
		{
			sqliteCommand.CommandText = "INSERT INTO character_skill_state(character_id,state) VALUES($id,$state) ON CONFLICT(character_id) DO UPDATE SET state=excluded.state";
			sqliteCommand.Parameters.AddWithValue("$state", text2);
			sqliteCommand.ExecuteNonQuery();
			sqliteCommand.CommandText = "DELETE FROM character_skill_slot WHERE character_id=$id";
			sqliteCommand.ExecuteNonQuery();
			for (int num = 0; num < 2; num++)
			{
				LearnedSkillRecord[] skills = array[num].Skills;
				foreach (LearnedSkillRecord learnedSkillRecord in skills)
				{
					sqliteCommand.Parameters.Clear();
					sqliteCommand.CommandText = "INSERT INTO character_skill_slot(character_id,page,slot,skill_id) VALUES($id,$page,$slot,$skill)";
					sqliteCommand.Parameters.AddWithValue("$id", character);
					sqliteCommand.Parameters.AddWithValue("$page", num);
					sqliteCommand.Parameters.AddWithValue("$slot", learnedSkillRecord.Slot);
					sqliteCommand.Parameters.AddWithValue("$skill", learnedSkillRecord.Id);
					sqliteCommand.ExecuteNonQuery();
				}
			}
		}
        Cn110SkillAtomicReplayR140.CommitAmbient(sqliteConnection, sqliteTransaction, account, character, characterRecord, array);
		sqliteTransaction.Commit();
		return new CharacterSkillsRecord(characterRecord with
		{
			Awakening = b
		}, array);
	}
}
