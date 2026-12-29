using System.Collections.Generic;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class SqliteWishStore(SqliteConnectionFactory factory)
{
	public uint[][] Read(long account, long character)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT w.kind,w.slot,w.item_id FROM character_wish_item w JOIN character c USING(character_id) WHERE c.account_id=$a AND c.character_id=$c ORDER BY w.kind,w.slot";
		sqliteCommand.Parameters.AddWithValue("$a", account);
		sqliteCommand.Parameters.AddWithValue("$c", character);
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		List<uint>[] array = new List<uint>[2]
		{
			new List<uint>(),
			new List<uint>()
		};
		while (sqliteDataReader.Read())
		{
			List<uint> list = array[sqliteDataReader.GetInt32(0)];
			int @int = sqliteDataReader.GetInt32(1);
			while (list.Count <= @int)
			{
				list.Add(0u);
			}
			list[@int] = checked((uint)sqliteDataReader.GetInt64(2));
		}
		return array.Select((List<uint> r) => r.ToArray()).ToArray();
	}

	public bool Save(long account, long character, byte kind, IReadOnlyList<uint> items)
	{
		if (kind > 1 || items.Count > 5 || items.Any((uint i) => i == uint.MaxValue) || items.Where((uint i) => i != 0).Distinct().Count() != Enumerable.Count(items, (uint i) => i != 0))
		{
			return false;
		}
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.Transaction = sqliteTransaction;
		sqliteCommand.CommandText = "SELECT 1 FROM character WHERE account_id=$a AND character_id=$c";
		sqliteCommand.Parameters.AddWithValue("$a", account);
		sqliteCommand.Parameters.AddWithValue("$c", character);
		if (sqliteCommand.ExecuteScalar() == null)
		{
			return false;
		}
		sqliteCommand.Parameters.AddWithValue("$k", kind);
		sqliteCommand.CommandText = "DELETE FROM character_wish_item WHERE character_id=$c AND kind=$k";
		sqliteCommand.ExecuteNonQuery();
		sqliteCommand.CommandText = "INSERT INTO character_wish_item(character_id,kind,slot,item_id) VALUES($c,$k,$s,$i)";
		sqliteCommand.Parameters.AddWithValue("$s", 0);
		sqliteCommand.Parameters.AddWithValue("$i", 0L);
		for (int num = 0; num < items.Count; num++)
		{
			if (items[num] != 0)
			{
				sqliteCommand.Parameters["$s"].Value = num;
				sqliteCommand.Parameters["$i"].Value = (long)items[num];
				sqliteCommand.ExecuteNonQuery();
			}
		}
		sqliteTransaction.Commit();
		return true;
	}

	internal static void Migrate(SqliteConnection db, SqliteTransaction tx)
	{
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.CommandText = "CREATE TABLE character_wish_item(\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\n    kind INTEGER NOT NULL CHECK(kind BETWEEN 0 AND 1),\n    slot INTEGER NOT NULL CHECK(slot BETWEEN 0 AND 4),\n    item_id INTEGER NOT NULL CHECK(item_id BETWEEN 1 AND 4294967294),\n    PRIMARY KEY(character_id,kind,slot), UNIQUE(character_id,kind,item_id));";
		sqliteCommand.ExecuteNonQuery();
	}
}
