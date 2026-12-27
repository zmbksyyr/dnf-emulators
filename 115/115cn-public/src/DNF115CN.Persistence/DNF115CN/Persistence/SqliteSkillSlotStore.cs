using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class SqliteSkillSlotStore(SqliteConnectionFactory factory)
{
	public SkillSlotRecord[] Read(long account, long character, IReadOnlyList<SkillSlotRecord> initial)
	{
		return Change(account, character, initial, (SkillSlotRecord[] rows) => rows);
	}

	public SkillSlotRecord[] Change(long account, long character, IReadOnlyList<SkillSlotRecord> initial, Func<SkillSlotRecord[], SkillSlotRecord[]> update)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.Transaction = sqliteTransaction;
		sqliteCommand.CommandText = "SELECT 1 FROM character WHERE character_id=$id AND account_id=$account";
		sqliteCommand.Parameters.AddWithValue("$id", character);
		sqliteCommand.Parameters.AddWithValue("$account", account);
		if (sqliteCommand.ExecuteScalar() == null)
		{
			throw new InvalidDataException("Skill character is not owned");
		}
		sqliteCommand.CommandText = "SELECT page,slot,skill_id FROM character_skill_slot WHERE character_id=$id ORDER BY page,slot";
		List<SkillSlotRecord> list = new List<SkillSlotRecord>();
		using (SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader())
		{
			while (sqliteDataReader.Read())
			{
				list.Add(new SkillSlotRecord((byte)sqliteDataReader.GetInt32(0), (byte)sqliteDataReader.GetInt32(1), (ushort)sqliteDataReader.GetInt32(2)));
			}
		}
		SkillSlotRecord[] arg = ((list.Count == 0) ? initial.ToArray() : list.ToArray());
		SkillSlotRecord[] array = update(arg);
		if (array.Length == 0 || array.Any((SkillSlotRecord r) => r.Page > 1 || r.SkillId == 0) || array.Select((SkillSlotRecord r) => (Page: r.Page, Slot: r.Slot)).Distinct().Count() != array.Length || array.Select((SkillSlotRecord r) => (Page: r.Page, SkillId: r.SkillId)).Distinct().Count() != array.Length)
		{
			throw new InvalidDataException("Invalid saved skill positions");
		}
		if (list.Count == 0 || !list.SequenceEqual(array))
		{
			sqliteCommand.CommandText = "DELETE FROM character_skill_slot WHERE character_id=$id";
			sqliteCommand.ExecuteNonQuery();
			SkillSlotRecord[] array2 = array;
			foreach (SkillSlotRecord skillSlotRecord in array2)
			{
				sqliteCommand.Parameters.Clear();
				sqliteCommand.CommandText = "INSERT INTO character_skill_slot(character_id,page,slot,skill_id) VALUES($id,$page,$slot,$skill)";
				sqliteCommand.Parameters.AddWithValue("$id", character);
				sqliteCommand.Parameters.AddWithValue("$page", skillSlotRecord.Page);
				sqliteCommand.Parameters.AddWithValue("$slot", skillSlotRecord.Slot);
				sqliteCommand.Parameters.AddWithValue("$skill", skillSlotRecord.SkillId);
				sqliteCommand.ExecuteNonQuery();
			}
		}
        var owner = new SqliteCharacterStore(factory).Find(account, character)
            ?? throw new InvalidDataException("Skill character is not owned");
        var pages = new[]
        {
            new SkillPageRecord(array.Where(r => r.Page == 0).Select(r => new LearnedSkillRecord(r.Slot, r.SkillId, 1)).ToArray(), new byte[21], new byte[40], 0),
            new SkillPageRecord(array.Where(r => r.Page == 1).Select(r => new LearnedSkillRecord(r.Slot, r.SkillId, 1)).ToArray(), new byte[21], new byte[40], 0)
        };
        Cn110SkillAtomicReplayR140.CommitAmbient(sqliteConnection, sqliteTransaction, account, character, owner, pages);
		sqliteTransaction.Commit();
		return array;
	}
}
