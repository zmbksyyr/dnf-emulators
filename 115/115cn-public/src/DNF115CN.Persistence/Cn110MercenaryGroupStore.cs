using System;
using System.Collections.Generic;
using System.Data.Common;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class Cn110MercenaryGroupStore(SqliteConnectionFactory factory)
{
	public const string Ddl = "CREATE TABLE IF NOT EXISTS cn110_mercenary_power_peak(\n    character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,\n    account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,\n    peak_points INTEGER NOT NULL DEFAULT 0 CHECK(peak_points >= 0),\n    updated_at INTEGER NOT NULL DEFAULT 0\n);\nCREATE INDEX IF NOT EXISTS idx_cn110_mercenary_power_peak_account\n    ON cn110_mercenary_power_peak(account_id);\nCREATE TABLE IF NOT EXISTS cn110_mercenary_ticket_bonus_day(\n    account_id INTEGER PRIMARY KEY REFERENCES account(account_id) ON DELETE CASCADE,\n    day_key TEXT NOT NULL,\n    applied_discovery INTEGER NOT NULL DEFAULT 0 CHECK(applied_discovery >= 0),\n    applied_side INTEGER NOT NULL DEFAULT 0 CHECK(applied_side >= 0)\n);";

	public static void EnsureTables(SqliteConnection db)
	{
		SqliteCommand val = db.CreateCommand();
		try
		{
			((DbCommand)(object)val).CommandText = "CREATE TABLE IF NOT EXISTS cn110_mercenary_power_peak(\n    character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,\n    account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,\n    peak_points INTEGER NOT NULL DEFAULT 0 CHECK(peak_points >= 0),\n    updated_at INTEGER NOT NULL DEFAULT 0\n);\nCREATE INDEX IF NOT EXISTS idx_cn110_mercenary_power_peak_account\n    ON cn110_mercenary_power_peak(account_id);\nCREATE TABLE IF NOT EXISTS cn110_mercenary_ticket_bonus_day(\n    account_id INTEGER PRIMARY KEY REFERENCES account(account_id) ON DELETE CASCADE,\n    day_key TEXT NOT NULL,\n    applied_discovery INTEGER NOT NULL DEFAULT 0 CHECK(applied_discovery >= 0),\n    applied_side INTEGER NOT NULL DEFAULT 0 CHECK(applied_side >= 0)\n);";
			((DbCommand)(object)val).ExecuteNonQuery();
		}
		finally
		{
			((IDisposable)val)?.Dispose();
		}
	}

	public Dictionary<long, int> ReadAndUpdatePeaks(long accountId, IReadOnlyList<(long CharacterId, int CurrentPoints)> current, long nowUnix)
	{
		SqliteConnection val = factory.Open();
		try
		{
			EnsureTables(val);
			SqliteTransaction val2 = val.BeginTransaction(false);
			try
			{
				Dictionary<long, int> dictionary = new Dictionary<long, int>();
				SqliteCommand val3 = val.CreateCommand();
				try
				{
					val3.Transaction = val2;
					val3.Parameters.AddWithValue("$a", (object)accountId);
					((DbCommand)(object)val3).CommandText = "SELECT character_id, peak_points FROM cn110_mercenary_power_peak WHERE account_id=$a";
					SqliteDataReader val4 = val3.ExecuteReader();
					try
					{
						while (((DbDataReader)(object)val4).Read())
						{
							dictionary[((DbDataReader)(object)val4).GetInt64(0)] = ((DbDataReader)(object)val4).GetInt32(1);
						}
					}
					finally
					{
						((IDisposable)val4)?.Dispose();
					}
				}
				finally
				{
					((IDisposable)val3)?.Dispose();
				}
				bool flag = false;
				foreach (var item3 in current)
				{
					long item = item3.CharacterId;
					int item2 = item3.CurrentPoints;
					int val5 = Math.Max(0, item2);
					int valueOrDefault = dictionary.GetValueOrDefault(item, 0);
					int num = (dictionary[item] = Math.Max(valueOrDefault, val5));
					if (num > valueOrDefault || !dictionary.ContainsKey(item))
					{
						SqliteCommand val6 = val.CreateCommand();
						try
						{
							val6.Transaction = val2;
							val6.Parameters.AddWithValue("$c", (object)item);
							val6.Parameters.AddWithValue("$a", (object)accountId);
							val6.Parameters.AddWithValue("$p", (object)num);
							val6.Parameters.AddWithValue("$now", (object)nowUnix);
							((DbCommand)(object)val6).CommandText = "INSERT INTO cn110_mercenary_power_peak(character_id, account_id, peak_points, updated_at)\nVALUES($c, $a, $p, $now)\nON CONFLICT(character_id) DO UPDATE SET\n    account_id=excluded.account_id,\n    peak_points=MAX(peak_points, excluded.peak_points),\n    updated_at=excluded.updated_at";
							((DbCommand)(object)val6).ExecuteNonQuery();
							flag = true;
						}
						finally
						{
							((IDisposable)val6)?.Dispose();
						}
					}
				}
				if (flag)
				{
					((DbTransaction)(object)val2).Commit();
				}
				else
				{
					((DbTransaction)(object)val2).Rollback();
				}
				return dictionary;
			}
			finally
			{
				((IDisposable)val2)?.Dispose();
			}
		}
		finally
		{
			((IDisposable)val)?.Dispose();
		}
	}

	public (int DiscoveryDelta, int SideDelta) ConsumeDailyTicketBonusDelta(long accountId, string dayKey, int targetDiscoveryBonus, int targetSideBonus)
	{
		SqliteConnection val = factory.Open();
		try
		{
			EnsureTables(val);
			SqliteTransaction val2 = val.BeginTransaction(false);
			try
			{
				(int DiscoveryDelta, int SideDelta) result = ConsumeDailyTicketBonusDelta(val, val2, accountId, dayKey, targetDiscoveryBonus, targetSideBonus, out var wrote);
				if (wrote)
				{
					((DbTransaction)(object)val2).Commit();
				}
				else
				{
					((DbTransaction)(object)val2).Rollback();
				}
				return result;
			}
			finally
			{
				((IDisposable)val2)?.Dispose();
			}
		}
		finally
		{
			((IDisposable)val)?.Dispose();
		}
	}

	public static (int DiscoveryDelta, int SideDelta) ConsumeDailyTicketBonusDelta(SqliteConnection db, SqliteTransaction tx, long accountId, string dayKey, int targetDiscoveryBonus, int targetSideBonus, out bool wrote)
	{
		int num = Math.Max(0, targetDiscoveryBonus);
		int num2 = Math.Max(0, targetSideBonus);
		wrote = false;
		string text = null;
		int num3 = 0;
		int num4 = 0;
		SqliteCommand val = db.CreateCommand();
		try
		{
			val.Transaction = tx;
			val.Parameters.AddWithValue("$a", (object)accountId);
			((DbCommand)(object)val).CommandText = "SELECT day_key, applied_discovery, applied_side FROM cn110_mercenary_ticket_bonus_day WHERE account_id=$a";
			SqliteDataReader val2 = val.ExecuteReader();
			try
			{
				if (((DbDataReader)(object)val2).Read())
				{
					text = ((DbDataReader)(object)val2).GetString(0);
					num3 = ((DbDataReader)(object)val2).GetInt32(1);
					num4 = ((DbDataReader)(object)val2).GetInt32(2);
				}
			}
			finally
			{
				((IDisposable)val2)?.Dispose();
			}
		}
		finally
		{
			((IDisposable)val)?.Dispose();
		}
		int num5;
		int num6;
		int num7;
		int num8;
		if (text == null || string.CompareOrdinal(dayKey, text) > 0)
		{
			num5 = num;
			num6 = num2;
			num7 = num;
			num8 = num2;
		}
		else
		{
			if (!string.Equals(dayKey, text, StringComparison.Ordinal))
			{
				return (DiscoveryDelta: 0, SideDelta: 0);
			}
			num5 = Math.Max(0, num - num3);
			num6 = Math.Max(0, num2 - num4);
			num7 = Math.Max(num3, num);
			num8 = Math.Max(num4, num2);
		}
		if (text == null || !string.Equals(dayKey, text, StringComparison.Ordinal) || num5 > 0 || num6 > 0)
		{
			SqliteCommand val3 = db.CreateCommand();
			try
			{
				val3.Transaction = tx;
				val3.Parameters.AddWithValue("$a", (object)accountId);
				val3.Parameters.AddWithValue("$day", (object)dayKey);
				val3.Parameters.AddWithValue("$d", (object)num7);
				val3.Parameters.AddWithValue("$s", (object)num8);
				((DbCommand)(object)val3).CommandText = "INSERT INTO cn110_mercenary_ticket_bonus_day(account_id, day_key, applied_discovery, applied_side)\nVALUES($a, $day, $d, $s)\nON CONFLICT(account_id) DO UPDATE SET\n    day_key=excluded.day_key,\n    applied_discovery=excluded.applied_discovery,\n    applied_side=excluded.applied_side";
				((DbCommand)(object)val3).ExecuteNonQuery();
				wrote = true;
			}
			finally
			{
				((IDisposable)val3)?.Dispose();
			}
		}
		return (DiscoveryDelta: num5, SideDelta: num6);
	}
}
