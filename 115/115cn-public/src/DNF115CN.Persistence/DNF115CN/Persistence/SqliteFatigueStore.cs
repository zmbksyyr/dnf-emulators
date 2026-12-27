using System;
using System.Globalization;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class SqliteFatigueStore(SqliteConnectionFactory factory)
{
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
				return sqliteCommand.ExecuteNonQuery() == 1 && Cn110CreatureFatigueStore.Apply(db, tx, owner, quote);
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
