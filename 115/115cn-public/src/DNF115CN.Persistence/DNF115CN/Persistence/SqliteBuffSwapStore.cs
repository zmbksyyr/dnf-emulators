using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class SqliteBuffSwapStore(SqliteConnectionFactory factory)
{
	internal static void Migrate(SqliteConnection db, SqliteTransaction tx)
	{
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.CommandText = "CREATE TABLE character_buff_swap(\r\n    character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,\r\n    skill INTEGER NOT NULL CHECK(skill BETWEEN 0 AND 65535));\r\nCREATE TABLE character_buff_item(\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    target INTEGER NOT NULL CHECK(target BETWEEN 0 AND 49),\r\n    instance_id INTEGER NOT NULL REFERENCES character_item(instance_id) ON DELETE CASCADE,\r\n    PRIMARY KEY(character_id,target),UNIQUE(character_id,instance_id));\r\nCREATE TRIGGER buff_template_changed AFTER UPDATE OF item_id,character_id ON character_item\r\n    WHEN OLD.item_id<>NEW.item_id OR OLD.character_id<>NEW.character_id\r\n    BEGIN DELETE FROM character_buff_item WHERE instance_id=OLD.instance_id; END;";
		sqliteCommand.ExecuteNonQuery();
	}

    public static bool HasLearnedSkill(SkillPageRecord[]? pages, ushort skill) =>
        pages is { Length: 2 } && pages.Any(page => page.Skills.Any(row => row.Id == skill && row.Level > 0));

	public BuffSwapRecord? Read(long account, long character)
	{
		checked
		{
			using SqliteConnection sqliteConnection = factory.Open();
			using SqliteTransaction transaction = sqliteConnection.BeginTransaction(deferred: true);
			using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
			sqliteCommand.Transaction = transaction;
			sqliteCommand.Parameters.AddWithValue("$a", account);
			sqliteCommand.Parameters.AddWithValue("$c", character);
			sqliteCommand.CommandText = "SELECT b.skill FROM character_buff_swap b JOIN character c USING(character_id) WHERE c.account_id=$a AND c.character_id=$c";
			if (!(sqliteCommand.ExecuteScalar() is long num))
			{
				return null;
			}
			sqliteCommand.CommandText = "SELECT b.target,i.instance_id,i.item_id,i.space,i.slot,i.state,i.sockets,i.auxiliary,i.fusion\r\nFROM character_buff_item b JOIN character_item i USING(instance_id)\r\nJOIN character c ON c.character_id=b.character_id\r\nWHERE c.account_id=$a AND b.character_id=$c AND i.character_id=$c ORDER BY b.target";
			using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
			List<BuffSwapRegistration> list = new List<BuffSwapRegistration>();
			while (sqliteDataReader.Read())
			{
				list.Add(new BuffSwapRegistration((byte)sqliteDataReader.GetInt32(0), new InventoryItemRecord(sqliteDataReader.GetInt64(1), (uint)sqliteDataReader.GetInt64(2), new ItemAddress((byte)sqliteDataReader.GetInt32(3), (short)sqliteDataReader.GetInt32(4)), (byte[])sqliteDataReader[5], (byte[])sqliteDataReader[6], (byte[])sqliteDataReader[7])
				{
					Fusion = FusionItemSnapshot.Optional((byte[])sqliteDataReader[8])
				}));
			}
			return new BuffSwapRecord((ushort)num, list.ToArray());
		}
	}

	public InventoryUseResult? Save(CharacterRecord expected, ushort skill, byte target, InventoryItemRecord? source, string key, byte[] identity, byte[] response)
	{
		if (target > 50 || (target == 50 && (object)source != null) || ((object)source != null && source.State.Length != 212) || string.IsNullOrWhiteSpace(key) || key.Length > 128 || identity.Length != 8 || response.Length != 8)
		{
			throw new ArgumentException("Invalid buff registration transaction");
		}
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.Transaction = sqliteTransaction;
		sqliteCommand.Parameters.AddWithValue("$a", expected.AccountId);
		sqliteCommand.Parameters.AddWithValue("$c", expected.Id);
		sqliteCommand.Parameters.AddWithValue("$key", key);
		sqliteCommand.CommandText = "SELECT 1 FROM character WHERE character_id=$c AND account_id=$a";
		if (sqliteCommand.ExecuteScalar() == null)
		{
			return null;
		}
		byte[] array = SHA256.HashData(identity);
		sqliteCommand.CommandText = "SELECT request_hash,response FROM character_item_use WHERE character_id=$c AND operation_key=$key";
		using (SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader())
		{
			if (sqliteDataReader.Read())
			{
				return ((ReadOnlySpan<byte>)array.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)(byte[])sqliteDataReader[0]) ? new InventoryUseResult(Replayed: true, (byte[])sqliteDataReader[1]) : null;
			}
		}
		sqliteCommand.Parameters.AddWithValue("$job", expected.Job);
		sqliteCommand.Parameters.AddWithValue("$growth", expected.Growth);
		sqliteCommand.Parameters.AddWithValue("$awakening", expected.Awakening);
		sqliteCommand.Parameters.AddWithValue("$level", expected.Level);
		sqliteCommand.Parameters.AddWithValue("$flags", expected.EquipmentSlots);
		sqliteCommand.CommandText = "SELECT 1 FROM character WHERE character_id=$c AND account_id=$a AND job=$job AND growth=$growth AND awakening=$awakening AND level=$level AND equipment_slot_flags=$flags";
		if (sqliteCommand.ExecuteScalar() == null)
		{
			return null;
		}
		if (skill != 0)
		{
			sqliteCommand.CommandText = "SELECT state FROM character_skill_state WHERE character_id=$c";
			SkillPageRecord[] array2 = ((sqliteCommand.ExecuteScalar() is string json) ? JsonSerializer.Deserialize<SkillPageRecord[]>(json) : null);
			if (!HasLearnedSkill(array2, skill))
			{
				return null;
			}
		}
		if ((object)source != null)
		{
			sqliteCommand.Parameters.AddWithValue("$instance", source.Instance);
			sqliteCommand.Parameters.AddWithValue("$item", source.Item);
			sqliteCommand.Parameters.AddWithValue("$space", source.Address.Space);
			sqliteCommand.Parameters.AddWithValue("$slot", source.Address.Slot);
			sqliteCommand.Parameters.AddWithValue("$state", source.State);
			sqliteCommand.Parameters.AddWithValue("$sockets", source.Sockets);
			sqliteCommand.Parameters.AddWithValue("$aux", source.Auxiliary);
			sqliteCommand.Parameters.AddWithValue("$fusion", source.Fusion ?? Array.Empty<byte>());
			sqliteCommand.CommandText = "SELECT 1 FROM character_item WHERE character_id=$c AND instance_id=$instance AND item_id=$item AND space=$space AND slot=$slot AND state=$state AND sockets=$sockets AND auxiliary=$aux AND fusion=$fusion";
			if (sqliteCommand.ExecuteScalar() == null)
			{
				return null;
			}
		}
		sqliteCommand.Parameters.AddWithValue("$skill", skill);
		sqliteCommand.Parameters.AddWithValue("$target", target);
		sqliteCommand.CommandText = "INSERT INTO character_buff_swap(character_id,skill) VALUES($c,$skill) ON CONFLICT(character_id) DO UPDATE SET skill=excluded.skill";
		sqliteCommand.ExecuteNonQuery();
		if (target != 50)
		{
			sqliteCommand.CommandText = "DELETE FROM character_buff_item WHERE character_id=$c AND target=$target";
			sqliteCommand.ExecuteNonQuery();
			if ((object)source != null)
			{
				sqliteCommand.CommandText = "INSERT INTO character_buff_item(character_id,target,instance_id) VALUES($c,$target,$instance)";
				sqliteCommand.ExecuteNonQuery();
			}
		}
		sqliteCommand.Parameters.AddWithValue("$hash", array);
		sqliteCommand.Parameters.AddWithValue("$response", response);
		sqliteCommand.CommandText = "INSERT INTO character_item_use(character_id,operation_key,request_hash,response) VALUES($c,$key,$hash,$response)";
		sqliteCommand.ExecuteNonQuery();
		sqliteTransaction.Commit();
		return new InventoryUseResult(Replayed: false, response.ToArray());
	}
}
