using System.Collections.Generic;
using System;
using System.Data.Common;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed record Cn110BufferRentalClaimItem(long BufferId, int RentalFee, int RentalChannel, int ClaimedRentalCount, bool IsActive);

public sealed record Cn110BufferRentalClaimResult(IReadOnlyList<Cn110BufferRentalClaimItem> Items, uint NetGoldCredited, uint OwnerGoldAfter);

public sealed record Cn110BufferRentalRecord(long BufferId, long AccountId, byte ServerNo, byte Job, byte GrowType, byte SecondGrow, int Level, string CharacName, int FameRegist, int FameCur, int BasicStat, int BasicDamage, int AwakeningStat, int AwakeningDamage, int RentalChannel, int RentalFee, int RentalCount, int UnclaimedCount, long UnclaimedGrossGold, string VisualJson, long UpdatedAt);

public sealed record Cn110BufferRentalRentResult(bool Ok, ushort ErrorCode, Cn110BufferRentalRecord? Record, uint RenterGoldAfter);

public sealed record Cn110BufferRentalStatistic(int RentalChannel, int OpenSum, int RentSum);

public sealed class Cn110BufferRentalStore(SqliteConnectionFactory factory)
{
	public const string Ddl = "CREATE TABLE IF NOT EXISTS cn110_buffer_rental(\n    buffer_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,\n    account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,\n    server_no INTEGER NOT NULL DEFAULT 1,\n    job INTEGER NOT NULL,\n    grow_type INTEGER NOT NULL,\n    second_grow INTEGER NOT NULL DEFAULT 0,\n    level INTEGER NOT NULL,\n    charac_name TEXT NOT NULL,\n    fame_regist INTEGER NOT NULL DEFAULT 0,\n    fame_cur INTEGER NOT NULL DEFAULT 0,\n    bs INTEGER NOT NULL DEFAULT 5000,\n    bd INTEGER NOT NULL DEFAULT 3000,\n    as_val INTEGER NOT NULL DEFAULT 5000,\n    ad_val INTEGER NOT NULL DEFAULT 3000,\n    rental_channel INTEGER NOT NULL DEFAULT 0,\n    rental_fee INTEGER NOT NULL DEFAULT 0,\n    rental_cnt INTEGER NOT NULL DEFAULT 0,\n    unclaimed_cnt INTEGER NOT NULL DEFAULT 0,\n    unclaimed_gross_gold INTEGER NOT NULL DEFAULT 0,\n    visual_json TEXT NOT NULL DEFAULT '{}',\n    updated_at INTEGER NOT NULL DEFAULT 0\n);\nCREATE INDEX IF NOT EXISTS idx_cn110_buffer_rental_account ON cn110_buffer_rental(account_id);\nCREATE INDEX IF NOT EXISTS idx_cn110_buffer_rental_channel ON cn110_buffer_rental(rental_channel);";

	private const string SelectColumns = "buffer_id, account_id, server_no, job, grow_type, second_grow, level, charac_name,\nfame_regist, fame_cur, bs, bd, as_val, ad_val, rental_channel, rental_fee,\nrental_cnt, unclaimed_cnt, unclaimed_gross_gold, visual_json, updated_at";

	public static void EnsureTables(SqliteConnection db)
	{
		SqliteCommand val = db.CreateCommand();
		try
		{
			((DbCommand)(object)val).CommandText = "CREATE TABLE IF NOT EXISTS cn110_buffer_rental(\n    buffer_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,\n    account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,\n    server_no INTEGER NOT NULL DEFAULT 1,\n    job INTEGER NOT NULL,\n    grow_type INTEGER NOT NULL,\n    second_grow INTEGER NOT NULL DEFAULT 0,\n    level INTEGER NOT NULL,\n    charac_name TEXT NOT NULL,\n    fame_regist INTEGER NOT NULL DEFAULT 0,\n    fame_cur INTEGER NOT NULL DEFAULT 0,\n    bs INTEGER NOT NULL DEFAULT 5000,\n    bd INTEGER NOT NULL DEFAULT 3000,\n    as_val INTEGER NOT NULL DEFAULT 5000,\n    ad_val INTEGER NOT NULL DEFAULT 3000,\n    rental_channel INTEGER NOT NULL DEFAULT 0,\n    rental_fee INTEGER NOT NULL DEFAULT 0,\n    rental_cnt INTEGER NOT NULL DEFAULT 0,\n    unclaimed_cnt INTEGER NOT NULL DEFAULT 0,\n    unclaimed_gross_gold INTEGER NOT NULL DEFAULT 0,\n    visual_json TEXT NOT NULL DEFAULT '{}',\n    updated_at INTEGER NOT NULL DEFAULT 0\n);\nCREATE INDEX IF NOT EXISTS idx_cn110_buffer_rental_account ON cn110_buffer_rental(account_id);\nCREATE INDEX IF NOT EXISTS idx_cn110_buffer_rental_channel ON cn110_buffer_rental(rental_channel);";
			((DbCommand)(object)val).ExecuteNonQuery();
		}
		finally
		{
			((IDisposable)val)?.Dispose();
		}
	}

