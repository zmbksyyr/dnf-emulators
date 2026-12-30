using System;
using System.Collections.Generic;
using System.Globalization;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class SqliteFatigueStore(SqliteConnectionFactory factory)
{
	public OrdinaryRoomFatigueCharge ChargeOrdinaryRoom(long account, long character, string runId, int room, int layer, string day, ushort limit, ushort bonusLimit, ushort cost, ushort minimum, bool waived, Func<ushort, ActivityStateGrant?>? progressGrantFactory = null, long nowUnix = 0, Func<ushort, IReadOnlyList<ActivityStateGrant>?>? progressGrantsFactory = null, AdventureCheckpoint? adventureCheckpoint = null, EndkeeperAdmission? endkeeper = null, WeeklyChallengeEntry? challenge = null, TuningEntry tuning = null)
	{
		if (string.IsNullOrWhiteSpace(runId) || runId.Length > 64 || room < 0 || layer < -1 || cost == 0 || limit == 0 || minimum > cost)
		{
			throw new ArgumentException("Invalid ordinary room fatigue charge");
		}
		using SqliteConnection db = factory.Open();
		using SqliteTransaction tx = db.BeginTransaction(deferred: false);
		using SqliteCommand command = db.CreateCommand();
		command.Transaction = tx;
		command.CommandText = "SELECT charged FROM ordinary_room_fatigue_receipt r JOIN character c USING(character_id) WHERE c.account_id=$a AND c.character_id=$c AND r.run_id=$run AND r.room=$room AND r.layer=$layer";
		command.Parameters.AddWithValue("$a", account);
		command.Parameters.AddWithValue("$c", character);
		command.Parameters.AddWithValue("$run", runId);
		command.Parameters.AddWithValue("$room", room);
		command.Parameters.AddWithValue("$layer", layer);
		object replay = command.ExecuteScalar();
        if (tuning != null && (endkeeper != null || challenge != null || room != 0 || layer != -1 || cost != 8 || minimum != 1 ||
            !tuning.Admit(db,tx,account,character,runId,adventureCheckpoint,replay != null && replay != DBNull.Value)))
        {
            tx.Rollback();
            return OrdinaryRoomFatigueCharge.Rejected;
        }
        if (challenge != null && (endkeeper != null || room != 0 || layer != -1 || cost != 30 || minimum != 30 ||
            adventureCheckpoint is not { ExpectedRevision:-1, Closed:false } || adventureCheckpoint.RunId != runId ||
            !challenge.Admit(db,tx,account,character,runId,true,replay != null && replay != DBNull.Value,waived)))
        {
            tx.Rollback();
            return OrdinaryRoomFatigueCharge.Rejected;
        }
		if (endkeeper != null && (room != 0 || layer != -1 || !SqliteEndkeeperAdmission.Apply(db, tx, account, character, runId, endkeeper, replay != null && replay != DBNull.Value)))
        {
            tx.Rollback();
            return OrdinaryRoomFatigueCharge.Rejected;
        }
        if (replay != null && replay != DBNull.Value)
        {
			if (adventureCheckpoint != null
				&& !SqliteAdventureStore.Apply(db, tx, character, adventureCheckpoint)
				&& !SqliteAdventureStore.Matches(db, tx, character, adventureCheckpoint))
			{
				tx.Rollback();
				return OrdinaryRoomFatigueCharge.Rejected;
			}
			tx.Commit();
			return OrdinaryRoomFatigueCharge.Replayed(checked((ushort)Convert.ToInt32(replay)));
		}

		CharacterFatigueState? expected = Read(db, tx, account, character);
		CharacterFatigueConsumption probe = new CharacterFatigueConsumption(expected, day, limit, cost)
		{
			BonusLimit = bonusLimit,
			Waived = waived
		};
		int available = probe.Available;
		if (!waived && available < minimum)
		{
			tx.Rollback();
			return OrdinaryRoomFatigueCharge.Rejected;
		}
		ushort charged = checked((ushort)(waived ? 0 : Math.Min(cost, available)));
		CharacterFatigueConsumption quote = probe with { Cost = (ushort)Math.Max(1, (int)charged) };
		bool noCharge = waived || charged == 0;
		CharacterFatigueState? projected = noCharge ? null : Project(quote);
		if (!noCharge && projected == null)
		{
			tx.Rollback();
			return OrdinaryRoomFatigueCharge.Rejected;
		}
		if (!noCharge)
		{
			command.Parameters.Clear();
			command.CommandText = "INSERT INTO character_fatigue(character_id,day,used,daily_limit,bonus_used) SELECT character_id,$day,$used,$limit,$bonus FROM character WHERE account_id=$a AND character_id=$c ON CONFLICT(character_id) DO UPDATE SET day=excluded.day,used=excluded.used,daily_limit=excluded.daily_limit,bonus_used=excluded.bonus_used";
			command.Parameters.AddWithValue("$a", account);
			command.Parameters.AddWithValue("$c", character);
			command.Parameters.AddWithValue("$day", projected.Day);
			command.Parameters.AddWithValue("$used", projected.Used);
			command.Parameters.AddWithValue("$limit", projected.Limit);
			command.Parameters.AddWithValue("$bonus", projected.BonusUsed);
			if (command.ExecuteNonQuery() != 1)
			{
				tx.Rollback();
				return OrdinaryRoomFatigueCharge.Rejected;
			}
		}
		SqliteFatigueRewardStore.Add(db, tx, account, day, charged);
		command.Parameters.Clear();
		command.CommandText = "INSERT INTO ordinary_room_fatigue_receipt(character_id,run_id,room,layer,day,charged,cost) SELECT character_id,$run,$room,$layer,$day,$charged,$cost FROM character WHERE account_id=$a AND character_id=$c";
		command.Parameters.AddWithValue("$a", account);
		command.Parameters.AddWithValue("$c", character);
		command.Parameters.AddWithValue("$run", runId);
		command.Parameters.AddWithValue("$room", room);
		command.Parameters.AddWithValue("$layer", layer);
		command.Parameters.AddWithValue("$day", day);
		command.Parameters.AddWithValue("$charged", charged);
		command.Parameters.AddWithValue("$cost", cost);
		try
		{
			if (command.ExecuteNonQuery() != 1)
			{
				tx.Rollback();
				return OrdinaryRoomFatigueCharge.Rejected;
			}
			if (charged > 0 && progressGrantFactory?.Invoke(charged) is ActivityStateGrant progressGrant
				&& !SqliteActivityEventStore.Apply(db, tx, account, progressGrant, nowUnix > 0 ? nowUnix : DateTimeOffset.UtcNow.ToUnixTimeSeconds()))
			{
				tx.Rollback();
				return OrdinaryRoomFatigueCharge.Rejected;
			}
			if (charged > 0 && progressGrantsFactory?.Invoke(charged) is IReadOnlyList<ActivityStateGrant> progressGrants)
			{
				foreach (ActivityStateGrant grant in progressGrants)
				{
					if (!SqliteActivityEventStore.Apply(db, tx, account, grant, nowUnix > 0 ? nowUnix : DateTimeOffset.UtcNow.ToUnixTimeSeconds()))
					{
						tx.Rollback();
						return OrdinaryRoomFatigueCharge.Rejected;
					}
				}
			}
			if (adventureCheckpoint != null && !SqliteAdventureStore.Apply(db, tx, character, adventureCheckpoint))
			{
				tx.Rollback();
				return OrdinaryRoomFatigueCharge.Rejected;
			}
			tx.Commit();
			return OrdinaryRoomFatigueCharge.Applied(charged);
		}
		catch (SqliteException ex) when (ex.SqliteErrorCode == 19 && endkeeper == null && challenge == null)
		{
			// A concurrent request won the unique receipt; replay its value.
			tx.Rollback();
			return ChargeOrdinaryRoom(account, character, runId, room, layer, day, limit, bonusLimit, cost, minimum, waived, progressGrantFactory, nowUnix, progressGrantsFactory, adventureCheckpoint, endkeeper, challenge);
		}
	}
	public CharacterFatigueState? Find(long account, long character)
	{
		using SqliteConnection db = factory.Open();
		return Read(db, null, account, character);
	}

	public CharacterFatigueConsumption? Quote(long account, long character, string day, ushort limit, ushort cost)
	{
		CharacterFatigueConsumption characterFatigueConsumption = new CharacterFatigueConsumption(Find(account, character), day, limit, cost);
		Validate(characterFatigueConsumption);
		if ((object)Project(characterFatigueConsumption) == null)
		{
			return null;
		}
		return characterFatigueConsumption;
	}

	private static CharacterFatigueState? Read(SqliteConnection db, SqliteTransaction? tx, long account, long character)
	{
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.CommandText = "SELECT f.day,f.used,f.daily_limit,f.bonus_used FROM character_fatigue f JOIN character c USING(character_id) WHERE c.account_id=$a AND c.character_id=$c";
		sqliteCommand.Parameters.AddWithValue("$a", account);
		sqliteCommand.Parameters.AddWithValue("$c", character);
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		return sqliteDataReader.Read() ? checked(new CharacterFatigueState(sqliteDataReader.GetString(0), (ushort)sqliteDataReader.GetInt32(1), (ushort)sqliteDataReader.GetInt32(2))
		{
			BonusUsed = (ushort)sqliteDataReader.GetInt32(3)
		}) : null;
	}

	public static CharacterFatigueState? Project(CharacterFatigueConsumption quote)
	{
		Validate(quote);
		CharacterFatigueState expected = quote.Expected;
		if ((object)expected != null && string.CompareOrdinal(quote.Day, expected.Day) < 0)
		{
			return null;
		}
		int num = ((quote.Expected?.Day == quote.Day) ? quote.Expected.Used : 0);
		int num2 = ((quote.Expected?.Day == quote.Day) ? quote.Expected.BonusUsed : 0);
		if (!quote.Waived && quote.Charged > quote.Available)
		{
			return null;
		}
		int num3 = Math.Min(quote.Charged, Math.Max(0, quote.Limit - quote.BonusLimit - (num - num2)));
		int num4;
		int num5;
		checked
		{
			num4 = num + quote.Charged;
			num5 = num2 + quote.Charged - num3;
			if (num4 > 65535)
			{
				return null;
			}
		}
		return new CharacterFatigueState(quote.Day, (ushort)num4, Math.Max((ushort)num4, quote.Limit))
		{
			BonusUsed = checked((ushort)num5)
		};
	}

	internal static bool Apply(SqliteConnection db, SqliteTransaction tx, SpecialDungeonOwner owner, CharacterFatigueConsumption quote)
	{
		if (!(Read(db, tx, owner.Account, owner.Character) != quote.Expected))
		{
			CharacterFatigueState characterFatigueState = Project(quote);
			if ((object)characterFatigueState != null)
			{
				using SqliteCommand sqliteCommand = db.CreateCommand();
				sqliteCommand.Transaction = tx;
				sqliteCommand.CommandText = "INSERT INTO character_fatigue(character_id,day,used,daily_limit,bonus_used)\r\nSELECT character_id,$day,$used,$limit,$bonus FROM character WHERE account_id=$a AND character_id=$c\r\nON CONFLICT(character_id) DO UPDATE SET day=excluded.day,used=excluded.used,daily_limit=excluded.daily_limit,bonus_used=excluded.bonus_used";
				sqliteCommand.Parameters.AddWithValue("$a", owner.Account);
				sqliteCommand.Parameters.AddWithValue("$c", owner.Character);
				sqliteCommand.Parameters.AddWithValue("$day", characterFatigueState.Day);
				sqliteCommand.Parameters.AddWithValue("$used", characterFatigueState.Used);
				sqliteCommand.Parameters.AddWithValue("$limit", characterFatigueState.Limit);
				sqliteCommand.Parameters.AddWithValue("$bonus", characterFatigueState.BonusUsed);
                if (sqliteCommand.ExecuteNonQuery() != 1) return false;
                SqliteFatigueRewardStore.Add(db, tx, owner.Account, quote.Day, checked((ushort)quote.Charged));
                return true;
			}
		}
		return false;
	}

	internal static void Validate(CharacterFatigueConsumption quote)
	{
		if (Day(quote.Day) && quote.Limit != 0 && quote.Cost != 0 && quote.Cost <= quote.Limit && quote.BonusLimit < quote.Limit && quote.Discount <= quote.Cost && (!quote.Waived || quote.Discount == 0))
		{
			CharacterFatigueState expected = quote.Expected;
			if ((object)expected == null || (Day(expected.Day) && expected.Limit != 0 && expected.Used <= expected.Limit && expected.BonusUsed <= expected.Used))
			{
				return;
			}
		}
		throw new ArgumentException("Invalid fatigue consumption quote");
		static bool Day(string value)
		{
			DateOnly result;
			return DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out result);
		}
	}

	internal static void Migrate(SqliteConnection db, SqliteTransaction tx)
	{
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.CommandText = "CREATE TABLE character_fatigue(\r\n    character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,\r\n    day TEXT NOT NULL CHECK(length(day)=10),\r\n    used INTEGER NOT NULL CHECK(used BETWEEN 0 AND 65535),\r\n    daily_limit INTEGER NOT NULL CHECK(daily_limit BETWEEN 1 AND 65535 AND used<=daily_limit));";
		sqliteCommand.ExecuteNonQuery();
	}

	internal static void MigrateOrdinaryRooms(SqliteConnection db, SqliteTransaction tx)
	{
		using SqliteCommand command = db.CreateCommand();
		command.Transaction = tx;
		command.CommandText = "CREATE TABLE IF NOT EXISTS ordinary_room_fatigue_receipt(\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    run_id TEXT NOT NULL CHECK(length(run_id) BETWEEN 1 AND 64),\r\n    room INTEGER NOT NULL CHECK(room >= 0),\r\n    layer INTEGER NOT NULL CHECK(layer >= -1),\r\n    day TEXT NOT NULL CHECK(length(day)=10),\r\n    charged INTEGER NOT NULL CHECK(charged BETWEEN 0 AND 65535),\r\n    cost INTEGER NOT NULL CHECK(cost BETWEEN 1 AND 65535),\r\n    PRIMARY KEY(character_id,run_id,room,layer));";
		command.ExecuteNonQuery();
	}

	internal static void Validate(CharacterFatigueRecovery change)
	{
		uint item = change.Item;
		bool flag = ((item == 0 || item == uint.MaxValue) ? true : false);
		if (flag || change.Amount == 0 || change.Amount > change.Expected.Used || change.BonusAmount > change.Expected.BonusUsed || change.BonusAmount > change.Amount || change.Amount - change.BonusAmount > change.Expected.BasicUsed || change.DailyUses < 0 || change.ValidUntil <= 0 || change.Level == 0 || change.Expected.Used > change.Expected.Limit || !DateOnly.TryParseExact(change.Expected.Day, "yyyy-MM-dd", out var _))
		{
			throw new ArgumentException("Invalid fatigue recovery");
		}
	}

	internal static bool Recover(SqliteConnection db, SqliteTransaction tx, long account, long character, CharacterFatigueRecovery change)
	{
		Validate(change);
		if (Read(db, tx, account, character) != change.Expected)
		{
			return false;
		}
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.Parameters.AddWithValue("$character", character);
		sqliteCommand.Parameters.AddWithValue("$day", change.Expected.Day);
		sqliteCommand.Parameters.AddWithValue("$item", change.Item);
		sqliteCommand.Parameters.AddWithValue("$amount", change.Amount);
		sqliteCommand.Parameters.AddWithValue("$bonus", change.BonusAmount);
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$level", change.Level);
		sqliteCommand.Parameters.AddWithValue("$job", change.Job);
		sqliteCommand.Parameters.AddWithValue("$growth", change.Growth);
		sqliteCommand.CommandText = "SELECT count(*) FROM character WHERE account_id=$account AND character_id=$character AND level=$level AND job=$job AND growth=$growth";
		if (Convert.ToInt64(sqliteCommand.ExecuteScalar()) != 1)
		{
			return false;
		}
		sqliteCommand.CommandText = "SELECT uses FROM character_fatigue_recovery WHERE character_id=$character AND day=$day AND item_id=$item";
		long num = Convert.ToInt64(sqliteCommand.ExecuteScalar() ?? ((object)0L));
		if (change.DailyUses > 0 && num >= change.DailyUses)
		{
			return false;
		}
		sqliteCommand.CommandText = "UPDATE character_fatigue SET used=used-$amount,bonus_used=bonus_used-$bonus WHERE character_id=$character;\r\nINSERT INTO character_fatigue_recovery(character_id,day,item_id,uses,recovered) VALUES($character,$day,$item,1,$amount)\r\nON CONFLICT(character_id,day,item_id) DO UPDATE SET uses=uses+1,recovered=recovered+$amount;";
		return sqliteCommand.ExecuteNonQuery() == 2;
	}

	internal static void MigrateRecovery(SqliteConnection db, SqliteTransaction tx)
	{
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.CommandText = "CREATE TABLE character_fatigue_recovery(\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    day TEXT NOT NULL CHECK(length(day)=10),\r\n    item_id INTEGER NOT NULL CHECK(item_id BETWEEN 1 AND 4294967294),\r\n    uses INTEGER NOT NULL CHECK(uses>0),\r\n    recovered INTEGER NOT NULL CHECK(recovered>0),\r\n    PRIMARY KEY(character_id,day,item_id));";
		sqliteCommand.ExecuteNonQuery();
	}
}
