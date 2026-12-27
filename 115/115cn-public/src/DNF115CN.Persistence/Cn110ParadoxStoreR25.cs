using System;
using System.Data.Common;
using System.IO;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class Cn110ParadoxStoreR25(SqliteConnectionFactory factory)
{

	public static void EnsureTables(SqliteConnection db)
	{
		SqliteCommand val = db.CreateCommand();
		try
		{
			((DbCommand)(object)val).CommandText = "CREATE TABLE IF NOT EXISTS cn110_paradox_board_r25(\n    account_id INTEGER PRIMARY KEY REFERENCES account(account_id) ON DELETE CASCADE,\n    region INTEGER NOT NULL CHECK(region >= 0), preset INTEGER NOT NULL CHECK(preset >= 0),\n    day_key TEXT NOT NULL, center_tickets INTEGER NOT NULL CHECK(center_tickets >= 0),\n    side_tickets INTEGER NOT NULL CHECK(side_tickets >= 0), discovery_tickets INTEGER NOT NULL CHECK(discovery_tickets >= 0),\n    visible INTEGER NOT NULL CHECK(visible BETWEEN 0 AND 34359738367),\n    area INTEGER NOT NULL CHECK(area BETWEEN 0 AND 4), bookmark INTEGER NOT NULL CHECK(bookmark BETWEEN -1 AND 4));\nCREATE TABLE IF NOT EXISTS cn110_paradox_gm_ticket_receipt_r1797(\n    account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,\n    request_id TEXT NOT NULL,\n    amount INTEGER NOT NULL CHECK(amount BETWEEN 1 AND 65535),\n    center_tickets INTEGER NOT NULL CHECK(center_tickets >= 0),\n    PRIMARY KEY(account_id, request_id));";
			((DbCommand)(object)val).ExecuteNonQuery();
		}
		finally
		{
			((IDisposable)val)?.Dispose();
		}
	}

	public Cn110ParadoxTicketGrantResult GrantMainTickets(long account, long character, Guid requestId, int amount)
	{
		if ((amount < 1 || amount > 65535) ? true : false)
		{
			throw new ArgumentOutOfRangeException("amount", "中心系统次数须为 1 至 65535。");
		}
		SqliteConnection val = factory.Open();
		try
		{
			EnsureTables(val);
			SqliteTransaction val2 = val.BeginTransaction(false);
			try
			{
				SqliteCommand val3 = val.CreateCommand();
				try
				{
					val3.Transaction = val2;
					val3.Parameters.AddWithValue("$account", (object)account);
					val3.Parameters.AddWithValue("$character", (object)character);
					((DbCommand)(object)val3).CommandText = "SELECT 1 FROM character WHERE account_id=$account AND character_id=$character";
					if (((DbCommand)(object)val3).ExecuteScalar() == null)
					{
						return new Cn110ParadoxTicketGrantResult(Cn110ParadoxTicketGrantStatus.NotOwned, 0);
					}
					if (requestId != Guid.Empty)
					{
						val3.Parameters.AddWithValue("$req", (object)requestId.ToString("N"));
						((DbCommand)(object)val3).CommandText = "SELECT center_tickets FROM cn110_paradox_gm_ticket_receipt_r1797 WHERE account_id=$account AND request_id=$req";
						object obj = ((DbCommand)(object)val3).ExecuteScalar();
						if (obj != null && obj != DBNull.Value)
						{
							return new Cn110ParadoxTicketGrantResult(Cn110ParadoxTicketGrantStatus.Replayed, Convert.ToInt32(obj));
						}
					}
					((DbCommand)(object)val3).CommandText = "SELECT center_tickets FROM cn110_paradox_board_r25 WHERE account_id=$account";
					object obj2 = ((DbCommand)(object)val3).ExecuteScalar();
					if (obj2 == null || obj2 == DBNull.Value)
					{
						return new Cn110ParadoxTicketGrantResult(Cn110ParadoxTicketGrantStatus.NotOpened, 0);
					}
					long num = Convert.ToInt64(obj2) + amount;
					if (num > int.MaxValue)
					{
						return new Cn110ParadoxTicketGrantResult(Cn110ParadoxTicketGrantStatus.Overflow, Convert.ToInt32(obj2));
					}
					int num2 = (int)num;
					val3.Parameters.AddWithValue("$center", (object)num2);
					((DbCommand)(object)val3).CommandText = "UPDATE cn110_paradox_board_r25 SET center_tickets=$center WHERE account_id=$account";
					((DbCommand)(object)val3).ExecuteNonQuery();
					if (requestId != Guid.Empty)
					{
						val3.Parameters.AddWithValue("$amount", (object)amount);
						((DbCommand)(object)val3).CommandText = "INSERT INTO cn110_paradox_gm_ticket_receipt_r1797(account_id, request_id, amount, center_tickets)\nVALUES($account, $req, $amount, $center)";
						((DbCommand)(object)val3).ExecuteNonQuery();
					}
					((DbTransaction)(object)val2).Commit();
					return new Cn110ParadoxTicketGrantResult(Cn110ParadoxTicketGrantStatus.Applied, num2);
				}
				finally
				{
					((IDisposable)val3)?.Dispose();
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
	}

	public string Apply(long account, long character, Func<Cn110ParadoxStateR25?, (Cn110ParadoxStateR25 State, string Notice)> change)
	{
		return ApplyWithMercenaryBonus(account, character, null, 0, 0, (Cn110ParadoxStateR25? before, (int DiscoveryDelta, int SideDelta) _) => ((Cn110ParadoxStateR25 State, string Notice))change(before));
	}

	public string ApplyWithMercenaryBonus(long account, long character, string? dayKey, int targetDiscoveryBonus, int targetSideBonus, Func<Cn110ParadoxStateR25?, (int DiscoveryDelta, int SideDelta), (Cn110ParadoxStateR25 State, string Notice)> change)
	{
		SqliteConnection val = factory.Open();
		try
		{
			if (dayKey != null)
			{
				Cn110MercenaryGroupStore.EnsureTables(val);
			}
			SqliteTransaction val2 = val.BeginTransaction(false);
			try
			{
				SqliteCommand val3 = val.CreateCommand();
				try
				{
					val3.Transaction = val2;
					val3.Parameters.AddWithValue("$account", (object)account);
					val3.Parameters.AddWithValue("$character", (object)character);
					((DbCommand)(object)val3).CommandText = "SELECT 1 FROM character WHERE account_id=$account AND character_id=$character";
					if (((DbCommand)(object)val3).ExecuteScalar() == null)
					{
						throw new InvalidDataException("Unknown maze owner");
					}
					((DbCommand)(object)val3).CommandText = "SELECT region,preset,day_key,center_tickets,side_tickets,discovery_tickets,visible,area,bookmark\nFROM cn110_paradox_board_r25 WHERE account_id=$account";
					SqliteDataReader val4 = val3.ExecuteReader();
					Cn110ParadoxStateR25 cn110ParadoxStateR;
					try
					{
						cn110ParadoxStateR = (((DbDataReader)(object)val4).Read() ? new Cn110ParadoxStateR25(((DbDataReader)(object)val4).GetInt32(0), ((DbDataReader)(object)val4).GetInt32(1), ((DbDataReader)(object)val4).GetString(2), ((DbDataReader)(object)val4).GetInt32(3), ((DbDataReader)(object)val4).GetInt32(4), ((DbDataReader)(object)val4).GetInt32(5), ((DbDataReader)(object)val4).GetInt64(6), ((DbDataReader)(object)val4).GetInt32(7), ((DbDataReader)(object)val4).GetInt32(8)) : null);
					}
					finally
					{
						((IDisposable)val4)?.Dispose();
					}
					(int, int) arg = ((dayKey != null) ? Cn110MercenaryGroupStore.ConsumeDailyTicketBonusDelta(val, val2, account, dayKey, targetDiscoveryBonus, targetSideBonus, out var _) : (0, 0));
					var (cn110ParadoxStateR2, result) = change(cn110ParadoxStateR, arg);
					if (cn110ParadoxStateR2 != cn110ParadoxStateR)
					{
						((DbCommand)(object)val3).CommandText = "INSERT INTO cn110_paradox_board_r25(account_id,region,preset,day_key,center_tickets,side_tickets,discovery_tickets,visible,area,bookmark)\nVALUES($account,$region,$preset,$day,$center,$side,$discovery,$visible,$area,$bookmark)\nON CONFLICT(account_id) DO UPDATE SET region=excluded.region,preset=excluded.preset,\n    day_key=excluded.day_key,center_tickets=excluded.center_tickets,\n    side_tickets=excluded.side_tickets,discovery_tickets=excluded.discovery_tickets,\n    visible=excluded.visible,area=excluded.area,bookmark=excluded.bookmark";
						val3.Parameters.AddWithValue("$region", (object)cn110ParadoxStateR2.Region);
						val3.Parameters.AddWithValue("$preset", (object)cn110ParadoxStateR2.Preset);
						val3.Parameters.AddWithValue("$day", (object)cn110ParadoxStateR2.DayKey);
						val3.Parameters.AddWithValue("$center", (object)cn110ParadoxStateR2.CenterTickets);
						val3.Parameters.AddWithValue("$side", (object)cn110ParadoxStateR2.SideTickets);
						val3.Parameters.AddWithValue("$discovery", (object)cn110ParadoxStateR2.DiscoveryTickets);
						val3.Parameters.AddWithValue("$visible", (object)cn110ParadoxStateR2.Visible);
						val3.Parameters.AddWithValue("$area", (object)cn110ParadoxStateR2.Area);
						val3.Parameters.AddWithValue("$bookmark", (object)cn110ParadoxStateR2.Bookmark);
						((DbCommand)(object)val3).ExecuteNonQuery();
					}
					((DbTransaction)(object)val2).Commit();
					return result;
				}
				finally
				{
					((IDisposable)val3)?.Dispose();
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
	}
}

public sealed record Cn110ParadoxStateR25(int Region, int Preset, string DayKey, int CenterTickets,
    int SideTickets, int DiscoveryTickets, long Visible, int Area, int Bookmark);

public enum Cn110ParadoxTicketGrantStatus { Applied, Replayed, NotOwned, NotOpened, Overflow }

public sealed record Cn110ParadoxTicketGrantResult(Cn110ParadoxTicketGrantStatus Status, int CenterTickets);