	public Cn110BufferRentalRecord? Find(long bufferId)
	{
		SqliteConnection val = factory.Open();
		try
		{
			EnsureTables(val);
			SqliteCommand val2 = val.CreateCommand();
			try
			{
				val2.Parameters.AddWithValue("$id", (object)bufferId);
				((DbCommand)(object)val2).CommandText = "SELECT buffer_id, account_id, server_no, job, grow_type, second_grow, level, charac_name,\nfame_regist, fame_cur, bs, bd, as_val, ad_val, rental_channel, rental_fee,\nrental_cnt, unclaimed_cnt, unclaimed_gross_gold, visual_json, updated_at FROM cn110_buffer_rental WHERE buffer_id=$id";
				SqliteDataReader val3 = val2.ExecuteReader();
				try
				{
					return ((DbDataReader)(object)val3).Read() ? ReadRow(val3) : null;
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

	public IReadOnlyList<Cn110BufferRentalRecord> ListByAccount(long accountId)
	{
		SqliteConnection val = factory.Open();
		try
		{
			EnsureTables(val);
			SqliteCommand val2 = val.CreateCommand();
			try
			{
				val2.Parameters.AddWithValue("$a", (object)accountId);
				((DbCommand)(object)val2).CommandText = "SELECT buffer_id, account_id, server_no, job, grow_type, second_grow, level, charac_name,\nfame_regist, fame_cur, bs, bd, as_val, ad_val, rental_channel, rental_fee,\nrental_cnt, unclaimed_cnt, unclaimed_gross_gold, visual_json, updated_at FROM cn110_buffer_rental WHERE account_id=$a ORDER BY buffer_id ASC";
				return ReadAll(val2);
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

	public IReadOnlyList<Cn110BufferRentalRecord> ListOpenByChannel(int channelId, int limit = 20)
	{
		SqliteConnection val = factory.Open();
		try
		{
			EnsureTables(val);
			SqliteCommand val2 = val.CreateCommand();
			try
			{
				val2.Parameters.AddWithValue("$ch", (object)channelId);
				val2.Parameters.AddWithValue("$lim", (object)Math.Clamp(limit, 1, 50));
				((DbCommand)(object)val2).CommandText = "SELECT buffer_id, account_id, server_no, job, grow_type, second_grow, level, charac_name,\nfame_regist, fame_cur, bs, bd, as_val, ad_val, rental_channel, rental_fee,\nrental_cnt, unclaimed_cnt, unclaimed_gross_gold, visual_json, updated_at FROM cn110_buffer_rental WHERE rental_channel=$ch ORDER BY fame_cur DESC, updated_at DESC LIMIT $lim";
				return ReadAll(val2);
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

	public IReadOnlyList<Cn110BufferRentalRecord> ListByIds(IReadOnlyList<long> ids)
	{
		if (ids.Count == 0)
		{
			return Array.Empty<Cn110BufferRentalRecord>();
		}
		SqliteConnection val = factory.Open();
		try
		{
			EnsureTables(val);
			SqliteCommand val2 = val.CreateCommand();
			try
			{
				List<string> list = new List<string>(ids.Count);
				for (int i = 0; i < ids.Count && i < 64; i++)
				{
					string text = $"$id{i}";
					list.Add(text);
					val2.Parameters.AddWithValue(text, (object)ids[i]);
				}
				((DbCommand)(object)val2).CommandText = $"SELECT {"buffer_id, account_id, server_no, job, grow_type, second_grow, level, charac_name,\nfame_regist, fame_cur, bs, bd, as_val, ad_val, rental_channel, rental_fee,\nrental_cnt, unclaimed_cnt, unclaimed_gross_gold, visual_json, updated_at"} FROM cn110_buffer_rental WHERE buffer_id IN ({string.Join(",", list)}) ORDER BY buffer_id ASC";
				return ReadAll(val2);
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

	public IReadOnlyList<Cn110BufferRentalStatistic> ChannelStatistics(IReadOnlyList<int> channels)
	{
		SqliteConnection val = factory.Open();
		try
		{
			EnsureTables(val);
			Dictionary<int, (int, int)> dictionary = new Dictionary<int, (int, int)>();
			SqliteCommand val2 = val.CreateCommand();
			try
			{
				((DbCommand)(object)val2).CommandText = "SELECT rental_channel, COUNT(*), COALESCE(SUM(rental_cnt), 0) FROM cn110_buffer_rental WHERE rental_channel > 0 GROUP BY rental_channel";
				SqliteDataReader val3 = val2.ExecuteReader();
				try
				{
					while (((DbDataReader)(object)val3).Read())
					{
						dictionary[((DbDataReader)(object)val3).GetInt32(0)] = (((DbDataReader)(object)val3).GetInt32(1), ((DbDataReader)(object)val3).GetInt32(2));
					}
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
			List<Cn110BufferRentalStatistic> list = new List<Cn110BufferRentalStatistic>(channels.Count);
			foreach (int channel in channels)
			{
				var (openSum, rentSum) = dictionary.GetValueOrDefault(channel);
				list.Add(new Cn110BufferRentalStatistic(channel, openSum, rentSum));
			}
			return list;
		}
		finally
		{
			((IDisposable)val)?.Dispose();
		}
	}

	public bool HasUnclaimedRewards(long accountId)
	{
		SqliteConnection val = factory.Open();
		try
		{
			EnsureTables(val);
			SqliteCommand val2 = val.CreateCommand();
			try
			{
				val2.Parameters.AddWithValue("$a", (object)accountId);
				((DbCommand)(object)val2).CommandText = "SELECT EXISTS(SELECT 1 FROM cn110_buffer_rental WHERE account_id=$a AND unclaimed_cnt > 0)";
				return Convert.ToInt64(((DbCommand)(object)val2).ExecuteScalar()) != 0;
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

	public (bool Ok, bool WasUpdate, Cn110BufferRentalRecord? Record) RegisterOrRefresh(Cn110BufferRentalRecord incoming, int maxSlotsPerAccount)
	{
		SqliteConnection val = factory.Open();
		try
		{
			EnsureTables(val);
			SqliteTransaction val2 = val.BeginTransaction(false);
			try
			{
				SqliteCommand val3 = val.CreateCommand();
				bool flag;
				try
				{
					val3.Transaction = val2;
					val3.Parameters.AddWithValue("$id", (object)incoming.BufferId);
					((DbCommand)(object)val3).CommandText = "SELECT COUNT(*) FROM cn110_buffer_rental WHERE buffer_id=$id";
					flag = Convert.ToInt64(((DbCommand)(object)val3).ExecuteScalar()) > 0;
				}
				finally
				{
					((IDisposable)val3)?.Dispose();
				}
				if (!flag)
				{
					SqliteCommand val4 = val.CreateCommand();
					try
					{
						val4.Transaction = val2;
						val4.Parameters.AddWithValue("$a", (object)incoming.AccountId);
						((DbCommand)(object)val4).CommandText = "SELECT COUNT(*) FROM cn110_buffer_rental WHERE account_id=$a";
						if (Convert.ToInt64(((DbCommand)(object)val4).ExecuteScalar()) >= Math.Max(1, maxSlotsPerAccount))
						{
							((DbTransaction)(object)val2).Rollback();
							return (Ok: false, WasUpdate: false, Record: null);
						}
					}
					finally
					{
						((IDisposable)val4)?.Dispose();
					}
				}
				SqliteCommand val5 = val.CreateCommand();
				try
				{
					val5.Transaction = val2;
					val5.Parameters.AddWithValue("$id", (object)incoming.BufferId);
					val5.Parameters.AddWithValue("$a", (object)incoming.AccountId);
					val5.Parameters.AddWithValue("$srv", (object)(int)incoming.ServerNo);
					val5.Parameters.AddWithValue("$job", (object)(int)incoming.Job);
					val5.Parameters.AddWithValue("$gt", (object)(int)incoming.GrowType);
					val5.Parameters.AddWithValue("$sgt", (object)(int)incoming.SecondGrow);
					val5.Parameters.AddWithValue("$lvl", (object)incoming.Level);
					val5.Parameters.AddWithValue("$name", (object)incoming.CharacName);
					val5.Parameters.AddWithValue("$fr", (object)incoming.FameRegist);
					val5.Parameters.AddWithValue("$fc", (object)incoming.FameCur);
					val5.Parameters.AddWithValue("$bs", (object)incoming.BasicStat);
					val5.Parameters.AddWithValue("$bd", (object)incoming.BasicDamage);
					val5.Parameters.AddWithValue("$as", (object)incoming.AwakeningStat);
					val5.Parameters.AddWithValue("$ad", (object)incoming.AwakeningDamage);
					val5.Parameters.AddWithValue("$vis", (object)incoming.VisualJson);
					val5.Parameters.AddWithValue("$now", (object)incoming.UpdatedAt);
					((DbCommand)(object)val5).CommandText = "INSERT INTO cn110_buffer_rental(\n    buffer_id, account_id, server_no, job, grow_type, second_grow, level, charac_name,\n    fame_regist, fame_cur, bs, bd, as_val, ad_val, rental_channel, rental_fee,\n    rental_cnt, unclaimed_cnt, unclaimed_gross_gold, visual_json, updated_at)\nVALUES($id, $a, $srv, $job, $gt, $sgt, $lvl, $name, $fr, $fc, $bs, $bd, $as, $ad, 0, 0, 0, 0, 0, $vis, $now)\nON CONFLICT(buffer_id) DO UPDATE SET\n    server_no=excluded.server_no,\n    job=excluded.job,\n    grow_type=excluded.grow_type,\n    second_grow=excluded.second_grow,\n    level=excluded.level,\n    charac_name=excluded.charac_name,\n    fame_regist=excluded.fame_regist,\n    fame_cur=excluded.fame_cur,\n    bs=excluded.bs,\n    bd=excluded.bd,\n    as_val=excluded.as_val,\n    ad_val=excluded.ad_val,\n    visual_json=excluded.visual_json,\n    updated_at=excluded.updated_at";
					((DbCommand)(object)val5).ExecuteNonQuery();
				}
				finally
				{
					((IDisposable)val5)?.Dispose();
				}
				SqliteCommand val6 = val.CreateCommand();
				Cn110BufferRentalRecord cn110BufferRentalRecord;
				try
				{
					val6.Transaction = val2;
					val6.Parameters.AddWithValue("$id", (object)incoming.BufferId);
					((DbCommand)(object)val6).CommandText = "SELECT buffer_id, account_id, server_no, job, grow_type, second_grow, level, charac_name,\nfame_regist, fame_cur, bs, bd, as_val, ad_val, rental_channel, rental_fee,\nrental_cnt, unclaimed_cnt, unclaimed_gross_gold, visual_json, updated_at FROM cn110_buffer_rental WHERE buffer_id=$id";
					SqliteDataReader val7 = val6.ExecuteReader();
					try
					{
						cn110BufferRentalRecord = (((DbDataReader)(object)val7).Read() ? ReadRow(val7) : null);
					}
					finally
					{
						((IDisposable)val7)?.Dispose();
					}
				}
				finally
				{
					((IDisposable)val6)?.Dispose();
				}
				((DbTransaction)(object)val2).Commit();
				return (Ok: cn110BufferRentalRecord != null, WasUpdate: flag, Record: cn110BufferRentalRecord);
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

	public Cn110BufferRentalRecord? Unregister(long accountId, long bufferId)
	{
		SqliteConnection val = factory.Open();
		try
		{
			EnsureTables(val);
			SqliteTransaction val2 = val.BeginTransaction(false);
			try
			{
				SqliteCommand val3 = val.CreateCommand();
				Cn110BufferRentalRecord cn110BufferRentalRecord;
				try
				{
					val3.Transaction = val2;
					val3.Parameters.AddWithValue("$id", (object)bufferId);
					val3.Parameters.AddWithValue("$a", (object)accountId);
					((DbCommand)(object)val3).CommandText = "SELECT buffer_id, account_id, server_no, job, grow_type, second_grow, level, charac_name,\nfame_regist, fame_cur, bs, bd, as_val, ad_val, rental_channel, rental_fee,\nrental_cnt, unclaimed_cnt, unclaimed_gross_gold, visual_json, updated_at FROM cn110_buffer_rental WHERE buffer_id=$id AND account_id=$a";
					SqliteDataReader val4 = val3.ExecuteReader();
					try
					{
						cn110BufferRentalRecord = (((DbDataReader)(object)val4).Read() ? ReadRow(val4) : null);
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
				if (cn110BufferRentalRecord == null)
				{
					((DbTransaction)(object)val2).Rollback();
					return null;
				}
				SqliteCommand val5 = val.CreateCommand();
				try
				{
					val5.Transaction = val2;
					val5.Parameters.AddWithValue("$id", (object)bufferId);
					val5.Parameters.AddWithValue("$a", (object)accountId);
					((DbCommand)(object)val5).CommandText = "DELETE FROM cn110_buffer_rental WHERE buffer_id=$id AND account_id=$a";
					((DbCommand)(object)val5).ExecuteNonQuery();
				}
				finally
				{
					((IDisposable)val5)?.Dispose();
				}
				((DbTransaction)(object)val2).Commit();
				return cn110BufferRentalRecord;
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

	public bool UpdateOpen(long accountId, long bufferId, int channelId, int fee, long nowUnix)
	{
		SqliteConnection val = factory.Open();
		try
		{
			EnsureTables(val);
			SqliteCommand val2 = val.CreateCommand();
			try
			{
				val2.Parameters.AddWithValue("$id", (object)bufferId);
				val2.Parameters.AddWithValue("$a", (object)accountId);
				val2.Parameters.AddWithValue("$ch", (object)channelId);
				val2.Parameters.AddWithValue("$fee", (object)fee);
				val2.Parameters.AddWithValue("$now", (object)nowUnix);
				((DbCommand)(object)val2).CommandText = "UPDATE cn110_buffer_rental SET rental_channel=$ch, rental_fee=$fee, updated_at=$now WHERE buffer_id=$id AND account_id=$a";
				return ((DbCommand)(object)val2).ExecuteNonQuery() == 1;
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

	public Cn110BufferRentalRentResult RentWithGoldPayment(long renterAccount, long renterCharacter, long bufferId, long nowUnix)
	{
		SqliteConnection val = factory.Open();
		try
		{
			EnsureTables(val);
			SqliteTransaction val2 = val.BeginTransaction(false);
			try
			{
				SqliteCommand val3 = val.CreateCommand();
				Cn110BufferRentalRecord cn110BufferRentalRecord;
				try
				{
					val3.Transaction = val2;
					val3.Parameters.AddWithValue("$id", (object)bufferId);
					((DbCommand)(object)val3).CommandText = "SELECT buffer_id, account_id, server_no, job, grow_type, second_grow, level, charac_name,\nfame_regist, fame_cur, bs, bd, as_val, ad_val, rental_channel, rental_fee,\nrental_cnt, unclaimed_cnt, unclaimed_gross_gold, visual_json, updated_at FROM cn110_buffer_rental WHERE buffer_id=$id";
					SqliteDataReader val4 = val3.ExecuteReader();
					try
					{
						cn110BufferRentalRecord = (((DbDataReader)(object)val4).Read() ? ReadRow(val4) : null);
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
				if (cn110BufferRentalRecord == null || cn110BufferRentalRecord.RentalChannel <= 0)
				{
					((DbTransaction)(object)val2).Rollback();
					return new Cn110BufferRentalRentResult(Ok: false, 441, null, 0u);
				}
				long num = 0L;
				SqliteCommand val5 = val.CreateCommand();
				try
				{
					val5.Transaction = val2;
					val5.Parameters.AddWithValue("$c", (object)renterCharacter);
					val5.Parameters.AddWithValue("$a", (object)renterAccount);
					((DbCommand)(object)val5).CommandText = "SELECT COALESCE((SELECT w.gold FROM character_wallet w WHERE w.character_id=$c), 0)\nFROM character c WHERE c.character_id=$c AND c.account_id=$a";
					object obj = ((DbCommand)(object)val5).ExecuteScalar();
					if (obj == null || obj == DBNull.Value)
					{
						((DbTransaction)(object)val2).Rollback();
						return new Cn110BufferRentalRentResult(Ok: false, 441, null, 0u);
					}
					num = Convert.ToInt64(obj);
				}
				finally
				{
					((IDisposable)val5)?.Dispose();
				}
				int num2 = Math.Max(0, cn110BufferRentalRecord.RentalFee);
				if (num < num2)
				{
					((DbTransaction)(object)val2).Rollback();
					return new Cn110BufferRentalRentResult(Ok: false, 18, null, (uint)Math.Min(num, 4294967295L));
				}
				long num3 = num - num2;
				if (num2 > 0)
				{
					SqliteCommand val6 = val.CreateCommand();
					try
					{
						val6.Transaction = val2;
						val6.Parameters.AddWithValue("$c", (object)renterCharacter);
						val6.Parameters.AddWithValue("$gold", (object)num3);
						((DbCommand)(object)val6).CommandText = "INSERT INTO character_wallet(character_id, gold) VALUES($c, $gold) ON CONFLICT(character_id) DO UPDATE SET gold=excluded.gold";
						((DbCommand)(object)val6).ExecuteNonQuery();
					}
					finally
					{
						((IDisposable)val6)?.Dispose();
					}
				}
				SqliteCommand val7 = val.CreateCommand();
				try
				{
					val7.Transaction = val2;
					val7.Parameters.AddWithValue("$id", (object)bufferId);
					val7.Parameters.AddWithValue("$fee", (object)num2);
					val7.Parameters.AddWithValue("$now", (object)nowUnix);
					((DbCommand)(object)val7).CommandText = "UPDATE cn110_buffer_rental\nSET rental_cnt = rental_cnt + 1,\n    unclaimed_cnt = unclaimed_cnt + 1,\n    unclaimed_gross_gold = unclaimed_gross_gold + $fee,\n    updated_at = $now\nWHERE buffer_id = $id";
					((DbCommand)(object)val7).ExecuteNonQuery();
				}
				finally
				{
					((IDisposable)val7)?.Dispose();
				}
				Cn110BufferRentalRecord record = cn110BufferRentalRecord with
				{
					RentalCount = cn110BufferRentalRecord.RentalCount + 1,
					UnclaimedCount = cn110BufferRentalRecord.UnclaimedCount + 1,
					UnclaimedGrossGold = cn110BufferRentalRecord.UnclaimedGrossGold + num2,
					UpdatedAt = nowUnix
				};
				((DbTransaction)(object)val2).Commit();
				return new Cn110BufferRentalRentResult(Ok: true, 0, record, checked((uint)num3));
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

	public Cn110BufferRentalClaimResult ClaimRewardsWithGoldCredit(long ownerAccount, long ownerCharacter, int commissionRatePercent, long nowUnix)
	{
		int num = Math.Clamp(commissionRatePercent, 0, 90);
		SqliteConnection val = factory.Open();
		try
		{
			EnsureTables(val);
			SqliteTransaction val2 = val.BeginTransaction(false);
			try
			{
				SqliteCommand val3 = val.CreateCommand();
				List<Cn110BufferRentalRecord> list;
				try
				{
					val3.Transaction = val2;
					val3.Parameters.AddWithValue("$a", (object)ownerAccount);
					((DbCommand)(object)val3).CommandText = "SELECT buffer_id, account_id, server_no, job, grow_type, second_grow, level, charac_name,\nfame_regist, fame_cur, bs, bd, as_val, ad_val, rental_channel, rental_fee,\nrental_cnt, unclaimed_cnt, unclaimed_gross_gold, visual_json, updated_at FROM cn110_buffer_rental WHERE account_id=$a AND unclaimed_cnt > 0 ORDER BY buffer_id ASC LIMIT 20";
					list = ReadAll(val3);
				}
				finally
				{
					((IDisposable)val3)?.Dispose();
				}
				long num2 = 0L;
				SqliteCommand val4 = val.CreateCommand();
				try
				{
					val4.Transaction = val2;
					val4.Parameters.AddWithValue("$c", (object)ownerCharacter);
					((DbCommand)(object)val4).CommandText = "SELECT COALESCE((SELECT gold FROM character_wallet WHERE character_id=$c), 0)";
					num2 = Convert.ToInt64(((DbCommand)(object)val4).ExecuteScalar());
				}
				finally
				{
					((IDisposable)val4)?.Dispose();
				}
				if (list.Count == 0)
				{
					((DbTransaction)(object)val2).Rollback();
					return new Cn110BufferRentalClaimResult(Array.Empty<Cn110BufferRentalClaimItem>(), 0u, (uint)Math.Min(num2, 4294967295L));
				}
				long num3 = 0L;
				List<Cn110BufferRentalClaimItem> list2 = new List<Cn110BufferRentalClaimItem>(list.Count);
				foreach (Cn110BufferRentalRecord item in list)
				{
					long val5 = item.UnclaimedGrossGold * (100 - num) / 100;
					num3 += Math.Max(0L, val5);
					list2.Add(new Cn110BufferRentalClaimItem(item.BufferId, item.RentalFee, item.RentalChannel, item.UnclaimedCount, item.RentalChannel > 0));
					SqliteCommand val6 = val.CreateCommand();
					try
					{
						val6.Transaction = val2;
						val6.Parameters.AddWithValue("$id", (object)item.BufferId);
						val6.Parameters.AddWithValue("$now", (object)nowUnix);
						((DbCommand)(object)val6).CommandText = "UPDATE cn110_buffer_rental SET unclaimed_cnt=0, unclaimed_gross_gold=0, updated_at=$now WHERE buffer_id=$id";
						((DbCommand)(object)val6).ExecuteNonQuery();
					}
					finally
					{
						((IDisposable)val6)?.Dispose();
					}
				}
				long val7 = Math.Max(0L, uint.MaxValue - num2);
				uint num4 = checked((uint)Math.Min(num3, val7));
				long num5 = num2 + num4;
				if (num4 != 0)
				{
					SqliteCommand val8 = val.CreateCommand();
					try
					{
						val8.Transaction = val2;
						val8.Parameters.AddWithValue("$c", (object)ownerCharacter);
						val8.Parameters.AddWithValue("$gold", (object)num5);
						((DbCommand)(object)val8).CommandText = "INSERT INTO character_wallet(character_id, gold) VALUES($c, $gold) ON CONFLICT(character_id) DO UPDATE SET gold=excluded.gold";
						((DbCommand)(object)val8).ExecuteNonQuery();
					}
					finally
					{
						((IDisposable)val8)?.Dispose();
					}
				}
				((DbTransaction)(object)val2).Commit();
				return new Cn110BufferRentalClaimResult(list2, num4, checked((uint)num5));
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

	private static List<Cn110BufferRentalRecord> ReadAll(SqliteCommand cmd)
	{
		List<Cn110BufferRentalRecord> list = new List<Cn110BufferRentalRecord>();
		SqliteDataReader val = cmd.ExecuteReader();
		try
		{
			while (((DbDataReader)(object)val).Read())
			{
				list.Add(ReadRow(val));
			}
			return list;
		}
		finally
		{
			((IDisposable)val)?.Dispose();
		}
	}

	private static Cn110BufferRentalRecord ReadRow(SqliteDataReader r)
	{
		return checked(new Cn110BufferRentalRecord(((DbDataReader)(object)r).GetInt64(0), ((DbDataReader)(object)r).GetInt64(1), (byte)((DbDataReader)(object)r).GetInt32(2), (byte)((DbDataReader)(object)r).GetInt32(3), (byte)((DbDataReader)(object)r).GetInt32(4), (byte)((DbDataReader)(object)r).GetInt32(5), ((DbDataReader)(object)r).GetInt32(6), ((DbDataReader)(object)r).GetString(7), ((DbDataReader)(object)r).GetInt32(8), ((DbDataReader)(object)r).GetInt32(9), ((DbDataReader)(object)r).GetInt32(10), ((DbDataReader)(object)r).GetInt32(11), ((DbDataReader)(object)r).GetInt32(12), ((DbDataReader)(object)r).GetInt32(13), ((DbDataReader)(object)r).GetInt32(14), ((DbDataReader)(object)r).GetInt32(15), ((DbDataReader)(object)r).GetInt32(16), ((DbDataReader)(object)r).GetInt32(17), ((DbDataReader)(object)r).GetInt64(18), ((DbDataReader)(object)r).GetString(19), ((DbDataReader)(object)r).GetInt64(20)));
	}
}
