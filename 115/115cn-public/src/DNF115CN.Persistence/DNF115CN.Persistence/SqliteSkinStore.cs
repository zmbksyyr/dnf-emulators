using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class SqliteSkinStore(SqliteConnectionFactory factory)
{
	internal static void MigrateCutscenes(SqliteConnection db, SqliteTransaction tx)
	{
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.CommandText = "CREATE TABLE character_skin_cutscene(\n    character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,\n    skin_ids BLOB NOT NULL CHECK(typeof(skin_ids)='blob' AND length(skin_ids)=80));";
		sqliteCommand.ExecuteNonQuery();
	}

	internal static void Migrate(SqliteConnection db, SqliteTransaction tx)
	{
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.CommandText = "CREATE TABLE account_skin(\n    account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,\n    skin_id INTEGER NOT NULL CHECK(skin_id BETWEEN 1 AND 4294967294),\n    PRIMARY KEY(account_id,skin_id));\nCREATE TABLE character_skin(\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\n    skin_id INTEGER NOT NULL CHECK(skin_id BETWEEN 1 AND 4294967294),\n    PRIMARY KEY(character_id,skin_id));\nCREATE TABLE character_skin_selection(\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\n    category INTEGER NOT NULL CHECK(category IN (0,2,6)),\n    skin_ids BLOB NOT NULL CHECK(length(skin_ids) IN (4,12)),\n    PRIMARY KEY(character_id,category));";
		sqliteCommand.ExecuteNonQuery();
	}

	public SkinOwnership Read(long account, long character)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction transaction = sqliteConnection.BeginTransaction();
		SqliteCommand c = sqliteConnection.CreateCommand();
		try
		{
			c.Transaction = transaction;
			c.Parameters.AddWithValue("$a", account);
			c.Parameters.AddWithValue("$c", character);
			c.CommandText = "SELECT 1 FROM character WHERE account_id=$a AND character_id=$c";
			if (c.ExecuteScalar() == null)
			{
				throw new InvalidDataException("Skin character ownership mismatch");
			}
			return new SkinOwnership(List("SELECT skin_id FROM character_skin WHERE character_id=$c ORDER BY skin_id"), List("SELECT skin_id FROM account_skin WHERE account_id=$a ORDER BY skin_id"));
		}
		finally
		{
			if (c != null)
			{
				((IDisposable)c).Dispose();
			}
		}
		uint[] List(string sql)
		{
			c.CommandText = sql;
			using SqliteDataReader sqliteDataReader = c.ExecuteReader();
			List<uint> list = new List<uint>();
			while (sqliteDataReader.Read())
			{
				list.Add(checked((uint)sqliteDataReader.GetInt64(0)));
			}
			return list.ToArray();
		}
	}

	public uint[]? Selected(long account, long character, uint category)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = ((category == 1) ? "SELECT s.skin_ids FROM character_skin_cutscene s JOIN character c USING(character_id) WHERE c.account_id=$a AND c.character_id=$c" : "SELECT s.skin_ids FROM character_skin_selection s JOIN character c USING(character_id) WHERE c.account_id=$a AND c.character_id=$c AND s.category=$g");
		sqliteCommand.Parameters.AddWithValue("$a", account);
		sqliteCommand.Parameters.AddWithValue("$c", character);
		sqliteCommand.Parameters.AddWithValue("$g", category);
		if (!(sqliteCommand.ExecuteScalar() is byte[] array))
		{
			return null;
		}
		uint[] array2 = new uint[array.Length / 4];
		for (int i = 0; i < array2.Length; i++)
		{
			array2[i] = BinaryPrimitives.ReadUInt32LittleEndian(array.AsSpan(i * 4));
		}
		return array2;
	}

	public bool Select(long account, long character, uint category, uint[] ids, IReadOnlySet<uint> defaults)
	{
		uint num = category;
		bool flag = ((num <= 2 || num == 6) ? true : false);
		if (!flag || ids.Length != ((category == 0) ? 3 : ((category != 1) ? 1 : 20)) || ids.Any((uint i) => i == uint.MaxValue || (category != 1 && i == 0)))
		{
			return false;
		}
		if (category == 1 && ids.Where((uint i) => i != 0).Distinct().Count() != ids.Count((uint i) => i != 0))
		{
			return false;
		}
		using (SqliteConnection sqliteConnection = factory.Open())
		{
			using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
			using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
			sqliteCommand.Transaction = sqliteTransaction;
			sqliteCommand.Parameters.AddWithValue("$a", account);
			sqliteCommand.Parameters.AddWithValue("$c", character);
			sqliteCommand.CommandText = "SELECT 1 FROM character WHERE account_id=$a AND character_id=$c";
			if (sqliteCommand.ExecuteScalar() == null)
			{
				flag = false;
			}
			else
			{
				sqliteCommand.Parameters.AddWithValue("$s", 0);
				foreach (uint item in ids.Where((uint i) => i != 0 && !defaults.Contains(i)))
				{
					sqliteCommand.Parameters["$s"].Value = item;
					sqliteCommand.CommandText = "SELECT 1 FROM character_skin WHERE character_id=$c AND skin_id=$s UNION SELECT 1 FROM account_skin WHERE account_id=$a AND skin_id=$s";
					if (sqliteCommand.ExecuteScalar() != null)
					{
						continue;
					}
					flag = false;
					goto end_IL_00e7;
				}
				byte[] array = new byte[ids.Length * 4];
				for (int num2 = 0; num2 < ids.Length; num2++)
				{
					BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(num2 * 4), ids[num2]);
				}
				sqliteCommand.Parameters.AddWithValue("$g", category);
				sqliteCommand.Parameters.AddWithValue("$b", array);
				sqliteCommand.CommandText = ((category == 1) ? "INSERT INTO character_skin_cutscene VALUES($c,$b) ON CONFLICT(character_id) DO UPDATE SET skin_ids=$b" : "INSERT INTO character_skin_selection VALUES($c,$g,$b) ON CONFLICT(character_id,category) DO UPDATE SET skin_ids=$b");
				sqliteCommand.ExecuteNonQuery();
				sqliteTransaction.Commit();
				flag = true;
			}
			end_IL_00e7:;
		}
		return flag;
	}

	internal static bool Unlock(SqliteConnection db, SqliteTransaction tx, long account, long character, SkinUnlock skin)
	{
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.Parameters.AddWithValue("$a", account);
		sqliteCommand.Parameters.AddWithValue("$c", character);
		sqliteCommand.Parameters.AddWithValue("$s", skin.Skin);
		sqliteCommand.CommandText = "SELECT 1 FROM account_skin WHERE account_id=$a AND skin_id=$s";
		if (sqliteCommand.ExecuteScalar() != null)
		{
			return false;
		}
		sqliteCommand.CommandText = (skin.AccountWide ? "INSERT OR IGNORE INTO account_skin VALUES($a,$s)" : "INSERT OR IGNORE INTO character_skin VALUES($c,$s)");
		return sqliteCommand.ExecuteNonQuery() == 1;
	}
}
