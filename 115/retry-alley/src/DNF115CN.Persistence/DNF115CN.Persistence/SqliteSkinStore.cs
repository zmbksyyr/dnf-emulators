using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class SqliteSkinStore(SqliteConnectionFactory factory, TimeProvider? clock = null)
{
	private readonly TimeProvider clock = clock ?? TimeProvider.System;

	// Resolve an isolated role lease before opening the transaction: its validation reads SQLite.
	// Without a lease the original clock is still sampled inside the transaction.
#nullable enable annotations
	public Func<long, long, DateTimeOffset?>? IsolatedFixtureUtc { get; init; }
#nullable restore annotations

	internal const string FullSelectionCheck = "(category IN (0,1) AND length(skin_ids)=80) OR (category=3 AND length(skin_ids)=16) OR (category IN (2,4,6,7,8) AND length(skin_ids)=4)";

	internal static void MigrateFullStorage(SqliteConnection db, SqliteTransaction tx)
	{
		using SqliteCommand command = db.CreateCommand();
		command.Transaction = tx;
		command.CommandText = """
			ALTER TABLE account_skin ADD COLUMN expires_at INTEGER NOT NULL DEFAULT 0 CHECK(expires_at BETWEEN 0 AND 2147483647);
			ALTER TABLE character_skin ADD COLUMN expires_at INTEGER NOT NULL DEFAULT 0 CHECK(expires_at BETWEEN 0 AND 2147483647);
			CREATE TABLE character_skin_selection_v2(
			    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
			    category INTEGER NOT NULL,
			    skin_ids BLOB NOT NULL CHECK(typeof(skin_ids)='blob'),
			    PRIMARY KEY(character_id,category),
			    CHECK((category IN (0,1) AND length(skin_ids)=80) OR (category=3 AND length(skin_ids)=16) OR (category IN (2,4,6,7,8) AND length(skin_ids)=4)));
			INSERT INTO character_skin_selection_v2(character_id,category,skin_ids)
			SELECT character_id,category,CASE WHEN category=0 THEN CAST(skin_ids || zeroblob(68) AS BLOB) ELSE skin_ids END
			FROM character_skin_selection;
			INSERT INTO character_skin_selection_v2(character_id,category,skin_ids)
			SELECT character_id,1,skin_ids FROM character_skin_cutscene;
			""";
		command.ExecuteNonQuery();
	}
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
		var fixture = IsolatedFixtureUtc?.Invoke(account, character);
		using SqliteConnection db = factory.Open();
		using SqliteTransaction tx = db.BeginTransaction();
		using SqliteCommand command = OwnerCommand(db, tx, account, character, (fixture ?? clock.GetUtcNow()).ToUnixTimeSeconds());
		if (!OwnsCharacter(command)) throw new InvalidDataException("Skin character ownership mismatch");
		Dictionary<uint, long> characterSkins = List("SELECT skin_id,expires_at FROM character_skin WHERE character_id=$c AND (expires_at=0 OR expires_at>=$now) ORDER BY skin_id");
		Dictionary<uint, long> accountSkins = List("SELECT skin_id,expires_at FROM account_skin WHERE account_id=$a AND (expires_at=0 OR expires_at>=$now) ORDER BY skin_id");
		return new SkinOwnership(characterSkins.Keys.ToArray(), accountSkins.Keys.ToArray())
		{
			CharacterExpirations = characterSkins,
			AccountExpirations = accountSkins
		};

		Dictionary<uint, long> List(string sql)
		{
			command.CommandText = sql;
			using SqliteDataReader reader = command.ExecuteReader();
			Dictionary<uint, long> result = new();
			while (reader.Read()) result.Add(checked((uint)reader.GetInt64(0)), reader.GetInt64(1));
			return result;
		}
	}

	public uint[]? Selected(long account, long character, uint category)
	{
		int width = Width(category);
		if (width == 0) return null;
		var fixture = IsolatedFixtureUtc?.Invoke(account, character);
		using SqliteConnection db = factory.Open();
		using SqliteTransaction tx = db.BeginTransaction();
		using SqliteCommand command = OwnerCommand(db, tx, account, character, (fixture ?? clock.GetUtcNow()).ToUnixTimeSeconds());
		if (!OwnsCharacter(command)) return null;
		command.Parameters.AddWithValue("$g", category);
		command.CommandText = "SELECT skin_ids FROM character_skin_selection_v2 WHERE character_id=$c AND category=$g";
		object? value = command.ExecuteScalar();
		if (value is not byte[])
		{
			command.CommandText = category == 1
				? "SELECT skin_ids FROM character_skin_cutscene WHERE character_id=$c"
				: "SELECT skin_ids FROM character_skin_selection WHERE character_id=$c AND category=$g";
			value = command.ExecuteScalar();
		}
		if (value is not byte[] bytes) return null;
		if (bytes.Length != width * 4 && !(category == 0 && bytes.Length == 12))
			throw new InvalidDataException("Invalid saved skin selection width");
		uint[] ids = new uint[width];
		for (int i = 0; i < bytes.Length / 4; i++) ids[i] = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(i * 4));
		command.Parameters.AddWithValue("$s", 0L);
		foreach (uint id in ids.Where(id => id != 0).Distinct())
		{
			command.Parameters["$s"].Value = (long)id;
			// A default need not have an ownership row. Clear only recorded expirations,
			// and keep a selection if the other ownership scope is still active.
			command.CommandText = "SELECT 1 FROM character_skin WHERE character_id=$c AND skin_id=$s AND expires_at>0 AND expires_at<$now UNION SELECT 1 FROM account_skin WHERE account_id=$a AND skin_id=$s AND expires_at>0 AND expires_at<$now";
			if (command.ExecuteScalar() is null || Active(command, id)) continue;
			for (int i = 0; i < ids.Length; i++) if (ids[i] == id) ids[i] = 0;
		}
		return ids;
	}

	public bool Select(long account, long character, uint category, uint[] ids, IReadOnlySet<uint> defaults)
		=> Select(account, character, category, ids, defaults, null);

	public bool Select(long account, long character, uint category, uint[] ids, IReadOnlySet<uint> defaults, Action? ensureCurrentSelection)
	{
		int width = Width(category);
		if (width == 0 || defaults is null || ids is null) return false;
		ids = category == 0 && ids.Length == 3 ? ids.Concat(new uint[17]).ToArray() : ids.ToArray();
		if (ids.Length != width || ids.Any(id => id == uint.MaxValue)
			|| (category == 0 && ids.Take(3).Any(id => id == 0))
			|| ((category == 2 || category == 6) && ids[0] == 0)
			|| (category == 1 && ids.Where(id => id != 0).Distinct().Count() != ids.Count(id => id != 0))) return false;
		var fixture = IsolatedFixtureUtc?.Invoke(account, character);
		using SqliteConnection db = factory.Open();
		using SqliteTransaction tx = db.BeginTransaction(deferred: false);
		long now = (fixture ?? clock.GetUtcNow()).ToUnixTimeSeconds();
		ensureCurrentSelection?.Invoke();
		using SqliteCommand command = OwnerCommand(db, tx, account, character, now);
		if (!OwnsCharacter(command)) return false;
		command.Parameters.AddWithValue("$s", 0L);
		foreach (uint id in ids.Where(id => id != 0 && !defaults.Contains(id)).Distinct())
			if (!Active(command, id)) return false;
		byte[] bytes = new byte[width * 4];
		for (int i = 0; i < width; i++) BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(i * 4), ids[i]);
		command.Parameters.AddWithValue("$g", category);
		command.Parameters.AddWithValue("$b", bytes);
		command.CommandText = "INSERT INTO character_skin_selection_v2(character_id,category,skin_ids) VALUES($c,$g,$b) ON CONFLICT(character_id,category) DO UPDATE SET skin_ids=excluded.skin_ids";
		command.ExecuteNonQuery();
		ensureCurrentSelection?.Invoke();
		tx.Commit();
		return true;
	}

	internal static bool Unlock(SqliteConnection db, SqliteTransaction tx, long account, long character, SkinUnlock skin)
	{
		uint[] ids = new[] { skin.Skin }.Concat(skin.AdditionalSkins ?? Array.Empty<uint>()).Distinct().ToArray();
		long now = skin.NowSeconds == 0 ? DateTimeOffset.UtcNow.ToUnixTimeSeconds() : skin.NowSeconds;
		if (ids.Length > 1024 || ids.Any(id => id == 0 || id == uint.MaxValue)
			|| now < 0 || skin.ExpiresAt < 0 || skin.ExpiresAt > int.MaxValue)
			throw new ArgumentException("Invalid skin ownership grant");
		if (skin.ExpiresAt != 0 && skin.ExpiresAt < now) return false;
		using SqliteCommand command = OwnerCommand(db, tx, account, character, now);
		if (!OwnsCharacter(command)) return false;
		command.Parameters.AddWithValue("$s", 0L);
		command.Parameters.AddWithValue("$expiry", skin.ExpiresAt);
		bool changed = false;
		foreach (uint id in ids)
		{
			command.Parameters["$s"].Value = (long)id;
			// An account entitlement covers a character grant only for its actual lifetime.
			// A character entitlement never blocks an account grant for the other characters.
			command.CommandText = "SELECT expires_at FROM account_skin WHERE account_id=$a AND skin_id=$s";
			if (Covers(command.ExecuteScalar())) continue;
			if (!skin.AccountWide)
			{
				command.CommandText = "SELECT expires_at FROM character_skin WHERE character_id=$c AND skin_id=$s";
				if (Covers(command.ExecuteScalar())) continue;
			}
			command.CommandText = skin.AccountWide
				? "INSERT INTO account_skin(account_id,skin_id,expires_at) VALUES($a,$s,$expiry) ON CONFLICT(account_id,skin_id) DO UPDATE SET expires_at=excluded.expires_at"
				: "INSERT INTO character_skin(character_id,skin_id,expires_at) VALUES($c,$s,$expiry) ON CONFLICT(character_id,skin_id) DO UPDATE SET expires_at=excluded.expires_at";
			changed |= command.ExecuteNonQuery() == 1;
		}
		return changed;

		bool Covers(object? existing)
		{
			if (existing is null) return false;
			long expiry = Convert.ToInt64(existing);
			return expiry == 0 || (expiry >= now && skin.ExpiresAt != 0 && (skin.PreserveActiveTerm || expiry >= skin.ExpiresAt));
		}
	}

	private static int Width(uint category) => category switch
	{
		0 or 1 => 20,
		3 => 4,
		2 or 4 or 6 or 7 or 8 => 1,
		_ => 0
	};

	private static SqliteCommand OwnerCommand(SqliteConnection db, SqliteTransaction tx, long account, long character, long now)
	{
		SqliteCommand command = db.CreateCommand();
		command.Transaction = tx;
		command.Parameters.AddWithValue("$a", account);
		command.Parameters.AddWithValue("$c", character);
		command.Parameters.AddWithValue("$now", now);
		return command;
	}

	private static bool OwnsCharacter(SqliteCommand command)
	{
		command.CommandText = "SELECT 1 FROM character WHERE account_id=$a AND character_id=$c";
		return command.ExecuteScalar() is not null;
	}

	private static bool Active(SqliteCommand command, uint skin)
	{
		command.Parameters["$s"].Value = (long)skin;
		command.CommandText = "SELECT 1 FROM character_skin WHERE character_id=$c AND skin_id=$s AND (expires_at=0 OR expires_at>=$now) UNION SELECT 1 FROM account_skin WHERE account_id=$a AND skin_id=$s AND (expires_at=0 OR expires_at>=$now)";
		return command.ExecuteScalar() is not null;
	}
}
