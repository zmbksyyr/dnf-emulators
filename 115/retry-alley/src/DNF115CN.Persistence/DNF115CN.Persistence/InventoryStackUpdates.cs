using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

internal static class InventoryStackUpdates
{
	public static void Validate(IReadOnlyList<InventoryStackUpdate> updates)
	{
		if (updates.Count > 1024 || updates.Select((InventoryStackUpdate u) => u.Before.Instance).Distinct().Count() != updates.Count)
		{
			throw new ArgumentException("Duplicate or excessive stack updates");
		}
		foreach (InventoryStackUpdate update in updates)
		{
			byte[] state = update.Before.State;
			byte[] after = update.After;
			bool flag = state.Length != 212 || after.Length != 212;
			if (!flag)
			{
				uint item = update.Before.Item;
				bool flag2 = ((item == 0 || item == uint.MaxValue) ? true : false);
				flag = flag2;
			}
			if (flag || BinaryPrimitives.ReadUInt32LittleEndian(state.AsSpan(2)) != update.Before.Item || !((ReadOnlySpan<byte>)state.AsSpan(0, 6)).SequenceEqual((ReadOnlySpan<byte>)after.AsSpan(0, 6)) || !((ReadOnlySpan<byte>)state.AsSpan(10)).SequenceEqual((ReadOnlySpan<byte>)after.AsSpan(10)) || BinaryPrimitives.ReadUInt32LittleEndian(after.AsSpan(6)) <= BinaryPrimitives.ReadUInt32LittleEndian(state.AsSpan(6)))
			{
				throw new ArgumentException("Stack grants may only increase the count of the same item");
			}
		}
	}

	public static bool Apply(SqliteConnection connection, SqliteTransaction transaction, long character, IReadOnlyList<InventoryStackUpdate> updates)
	{
		foreach (InventoryStackUpdate update in updates)
		{
			using SqliteCommand sqliteCommand = connection.CreateCommand();
			sqliteCommand.Transaction = transaction;
			sqliteCommand.CommandText = "UPDATE character_item SET state=$after\nWHERE character_id=$character AND instance_id=$instance AND item_id=$item\nAND space=$space AND slot=$slot AND state=$before AND sockets=$sockets AND auxiliary=$auxiliary";
			InventoryItemRecord before = update.Before;
			sqliteCommand.Parameters.AddWithValue("$character", character);
			sqliteCommand.Parameters.AddWithValue("$instance", before.Instance);
			sqliteCommand.Parameters.AddWithValue("$item", before.Item);
			sqliteCommand.Parameters.AddWithValue("$space", before.Address.Space);
			sqliteCommand.Parameters.AddWithValue("$slot", before.Address.Slot);
			sqliteCommand.Parameters.AddWithValue("$before", before.State);
			sqliteCommand.Parameters.AddWithValue("$after", update.After);
			sqliteCommand.Parameters.AddWithValue("$sockets", before.Sockets);
			sqliteCommand.Parameters.AddWithValue("$auxiliary", before.Auxiliary);
			if (sqliteCommand.ExecuteNonQuery() != 1)
			{
				return false;
			}
		}
		return true;
	}
}
