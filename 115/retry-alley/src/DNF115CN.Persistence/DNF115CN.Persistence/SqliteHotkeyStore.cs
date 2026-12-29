using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class SqliteHotkeyStore(SqliteConnectionFactory factory)
{
	internal static void Migrate(SqliteConnection db, SqliteTransaction tx)
	{
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.CommandText = "CREATE TABLE account_hotkey (\n    account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,\n    group_id INTEGER NOT NULL CHECK(group_id IN (3,4)),\n    bindings BLOB NOT NULL CHECK(typeof(bindings)='blob' AND length(bindings)<=632 AND length(bindings)%4=0),\n    PRIMARY KEY(account_id,group_id)\n);\nCREATE TABLE character_hotkey (\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\n    group_id INTEGER NOT NULL CHECK(group_id IN (3,4)),\n    bindings BLOB NOT NULL CHECK(typeof(bindings)='blob' AND length(bindings)<=632 AND length(bindings)%4=0),\n    PRIMARY KEY(character_id,group_id)\n);";
		sqliteCommand.ExecuteNonQuery();
	}

	public HotkeySnapshot Read(long account, long character, byte group)
	{
		Validate(0, group, Array.Empty<HotkeyRecord>());
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: true);
		RequireOwner(sqliteConnection, sqliteTransaction, account, character);
		HotkeySnapshot result = Snapshot(sqliteConnection, sqliteTransaction, account, character, group);
		sqliteTransaction.Commit();
		return result;
	}

	public HotkeySnapshot Save(long account, long character, byte scope, byte group, IReadOnlyList<HotkeyRecord> entries)
	{
		Validate(scope, group, entries);
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction();
		RequireOwner(sqliteConnection, sqliteTransaction, account, character);
		Dictionary<ushort, ushort> dictionary = (ReadScope(sqliteConnection, sqliteTransaction, scope == 1, (scope == 1) ? account : character, group) ?? Array.Empty<HotkeyRecord>()).ToDictionary((HotkeyRecord e) => e.Action, (HotkeyRecord e) => e.Key);
		foreach (HotkeyRecord entry in entries)
		{
			dictionary[entry.Action] = entry.Key;
		}
		byte[] array = new byte[dictionary.Count * 4];
		int num = 0;
		foreach (KeyValuePair<ushort, ushort> item in dictionary.OrderBy((KeyValuePair<ushort, ushort> e) => e.Key))
		{
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(num), item.Key);
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(num + 2), item.Value);
			num += 4;
		}
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.Transaction = sqliteTransaction;
		string value = ((scope == 1) ? "account_hotkey" : "character_hotkey");
		string value2 = ((scope == 1) ? "account_id" : "character_id");
		sqliteCommand.CommandText = $"INSERT INTO {value}({value2},group_id,bindings) VALUES($id,$g,$b) ON CONFLICT({value2},group_id) DO UPDATE SET bindings=excluded.bindings";
		sqliteCommand.Parameters.AddWithValue("$id", (scope == 1) ? account : character);
		sqliteCommand.Parameters.AddWithValue("$g", group);
		sqliteCommand.Parameters.AddWithValue("$b", array);
		sqliteCommand.ExecuteNonQuery();
		if (scope == 1)
		{
			sqliteCommand.Parameters.Clear();
			sqliteCommand.CommandText = "DELETE FROM character_hotkey WHERE character_id=$c AND group_id=$g";
			sqliteCommand.Parameters.AddWithValue("$c", character);
			sqliteCommand.Parameters.AddWithValue("$g", group);
			sqliteCommand.ExecuteNonQuery();
		}
		HotkeySnapshot result = Snapshot(sqliteConnection, sqliteTransaction, account, character, group);
		sqliteTransaction.Commit();
		return result;
	}

	private static void Validate(byte scope, byte group, IReadOnlyList<HotkeyRecord> entries)
	{
		bool flag = scope > 1;
		if (!flag)
		{
			bool flag2 = (uint)(group - 3) <= 1u;
			flag = !flag2;
		}
		if (flag || entries.Count > 158 || entries.Any((HotkeyRecord e) => e.Action >= 158) || entries.Select((HotkeyRecord e) => e.Action).Distinct().Count() != entries.Count)
		{
			throw new ArgumentException("Invalid keyboard settings");
		}
	}

	private static void RequireOwner(SqliteConnection db, SqliteTransaction tx, long account, long character)
	{
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.CommandText = "SELECT 1 FROM character WHERE account_id=$a AND character_id=$c";
		sqliteCommand.Parameters.AddWithValue("$a", account);
		sqliteCommand.Parameters.AddWithValue("$c", character);
		if (sqliteCommand.ExecuteScalar() == null)
		{
			throw new InvalidDataException("Keyboard character is not owned by account");
		}
	}

	private static HotkeySnapshot Snapshot(SqliteConnection db, SqliteTransaction tx, long account, long character, byte group)
	{
		return new HotkeySnapshot(ReadScope(db, tx, account: true, account, group), ReadScope(db, tx, account: false, character, group));
	}

	private static HotkeyRecord[]? ReadScope(SqliteConnection db, SqliteTransaction tx, bool account, long id, byte group)
	{
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.CommandText = (account ? "SELECT bindings FROM account_hotkey WHERE account_id=$id AND group_id=$g" : "SELECT bindings FROM character_hotkey WHERE character_id=$id AND group_id=$g");
		sqliteCommand.Parameters.AddWithValue("$id", id);
		sqliteCommand.Parameters.AddWithValue("$g", group);
		if (!(sqliteCommand.ExecuteScalar() is byte[] array))
		{
			return null;
		}
		if (array.Length % 4 != 0)
		{
			throw new InvalidDataException("Corrupt keyboard bindings");
		}
		HotkeyRecord[] array2 = new HotkeyRecord[array.Length / 4];
		for (int i = 0; i < array2.Length; i++)
		{
			array2[i] = new HotkeyRecord(BinaryPrimitives.ReadUInt16LittleEndian(array.AsSpan(i * 4)), BinaryPrimitives.ReadUInt16LittleEndian(array.AsSpan(i * 4 + 2)));
		}
		Validate(0, group, array2);
		return array2;
	}
}
