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

	internal static void EnsureExtendedTables(SqliteConnection db, SqliteTransaction? tx = null)
	{
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.CommandText = "CREATE TABLE IF NOT EXISTS character_skin_selection_ext(\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\n    category INTEGER NOT NULL CHECK(category IN (3,7,8)),\n    skin_ids BLOB NOT NULL CHECK(typeof(skin_ids)='blob' AND length(skin_ids) IN (4,16)),\n    PRIMARY KEY(character_id,category));\nCREATE TABLE IF NOT EXISTS character_skin_raid_frame(\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\n    skin_id INTEGER NOT NULL CHECK(skin_id BETWEEN 1 AND 4294967294),\n    PRIMARY KEY(character_id,skin_id));";
		sqliteCommand.ExecuteNonQuery();
	}

	// Keep the existing category CHECK constraints intact. Removing a collection entry also clears its selection.
	internal static void EnsureWeaponSelection(SqliteConnection db)
	{
		using var cmd = db.CreateCommand();
		cmd.CommandText = """
			CREATE TABLE IF NOT EXISTS character_weapon_skin_selection(
			    character_id INTEGER PRIMARY KEY, skin_id INTEGER NOT NULL,
			    FOREIGN KEY(character_id,skin_id) REFERENCES character_skin(character_id,skin_id) ON DELETE CASCADE)
			""";
		cmd.ExecuteNonQuery();
	}

	public uint SelectedWeapon(long account, long character)
	{
		using var db = factory.Open();
		using var cmd = db.CreateCommand();
		cmd.CommandText = "SELECT s.skin_id FROM character_weapon_skin_selection s JOIN character c USING(character_id) JOIN character_skin k USING(character_id,skin_id) WHERE c.account_id=$a AND c.character_id=$c";
		cmd.Parameters.AddWithValue("$a", account);
		cmd.Parameters.AddWithValue("$c", character);
		return checked((uint)(cmd.ExecuteScalar() as long? ?? 0));
	}

	// Legacy weapon collections live in character_skin. Only the weapon page may use
	// siblings' candidates; the game filters out skin catalog IDs and incompatible jobs.
	public uint[] SiblingSkinIds(long account, long character)
	{
		using var db = factory.Open();
		using var cmd = db.CreateCommand();
		cmd.CommandText = """
			SELECT DISTINCT s.skin_id FROM character_skin s JOIN character c USING(character_id)
			WHERE c.account_id=$a AND c.character_id<>$c
			AND EXISTS(SELECT 1 FROM character WHERE account_id=$a AND character_id=$c)
			""";
		cmd.Parameters.AddWithValue("$a", account);
		cmd.Parameters.AddWithValue("$c", character);
		using var reader = cmd.ExecuteReader();
		var ids = new List<uint>();
		while (reader.Read()) ids.Add(checked((uint)reader.GetInt64(0)));
		return ids.ToArray();
	}

	public bool SelectWeapon(long account, long character, uint id)
	{
		using var db = factory.Open();
		using var tx = db.BeginTransaction(deferred: false);
		using var cmd = db.CreateCommand();
		cmd.Transaction = tx;
		cmd.Parameters.AddWithValue("$a", account);
		cmd.Parameters.AddWithValue("$c", character);
		cmd.Parameters.AddWithValue("$id", id);
		// Preserve the v83 FK and independent per-character selection. Only materialize
		// an owned weapon for the active character, never another category or account.
		if (id != 0)
		{
			cmd.CommandText = """
				INSERT OR IGNORE INTO character_skin(character_id,skin_id)
				SELECT character_id,$id FROM character WHERE account_id=$a AND character_id=$c AND (
					EXISTS(SELECT 1 FROM account_skin WHERE account_id=$a AND skin_id=$id) OR
					EXISTS(SELECT 1 FROM character_skin s JOIN character c USING(character_id)
					       WHERE c.account_id=$a AND s.skin_id=$id))
				""";
			cmd.ExecuteNonQuery();
		}
		cmd.CommandText = "SELECT 1 FROM character WHERE account_id=$a AND character_id=$c AND ($id=0 OR EXISTS(SELECT 1 FROM character_skin WHERE character_id=$c AND skin_id=$id))";
		if (cmd.ExecuteScalar() == null) return false;
		cmd.CommandText = id == 0 ? "DELETE FROM character_weapon_skin_selection WHERE character_id=$c" :
			"INSERT INTO character_weapon_skin_selection(character_id,skin_id) VALUES($c,$id) ON CONFLICT(character_id) DO UPDATE SET skin_id=excluded.skin_id";
		cmd.ExecuteNonQuery();
		tx.Commit();
		return true;
	}

	public uint[]? Selected(long account, long character, uint category)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		if (category is 3 or 7 or 8)
		{
			EnsureExtendedTables(sqliteConnection);
		}
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = category switch
		{
			1u => "SELECT s.skin_ids FROM character_skin_cutscene s JOIN character c USING(character_id) WHERE c.account_id=$a AND c.character_id=$c",
			3u or 7u or 8u => "SELECT s.skin_ids FROM character_skin_selection_ext s JOIN character c USING(character_id) WHERE c.account_id=$a AND c.character_id=$c AND s.category=$g",
			_ => "SELECT s.skin_ids FROM character_skin_selection s JOIN character c USING(character_id) WHERE c.account_id=$a AND c.character_id=$c AND s.category=$g",
		};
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

	public uint[] SelectedRaidFrames(long account, long character)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		EnsureExtendedTables(sqliteConnection);
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT s.skin_id FROM character_skin_raid_frame s JOIN character c USING(character_id) WHERE c.account_id=$a AND c.character_id=$c ORDER BY s.skin_id";
		sqliteCommand.Parameters.AddWithValue("$a", account);
		sqliteCommand.Parameters.AddWithValue("$c", character);
		using SqliteDataReader reader = sqliteCommand.ExecuteReader();
		List<uint> list = new List<uint>();
		while (reader.Read())
		{
			list.Add(checked((uint)reader.GetInt64(0)));
		}
		return list.ToArray();
	}

	public bool UpdateRaidFrame(long account, long character, uint skinId, bool add, uint? defaultRaidFrame)
	{
		if (skinId == 0 || skinId == uint.MaxValue)
		{
			return false;
		}
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
		EnsureExtendedTables(sqliteConnection, sqliteTransaction);
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.Transaction = sqliteTransaction;
		sqliteCommand.Parameters.AddWithValue("$a", account);
		sqliteCommand.Parameters.AddWithValue("$c", character);
		sqliteCommand.Parameters.AddWithValue("$s", skinId);
		sqliteCommand.CommandText = "SELECT 1 FROM character WHERE account_id=$a AND character_id=$c";
		if (sqliteCommand.ExecuteScalar() == null)
		{
			return false;
		}
		if (add && (!defaultRaidFrame.HasValue || skinId != defaultRaidFrame.Value))
		{
			sqliteCommand.CommandText = "SELECT 1 FROM character_skin WHERE character_id=$c AND skin_id=$s UNION SELECT 1 FROM account_skin WHERE account_id=$a AND skin_id=$s";
			if (sqliteCommand.ExecuteScalar() == null)
			{
				return false;
			}
		}
		sqliteCommand.CommandText = add
			? "INSERT OR IGNORE INTO character_skin_raid_frame(character_id,skin_id) VALUES($c,$s)"
			: "DELETE FROM character_skin_raid_frame WHERE character_id=$c AND skin_id=$s";
		sqliteCommand.ExecuteNonQuery();
		sqliteTransaction.Commit();
		return true;
	}

	public bool Select(long account, long character, uint category, uint[] ids, IReadOnlySet<uint> defaults)
	{
		int expectedLength = category switch
		{
			0u => 3,
			1u => 20,
			2u or 6u or 7u or 8u => 1,
			3u => 4,
			_ => -1,
		};
		bool zeroAllowed = category is 1u or 3u;
		bool flag = expectedLength > 0;
		if (!flag || ids.Length != expectedLength || ids.Any((uint i) => i == uint.MaxValue || (!zeroAllowed && i == 0)))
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
			if (category is 3u or 7u or 8u)
			{
				EnsureExtendedTables(sqliteConnection, sqliteTransaction);
			}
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
				sqliteCommand.CommandText = category switch
				{
					1u => "INSERT INTO character_skin_cutscene(character_id,skin_ids) VALUES($c,$b) ON CONFLICT(character_id) DO UPDATE SET skin_ids=$b",
					3u or 7u or 8u => "INSERT INTO character_skin_selection_ext(character_id,category,skin_ids) VALUES($c,$g,$b) ON CONFLICT(character_id,category) DO UPDATE SET skin_ids=$b",
					_ => "INSERT INTO character_skin_selection(character_id,category,skin_ids) VALUES($c,$g,$b) ON CONFLICT(character_id,category) DO UPDATE SET skin_ids=$b",
				};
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
		SqliteParameter skinParam = sqliteCommand.Parameters.AddWithValue("$s", 0);
		int unlocked = 0;
		foreach (uint skinId in skin.AllSkins())
		{
			skinParam.Value = skinId;
			sqliteCommand.CommandText = "SELECT 1 FROM account_skin WHERE account_id=$a AND skin_id=$s";
			if (sqliteCommand.ExecuteScalar() != null)
			{
				continue;
			}
			sqliteCommand.CommandText = (skin.AccountWide ? "INSERT OR IGNORE INTO account_skin(account_id,skin_id) VALUES($a,$s)" : "INSERT OR IGNORE INTO character_skin(character_id,skin_id) VALUES($c,$s)");
			if (sqliteCommand.ExecuteNonQuery() == 1)
			{
				unlocked++;
			}
		}
		return unlocked > 0;
	}
}
