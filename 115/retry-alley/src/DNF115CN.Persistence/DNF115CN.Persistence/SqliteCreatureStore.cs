using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class SqliteCreatureStore(SqliteConnectionFactory factory)
{
	public IReadOnlyDictionary<long, CreatureState> Ensure(long account, long character, IReadOnlyList<CreatureIdentity> pets)
        => EnsureValidated(null, account, character, pets);

    public IReadOnlyDictionary<long, CreatureState> EnsureValidated(Action? ensureCurrent, long account, long character, IReadOnlyList<CreatureIdentity> pets)
	{
		if (pets.Select((CreatureIdentity p) => p.Instance).Distinct().Count() != pets.Count || pets.Any(delegate(CreatureIdentity p)
		{
			bool flag = p.Instance <= 0;
			if (!flag)
			{
				uint item = p.Item;
				bool flag2 = ((item == 0 || item == uint.MaxValue) ? true : false);
				flag = flag2;
			}
			return flag;
		}))
		{
			throw new ArgumentException("Invalid creature identities");
		}
		if (pets.Count == 0)
		{
			return new Dictionary<long, CreatureState>();
		}
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
        ensureCurrent?.Invoke();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.Transaction = sqliteTransaction;
		sqliteCommand.Parameters.AddWithValue("$a", account);
		sqliteCommand.Parameters.AddWithValue("$c", character);
		sqliteCommand.CommandText = "SELECT EXISTS(SELECT 1 FROM character WHERE account_id=$a AND character_id=$c)";
		if (Convert.ToInt32(sqliteCommand.ExecuteScalar()) != 1)
		{
			throw new InvalidDataException("Creature character is not owned");
		}
		sqliteCommand.CommandText = "SELECT instance_id,item_id FROM character_item WHERE character_id=$c\r\nUNION ALL SELECT instance_id,item_id FROM account_storage_item WHERE account_id=$a;";
		Dictionary<long, uint> owned = new Dictionary<long, uint>();
		using (SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader())
		{
			while (sqliteDataReader.Read())
			{
				owned.Add(sqliteDataReader.GetInt64(0), checked((uint)sqliteDataReader.GetInt64(1)));
			}
		}
		if (pets.Any((CreatureIdentity p) => owned.GetValueOrDefault(p.Instance) != p.Item))
		{
			throw new InvalidDataException("Creature instance is not owned");
		}
		sqliteCommand.Parameters.AddWithValue("$i", 0L);
		sqliteCommand.Parameters.AddWithValue("$t", 0L);
		sqliteCommand.Parameters.AddWithValue("$xp", 0L);
		foreach (CreatureIdentity pet in pets)
		{
			sqliteCommand.Parameters["$i"].Value = pet.Instance;
			sqliteCommand.Parameters["$t"].Value = (long)pet.Item;
			sqliteCommand.Parameters["$xp"].Value = (long)pet.InitialExperience;
			sqliteCommand.CommandText = "INSERT INTO item_creature(account_id,instance_id,item_id,experience) SELECT $a,$i,$t,$xp WHERE NOT EXISTS(SELECT 1 FROM item_creature WHERE instance_id=$i)";
			sqliteCommand.ExecuteNonQuery();
		}
		sqliteCommand.CommandText = "SELECT instance_id,item_id,creature_key,experience,satiety,name,fraction FROM item_creature WHERE account_id=$a";
		Dictionary<long, uint> dictionary = pets.ToDictionary((CreatureIdentity p) => p.Instance, (CreatureIdentity p) => p.Item);
		Dictionary<long, CreatureState> dictionary2 = new Dictionary<long, CreatureState>();
		using (SqliteDataReader sqliteDataReader2 = sqliteCommand.ExecuteReader())
		{
			while (sqliteDataReader2.Read())
			{
				long @int = sqliteDataReader2.GetInt64(0);
				if (dictionary.TryGetValue(@int, out var value))
				{
					if (sqliteDataReader2.GetInt64(1) != value)
					{
						throw new InvalidDataException("Creature identity changed template");
					}
					dictionary2.Add(@int, checked(new CreatureState(@int, value, (uint)sqliteDataReader2.GetInt64(2), (uint)sqliteDataReader2.GetInt64(3), (byte)sqliteDataReader2.GetInt32(4), (byte[])sqliteDataReader2[5], sqliteDataReader2.GetInt32(6))));
				}
			}
		}
		if (dictionary2.Count != pets.Count)
		{
			throw new InvalidDataException("Creature identity changed owner");
		}
        ensureCurrent?.Invoke();
		sqliteTransaction.Commit();
		return dictionary2;
	}

	/// <summary>Quest predicates can run inside another write transaction. This read has no initialization side effects.</summary>
	public IReadOnlyDictionary<long, uint> ReadOwnedExperience(long account, long character, IReadOnlyList<CreatureIdentity> pets)
	{
		if (pets.Any(p => p.Instance <= 0 || p.Item is 0 or uint.MaxValue)
			|| pets.Select(p => p.Instance).Distinct().Count() != pets.Count)
			throw new ArgumentException("Invalid creature identities");
		if (pets.Count == 0) return new Dictionary<long, uint>();
		Dictionary<long, CreatureIdentity> requested = pets.ToDictionary(p => p.Instance);
		Dictionary<long, uint> result = new();
		using SqliteConnection db = factory.Open();
		using SqliteCommand command = db.CreateCommand();
		command.CommandText = """
SELECT o.instance_id,o.item_id,s.account_id,s.item_id,s.experience
FROM (SELECT i.instance_id,i.item_id FROM character_item i JOIN character c USING(character_id)
      WHERE c.account_id=$a AND c.character_id=$c
      UNION ALL SELECT instance_id,item_id FROM account_storage_item WHERE account_id=$a
      AND EXISTS(SELECT 1 FROM character WHERE account_id=$a AND character_id=$c)) o
LEFT JOIN item_creature s ON s.instance_id=o.instance_id;
""";
		command.Parameters.AddWithValue("$a", account);
		command.Parameters.AddWithValue("$c", character);
		using SqliteDataReader reader = command.ExecuteReader();
		while (reader.Read())
		{
			long instance = reader.GetInt64(0);
			if (!requested.TryGetValue(instance, out CreatureIdentity? pet)) continue;
			if (reader.GetInt64(1) != pet.Item || (!reader.IsDBNull(2)
				&& (reader.GetInt64(2) != account || reader.GetInt64(3) != pet.Item)))
				throw new InvalidDataException("Creature identity changed owner or template");
			result.Add(instance, reader.IsDBNull(4) ? pet.InitialExperience : checked((uint)reader.GetInt64(4)));
		}
		if (result.Count != pets.Count) throw new InvalidDataException("Creature instance is not owned");
		return result;
	}

	internal static bool Award(SqliteConnection db, SqliteTransaction tx, long account, long character, CreatureExperienceGrant grant)
	{
		if (grant.Instance <= 0 || grant.Item == 0 || grant.Amount == 0 || grant.Maximum == 0)
		{
			throw new ArgumentException("Invalid creature experience grant");
		}
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.CommandText = "UPDATE item_creature SET experience=MIN($max,experience+$amount)\r\nWHERE account_id=$a AND instance_id=$i AND item_id=$t AND experience <= $max AND satiety>0\r\n  AND EXISTS(SELECT 1 FROM character_item i JOIN character c USING(character_id)\r\n             WHERE c.character_id=$c AND c.account_id=$a AND i.instance_id=$i AND i.item_id=$t AND i.space=3 AND i.slot=26);";
		sqliteCommand.Parameters.AddWithValue("$a", account);
		sqliteCommand.Parameters.AddWithValue("$c", character);
		sqliteCommand.Parameters.AddWithValue("$i", grant.Instance);
		sqliteCommand.Parameters.AddWithValue("$t", (long)grant.Item);
		sqliteCommand.Parameters.AddWithValue("$max", (long)grant.Maximum);
		sqliteCommand.Parameters.AddWithValue("$amount", (long)grant.Amount);
		return sqliteCommand.ExecuteNonQuery() == 1;
	}

	internal static bool ApplyExperienceItem(SqliteConnection db, SqliteTransaction tx, long account, long character, CreatureExperienceChange change)
	{
		if (change.Instance <= 0 || change.Item is 0 or uint.MaxValue || change.Expected >= change.Value
			|| change.Value > change.Maximum || change.ExpectedItemState.Length != 212)
			throw new ArgumentException("Invalid creature experience item change");
		using SqliteCommand command = db.CreateCommand();
		command.Transaction = tx;
		command.CommandText = """
UPDATE item_creature SET experience=$new
WHERE account_id=$a AND instance_id=$i AND item_id=$t AND experience=$old
AND EXISTS(SELECT 1 FROM character_item i JOIN character c USING(character_id)
           WHERE c.character_id=$c AND c.account_id=$a AND i.instance_id=$i AND i.item_id=$t
             AND i.space=3 AND i.slot=26 AND i.state=$state);
""";
		command.Parameters.AddWithValue("$a", account);
		command.Parameters.AddWithValue("$c", character);
		command.Parameters.AddWithValue("$i", change.Instance);
		command.Parameters.AddWithValue("$t", (long)change.Item);
		command.Parameters.AddWithValue("$old", (long)change.Expected);
		command.Parameters.AddWithValue("$new", (long)change.Value);
		command.Parameters.AddWithValue("$state", change.ExpectedItemState);
		return command.ExecuteNonQuery() == 1;
	}

	internal static void Migrate(SqliteConnection db, SqliteTransaction tx)
	{
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.CommandText = "CREATE TABLE item_creature(\r\n    creature_key INTEGER PRIMARY KEY AUTOINCREMENT CHECK(creature_key BETWEEN 1 AND 4294967295),\r\n    account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,\r\n    instance_id INTEGER NOT NULL UNIQUE CHECK(instance_id>0), item_id INTEGER NOT NULL CHECK(item_id BETWEEN 1 AND 4294967294),\r\n    experience INTEGER NOT NULL DEFAULT 0 CHECK(experience BETWEEN 0 AND 4294967295),\r\n    satiety INTEGER NOT NULL DEFAULT 100 CHECK(satiety BETWEEN 0 AND 100),\r\n    name BLOB NOT NULL DEFAULT X'' CHECK(length(name)<30),\r\n    fraction INTEGER NOT NULL DEFAULT 0 CHECK(fraction BETWEEN -359 AND 359));\r\nCREATE INDEX ix_item_creature_account ON item_creature(account_id);\r\nCREATE TABLE character_creature_clock(\r\n    character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,\r\n    session_key TEXT NOT NULL, last_seconds INTEGER NOT NULL CHECK(last_seconds>=0));";
		sqliteCommand.ExecuteNonQuery();
	}

	internal static bool Feed(SqliteConnection db, SqliteTransaction tx, long account, long character, CreatureSatietyChange change)
	{
		if (change.Instance <= 0 || change.Item == 0 || change.Expected >= change.Value || change.Value > 100)
		{
			throw new ArgumentException("Invalid creature feeding plan");
		}
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.CommandText = "UPDATE item_creature SET satiety=$new,fraction=0 WHERE account_id=$a AND instance_id=$i AND item_id=$t AND satiety=$old\r\nAND EXISTS(SELECT 1 FROM character_item i JOIN character c USING(character_id)\r\n           WHERE c.character_id=$c AND c.account_id=$a AND i.instance_id=$i AND i.item_id=$t AND i.space=3 AND i.slot=26);";
		sqliteCommand.Parameters.AddWithValue("$a", account);
		sqliteCommand.Parameters.AddWithValue("$c", character);
		sqliteCommand.Parameters.AddWithValue("$i", change.Instance);
		sqliteCommand.Parameters.AddWithValue("$t", (long)change.Item);
		sqliteCommand.Parameters.AddWithValue("$old", change.Expected);
		sqliteCommand.Parameters.AddWithValue("$new", change.Value);
		return sqliteCommand.ExecuteNonQuery() == 1;
	}

	public bool HatchAndEquip(long account, long character, string key, byte[] identity, InventoryItemRecord egg, uint output, byte[] grownState, uint initialExperience, InventoryItemRecord? displaced)
		=> HatchAndEquipValidated(null, null, account, character, key, identity, egg, output, grownState, initialExperience, displaced);

	public bool HatchAndEquipValidated(Action? validateNewHatch, Action? ensureCurrentSelection, long account, long character, string key, byte[] identity, InventoryItemRecord egg, uint output, byte[] grownState, uint initialExperience, InventoryItemRecord? displaced)
	{
		ItemAddress itemAddress = new ItemAddress(3, 26);
		int length = key.Length;
		bool flag = ((length > 128 || length == 0) ? true : false);
		bool flag2 = flag;
		if (!flag2)
		{
			int num = identity.Length;
			bool flag3 = ((num > 65536 || num == 0) ? true : false);
			flag2 = flag3;
		}
		bool flag4 = flag2 || egg.Instance <= 0 || egg.Address.Space != 7 || egg.State.Length != 212 || grownState.Length != 212;
		if (!flag4)
		{
			bool flag3 = ((output > int.MaxValue || output == 0) ? true : false);
			flag4 = flag3;
		}
		if (!flag4 && output != egg.Item && egg.Sockets.Length == 0 && egg.Auxiliary.Length == 0)
		{
			byte[] fusion = egg.Fusion;
			if ((fusion == null || fusion.Length <= 0) && BinaryPrimitives.ReadUInt32LittleEndian(egg.State.AsSpan(2)) == egg.Item && BinaryPrimitives.ReadUInt32LittleEndian(grownState.AsSpan(2)) == output && ((ReadOnlySpan<byte>)egg.State.AsSpan(0, 2)).SequenceEqual((ReadOnlySpan<byte>)grownState.AsSpan(0, 2)) && ((ReadOnlySpan<byte>)egg.State.AsSpan(6)).SequenceEqual((ReadOnlySpan<byte>)grownState.AsSpan(6)) && ((object)displaced == null || (displaced.Instance != egg.Instance && !(displaced.Address != itemAddress))))
			{
				using (SqliteConnection sqliteConnection = factory.Open())
				{
					using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
					ensureCurrentSelection?.Invoke();
					using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
					sqliteCommand.Transaction = sqliteTransaction;
					sqliteCommand.Parameters.AddWithValue("$a", account);
					sqliteCommand.Parameters.AddWithValue("$c", character);
					sqliteCommand.Parameters.AddWithValue("$i", egg.Instance);
					sqliteCommand.Parameters.AddWithValue("$key", key);
					sqliteCommand.CommandText = "SELECT EXISTS(SELECT 1 FROM character WHERE account_id=$a AND character_id=$c)";
					if (Convert.ToInt32(sqliteCommand.ExecuteScalar()) != 1)
					{
						flag4 = false;
					}
					else
					{
						byte[] array = SHA256.HashData(identity);
						sqliteCommand.CommandText = "SELECT request_hash FROM character_item_use WHERE character_id=$c AND operation_key=$key";
						if (sqliteCommand.ExecuteScalar() is byte[] array2)
						{
							flag4 = ((ReadOnlySpan<byte>)array2.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)array);
						}
						else
						{
							validateNewHatch?.Invoke();
							sqliteCommand.Parameters.AddWithValue("$other", displaced?.Instance ?? (-1));
							sqliteCommand.CommandText = "SELECT EXISTS(SELECT 1 FROM character_item_appearance WHERE base_instance IN ($i,$other) OR look_instance IN ($i,$other))";
							if (Convert.ToInt32(sqliteCommand.ExecuteScalar()) != 0)
							{
								flag4 = false;
							}
							else
							{
								sqliteCommand.CommandText = "SELECT EXISTS(SELECT 1 FROM item_creature WHERE instance_id=$i)";
								if (Convert.ToInt32(sqliteCommand.ExecuteScalar()) != 0)
								{
									flag4 = false;
								}
								else
								{
									sqliteCommand.CommandText = "SELECT instance_id FROM character_item WHERE character_id=$c AND space=3 AND slot=26";
									if (sqliteCommand.ExecuteScalar() as long? != displaced?.Instance)
									{
										flag4 = false;
									}
									else
									{
										List<EquipmentRelocation> list = new List<EquipmentRelocation>
										{
											new EquipmentRelocation(egg, itemAddress)
										};
										if ((object)displaced != null)
										{
											list.Add(new EquipmentRelocation(displaced, egg.Address));
										}
										if (!SqliteInventoryStore.RelocateEquipment(sqliteConnection, sqliteTransaction, character, list))
										{
											flag4 = false;
										}
										else
										{
											sqliteCommand.Parameters.AddWithValue("$t", output);
											sqliteCommand.Parameters.AddWithValue("$state", grownState);
											sqliteCommand.Parameters.AddWithValue("$xp", initialExperience);
											sqliteCommand.CommandText = "UPDATE character_item SET item_id=$t,state=$state WHERE character_id=$c AND instance_id=$i AND space=3 AND slot=26";
											if (sqliteCommand.ExecuteNonQuery() != 1)
											{
												flag4 = false;
											}
											else
											{
												sqliteCommand.CommandText = "INSERT INTO item_creature(account_id,instance_id,item_id,experience) VALUES($a,$i,$t,$xp)";
												sqliteCommand.ExecuteNonQuery();
												sqliteCommand.Parameters.AddWithValue("$hash", array);
												sqliteCommand.CommandText = "INSERT INTO character_item_use(character_id,operation_key,request_hash,response) VALUES($c,$key,$hash,X'01')";
												sqliteCommand.ExecuteNonQuery();
												validateNewHatch?.Invoke();
												ensureCurrentSelection?.Invoke();
												sqliteTransaction.Commit();
												flag4 = true;
											}
										}
									}
								}
							}
						}
					}
				}
				return flag4;
			}
		}
		throw new ArgumentException("Invalid creature hatch movement");
	}

	public bool BeginSession(long account, long character, string session, long now)
        => BeginSessionValidated(null, account, character, session, now);

    public bool BeginSessionValidated(Action? ensureCurrent, long account, long character, string session, long now)
	{
		if (!Guid.TryParseExact(session, "N", out var _) || now < 0)
		{
			throw new ArgumentException("Invalid creature clock");
		}
		using SqliteConnection sqliteConnection = factory.Open();
        using SqliteTransaction tx = sqliteConnection.BeginTransaction(deferred: false);
        ensureCurrent?.Invoke();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
        sqliteCommand.Transaction = tx;
		sqliteCommand.CommandText = "INSERT INTO character_creature_clock SELECT character_id,$s,$now FROM character WHERE account_id=$a AND character_id=$c\r\nON CONFLICT(character_id) DO UPDATE SET session_key=$s,last_seconds=$now;";
		sqliteCommand.Parameters.AddWithValue("$a", account);
		sqliteCommand.Parameters.AddWithValue("$c", character);
		sqliteCommand.Parameters.AddWithValue("$s", session);
		sqliteCommand.Parameters.AddWithValue("$now", now);
		bool accepted = sqliteCommand.ExecuteNonQuery() == 1;
        ensureCurrent?.Invoke();
        tx.Commit();
        return accepted;
	}

	public CreatureLoyaltyResult Advance(long account, long character, string session, long now, bool inDungeon, IReadOnlySet<uint> petTemplates, IReadOnlyDictionary<long, InventoryItemRecord> foodRows)
        => AdvanceValidated(null, null, false, null, null, account, character, session, now, inDungeon, petTemplates, foodRows);

    /// <summary>The Tick's source snapshot and selection are revalidated under the writer, then immediately before commit.</summary>
    public CreatureLoyaltyResult AdvanceValidated(Func<bool>? isCurrent, Func<InventoryItemRecord, bool>? canConsume, bool validateWornSnapshot,
        InventoryItemRecord? expectedWorn, uint? expectedExperience,
        long account, long character, string session, long now, bool inDungeon, IReadOnlySet<uint> petTemplates, IReadOnlyDictionary<long, InventoryItemRecord> foodRows)
	{
		if (now < 0)
		{
			throw new ArgumentException("Invalid creature clock");
		}
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
        if (isCurrent?.Invoke() == false) return new(false, false, false);
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.Transaction = sqliteTransaction;
		sqliteCommand.Parameters.AddWithValue("$a", account);
		sqliteCommand.Parameters.AddWithValue("$c", character);
		sqliteCommand.Parameters.AddWithValue("$s", session);
		sqliteCommand.Parameters.AddWithValue("$now", now);
		sqliteCommand.CommandText = "SELECT t.last_seconds FROM character_creature_clock t JOIN character c USING(character_id) WHERE c.account_id=$a AND c.character_id=$c AND t.session_key=$s";
		if (!(sqliteCommand.ExecuteScalar() is long num))
		{
			return new CreatureLoyaltyResult(Accepted: false, Changed: false, Fed: false);
		}
		if (now <= num)
		{
			return new CreatureLoyaltyResult(Accepted: true, Changed: false, Fed: false);
		}
		long num2 = now - num;
        if (validateWornSnapshot)
        {
            sqliteCommand.CommandText = "SELECT i.instance_id,i.item_id,i.space,i.slot,i.state,i.sockets,i.auxiliary,i.fusion,i.avatar_suffix,p.experience FROM character_item i JOIN item_creature p USING(instance_id) WHERE i.character_id=$c AND i.space=3 AND i.slot=26";
            using SqliteDataReader worn = sqliteCommand.ExecuteReader();
            bool present = worn.Read();
            if (expectedWorn == null ? present : (!present || !Matches(worn, expectedWorn) || (expectedExperience.HasValue && worn.GetInt64(9) != expectedExperience.Value)))
                return new(false, false, false);
        }
		sqliteCommand.CommandText = "SELECT p.instance_id,p.item_id,p.satiety,p.fraction,i.space,i.slot FROM item_creature p\r\nJOIN character_item i ON i.instance_id=p.instance_id AND i.item_id=p.item_id\r\nWHERE p.account_id=$a AND i.character_id=$c AND (i.space=7 OR i.space=3)\r\nORDER BY CASE WHEN i.space=3 AND i.slot=26 THEN 0 ELSE 1 END,p.instance_id;";
		List<(long, int, int, bool)> list = new List<(long, int, int, bool)>();
		using (SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader())
		{
			while (sqliteDataReader.Read())
			{
				if (petTemplates.Contains(checked((uint)sqliteDataReader.GetInt64(1))))
				{
					list.Add((sqliteDataReader.GetInt64(0), sqliteDataReader.GetInt32(2), sqliteDataReader.GetInt32(3), sqliteDataReader.GetInt32(4) == 3 && sqliteDataReader.GetInt32(5) == 26));
				}
			}
		}
		sqliteCommand.CommandText = "SELECT instance_id,item_id,space,slot,state,sockets,auxiliary,fusion,avatar_suffix FROM character_item WHERE character_id=$c AND space=7 AND slot BETWEEN 376 AND 431 ORDER BY slot";
		List<(long, byte[], uint)> list2 = new List<(long, byte[], uint)>();
		using (SqliteDataReader sqliteDataReader2 = sqliteCommand.ExecuteReader())
		{
			while (sqliteDataReader2.Read())
			{
				byte[] array = (byte[])sqliteDataReader2[4];
				if (foodRows.TryGetValue(sqliteDataReader2.GetInt64(0), out InventoryItemRecord value) && array.Length == 212 && Matches(sqliteDataReader2, value) && canConsume?.Invoke(value) != false)
				{
					list2.Add((sqliteDataReader2.GetInt64(0), array, BinaryPrimitives.ReadUInt32LittleEndian(array.AsSpan(6))));
				}
			}
		}
		uint[] counts = list2.Select<(long, byte[], uint), uint>(((long Instance, byte[] State, uint Before) f) => f.Before).ToArray();
		int foodIndex = 0;
		bool flag = false;
		bool fed = false;
		sqliteCommand.Parameters.AddWithValue("$i", 0L);
		sqliteCommand.Parameters.AddWithValue("$points", 0);
		sqliteCommand.Parameters.AddWithValue("$fraction", 0);
		foreach (var item in list)
		{
			long points = item.Item2;
			long fraction = item.Item3;
			long num3 = num2;
			long rate = ((!(item.Item4 & inDungeon)) ? 1 : (-6));
			while (true)
			{
				if (item.Item4 && points <= 10 && CanFeed())
				{
					counts[foodIndex]--;
					points = 100L;
					fraction = 0L;
					fed = true;
					continue;
				}
				if (rate >= 0 || !item.Item4 || points <= 10 || !CanFeed())
				{
					break;
				}
				long num4 = (checked((points - 10) * 360) + fraction + 5) / 6;
				if (num4 > num3)
				{
					break;
				}
				Apply(num4);
				num3 -= num4;
			}
			Apply(num3);
			flag |= points != item.Item2;
			sqliteCommand.Parameters["$i"].Value = item.Item1;
			sqliteCommand.Parameters["$points"].Value = points;
			sqliteCommand.Parameters["$fraction"].Value = fraction;
			sqliteCommand.CommandText = "UPDATE item_creature SET satiety=$points,fraction=$fraction WHERE account_id=$a AND instance_id=$i";
			sqliteCommand.ExecuteNonQuery();
			void Apply(long elapsed)
			{
				long num6 = checked(fraction + rate * elapsed);
				points += num6 / 360;
				fraction = num6 % 360;
				if (points < 0 || (points == 0L && fraction < 0))
				{
					points = 0L;
					fraction = 0L;
				}
				if (points > 100 || (points == 100 && fraction > 0))
				{
					points = 100L;
					fraction = 0L;
				}
			}
		}
		sqliteCommand.Parameters.AddWithValue("$state", Array.Empty<byte>());
		for (int num5 = 0; num5 < list2.Count; num5++)
		{
			if (counts[num5] != list2[num5].Item3)
			{
				sqliteCommand.Parameters["$i"].Value = list2[num5].Item1;
				if (counts[num5] == 0)
				{
					sqliteCommand.CommandText = "DELETE FROM character_item WHERE character_id=$c AND instance_id=$i";
				}
				else
				{
					byte[] array2 = list2[num5].Item2.ToArray();
					BinaryPrimitives.WriteUInt32LittleEndian(array2.AsSpan(6), counts[num5]);
					sqliteCommand.Parameters["$state"].Value = array2;
					sqliteCommand.CommandText = "UPDATE character_item SET state=$state WHERE character_id=$c AND instance_id=$i";
				}
				if (sqliteCommand.ExecuteNonQuery() != 1)
				{
					throw new InvalidDataException("Automatic creature food changed");
				}
			}
		}
		sqliteCommand.CommandText = "UPDATE character_creature_clock SET last_seconds=$now WHERE character_id=$c AND session_key=$s";
		if (sqliteCommand.ExecuteNonQuery() != 1)
		{
			throw new InvalidDataException("Creature clock changed");
		}
        // Validate only food actually consumed; unused expired food must not block normal clock progression.
        for (int i = 0; i < counts.Length; i++)
            if (counts[i] != list2[i].Item3 && canConsume?.Invoke(foodRows[list2[i].Item1]) == false)
                return new(false, false, false);
        if (isCurrent?.Invoke() == false) return new(false, false, false);
		sqliteTransaction.Commit();
		return new CreatureLoyaltyResult(Accepted: true, flag, fed);
        static bool Matches(SqliteDataReader row, InventoryItemRecord snapshot)
            => row.GetInt64(0) == snapshot.Instance && row.GetInt64(1) == snapshot.Item
                && row.GetInt32(2) == snapshot.Address.Space && row.GetInt32(3) == snapshot.Address.Slot
                && ((byte[])row[4]).AsSpan().SequenceEqual(snapshot.State)
                && ((byte[])row[5]).AsSpan().SequenceEqual(snapshot.Sockets)
                && ((byte[])row[6]).AsSpan().SequenceEqual(snapshot.Auxiliary)
                && ((byte[])row[7]).AsSpan().SequenceEqual(snapshot.Fusion ?? Array.Empty<byte>())
                && row.GetInt64(8) == snapshot.AvatarSuffix;
		bool CanFeed()
		{
			for (; foodIndex < counts.Length && counts[foodIndex] == 0; foodIndex++)
			{
			}
			return foodIndex < counts.Length;
		}
	}
}
