using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class Cn110GuildR28
{

	public const uint GuildCoinItemId = 490011648u;

	public const string NativeGuildExtDdl = "CREATE TABLE IF NOT EXISTS cn110_guild_hall_ext_r30(\n    guild_id INTEGER PRIMARY KEY REFERENCES cn110_guild_r28(guild_id) ON DELETE CASCADE,\n    today_exp INTEGER NOT NULL DEFAULT 0,\n    today_exp_day TEXT NOT NULL DEFAULT '',\n    mileage INTEGER NOT NULL DEFAULT 0);\nCREATE TABLE IF NOT EXISTS cn110_guild_npc_ext_r30(\n    guild_id INTEGER NOT NULL REFERENCES cn110_guild_r28(guild_id) ON DELETE CASCADE,\n    npc_id INTEGER NOT NULL CHECK(npc_id BETWEEN 400001060 AND 400001067),\n    level INTEGER NOT NULL DEFAULT 1 CHECK(level BETWEEN 1 AND 5),\n    finish INTEGER NOT NULL DEFAULT 0 CHECK(finish>=0),\n    contract INTEGER NOT NULL DEFAULT 0 CHECK(contract>=0),\n    PRIMARY KEY(guild_id, npc_id));\nCREATE TABLE IF NOT EXISTS cn110_guild_benefit_r30(\n    guild_id INTEGER NOT NULL REFERENCES cn110_guild_r28(guild_id) ON DELETE CASCADE,\n    character_id INTEGER NOT NULL DEFAULT 0,\n    benefit_id INTEGER NOT NULL,\n    count_val INTEGER NOT NULL DEFAULT 0,\n    expire_at INTEGER NOT NULL DEFAULT 0,\n    PRIMARY KEY(guild_id, character_id, benefit_id));\nCREATE TABLE IF NOT EXISTS cn110_guild_trainer_buff_r30(\n    guild_id INTEGER NOT NULL REFERENCES cn110_guild_r28(guild_id) ON DELETE CASCADE,\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\n    slot_index INTEGER NOT NULL CHECK(slot_index BETWEEN 0 AND 15),\n    state INTEGER NOT NULL DEFAULT 2 CHECK(state BETWEEN 0 AND 3),\n    PRIMARY KEY(guild_id, character_id, slot_index));\nCREATE TABLE IF NOT EXISTS cn110_guild_request_msg_r30(\n    guild_id INTEGER NOT NULL REFERENCES cn110_guild_r28(guild_id) ON DELETE CASCADE,\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\n    message TEXT NOT NULL DEFAULT '',\n    created_at INTEGER NOT NULL DEFAULT 0,\n    PRIMARY KEY(guild_id, character_id));\nCREATE TABLE IF NOT EXISTS cn110_guild_contrib_receipt_r30(\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\n    receipt_key TEXT NOT NULL,\n    guild_id INTEGER NOT NULL,\n    contrib INTEGER NOT NULL DEFAULT 0,\n    exp INTEGER NOT NULL DEFAULT 0,\n    funds INTEGER NOT NULL DEFAULT 0,\n    crystal INTEGER NOT NULL DEFAULT 0,\n    coins INTEGER NOT NULL DEFAULT 0,\n    created_at INTEGER NOT NULL DEFAULT 0,\n    PRIMARY KEY(character_id, receipt_key));\nCREATE TABLE IF NOT EXISTS cn110_guild_mileage_log_r30(\n    log_id INTEGER PRIMARY KEY AUTOINCREMENT,\n    guild_id INTEGER NOT NULL REFERENCES cn110_guild_r28(guild_id) ON DELETE CASCADE,\n    character_id INTEGER NOT NULL,\n    char_name TEXT NOT NULL DEFAULT '',\n    action INTEGER NOT NULL DEFAULT 1,\n    delta INTEGER NOT NULL DEFAULT 0,\n    balance INTEGER NOT NULL DEFAULT 0,\n    at INTEGER NOT NULL DEFAULT 0);\nCREATE INDEX IF NOT EXISTS ix_cn110_guild_mileage_log_r30_guild\n    ON cn110_guild_mileage_log_r30(guild_id, log_id DESC);\nCREATE TABLE IF NOT EXISTS cn110_guild_spec_event_r30(\n    guild_id INTEGER NOT NULL REFERENCES cn110_guild_r28(guild_id) ON DELETE CASCADE,\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\n    step_id INTEGER NOT NULL,\n    claimed INTEGER NOT NULL DEFAULT 0,\n    claimed_at INTEGER NOT NULL DEFAULT 0,\n    PRIMARY KEY(guild_id, character_id, step_id));";

	public static readonly uint[] DefaultNativeRankMasks = new uint[5] { 4294967295u, 2097151u, 0u, 0u, 520u };

	public static readonly string[] DefaultNativeRankNames = new string[5] { "会长", "副会长", "优秀成员", "一般成员", "新成员" };

	public int EffectiveFoundingGold
	{
		get
		{
			int? num = foundingGold;
			if (!num.HasValue || num.GetValueOrDefault() <= 0)
			{
				return 300000;
			}
			return foundingGold.Value;
		}
	}

	public static void MigrateNativeGuildSchema(SqliteConnection db)
	{
		EnsureColumn(db, "cn110_guild_r28", "created_at", "INTEGER NOT NULL DEFAULT 0");
		EnsureColumn(db, "cn110_guild_r28", "mark", "INTEGER NOT NULL DEFAULT 0");
		EnsureColumn(db, "cn110_guild_r28", "tags", "INTEGER NOT NULL DEFAULT 0");
		EnsureColumn(db, "cn110_guild_r28", "join_type", "INTEGER NOT NULL DEFAULT 1");
		EnsureColumn(db, "cn110_guild_r28", "max_members", "INTEGER NOT NULL DEFAULT 300");
		EnsureColumn(db, "cn110_guild_r28", "cargo_slots", "INTEGER NOT NULL DEFAULT 56");
		EnsureColumn(db, "cn110_guild_r28", "flag_id", "INTEGER NOT NULL DEFAULT 0");
		EnsureColumn(db, "cn110_guild_r28", "aura_id", "INTEGER NOT NULL DEFAULT 0");
		EnsureColumn(db, "cn110_guild_buff_r30", "exp_until", "INTEGER NOT NULL DEFAULT 0");
		EnsureColumn(db, "cn110_guild_member_r28", "memo", "TEXT NOT NULL DEFAULT ''");
		EnsureColumn(db, "cn110_guild_member_r28", "title", "TEXT NOT NULL DEFAULT ''");
		EnsureColumn(db, "cn110_guild_member_r28", "weekly_contrib", "INTEGER NOT NULL DEFAULT 0");
		EnsureColumn(db, "cn110_guild_member_r28", "total_contrib", "INTEGER NOT NULL DEFAULT 0");
		EnsureColumn(db, "cn110_guild_member_r28", "last_login", "INTEGER NOT NULL DEFAULT 0");
		EnsureColumn(db, "cn110_guild_member_r28", "contrib_week", "TEXT NOT NULL DEFAULT ''");
		EnsureColumn(db, "cn110_guild_member_r28", "weekly_reward_week", "TEXT NOT NULL DEFAULT ''");
		SqliteCommand val = db.CreateCommand();
		try
		{
			((DbCommand)(object)val).CommandText = "CREATE TABLE IF NOT EXISTS cn110_guild_hall_ext_r30(\n    guild_id INTEGER PRIMARY KEY REFERENCES cn110_guild_r28(guild_id) ON DELETE CASCADE,\n    today_exp INTEGER NOT NULL DEFAULT 0,\n    today_exp_day TEXT NOT NULL DEFAULT '',\n    mileage INTEGER NOT NULL DEFAULT 0);\nCREATE TABLE IF NOT EXISTS cn110_guild_npc_ext_r30(\n    guild_id INTEGER NOT NULL REFERENCES cn110_guild_r28(guild_id) ON DELETE CASCADE,\n    npc_id INTEGER NOT NULL CHECK(npc_id BETWEEN 400001060 AND 400001067),\n    level INTEGER NOT NULL DEFAULT 1 CHECK(level BETWEEN 1 AND 5),\n    finish INTEGER NOT NULL DEFAULT 0 CHECK(finish>=0),\n    contract INTEGER NOT NULL DEFAULT 0 CHECK(contract>=0),\n    PRIMARY KEY(guild_id, npc_id));\nCREATE TABLE IF NOT EXISTS cn110_guild_benefit_r30(\n    guild_id INTEGER NOT NULL REFERENCES cn110_guild_r28(guild_id) ON DELETE CASCADE,\n    character_id INTEGER NOT NULL DEFAULT 0,\n    benefit_id INTEGER NOT NULL,\n    count_val INTEGER NOT NULL DEFAULT 0,\n    expire_at INTEGER NOT NULL DEFAULT 0,\n    PRIMARY KEY(guild_id, character_id, benefit_id));\nCREATE TABLE IF NOT EXISTS cn110_guild_trainer_buff_r30(\n    guild_id INTEGER NOT NULL REFERENCES cn110_guild_r28(guild_id) ON DELETE CASCADE,\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\n    slot_index INTEGER NOT NULL CHECK(slot_index BETWEEN 0 AND 15),\n    state INTEGER NOT NULL DEFAULT 2 CHECK(state BETWEEN 0 AND 3),\n    PRIMARY KEY(guild_id, character_id, slot_index));\nCREATE TABLE IF NOT EXISTS cn110_guild_request_msg_r30(\n    guild_id INTEGER NOT NULL REFERENCES cn110_guild_r28(guild_id) ON DELETE CASCADE,\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\n    message TEXT NOT NULL DEFAULT '',\n    created_at INTEGER NOT NULL DEFAULT 0,\n    PRIMARY KEY(guild_id, character_id));\nCREATE TABLE IF NOT EXISTS cn110_guild_contrib_receipt_r30(\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\n    receipt_key TEXT NOT NULL,\n    guild_id INTEGER NOT NULL,\n    contrib INTEGER NOT NULL DEFAULT 0,\n    exp INTEGER NOT NULL DEFAULT 0,\n    funds INTEGER NOT NULL DEFAULT 0,\n    crystal INTEGER NOT NULL DEFAULT 0,\n    coins INTEGER NOT NULL DEFAULT 0,\n    created_at INTEGER NOT NULL DEFAULT 0,\n    PRIMARY KEY(character_id, receipt_key));\nCREATE TABLE IF NOT EXISTS cn110_guild_mileage_log_r30(\n    log_id INTEGER PRIMARY KEY AUTOINCREMENT,\n    guild_id INTEGER NOT NULL REFERENCES cn110_guild_r28(guild_id) ON DELETE CASCADE,\n    character_id INTEGER NOT NULL,\n    char_name TEXT NOT NULL DEFAULT '',\n    action INTEGER NOT NULL DEFAULT 1,\n    delta INTEGER NOT NULL DEFAULT 0,\n    balance INTEGER NOT NULL DEFAULT 0,\n    at INTEGER NOT NULL DEFAULT 0);\nCREATE INDEX IF NOT EXISTS ix_cn110_guild_mileage_log_r30_guild\n    ON cn110_guild_mileage_log_r30(guild_id, log_id DESC);\nCREATE TABLE IF NOT EXISTS cn110_guild_spec_event_r30(\n    guild_id INTEGER NOT NULL REFERENCES cn110_guild_r28(guild_id) ON DELETE CASCADE,\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\n    step_id INTEGER NOT NULL,\n    claimed INTEGER NOT NULL DEFAULT 0,\n    claimed_at INTEGER NOT NULL DEFAULT 0,\n    PRIMARY KEY(guild_id, character_id, step_id));";
			((DbCommand)(object)val).ExecuteNonQuery();
		}
		finally
		{
			((IDisposable)val)?.Dispose();
		}
	}

	private static void EnsureColumn(SqliteConnection db, string table, string column, string definition)
	{
		SqliteCommand val = db.CreateCommand();
		try
		{
			((DbCommand)(object)val).CommandText = "PRAGMA table_info(" + table + ")";
			bool flag = false;
			SqliteDataReader val2 = val.ExecuteReader();
			try
			{
				while (((DbDataReader)(object)val2).Read())
				{
					if (string.Equals(((DbDataReader)(object)val2).GetString(1), column, StringComparison.OrdinalIgnoreCase))
					{
						flag = true;
						break;
					}
				}
			}
			finally
			{
				((IDisposable)val2)?.Dispose();
			}
			if (!flag)
			{
				SqliteCommand val3 = db.CreateCommand();
				try
				{
					((DbCommand)(object)val3).CommandText = $"ALTER TABLE {table} ADD COLUMN {column} {definition}";
					((DbCommand)(object)val3).ExecuteNonQuery();
					return;
				}
				finally
				{
					((IDisposable)val3)?.Dispose();
				}
			}
		}
		finally
		{
			((IDisposable)val)?.Dispose();
		}
	}

	private static string? LegacyNpcKey(int npcId)
	{
		return npcId switch
		{
			400001060 => "stone", 
			400001064 => "coach", 
			400001065 => "alch", 
			400001066 => "mage", 
			400001067 => "engineer", 
			_ => null, 
		};
	}

	private string CurrentDayString()
	{
		return (clock.GetUtcNow().ToOffset(offset) - TimeSpan.FromHours(6)).Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
	}

	public NativeGuildCreateResult CreateNativeGuild(long account, long character, string name, string promoteMessage, int? overrideFoundingGold = null)
	{
		if (account <= 0 || character <= 0 || string.IsNullOrWhiteSpace(name))
		{
			return new NativeGuildCreateResult(NativeGuildCreateStatus.InvalidCharacter, 0L);
		}
		int num = ((overrideFoundingGold.HasValue && overrideFoundingGold.GetValueOrDefault() > 0) ? overrideFoundingGold.Value : EffectiveFoundingGold);
		string text = name.Trim();
		string text2 = (promoteMessage ?? string.Empty).Trim();
		if (text2.Length > 120)
		{
			text2 = text2.Substring(0, 120);
		}
		long num2 = Math.Max(1L, clock.GetUtcNow().ToUnixTimeSeconds());
		SqliteConnection val = factory.Open();
		try
		{
			EnsureTables(val);
			SqliteTransaction val2 = val.BeginTransaction(false);
			try
			{
				SqliteCommand q = val.CreateCommand();
				try
				{
					q.Transaction = val2;
					string text3 = CurrentDayString();
					q.Parameters.AddWithValue("$a", (object)account);
					q.Parameters.AddWithValue("$c", (object)character);
					q.Parameters.AddWithValue("$name", (object)text);
					q.Parameters.AddWithValue("$about", (object)text2);
					q.Parameters.AddWithValue("$fee", (object)num);
					q.Parameters.AddWithValue("$day", (object)text3);
					q.Parameters.AddWithValue("$now", (object)num2);
					if (Num("SELECT EXISTS(SELECT 1 FROM character WHERE character_id=$c AND account_id=$a)") != 1)
					{
						return new NativeGuildCreateResult(NativeGuildCreateStatus.InvalidCharacter, 0L);
					}
					if (Num("SELECT EXISTS(SELECT 1 FROM cn110_guild_member_r28 WHERE character_id=$c)") != 0L)
					{
						return new NativeGuildCreateResult(NativeGuildCreateStatus.AlreadyInGuild, 0L);
					}
					if (Num("SELECT EXISTS(SELECT 1 FROM cn110_guild_wait_r28 WHERE character_id=$c AND until_day>$day)") != 0L)
					{
						return new NativeGuildCreateResult(NativeGuildCreateStatus.WaitingCooldown, 0L);
					}
					if (Num("SELECT EXISTS(SELECT 1 FROM cn110_guild_r28 WHERE name=$name COLLATE NOCASE)") != 0L)
					{
						return new NativeGuildCreateResult(NativeGuildCreateStatus.NameTaken, 0L);
					}
					if (Write("UPDATE character_wallet SET gold=gold-$fee WHERE character_id=$c AND gold>=$fee") != 1)
					{
						return new NativeGuildCreateResult(NativeGuildCreateStatus.InsufficientGold, 0L);
					}
					Write("INSERT INTO cn110_guild_r28(leader,name,motto,about,open,created_at,mark,tags,join_type,max_members,cargo_slots) VALUES($c,$name,$about,$about,0,$now,0,0,1,300,56)");
					long num3 = Num("SELECT last_insert_rowid()");
					q.Parameters.AddWithValue("$g", (object)num3);
					Write("INSERT INTO cn110_guild_member_r28(character_id,guild_id,deputy,representative,rank,last_login) VALUES($c,$g,0,1,1,$now)");
					Write("INSERT OR IGNORE INTO cn110_guild_hall_r30(guild_id) VALUES($g)");
					Write("INSERT OR IGNORE INTO cn110_guild_buff_r30(guild_id) VALUES($g)");
					string[] array = new string[5] { "stone", "coach", "alch", "mage", "engineer" };
					foreach (string text4 in array)
					{
						SqliteCommand val3 = val.CreateCommand();
						try
						{
							val3.Transaction = val2;
							((DbCommand)(object)val3).CommandText = "INSERT OR IGNORE INTO cn110_guild_npc_r30(guild_id,npc,level,finish,contract) VALUES($g,$npc,1,0,0)";
							val3.Parameters.AddWithValue("$g", (object)num3);
							val3.Parameters.AddWithValue("$npc", (object)text4);
							((DbCommand)(object)val3).ExecuteNonQuery();
						}
						finally
						{
							((IDisposable)val3)?.Dispose();
						}
					}
					for (int j = 400001060; j <= 400001067; j++)
					{
						SqliteCommand val4 = val.CreateCommand();
						try
						{
							val4.Transaction = val2;
							((DbCommand)(object)val4).CommandText = "INSERT OR IGNORE INTO cn110_guild_npc_ext_r30(guild_id,npc_id,level,finish,contract) VALUES($g,$id,1,0,0)";
							val4.Parameters.AddWithValue("$g", (object)num3);
							val4.Parameters.AddWithValue("$id", (object)j);
							((DbCommand)(object)val4).ExecuteNonQuery();
						}
						finally
						{
							((IDisposable)val4)?.Dispose();
						}
					}
					Write("INSERT OR IGNORE INTO cn110_guild_rank_r300(guild_id,rank,mask,name)\nSELECT $g, v.rank, v.mask, v.name FROM (\n    SELECT 1 rank, 4294967295 mask, '会长' name\n    UNION ALL SELECT 2, 2097151, '副会长'\n    UNION ALL SELECT 3, 0, '优秀成员'\n    UNION ALL SELECT 4, 0, '一般成员'\n    UNION ALL SELECT 5, 0, '新成员') v");
					Write("DELETE FROM cn110_guild_proposal_r28 WHERE character_id=$c");
					Write("DELETE FROM cn110_guild_request_r28 WHERE character_id=$c");
					Write("DELETE FROM cn110_guild_request_msg_r30 WHERE character_id=$c");
					Write("DELETE FROM cn110_guild_wait_r28 WHERE character_id=$c");
					((DbTransaction)(object)val2).Commit();
					return new NativeGuildCreateResult(NativeGuildCreateStatus.Created, num3);
				}
				finally
				{
					if (q != null)
					{
						((IDisposable)q).Dispose();
					}
				}
				long Num(string sql)
				{
					((DbCommand)(object)q).CommandText = sql;
					return Convert.ToInt64(((DbCommand)(object)q).ExecuteScalar() ?? ((object)0), CultureInfo.InvariantCulture);
				}
				int Write(string sql)
				{
					((DbCommand)(object)q).CommandText = sql;
					return ((DbCommand)(object)q).ExecuteNonQuery();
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

	public NativeGuildJoinStatus JoinNativeGuild(long guildId, long character)
	{
		if (guildId <= 0 || character <= 0)
		{
			return NativeGuildJoinStatus.InvalidTarget;
		}
		SqliteConnection val = factory.Open();
		try
		{
			EnsureTables(val);
			SqliteTransaction val2 = val.BeginTransaction(false);
			try
			{
				SqliteCommand q = val.CreateCommand();
				try
				{
					q.Transaction = val2;
					string text = CurrentDayString();
					long num = Math.Max(1L, clock.GetUtcNow().ToUnixTimeSeconds());
					q.Parameters.AddWithValue("$g", (object)guildId);
					q.Parameters.AddWithValue("$c", (object)character);
					q.Parameters.AddWithValue("$day", (object)text);
					q.Parameters.AddWithValue("$now", (object)num);
					if (Num("SELECT EXISTS(SELECT 1 FROM character WHERE character_id=$c)") != 1)
					{
						return NativeGuildJoinStatus.InvalidTarget;
					}
					if (Num("SELECT EXISTS(SELECT 1 FROM cn110_guild_r28 WHERE guild_id=$g)") != 1)
					{
						return NativeGuildJoinStatus.GuildMissing;
					}
					if (Num("SELECT EXISTS(SELECT 1 FROM cn110_guild_member_r28 WHERE character_id=$c)") != 0L)
					{
						return NativeGuildJoinStatus.AlreadyInGuild;
					}
					if (Num("SELECT EXISTS(SELECT 1 FROM cn110_guild_wait_r28 WHERE character_id=$c AND until_day>$day)") != 0L)
					{
						return NativeGuildJoinStatus.WaitingCooldown;
					}
					Write("INSERT INTO cn110_guild_member_r28(character_id,guild_id,deputy,representative,rank,last_login) VALUES($c,$g,0,0,5,$now)");
					Write("DELETE FROM cn110_guild_request_r28 WHERE character_id=$c");
					Write("DELETE FROM cn110_guild_request_msg_r30 WHERE character_id=$c");
					Write("DELETE FROM cn110_guild_proposal_r28 WHERE character_id=$c");
					Write("DELETE FROM cn110_guild_wait_r28 WHERE character_id=$c");
					((DbTransaction)(object)val2).Commit();
					return NativeGuildJoinStatus.Joined;
				}
				finally
				{
					if (q != null)
					{
						((IDisposable)q).Dispose();
					}
				}
				long Num(string sql)
				{
					((DbCommand)(object)q).CommandText = sql;
					return Convert.ToInt64(((DbCommand)(object)q).ExecuteScalar() ?? ((object)0), CultureInfo.InvariantCulture);
				}
				int Write(string sql)
				{
					((DbCommand)(object)q).CommandText = sql;
					return ((DbCommand)(object)q).ExecuteNonQuery();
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

	public long? GetGuildIdForCharacter(long character)
	{
		if (character <= 0)
		{
			return null;
		}
		SqliteConnection val = factory.Open();
		try
		{
			SqliteCommand val2 = val.CreateCommand();
			try
			{
				((DbCommand)(object)val2).CommandText = "SELECT EXISTS(SELECT 1 FROM sqlite_master WHERE type='table' AND name='cn110_guild_member_r28')";
				if (Convert.ToInt32(((DbCommand)(object)val2).ExecuteScalar(), CultureInfo.InvariantCulture) != 1)
				{
					return null;
				}
				SqliteCommand val3 = val.CreateCommand();
				try
				{
					((DbCommand)(object)val3).CommandText = "SELECT guild_id FROM cn110_guild_member_r28 WHERE character_id=$c";
					val3.Parameters.AddWithValue("$c", (object)character);
					object obj = ((DbCommand)(object)val3).ExecuteScalar();
					return (obj == null || obj == DBNull.Value) ? ((long?)null) : new long?(Convert.ToInt64(obj, CultureInfo.InvariantCulture));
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

	public NativeGuildEntityIdentity? ReadGuildEntityIdentity(long character)
	{
		if (character <= 0)
		{
			return null;
		}
		SqliteConnection val = factory.Open();
		try
		{
			SqliteCommand val2 = val.CreateCommand();
			try
			{
				((DbCommand)(object)val2).CommandText = "SELECT EXISTS(SELECT 1 FROM sqlite_master WHERE type='table' AND name='cn110_guild_member_r28')";
				if (Convert.ToInt32(((DbCommand)(object)val2).ExecuteScalar(), CultureInfo.InvariantCulture) != 1)
				{
					return null;
				}
				EnsureTables(val);
				SqliteCommand val3 = val.CreateCommand();
				try
				{
					((DbCommand)(object)val3).CommandText = "SELECT g.guild_id, g.name, COALESCE(g.mark, 0),\n       CASE WHEN g.leader = m.character_id THEN 1\n            WHEN COALESCE(m.rank, 0) BETWEEN 1 AND 5 THEN m.rank\n            WHEN m.deputy = 1 THEN 2\n            ELSE 5 END\nFROM cn110_guild_member_r28 m\nJOIN cn110_guild_r28 g ON g.guild_id = m.guild_id\nWHERE m.character_id = $c\nLIMIT 1";
					val3.Parameters.AddWithValue("$c", (object)character);
					SqliteDataReader val4 = val3.ExecuteReader();
					try
					{
						if (!((DbDataReader)(object)val4).Read())
						{
							return null;
						}
						long @int = ((DbDataReader)(object)val4).GetInt64(0);
						if (@int <= 0 || @int > uint.MaxValue)
						{
							return null;
						}
						string name = (((DbDataReader)(object)val4).IsDBNull(1) ? string.Empty : ((DbDataReader)(object)val4).GetString(1));
						uint mark = (uint)(((DbDataReader)(object)val4).IsDBNull(2) ? 0 : ((DbDataReader)(object)val4).GetInt64(2));
						byte rank = (byte)Math.Clamp(((DbDataReader)(object)val4).IsDBNull(3) ? 5 : ((DbDataReader)(object)val4).GetInt32(3), 1, 5);
						return new NativeGuildEntityIdentity((uint)@int, name, mark, rank);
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

	public void TouchMemberLogin(long characterId)
	{
		if (characterId <= 0)
		{
			return;
		}
		try
		{
			SqliteConnection val = factory.Open();
			try
			{
				EnsureTables(val);
				SqliteCommand val2 = val.CreateCommand();
				try
				{
					((DbCommand)(object)val2).CommandText = "UPDATE cn110_guild_member_r28 SET last_login=$now WHERE character_id=$c";
					val2.Parameters.AddWithValue("$now", (object)Math.Max(1L, clock.GetUtcNow().ToUnixTimeSeconds()));
					val2.Parameters.AddWithValue("$c", (object)characterId);
					((DbCommand)(object)val2).ExecuteNonQuery();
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
		catch (SqliteException)
		{
		}
	}

	public NativeGuildSnapshot? ReadNativeGuildSnapshot(long character)
	{
		if (character <= 0)
		{
			return null;
		}
		SqliteConnection val = factory.Open();
		try
		{
			SqliteCommand val2 = val.CreateCommand();
			try
			{
				((DbCommand)(object)val2).CommandText = "SELECT EXISTS(SELECT 1 FROM sqlite_master WHERE type='table' AND name='cn110_guild_member_r28')";
				if (Convert.ToInt32(((DbCommand)(object)val2).ExecuteScalar(), CultureInfo.InvariantCulture) != 1)
				{
					return null;
				}
				EnsureTables(val);
				long num = Math.Max(1L, clock.GetUtcNow().ToUnixTimeSeconds());
				string text = CurrentDayString();
				SqliteCommand val3 = val.CreateCommand();
				long @int;
				string name;
				string motto;
				string about;
				bool open;
				long int2;
				string leaderName;
				int int3;
				int int4;
				int int5;
				int int6;
				long num2;
				uint mark;
				uint tags;
				byte joinType;
				ushort maxMembers;
				ushort cargoSlots;
				string myMemberTitle;
				long int7;
				uint flagId;
				uint auraId;
				uint num3;
				string a;
				uint mileage;
				long expBuffUntil;
				try
				{
					((DbCommand)(object)val3).CommandText = "SELECT g.guild_id, g.name, g.motto, g.about, g.open, g.leader, lc.name,\n       CASE WHEN g.leader=m.character_id THEN 1 WHEN m.deputy=1 THEN 2 ELSE COALESCE(m.rank, 5) END,\n       COALESCE(h.exp, 0), COALESCE(h.funds, 0), COALESCE(h.crystal, 0),\n       COALESCE(g.created_at, 0), COALESCE(g.mark, 0), COALESCE(g.tags, 0),\n       COALESCE(g.join_type, CASE WHEN g.open=1 THEN 0 ELSE 1 END),\n       COALESCE(g.max_members, 300), COALESCE(g.cargo_slots, 56),\n       COALESCE(m.title, ''), COALESCE(b.stat_until, 0),\n       COALESCE(g.flag_id, 0), COALESCE(g.aura_id, 0),\n       COALESCE(he.today_exp, 0), COALESCE(he.today_exp_day, ''),\n       COALESCE(he.mileage, 0), COALESCE(b.exp_until, 0)\nFROM cn110_guild_member_r28 m\nJOIN cn110_guild_r28 g USING(guild_id)\nJOIN character lc ON lc.character_id = g.leader\nLEFT JOIN cn110_guild_hall_r30 h ON h.guild_id = g.guild_id\nLEFT JOIN cn110_guild_hall_ext_r30 he ON he.guild_id = g.guild_id\nLEFT JOIN cn110_guild_buff_r30 b ON b.guild_id = g.guild_id\nWHERE m.character_id = $c";
					val3.Parameters.AddWithValue("$c", (object)character);
					SqliteDataReader val4 = val3.ExecuteReader();
					try
					{
						if (!((DbDataReader)(object)val4).Read())
						{
							return null;
						}
						@int = ((DbDataReader)(object)val4).GetInt64(0);
						name = ((DbDataReader)(object)val4).GetString(1);
						motto = ((DbDataReader)(object)val4).GetString(2);
						about = ((DbDataReader)(object)val4).GetString(3);
						open = ((DbDataReader)(object)val4).GetInt32(4) != 0;
						int2 = ((DbDataReader)(object)val4).GetInt64(5);
						leaderName = ((DbDataReader)(object)val4).GetString(6);
						int3 = ((DbDataReader)(object)val4).GetInt32(7);
						int4 = ((DbDataReader)(object)val4).GetInt32(8);
						int5 = ((DbDataReader)(object)val4).GetInt32(9);
						int6 = ((DbDataReader)(object)val4).GetInt32(10);
						num2 = ((DbDataReader)(object)val4).GetInt64(11);
						mark = (uint)((DbDataReader)(object)val4).GetInt64(12);
						tags = (uint)((DbDataReader)(object)val4).GetInt64(13);
						checked
						{
							joinType = (byte)Math.Clamp(((DbDataReader)(object)val4).GetInt32(14), 0, 2);
							maxMembers = (ushort)Math.Clamp(((DbDataReader)(object)val4).GetInt32(15), 50, 1000);
							cargoSlots = (ushort)Math.Clamp(((DbDataReader)(object)val4).GetInt32(16), 8, 128);
							myMemberTitle = ((DbDataReader)(object)val4).GetString(17);
							int7 = ((DbDataReader)(object)val4).GetInt64(18);
						}
						flagId = (uint)Math.Max(0L, ((DbDataReader)(object)val4).GetInt64(19));
						auraId = (uint)Math.Max(0L, ((DbDataReader)(object)val4).GetInt64(20));
						num3 = (uint)Math.Max(0L, ((DbDataReader)(object)val4).GetInt64(21));
						a = ((DbDataReader)(object)val4).GetString(22);
						mileage = (uint)Math.Max(0L, ((DbDataReader)(object)val4).GetInt64(23));
						expBuffUntil = Math.Max(0L, ((DbDataReader)(object)val4).GetInt64(24));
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
				uint todayExp = (string.Equals(a, text, StringComparison.Ordinal) ? num3 : 0u);
				string text2 = CurrentWeekString();
				if (num2 <= 0)
				{
					num2 = num;
					SqliteCommand val5 = val.CreateCommand();
					try
					{
						((DbCommand)(object)val5).CommandText = "UPDATE cn110_guild_r28 SET created_at=$now WHERE guild_id=$g AND created_at<=0";
						val5.Parameters.AddWithValue("$now", (object)num);
						val5.Parameters.AddWithValue("$g", (object)@int);
						((DbCommand)(object)val5).ExecuteNonQuery();
					}
					finally
					{
						((IDisposable)val5)?.Dispose();
					}
				}
				SettleFinishedUpgrades(val, null, @int, num);
				List<NativeGuildNpcState> list = ReadHallNpcs(val, null, @int);
				int hallRank = Math.Clamp(list.FirstOrDefault((NativeGuildNpcState n) => n.NpcId == 400001060)?.Level ?? 1, 1, 5);
				List<NativeGuildRankInfo> ranks = ReadRanks(val, @int);
				List<NativeGuildBenefitState> guildBenefits = ReadActiveBenefits(val, @int, 0L, num);
				List<NativeGuildBenefitState> personalBenefits = ReadActiveBenefits(val, @int, character, num);
				// 守护石是公会常驻福利，按已生效等级投影一次，不写入计时福利表。
				int stoneBenefitId = 1003 + (hallRank - 1) * 5;
				guildBenefits.RemoveAll(b => b.BenefitId is 1003 or 1008 or 1013 or 1018 or 1023);
				guildBenefits.Add(new NativeGuildBenefitState(stoneBenefitId, 1, 0L));
				guildBenefits.Sort((a, b) => a.BenefitId.CompareTo(b.BenefitId));
				NativeGuildNpcState coachNpc = list.FirstOrDefault((NativeGuildNpcState n) => n.NpcId == 400001064) ?? new NativeGuildNpcState(400001064, 1, 0L, 0L);
				byte[] trainerBuffStates = BuildTrainerBuffStates(val, @int, character, coachNpc, num);
				uint num4 = CountCharacterInventoryItem(val, null, character, 490011648u);
				Dictionary<long, uint> dictionary = ReadSavedFamesForGuild(val, @int);
				List<NativeGuildMemberInfo> list2 = new List<NativeGuildMemberInfo>();
				SqliteCommand val6 = val.CreateCommand();
				checked
				{
					try
					{
						((DbCommand)(object)val6).CommandText = "SELECT c.character_id, c.name, c.name_bytes, c.level, c.job, c.growth, c.awakening,\n       CASE WHEN g.leader=m.character_id THEN 1 WHEN m.deputy=1 THEN 2 ELSE COALESCE(m.rank, 5) END,\n       m.representative, m.sign_day, COALESCE(e.name, X''),\n       COALESCE(m.memo, ''), COALESCE(m.title, ''),\n       CASE WHEN COALESCE(m.contrib_week, '')='' OR m.contrib_week=$week THEN COALESCE(m.weekly_contrib, 0) ELSE 0 END,\n       COALESCE(m.total_contrib, 0),\n       COALESCE(m.last_login, 0), COALESCE(e.earned_experience, 0)\nFROM cn110_guild_member_r28 m\nJOIN cn110_guild_r28 g USING(guild_id)\nJOIN character c ON c.character_id = m.character_id\nLEFT JOIN account_explorer e ON e.account_id = c.account_id\nWHERE m.guild_id = $g\nORDER BY CASE WHEN g.leader=m.character_id THEN 0 WHEN m.deputy=1 THEN 1 ELSE 2 END,\n         CASE WHEN COALESCE(m.contrib_week, '')='' OR m.contrib_week=$week THEN COALESCE(m.weekly_contrib, 0) ELSE 0 END DESC,\n         c.character_id";
						val6.Parameters.AddWithValue("$g", (object)@int);
						val6.Parameters.AddWithValue("$week", (object)text2);
						SqliteDataReader val7 = val6.ExecuteReader();
						try
						{
							while (((DbDataReader)(object)val7).Read())
							{
								long int8 = ((DbDataReader)(object)val7).GetInt64(0);
								uint guildCoins = ((int8 == character) ? num4 : 0u);
								long num5 = Math.Max(0L, ((DbDataReader)(object)val7).GetInt64(16));
								uint explorerLevel = (uint)(1 + Math.Clamp(unchecked(num5 / 1000000), 0L, 50L));
								dictionary.TryGetValue(int8, out var value);
								list2.Add(new NativeGuildMemberInfo(int8, ((DbDataReader)(object)val7).GetString(1), (byte[])((DbDataReader)(object)val7)[2], (byte)((DbDataReader)(object)val7).GetInt32(3), (byte)((DbDataReader)(object)val7).GetInt32(4), (byte)((DbDataReader)(object)val7).GetInt32(5), (byte)((DbDataReader)(object)val7).GetInt32(6), ((DbDataReader)(object)val7).GetInt32(7), ((DbDataReader)(object)val7).GetInt32(8) != 0, ((DbDataReader)(object)val7).GetString(9), (byte[])((DbDataReader)(object)val7)[10], ((DbDataReader)(object)val7).GetString(11), ((DbDataReader)(object)val7).GetString(12), (uint)Math.Max(0L, ((DbDataReader)(object)val7).GetInt64(13)), (uint)Math.Max(0L, ((DbDataReader)(object)val7).GetInt64(14)), ((DbDataReader)(object)val7).GetInt64(15), guildCoins, explorerLevel, value));
							}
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
					return new NativeGuildSnapshot(@int, name, motto, about, open, int2, leaderName, int3, hallRank, int4, int5, int6, text, list2, num2, mark, tags, joinType, maxMembers, cargoSlots, myMemberTitle, num4, int7, ranks, list, guildBenefits, personalBenefits, trainerBuffStates, flagId, auraId, todayExp, mileage, expBuffUntil);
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

	private static void SettleFinishedUpgrades(SqliteConnection db, SqliteTransaction? tx, long guildId, long nowUnix)
	{
		SqliteCommand val = db.CreateCommand();
		try
		{
			val.Transaction = tx;
			((DbCommand)(object)val).CommandText = "UPDATE cn110_guild_npc_r30\nSET level = CASE WHEN npc='stone' THEN MIN(level+1, 5) ELSE MIN(level+1, 4) END,\n    finish = 0\nWHERE guild_id=$g AND finish>0 AND finish<=$now";
			val.Parameters.AddWithValue("$g", (object)guildId);
			val.Parameters.AddWithValue("$now", (object)nowUnix);
			((DbCommand)(object)val).ExecuteNonQuery();
			SqliteCommand val2 = db.CreateCommand();
			try
			{
				val2.Transaction = tx;
				((DbCommand)(object)val2).CommandText = "UPDATE cn110_guild_npc_ext_r30\nSET level = CASE WHEN npc_id<=400001063 THEN MIN(level+1, 5) ELSE MIN(level+1, 4) END,\n    finish = 0\nWHERE guild_id=$g AND finish>0 AND finish<=$now";
				val2.Parameters.AddWithValue("$g", (object)guildId);
				val2.Parameters.AddWithValue("$now", (object)nowUnix);
				((DbCommand)(object)val2).ExecuteNonQuery();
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

	private static List<NativeGuildNpcState> ReadHallNpcs(SqliteConnection db, SqliteTransaction? tx, long guildId)
	{
		Dictionary<string, (int, long, long)> dictionary = new Dictionary<string, (int, long, long)>(StringComparer.OrdinalIgnoreCase);
		SqliteCommand val = db.CreateCommand();
		try
		{
			val.Transaction = tx;
			((DbCommand)(object)val).CommandText = "SELECT npc, level, finish, contract FROM cn110_guild_npc_r30 WHERE guild_id=$g";
			val.Parameters.AddWithValue("$g", (object)guildId);
			SqliteDataReader val2 = val.ExecuteReader();
			try
			{
				while (((DbDataReader)(object)val2).Read())
				{
					dictionary[((DbDataReader)(object)val2).GetString(0)] = (((DbDataReader)(object)val2).GetInt32(1), ((DbDataReader)(object)val2).GetInt64(2), ((DbDataReader)(object)val2).GetInt64(3));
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
		Dictionary<int, (int, long, long)> dictionary2 = new Dictionary<int, (int, long, long)>();
		SqliteCommand val3 = db.CreateCommand();
		try
		{
			val3.Transaction = tx;
			((DbCommand)(object)val3).CommandText = "SELECT npc_id, level, finish, contract FROM cn110_guild_npc_ext_r30 WHERE guild_id=$g";
			val3.Parameters.AddWithValue("$g", (object)guildId);
			SqliteDataReader val4 = val3.ExecuteReader();
			try
			{
				while (((DbDataReader)(object)val4).Read())
				{
					dictionary2[((DbDataReader)(object)val4).GetInt32(0)] = (((DbDataReader)(object)val4).GetInt32(1), ((DbDataReader)(object)val4).GetInt64(2), ((DbDataReader)(object)val4).GetInt64(3));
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
		List<NativeGuildNpcState> list = new List<NativeGuildNpcState>(8);
		for (int i = 400001060; i <= 400001067; i++)
		{
			string text = LegacyNpcKey(i);
			(int, long, long) value2;
			if (text != null && dictionary.TryGetValue(text, out var value))
			{
				int max = ((i <= 400001063) ? 5 : 4);
				list.Add(new NativeGuildNpcState(i, Math.Clamp(value.Item1, 1, max), Math.Max(0L, value.Item2), Math.Max(0L, value.Item3)));
			}
			else if (dictionary2.TryGetValue(i, out value2))
			{
				int max2 = ((i <= 400001063) ? 5 : 4);
				list.Add(new NativeGuildNpcState(i, Math.Clamp(value2.Item1, 1, max2), Math.Max(0L, value2.Item2), Math.Max(0L, value2.Item3)));
			}
			else
			{
				list.Add(new NativeGuildNpcState(i, 1, 0L, 0L));
			}
		}
		return list;
	}

	private static List<NativeGuildRankInfo> ReadRanks(SqliteConnection db, long guildId)
	{
		Dictionary<int, (uint, string)> dictionary = new Dictionary<int, (uint, string)>();
		SqliteCommand val = db.CreateCommand();
		try
		{
			((DbCommand)(object)val).CommandText = "SELECT rank, mask, name FROM cn110_guild_rank_r300 WHERE guild_id=$g ORDER BY rank";
			val.Parameters.AddWithValue("$g", (object)guildId);
			SqliteDataReader val2 = val.ExecuteReader();
			try
			{
				while (((DbDataReader)(object)val2).Read())
				{
					int @int = ((DbDataReader)(object)val2).GetInt32(0);
					if ((@int >= 1 && @int <= 5) || 1 == 0)
					{
						uint item;
						if (@int == 1)
						{
							item = uint.MaxValue;
						}
						else
						{
							item = (uint)(((DbDataReader)(object)val2).IsDBNull(1) ? DefaultNativeRankMasks[@int - 1] : ((DbDataReader)(object)val2).GetInt64(1));
						}
						string item2 = ((((DbDataReader)(object)val2).IsDBNull(2) || string.IsNullOrWhiteSpace(((DbDataReader)(object)val2).GetString(2))) ? DefaultNativeRankNames[@int - 1] : ((DbDataReader)(object)val2).GetString(2));
						dictionary[@int] = (item, item2);
					}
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
		List<NativeGuildRankInfo> list = new List<NativeGuildRankInfo>(5);
		for (int i = 1; i <= 5; i++)
		{
			if (dictionary.TryGetValue(i, out var value))
			{
				list.Add(new NativeGuildRankInfo(i, value.Item1, value.Item2));
			}
			else
			{
				list.Add(new NativeGuildRankInfo(i, DefaultNativeRankMasks[i - 1], DefaultNativeRankNames[i - 1]));
			}
		}
		return list;
	}

	private static List<NativeGuildBenefitState> ReadActiveBenefits(SqliteConnection db, long guildId, long characterId, long nowUnix)
	{
		List<NativeGuildBenefitState> list = new List<NativeGuildBenefitState>();
		SqliteCommand val = db.CreateCommand();
		try
		{
			((DbCommand)(object)val).CommandText = "SELECT benefit_id, count_val, expire_at FROM cn110_guild_benefit_r30 WHERE guild_id=$g AND character_id=$c AND (expire_at=0 OR expire_at>$now) ORDER BY benefit_id";
			val.Parameters.AddWithValue("$g", (object)guildId);
			val.Parameters.AddWithValue("$c", (object)characterId);
			val.Parameters.AddWithValue("$now", (object)nowUnix);
			SqliteDataReader val2 = val.ExecuteReader();
			try
			{
				while (((DbDataReader)(object)val2).Read())
				{
					list.Add(new NativeGuildBenefitState(((DbDataReader)(object)val2).GetInt32(0), checked((ushort)Math.Clamp(((DbDataReader)(object)val2).GetInt32(1), 0, 65535)), Math.Max(0L, ((DbDataReader)(object)val2).GetInt64(2))));
				}
				return list;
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

	private static byte[] BuildTrainerBuffStates(SqliteConnection db, long guildId, long characterId, NativeGuildNpcState coachNpc, long nowUnix)
	{
		byte[] array = new byte[16];
		bool flag = coachNpc.ContractEndTime > nowUnix;
		int num = Math.Clamp(coachNpc.Level, 1, 4);
		Dictionary<int, byte> dictionary = new Dictionary<int, byte>();
		SqliteCommand val = db.CreateCommand();
		try
		{
			((DbCommand)(object)val).CommandText = "SELECT slot_index, state FROM cn110_guild_trainer_buff_r30 WHERE guild_id=$g AND character_id=$c";
			val.Parameters.AddWithValue("$g", (object)guildId);
			val.Parameters.AddWithValue("$c", (object)characterId);
			SqliteDataReader val2 = val.ExecuteReader();
			try
			{
				while (((DbDataReader)(object)val2).Read())
				{
					int @int = ((DbDataReader)(object)val2).GetInt32(0);
					if (@int >= 0 && @int < 16)
					{
						dictionary[@int] = (byte)Math.Clamp(((DbDataReader)(object)val2).GetInt32(1), 0, 3);
					}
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
		for (int i = 0; i < 16; i++)
		{
			int num2 = i % 4 + 1;
			byte value;
			if (!flag || num2 > num)
			{
				array[i] = 0;
			}
			else if (dictionary.TryGetValue(i, out value) && value >= 2)
			{
				array[i] = value;
			}
			else
			{
				array[i] = 1;
			}
		}
		return array;
	}

	private static uint CountCharacterInventoryItem(SqliteConnection db, SqliteTransaction? tx, long characterId, uint itemId)
	{
		try
		{
			SqliteCommand val = db.CreateCommand();
			try
			{
				val.Transaction = tx;
				((DbCommand)(object)val).CommandText = "SELECT state FROM character_item WHERE character_id=$c AND item_id=$i AND space=0 AND slot>=2";
				val.Parameters.AddWithValue("$c", (object)characterId);
				val.Parameters.AddWithValue("$i", (object)(long)itemId);
				long num = 0L;
				SqliteDataReader val2 = val.ExecuteReader();
				try
				{
					while (((DbDataReader)(object)val2).Read())
					{
						byte[] array = (byte[])((DbDataReader)(object)val2)[0];
						if (array.Length >= 10)
						{
							num += BinaryPrimitives.ReadUInt32LittleEndian(array.AsSpan(6, 4));
						}
					}
					return (uint)Math.Min(num, 4294967295L);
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
		catch (SqliteException)
		{
			return 0u;
		}
	}

	private static bool TryConsumeCharacterInventoryItem(SqliteConnection db, SqliteTransaction tx, long characterId, uint itemId, uint needed)
	{
		if (needed == 0)
		{
			return true;
		}
		List<(long, byte[], uint)> list = new List<(long, byte[], uint)>();
		long num = 0L;
		SqliteCommand val = db.CreateCommand();
		try
		{
			val.Transaction = tx;
			((DbCommand)(object)val).CommandText = "SELECT instance_id, state FROM character_item WHERE character_id=$c AND item_id=$i AND space=0 AND slot>=2 ORDER BY slot";
			val.Parameters.AddWithValue("$c", (object)characterId);
			val.Parameters.AddWithValue("$i", (object)(long)itemId);
			SqliteDataReader val2 = val.ExecuteReader();
			try
			{
				while (((DbDataReader)(object)val2).Read())
				{
					byte[] array = (byte[])((DbDataReader)(object)val2)[1];
					if (array.Length >= 10)
					{
						uint num2 = BinaryPrimitives.ReadUInt32LittleEndian(array.AsSpan(6, 4));
						if (num2 != 0)
						{
							list.Add((((DbDataReader)(object)val2).GetInt64(0), array, num2));
							num += num2;
						}
					}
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
		if (num < needed)
		{
			return false;
		}
		uint num3 = needed;
		foreach (var (num4, array2, num5) in list)
		{
			if (num3 == 0)
			{
				break;
			}
			if (num5 <= num3)
			{
				SqliteCommand val3 = db.CreateCommand();
				try
				{
					val3.Transaction = tx;
					((DbCommand)(object)val3).CommandText = "DELETE FROM character_item WHERE instance_id=$id AND character_id=$c";
					val3.Parameters.AddWithValue("$id", (object)num4);
					val3.Parameters.AddWithValue("$c", (object)characterId);
					((DbCommand)(object)val3).ExecuteNonQuery();
					num3 -= num5;
				}
				finally
				{
					((IDisposable)val3)?.Dispose();
				}
				continue;
			}
			byte[] array3 = (byte[])array2.Clone();
			BinaryPrimitives.WriteUInt32LittleEndian(array3.AsSpan(6, 4), num5 - num3);
			SqliteCommand val4 = db.CreateCommand();
			try
			{
				val4.Transaction = tx;
				((DbCommand)(object)val4).CommandText = "UPDATE character_item SET state=$s WHERE instance_id=$id AND character_id=$c";
				val4.Parameters.AddWithValue("$s", (object)array3);
				val4.Parameters.AddWithValue("$id", (object)num4);
				val4.Parameters.AddWithValue("$c", (object)characterId);
				((DbCommand)(object)val4).ExecuteNonQuery();
				num3 = 0u;
			}
			finally
			{
				((IDisposable)val4)?.Dispose();
			}
		}
		return num3 == 0;
	}

	private static bool HasGuildOfficerPermission(SqliteConnection db, SqliteTransaction? tx, long guildId, long characterId, bool leaderOnly = false)
	{
		SqliteCommand val = db.CreateCommand();
		try
		{
			val.Transaction = tx;
			((DbCommand)(object)val).CommandText = "SELECT g.leader, m.deputy, COALESCE(m.rank, 5)\nFROM cn110_guild_r28 g\nJOIN cn110_guild_member_r28 m ON m.guild_id=g.guild_id AND m.character_id=$c\nWHERE g.guild_id=$g";
			val.Parameters.AddWithValue("$g", (object)guildId);
			val.Parameters.AddWithValue("$c", (object)characterId);
			SqliteDataReader val2 = val.ExecuteReader();
			try
			{
				if (!((DbDataReader)(object)val2).Read())
				{
					return false;
				}
				bool flag = ((DbDataReader)(object)val2).GetInt64(0) == characterId;
				if (leaderOnly)
				{
					return flag;
				}
				return flag || ((DbDataReader)(object)val2).GetInt32(1) == 1 || ((DbDataReader)(object)val2).GetInt32(2) <= 2;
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

	public NativeGuildOpResult UpdateGuildNotice(long actorCharacterId, string notice)
	{
		string text = (notice ?? string.Empty).Trim();
		if (text.Length > 240)
		{
			text = text.Substring(0, 240);
		}
		SqliteConnection val = factory.Open();
		try
		{
			EnsureTables(val);
			SqliteTransaction val2 = val.BeginTransaction(false);
			try
			{
				long? guildIdInTx = GetGuildIdInTx(val, val2, actorCharacterId);
				if (!guildIdInTx.HasValue)
				{
					return new NativeGuildOpResult(Success: false, 34, 0L, 0L);
				}
				if (!HasGuildOfficerPermission(val, val2, guildIdInTx.Value, actorCharacterId))
				{
					return new NativeGuildOpResult(Success: false, 36, 0L, 0L);
				}
				SqliteCommand val3 = val.CreateCommand();
				try
				{
					val3.Transaction = val2;
					((DbCommand)(object)val3).CommandText = "UPDATE cn110_guild_r28 SET motto=$m WHERE guild_id=$g";
					val3.Parameters.AddWithValue("$m", (object)text);
					val3.Parameters.AddWithValue("$g", (object)guildIdInTx.Value);
					((DbCommand)(object)val3).ExecuteNonQuery();
				}
				finally
				{
					((IDisposable)val3)?.Dispose();
				}
				((DbTransaction)(object)val2).Commit();
				return new NativeGuildOpResult(Success: true, 0, guildIdInTx.Value, 0L);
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

	public NativeGuildOpResult UpdateGuildSettings(long actorCharacterId, uint changeMask, string promoteMsg, bool autoJoin, uint tagsMask, byte joinType)
	{
		string text = (promoteMsg ?? string.Empty).Trim();
		if (text.Length > 240)
		{
			text = text.Substring(0, 240);
		}
		byte b = (byte)Math.Clamp((int)joinType, 0, 2);
		SqliteConnection val = factory.Open();
		try
		{
			EnsureTables(val);
			SqliteTransaction val2 = val.BeginTransaction(false);
			try
			{
				long? guildIdInTx = GetGuildIdInTx(val, val2, actorCharacterId);
				if (!guildIdInTx.HasValue)
				{
					return new NativeGuildOpResult(Success: false, 34, 0L, 0L);
				}
				if (!HasGuildOfficerPermission(val, val2, guildIdInTx.Value, actorCharacterId))
				{
					return new NativeGuildOpResult(Success: false, 36, 0L, 0L);
				}
				SqliteCommand val3 = val.CreateCommand();
				try
				{
					val3.Transaction = val2;
					((DbCommand)(object)val3).CommandText = "UPDATE cn110_guild_r28\nSET about = CASE WHEN ($mask & 32) <> 0 THEN $about ELSE about END,\n    open = CASE WHEN ($mask & 32) <> 0 THEN $open WHEN ($mask & 2) <> 0 THEN CASE WHEN $jt=0 THEN 1 ELSE 0 END ELSE open END,\n    tags = CASE WHEN ($mask & 131072) <> 0 THEN $tags ELSE tags END,\n    join_type = CASE WHEN ($mask & 2) <> 0 THEN $jt ELSE join_type END\nWHERE guild_id=$g";
					val3.Parameters.AddWithValue("$mask", (object)(long)changeMask);
					val3.Parameters.AddWithValue("$about", (object)text);
					val3.Parameters.AddWithValue("$open", (object)((autoJoin || b == 0) ? 1 : 0));
					val3.Parameters.AddWithValue("$tags", (object)(long)tagsMask);
					val3.Parameters.AddWithValue("$jt", (object)(int)b);
					val3.Parameters.AddWithValue("$g", (object)guildIdInTx.Value);
					((DbCommand)(object)val3).ExecuteNonQuery();
				}
				finally
				{
					((IDisposable)val3)?.Dispose();
				}
				((DbTransaction)(object)val2).Commit();
				return new NativeGuildOpResult(Success: true, 0, guildIdInTx.Value, 0L);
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

	public NativeGuildOpResult UpdateGuildRankMask(long actorCharacterId, int clientGradeIndex, uint permMask)
	{
		int num = Math.Clamp(clientGradeIndex, 2, 5);
		SqliteConnection val = factory.Open();
		try
		{
			EnsureTables(val);
			SqliteTransaction val2 = val.BeginTransaction(false);
			try
			{
				long? guildIdInTx = GetGuildIdInTx(val, val2, actorCharacterId);
				if (!guildIdInTx.HasValue)
				{
					return new NativeGuildOpResult(Success: false, 34, 0L, 0L);
				}
				if (!HasGuildOfficerPermission(val, val2, guildIdInTx.Value, actorCharacterId, leaderOnly: true))
				{
					return new NativeGuildOpResult(Success: false, 36, 0L, 0L);
				}
				SqliteCommand val3 = val.CreateCommand();
				try
				{
					val3.Transaction = val2;
					((DbCommand)(object)val3).CommandText = "INSERT INTO cn110_guild_rank_r300(guild_id,rank,mask,name)\nVALUES($g,$r,$m,$def)\nON CONFLICT(guild_id,rank) DO UPDATE SET mask=$m";
					val3.Parameters.AddWithValue("$g", (object)guildIdInTx.Value);
					val3.Parameters.AddWithValue("$r", (object)num);
					val3.Parameters.AddWithValue("$m", (object)(long)permMask);
					val3.Parameters.AddWithValue("$def", (object)DefaultNativeRankNames[Math.Clamp(num - 1, 0, 4)]);
					((DbCommand)(object)val3).ExecuteNonQuery();
				}
				finally
				{
					((IDisposable)val3)?.Dispose();
				}
				((DbTransaction)(object)val2).Commit();
				return new NativeGuildOpResult(Success: true, 0, guildIdInTx.Value, 0L);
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

	public NativeGuildOpResult UpdateGuildRankName(long actorCharacterId, int clientGradeIndex, string newName)
	{
		string text = (newName ?? string.Empty).Trim();
		if (text.Length == 0 || text.Length > 20)
		{
			return new NativeGuildOpResult(Success: false, 159, 0L, 0L);
		}
		int num = ((clientGradeIndex <= 0) ? 1 : Math.Clamp((clientGradeIndex <= 5) ? clientGradeIndex : 5, 1, 5));
		SqliteConnection val = factory.Open();
		try
		{
			EnsureTables(val);
			SqliteTransaction val2 = val.BeginTransaction(false);
			try
			{
				long? guildIdInTx = GetGuildIdInTx(val, val2, actorCharacterId);
				if (!guildIdInTx.HasValue)
				{
					return new NativeGuildOpResult(Success: false, 34, 0L, 0L);
				}
				if (!HasGuildOfficerPermission(val, val2, guildIdInTx.Value, actorCharacterId, leaderOnly: true))
				{
					return new NativeGuildOpResult(Success: false, 36, 0L, 0L);
				}
				SqliteCommand val3 = val.CreateCommand();
				try
				{
					val3.Transaction = val2;
					((DbCommand)(object)val3).CommandText = "INSERT INTO cn110_guild_rank_r300(guild_id,rank,mask,name)\nVALUES($g,$r,$m,$nm)\nON CONFLICT(guild_id,rank) DO UPDATE SET name=$nm";
					val3.Parameters.AddWithValue("$g", (object)guildIdInTx.Value);
					val3.Parameters.AddWithValue("$r", (object)num);
					val3.Parameters.AddWithValue("$m", (object)(long)DefaultNativeRankMasks[Math.Clamp(num - 1, 0, 4)]);
					val3.Parameters.AddWithValue("$nm", (object)text);
					((DbCommand)(object)val3).ExecuteNonQuery();
				}
				finally
				{
					((IDisposable)val3)?.Dispose();
				}
				((DbTransaction)(object)val2).Commit();
				return new NativeGuildOpResult(Success: true, 0, guildIdInTx.Value, 0L);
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

	public NativeGuildOpResult ChangeMemberRank(long actorCharacterId, string targetName, int newClientRank)
	{
		int num = Math.Clamp(newClientRank, 2, 5);
		SqliteConnection val = factory.Open();
		try
		{
			EnsureTables(val);
			SqliteTransaction val2 = val.BeginTransaction(false);
			try
			{
				long? guildIdInTx = GetGuildIdInTx(val, val2, actorCharacterId);
				if (!guildIdInTx.HasValue)
				{
					return new NativeGuildOpResult(Success: false, 34, 0L, 0L);
				}
				if (!HasGuildOfficerPermission(val, val2, guildIdInTx.Value, actorCharacterId, leaderOnly: true))
				{
					return new NativeGuildOpResult(Success: false, 36, 0L, 0L);
				}
				long num2 = FindMemberIdByNameInTx(val, val2, guildIdInTx.Value, targetName);
				if (num2 <= 0 || num2 == actorCharacterId)
				{
					return new NativeGuildOpResult(Success: false, 36, 0L, 0L);
				}
				SqliteCommand val3 = val.CreateCommand();
				try
				{
					val3.Transaction = val2;
					((DbCommand)(object)val3).CommandText = "UPDATE cn110_guild_member_r28 SET rank=$r, deputy=$d WHERE guild_id=$g AND character_id=$t";
					val3.Parameters.AddWithValue("$r", (object)num);
					val3.Parameters.AddWithValue("$d", (object)((num == 2) ? 1 : 0));
					val3.Parameters.AddWithValue("$g", (object)guildIdInTx.Value);
					val3.Parameters.AddWithValue("$t", (object)num2);
					((DbCommand)(object)val3).ExecuteNonQuery();
				}
				finally
				{
					((IDisposable)val3)?.Dispose();
				}
				((DbTransaction)(object)val2).Commit();
				return new NativeGuildOpResult(Success: true, 0, guildIdInTx.Value, num2, targetName);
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

	public NativeGuildOpResult SetMemberTitle(long actorCharacterId, string targetName, string title)
	{
		string text = (title ?? string.Empty).Trim();
		if (text.Length > 16)
		{
			text = text.Substring(0, 16);
		}
		SqliteConnection val = factory.Open();
		try
		{
			EnsureTables(val);
			SqliteTransaction val2 = val.BeginTransaction(false);
			try
			{
				long? guildIdInTx = GetGuildIdInTx(val, val2, actorCharacterId);
				if (!guildIdInTx.HasValue)
				{
					return new NativeGuildOpResult(Success: false, 34, 0L, 0L);
				}
				if (!HasGuildOfficerPermission(val, val2, guildIdInTx.Value, actorCharacterId))
				{
					return new NativeGuildOpResult(Success: false, 36, 0L, 0L);
				}
				long num = (string.IsNullOrWhiteSpace(targetName) ? actorCharacterId : FindMemberIdByNameInTx(val, val2, guildIdInTx.Value, targetName));
				if (num <= 0)
				{
					return new NativeGuildOpResult(Success: false, 3, 0L, 0L);
				}
				SqliteCommand val3 = val.CreateCommand();
				try
				{
					val3.Transaction = val2;
					((DbCommand)(object)val3).CommandText = "UPDATE cn110_guild_member_r28 SET title=$t WHERE guild_id=$g AND character_id=$c";
					val3.Parameters.AddWithValue("$t", (object)text);
					val3.Parameters.AddWithValue("$g", (object)guildIdInTx.Value);
					val3.Parameters.AddWithValue("$c", (object)num);
					((DbCommand)(object)val3).ExecuteNonQuery();
				}
				finally
				{
					((IDisposable)val3)?.Dispose();
				}
				((DbTransaction)(object)val2).Commit();
				return new NativeGuildOpResult(Success: true, 0, guildIdInTx.Value, num, targetName);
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

	public NativeGuildOpResult WriteMemberMemo(long actorCharacterId, string memo)
	{
		string text = (memo ?? string.Empty).Trim();
		if (text.Length > 20)
		{
			text = text.Substring(0, 20);
		}
		SqliteConnection val = factory.Open();
		try
		{
			EnsureTables(val);
			SqliteTransaction val2 = val.BeginTransaction(false);
			try
			{
				long? guildIdInTx = GetGuildIdInTx(val, val2, actorCharacterId);
				if (!guildIdInTx.HasValue)
				{
					return new NativeGuildOpResult(Success: false, 34, 0L, 0L);
				}
				SqliteCommand val3 = val.CreateCommand();
				try
				{
					val3.Transaction = val2;
					((DbCommand)(object)val3).CommandText = "UPDATE cn110_guild_member_r28 SET memo=$m WHERE guild_id=$g AND character_id=$c";
					val3.Parameters.AddWithValue("$m", (object)text);
					val3.Parameters.AddWithValue("$g", (object)guildIdInTx.Value);
					val3.Parameters.AddWithValue("$c", (object)actorCharacterId);
					((DbCommand)(object)val3).ExecuteNonQuery();
				}
				finally
				{
					((IDisposable)val3)?.Dispose();
				}
				((DbTransaction)(object)val2).Commit();
				return new NativeGuildOpResult(Success: true, 0, guildIdInTx.Value, actorCharacterId);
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

	public NativeGuildOpResult SetRepresentative(long actorAccountId, long actorCharacterId, string targetName)
	{
		SqliteConnection val = factory.Open();
		try
		{
			EnsureTables(val);
			SqliteTransaction val2 = val.BeginTransaction(false);
			try
			{
				long? guildIdInTx = GetGuildIdInTx(val, val2, actorCharacterId);
				if (!guildIdInTx.HasValue)
				{
					return new NativeGuildOpResult(Success: false, 34, 0L, 0L);
				}
				long num = (string.IsNullOrWhiteSpace(targetName) ? actorCharacterId : FindMemberIdByNameInTx(val, val2, guildIdInTx.Value, targetName));
				if (num <= 0)
				{
					return new NativeGuildOpResult(Success: false, 34, 0L, 0L);
				}
				SqliteCommand val3 = val.CreateCommand();
				try
				{
					val3.Transaction = val2;
					((DbCommand)(object)val3).CommandText = "UPDATE cn110_guild_member_r28 SET representative=0 WHERE character_id IN (SELECT character_id FROM character WHERE account_id=$a)";
					val3.Parameters.AddWithValue("$a", (object)actorAccountId);
					((DbCommand)(object)val3).ExecuteNonQuery();
				}
				finally
				{
					((IDisposable)val3)?.Dispose();
				}
				SqliteCommand val4 = val.CreateCommand();
				try
				{
					val4.Transaction = val2;
					((DbCommand)(object)val4).CommandText = "UPDATE cn110_guild_member_r28 SET representative=1 WHERE guild_id=$g AND character_id=$t";
					val4.Parameters.AddWithValue("$g", (object)guildIdInTx.Value);
					val4.Parameters.AddWithValue("$t", (object)num);
					((DbCommand)(object)val4).ExecuteNonQuery();
				}
				finally
				{
					((IDisposable)val4)?.Dispose();
				}
				((DbTransaction)(object)val2).Commit();
				return new NativeGuildOpResult(Success: true, 0, guildIdInTx.Value, num, targetName);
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

	public NativeGuildLeaveResult LeaveOrKickMember(long actorCharacterId, string? targetName)
	{
		SqliteConnection val = factory.Open();
		try
		{
			EnsureTables(val);
			SqliteTransaction val2 = val.BeginTransaction(false);
			try
			{
				long? guildIdInTx = GetGuildIdInTx(val, val2, actorCharacterId);
				if (!guildIdInTx.HasValue)
				{
					return new NativeGuildLeaveResult(Success: false, 34, IsSelfLeave: true, 0L, "", 0L, "");
				}
				string guildName = "";
				long num = 0L;
				SqliteCommand val3 = val.CreateCommand();
				try
				{
					val3.Transaction = val2;
					((DbCommand)(object)val3).CommandText = "SELECT name, leader FROM cn110_guild_r28 WHERE guild_id=$g";
					val3.Parameters.AddWithValue("$g", (object)guildIdInTx.Value);
					SqliteDataReader val4 = val3.ExecuteReader();
					try
					{
						if (!((DbDataReader)(object)val4).Read())
						{
							return new NativeGuildLeaveResult(Success: false, 34, IsSelfLeave: true, 0L, "", 0L, "");
						}
						guildName = ((DbDataReader)(object)val4).GetString(0);
						num = ((DbDataReader)(object)val4).GetInt64(1);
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
				bool flag = string.IsNullOrWhiteSpace(targetName);
				long num2 = (flag ? actorCharacterId : FindMemberIdByNameInTx(val, val2, guildIdInTx.Value, targetName));
				if (num2 <= 0)
				{
					return new NativeGuildLeaveResult(Success: false, 3, flag, guildIdInTx.Value, guildName, 0L, targetName ?? "");
				}
				if (num2 == actorCharacterId)
				{
					flag = true;
				}
				if (num2 == num)
				{
					return new NativeGuildLeaveResult(Success: false, 24, flag, guildIdInTx.Value, guildName, num2, targetName ?? "");
				}
				if (!flag && !HasGuildOfficerPermission(val, val2, guildIdInTx.Value, actorCharacterId))
				{
					return new NativeGuildLeaveResult(Success: false, 36, IsSelfLeave: false, guildIdInTx.Value, guildName, num2, targetName ?? "");
				}
				string targetName2 = "";
				SqliteCommand val5 = val.CreateCommand();
				try
				{
					val5.Transaction = val2;
					((DbCommand)(object)val5).CommandText = "SELECT name FROM character WHERE character_id=$c";
					val5.Parameters.AddWithValue("$c", (object)num2);
					targetName2 = Convert.ToString(((DbCommand)(object)val5).ExecuteScalar(), CultureInfo.InvariantCulture) ?? targetName ?? "";
				}
				finally
				{
					((IDisposable)val5)?.Dispose();
				}
				SqliteCommand val6 = val.CreateCommand();
				try
				{
					val6.Transaction = val2;
					((DbCommand)(object)val6).CommandText = "DELETE FROM cn110_guild_member_r28 WHERE guild_id=$g AND character_id=$t";
					val6.Parameters.AddWithValue("$g", (object)guildIdInTx.Value);
					val6.Parameters.AddWithValue("$t", (object)num2);
					((DbCommand)(object)val6).ExecuteNonQuery();
				}
				finally
				{
					((IDisposable)val6)?.Dispose();
				}
				SqliteCommand val7 = val.CreateCommand();
				try
				{
					val7.Transaction = val2;
					((DbCommand)(object)val7).CommandText = "DELETE FROM cn110_guild_trainer_buff_r30 WHERE guild_id=$g AND character_id=$t";
					val7.Parameters.AddWithValue("$g", (object)guildIdInTx.Value);
					val7.Parameters.AddWithValue("$t", (object)num2);
					((DbCommand)(object)val7).ExecuteNonQuery();
				}
				finally
				{
					((IDisposable)val7)?.Dispose();
				}
				SqliteCommand val8 = val.CreateCommand();
				try
				{
					val8.Transaction = val2;
					((DbCommand)(object)val8).CommandText = "DELETE FROM cn110_guild_benefit_r30 WHERE guild_id=$g AND character_id=$t";
					val8.Parameters.AddWithValue("$g", (object)guildIdInTx.Value);
					val8.Parameters.AddWithValue("$t", (object)num2);
					((DbCommand)(object)val8).ExecuteNonQuery();
				}
				finally
				{
					((IDisposable)val8)?.Dispose();
				}
				((DbTransaction)(object)val2).Commit();
				return new NativeGuildLeaveResult(Success: true, 0, flag, guildIdInTx.Value, guildName, num2, targetName2);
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

	public NativeGuildOpResult DelegateMaster(long actorCharacterId, string targetName)
	{
		SqliteConnection val = factory.Open();
		try
		{
			EnsureTables(val);
			SqliteTransaction val2 = val.BeginTransaction(false);
			try
			{
				long? guildIdInTx = GetGuildIdInTx(val, val2, actorCharacterId);
				if (!guildIdInTx.HasValue)
				{
					return new NativeGuildOpResult(Success: false, 34, 0L, 0L);
				}
				if (!HasGuildOfficerPermission(val, val2, guildIdInTx.Value, actorCharacterId, leaderOnly: true))
				{
					return new NativeGuildOpResult(Success: false, 36, 0L, 0L);
				}
				long num = FindMemberIdByNameInTx(val, val2, guildIdInTx.Value, targetName);
				if (num <= 0 || num == actorCharacterId)
				{
					return new NativeGuildOpResult(Success: false, 86, 0L, 0L);
				}
				SqliteCommand val3 = val.CreateCommand();
				try
				{
					val3.Transaction = val2;
					((DbCommand)(object)val3).CommandText = "UPDATE cn110_guild_r28 SET leader=$t WHERE guild_id=$g AND leader=$c";
					val3.Parameters.AddWithValue("$t", (object)num);
					val3.Parameters.AddWithValue("$g", (object)guildIdInTx.Value);
					val3.Parameters.AddWithValue("$c", (object)actorCharacterId);
					if (((DbCommand)(object)val3).ExecuteNonQuery() != 1)
					{
						return new NativeGuildOpResult(Success: false, 36, 0L, 0L);
					}
				}
				finally
				{
					((IDisposable)val3)?.Dispose();
				}
				SqliteCommand val4 = val.CreateCommand();
				try
				{
					val4.Transaction = val2;
					((DbCommand)(object)val4).CommandText = "UPDATE cn110_guild_member_r28 SET deputy=1, rank=2 WHERE guild_id=$g AND character_id=$c";
					val4.Parameters.AddWithValue("$g", (object)guildIdInTx.Value);
					val4.Parameters.AddWithValue("$c", (object)actorCharacterId);
					((DbCommand)(object)val4).ExecuteNonQuery();
				}
				finally
				{
					((IDisposable)val4)?.Dispose();
				}
				SqliteCommand val5 = val.CreateCommand();
				try
				{
					val5.Transaction = val2;
					((DbCommand)(object)val5).CommandText = "UPDATE cn110_guild_member_r28 SET deputy=0, rank=1 WHERE guild_id=$g AND character_id=$t";
					val5.Parameters.AddWithValue("$g", (object)guildIdInTx.Value);
					val5.Parameters.AddWithValue("$t", (object)num);
					((DbCommand)(object)val5).ExecuteNonQuery();
				}
				finally
				{
					((IDisposable)val5)?.Dispose();
				}
				((DbTransaction)(object)val2).Commit();
				return new NativeGuildOpResult(Success: true, 0, guildIdInTx.Value, num, targetName);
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

	public NativeGuildOpResult DisbandGuild(long actorCharacterId, out List<long> formerMembers)
	{
		formerMembers = new List<long>();
		SqliteConnection val = factory.Open();
		try
		{
			EnsureTables(val);
			SqliteTransaction val2 = val.BeginTransaction(false);
			try
			{
				long? guildIdInTx = GetGuildIdInTx(val, val2, actorCharacterId);
				if (!guildIdInTx.HasValue)
				{
					return new NativeGuildOpResult(Success: false, 105, 0L, 0L);
				}
				if (!HasGuildOfficerPermission(val, val2, guildIdInTx.Value, actorCharacterId, leaderOnly: true))
				{
					return new NativeGuildOpResult(Success: false, 105, 0L, 0L);
				}
				SqliteCommand val3 = val.CreateCommand();
				try
				{
					val3.Transaction = val2;
					((DbCommand)(object)val3).CommandText = "SELECT character_id FROM cn110_guild_member_r28 WHERE guild_id=$g";
					val3.Parameters.AddWithValue("$g", (object)guildIdInTx.Value);
					SqliteDataReader val4 = val3.ExecuteReader();
					try
					{
						while (((DbDataReader)(object)val4).Read())
						{
							formerMembers.Add(((DbDataReader)(object)val4).GetInt64(0));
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
				SqliteCommand val5 = val.CreateCommand();
				try
				{
					val5.Transaction = val2;
					((DbCommand)(object)val5).CommandText = "DELETE FROM cn110_guild_r28 WHERE guild_id=$g AND leader=$c";
					val5.Parameters.AddWithValue("$g", (object)guildIdInTx.Value);
					val5.Parameters.AddWithValue("$c", (object)actorCharacterId);
					if (((DbCommand)(object)val5).ExecuteNonQuery() != 1)
					{
						return new NativeGuildOpResult(Success: false, 105, 0L, 0L);
					}
				}
				finally
				{
					((IDisposable)val5)?.Dispose();
				}
				((DbTransaction)(object)val2).Commit();
				return new NativeGuildOpResult(Success: true, 0, guildIdInTx.Value, 0L);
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

	public NativeGuildOpResult RenameGuild(long actorCharacterId, string newName)
	{
		string text = (newName ?? string.Empty).Trim();
		int length = text.Length;
		if ((length < 1 || length > 20) ? true : false)
		{
			return new NativeGuildOpResult(Success: false, 106, 0L, 0L);
		}
		SqliteConnection val = factory.Open();
		try
		{
			EnsureTables(val);
			SqliteTransaction val2 = val.BeginTransaction(false);
			try
			{
				long? guildIdInTx = GetGuildIdInTx(val, val2, actorCharacterId);
				if (!guildIdInTx.HasValue)
				{
					return new NativeGuildOpResult(Success: false, 86, 0L, 0L);
				}
				if (!HasGuildOfficerPermission(val, val2, guildIdInTx.Value, actorCharacterId, leaderOnly: true))
				{
					return new NativeGuildOpResult(Success: false, 86, 0L, 0L);
				}
				SqliteCommand val3 = val.CreateCommand();
				try
				{
					val3.Transaction = val2;
					((DbCommand)(object)val3).CommandText = "SELECT EXISTS(SELECT 1 FROM cn110_guild_r28 WHERE name=$n COLLATE NOCASE AND guild_id<>$g)";
					val3.Parameters.AddWithValue("$n", (object)text);
					val3.Parameters.AddWithValue("$g", (object)guildIdInTx.Value);
					if (Convert.ToInt32(((DbCommand)(object)val3).ExecuteScalar(), CultureInfo.InvariantCulture) != 0)
					{
						return new NativeGuildOpResult(Success: false, 109, 0L, 0L);
					}
				}
				finally
				{
					((IDisposable)val3)?.Dispose();
				}
				SqliteCommand val4 = val.CreateCommand();
				try
				{
					val4.Transaction = val2;
					((DbCommand)(object)val4).CommandText = "UPDATE cn110_guild_r28 SET name=$n WHERE guild_id=$g";
					val4.Parameters.AddWithValue("$n", (object)text);
					val4.Parameters.AddWithValue("$g", (object)guildIdInTx.Value);
					((DbCommand)(object)val4).ExecuteNonQuery();
				}
				finally
				{
					((IDisposable)val4)?.Dispose();
				}
				((DbTransaction)(object)val2).Commit();
				return new NativeGuildOpResult(Success: true, 0, guildIdInTx.Value, 0L, text);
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

	public NativeGuildOpResult ChangeGuildMark(long actorCharacterId, uint packedMark)
	{
		SqliteConnection val = factory.Open();
		try
		{
			EnsureTables(val);
			SqliteTransaction val2 = val.BeginTransaction(false);
			try
			{
				long? guildIdInTx = GetGuildIdInTx(val, val2, actorCharacterId);
				if (!guildIdInTx.HasValue)
				{
					return new NativeGuildOpResult(Success: false, 34, 0L, 0L);
				}
				if (!HasGuildOfficerPermission(val, val2, guildIdInTx.Value, actorCharacterId))
				{
					return new NativeGuildOpResult(Success: false, 36, 0L, 0L);
				}
				SqliteCommand val3 = val.CreateCommand();
				try
				{
					val3.Transaction = val2;
					((DbCommand)(object)val3).CommandText = "UPDATE cn110_guild_r28 SET mark=$m WHERE guild_id=$g";
					val3.Parameters.AddWithValue("$m", (object)(long)packedMark);
					val3.Parameters.AddWithValue("$g", (object)guildIdInTx.Value);
					((DbCommand)(object)val3).ExecuteNonQuery();
				}
				finally
				{
					((IDisposable)val3)?.Dispose();
				}
				((DbTransaction)(object)val2).Commit();
				return new NativeGuildOpResult(Success: true, 0, guildIdInTx.Value, 0L);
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

	public NativeGuildOpResult UpgradeNativeHallNpc(long actorCharacterId, int npcId, int maxLevel, int requiredGrade, int requiredLevel, int currentGuildLevel, int fundsCost, int crystalCost, int durationSeconds, out NativeGuildNpcState updatedNpc)
	{
		updatedNpc = new NativeGuildNpcState(npcId, 1, 0L, 0L);
		if ((npcId < 400001060 || npcId > 400001067) ? true : false)
		{
			return new NativeGuildOpResult(Success: false, 1, 0L, 0L);
		}
		long num = Math.Max(1L, clock.GetUtcNow().ToUnixTimeSeconds());
		SqliteConnection val = factory.Open();
		try
		{
			EnsureTables(val);
			SqliteTransaction val2 = val.BeginTransaction(false);
			try
			{
				long? guildIdInTx = GetGuildIdInTx(val, val2, actorCharacterId);
				if (!guildIdInTx.HasValue)
				{
					return new NativeGuildOpResult(Success: false, 1, 0L, 0L);
				}
				if (!HasGuildOfficerPermission(val, val2, guildIdInTx.Value, actorCharacterId))
				{
					return new NativeGuildOpResult(Success: false, 1, 0L, 0L);
				}
				SettleFinishedUpgrades(val, val2, guildIdInTx.Value, num);
				List<NativeGuildNpcState> source = ReadHallNpcs(val, val2, guildIdInTx.Value);
				NativeGuildNpcState nativeGuildNpcState = source.First((NativeGuildNpcState n) => n.NpcId == 400001060);
				NativeGuildNpcState nativeGuildNpcState2 = source.First((NativeGuildNpcState n) => n.NpcId == npcId);
				int num2 = Math.Clamp(nativeGuildNpcState.Level - 1, 0, 4);
				if (nativeGuildNpcState2.Level >= maxLevel)
				{
					return new NativeGuildOpResult(Success: false, 2, guildIdInTx.Value, 0L);
				}
				if (source.Any((NativeGuildNpcState n) => n.UpgradeFinishTime > num))
				{
					return new NativeGuildOpResult(Success: false, 4, guildIdInTx.Value, 0L);
				}
				if (num2 < requiredGrade || (num2 == requiredGrade && currentGuildLevel < requiredLevel))
				{
					return new NativeGuildOpResult(Success: false, 5, guildIdInTx.Value, 0L);
				}
				SqliteCommand val3 = val.CreateCommand();
				try
				{
					val3.Transaction = val2;
					((DbCommand)(object)val3).CommandText = "INSERT OR IGNORE INTO cn110_guild_hall_r30(guild_id) VALUES($g)";
					val3.Parameters.AddWithValue("$g", (object)guildIdInTx.Value);
					((DbCommand)(object)val3).ExecuteNonQuery();
				}
				finally
				{
					((IDisposable)val3)?.Dispose();
				}
				SqliteCommand val4 = val.CreateCommand();
				try
				{
					val4.Transaction = val2;
					((DbCommand)(object)val4).CommandText = "UPDATE cn110_guild_hall_r30 SET funds=funds-$f, crystal=crystal-$c WHERE guild_id=$g AND funds>=$f AND crystal>=$c";
					val4.Parameters.AddWithValue("$f", (object)Math.Max(0, fundsCost));
					val4.Parameters.AddWithValue("$c", (object)Math.Max(0, crystalCost));
					val4.Parameters.AddWithValue("$g", (object)guildIdInTx.Value);
					if (((DbCommand)(object)val4).ExecuteNonQuery() != 1)
					{
						return new NativeGuildOpResult(Success: false, 3, guildIdInTx.Value, 0L);
					}
				}
				finally
				{
					((IDisposable)val4)?.Dispose();
				}
				long num3 = ((durationSeconds > 0) ? (num + durationSeconds) : 0);
				int level = ((durationSeconds > 0) ? nativeGuildNpcState2.Level : Math.Min(maxLevel, nativeGuildNpcState2.Level + 1));
				SaveHallNpcState(val, val2, guildIdInTx.Value, npcId, level, num3, nativeGuildNpcState2.ContractEndTime);
				updatedNpc = new NativeGuildNpcState(npcId, level, num3, nativeGuildNpcState2.ContractEndTime);
				((DbTransaction)(object)val2).Commit();
				return new NativeGuildOpResult(Success: true, 0, guildIdInTx.Value, 0L);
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

	public NativeGuildOpResult ExtendNativeHallNpcContract(long actorCharacterId, int npcId, int days, int fundsCost, out NativeGuildNpcState updatedNpc)
	{
		updatedNpc = new NativeGuildNpcState(npcId, 1, 0L, 0L);
		bool flag = ((npcId < 400001064 || npcId > 400001067) ? true : false);
		bool flag2 = flag;
		if (!flag2)
		{
			bool flag3 = ((days < 1 || days > 90) ? true : false);
			flag2 = flag3;
		}
		if (flag2)
		{
			return new NativeGuildOpResult(Success: false, 1, 0L, 0L);
		}
		long num = Math.Max(1L, clock.GetUtcNow().ToUnixTimeSeconds());
		SqliteConnection val = factory.Open();
		try
		{
			EnsureTables(val);
			SqliteTransaction val2 = val.BeginTransaction(false);
			try
			{
				long? guildIdInTx = GetGuildIdInTx(val, val2, actorCharacterId);
				if (!guildIdInTx.HasValue)
				{
					return new NativeGuildOpResult(Success: false, 1, 0L, 0L);
				}
				if (!HasGuildOfficerPermission(val, val2, guildIdInTx.Value, actorCharacterId))
				{
					return new NativeGuildOpResult(Success: false, 1, 0L, 0L);
				}
				SettleFinishedUpgrades(val, val2, guildIdInTx.Value, num);
				List<NativeGuildNpcState> source = ReadHallNpcs(val, val2, guildIdInTx.Value);
				NativeGuildNpcState nativeGuildNpcState = source.First((NativeGuildNpcState n) => n.NpcId == 400001060);
				NativeGuildNpcState nativeGuildNpcState2 = source.First((NativeGuildNpcState n) => n.NpcId == npcId);
				if (nativeGuildNpcState.Level < 2)
				{
					return new NativeGuildOpResult(Success: false, 3, guildIdInTx.Value, 0L);
				}
				long num2 = Math.Max(num, nativeGuildNpcState2.ContractEndTime) + (long)days * 86400L;
				if (num2 > num + 7776000)
				{
					return new NativeGuildOpResult(Success: false, 2, guildIdInTx.Value, 0L);
				}
				SqliteCommand val3 = val.CreateCommand();
				try
				{
					val3.Transaction = val2;
					((DbCommand)(object)val3).CommandText = "INSERT OR IGNORE INTO cn110_guild_hall_r30(guild_id) VALUES($g)";
					val3.Parameters.AddWithValue("$g", (object)guildIdInTx.Value);
					((DbCommand)(object)val3).ExecuteNonQuery();
				}
				finally
				{
					((IDisposable)val3)?.Dispose();
				}
				SqliteCommand val4 = val.CreateCommand();
				try
				{
					val4.Transaction = val2;
					((DbCommand)(object)val4).CommandText = "UPDATE cn110_guild_hall_r30 SET funds=funds-$f WHERE guild_id=$g AND funds>=$f";
					val4.Parameters.AddWithValue("$f", (object)Math.Max(0, fundsCost));
					val4.Parameters.AddWithValue("$g", (object)guildIdInTx.Value);
					if (((DbCommand)(object)val4).ExecuteNonQuery() != 1)
					{
						return new NativeGuildOpResult(Success: false, 2, guildIdInTx.Value, 0L);
					}
				}
				finally
				{
					((IDisposable)val4)?.Dispose();
				}
				SaveHallNpcState(val, val2, guildIdInTx.Value, npcId, nativeGuildNpcState2.Level, nativeGuildNpcState2.UpgradeFinishTime, num2);
				updatedNpc = new NativeGuildNpcState(npcId, nativeGuildNpcState2.Level, nativeGuildNpcState2.UpgradeFinishTime, num2);
				((DbTransaction)(object)val2).Commit();
				return new NativeGuildOpResult(Success: true, 0, guildIdInTx.Value, 0L);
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

	public NativeGuildOpResult UnlockTrainerBuffSlot(long actorCharacterId, int slotIndex, int coinCost, int goldCost)
	{
		if ((slotIndex < 0 || slotIndex >= 16) ? true : false)
		{
			return new NativeGuildOpResult(Success: false, 1, 0L, 0L);
		}
		long num = Math.Max(1L, clock.GetUtcNow().ToUnixTimeSeconds());
		SqliteConnection val = factory.Open();
		try
		{
			EnsureTables(val);
			SqliteTransaction val2 = val.BeginTransaction(false);
			try
			{
				long? guildIdInTx = GetGuildIdInTx(val, val2, actorCharacterId);
				if (!guildIdInTx.HasValue)
				{
					return new NativeGuildOpResult(Success: false, 1, 0L, 0L);
				}
				SettleFinishedUpgrades(val, val2, guildIdInTx.Value, num);
				NativeGuildNpcState nativeGuildNpcState = ReadHallNpcs(val, val2, guildIdInTx.Value).First((NativeGuildNpcState n) => n.NpcId == 400001064);
				int num2 = slotIndex % 4 + 1;
				if (nativeGuildNpcState.ContractEndTime <= num || nativeGuildNpcState.Level < num2)
				{
					return new NativeGuildOpResult(Success: false, 3, guildIdInTx.Value, 0L);
				}
				SqliteCommand val3 = val.CreateCommand();
				try
				{
					val3.Transaction = val2;
					((DbCommand)(object)val3).CommandText = "SELECT state FROM cn110_guild_trainer_buff_r30 WHERE guild_id=$g AND character_id=$c AND slot_index=$s";
					val3.Parameters.AddWithValue("$g", (object)guildIdInTx.Value);
					val3.Parameters.AddWithValue("$c", (object)actorCharacterId);
					val3.Parameters.AddWithValue("$s", (object)slotIndex);
					object obj = ((DbCommand)(object)val3).ExecuteScalar();
					if (obj != null && obj != DBNull.Value && Convert.ToInt32(obj, CultureInfo.InvariantCulture) >= 2)
					{
						((DbTransaction)(object)val2).Commit();
						return new NativeGuildOpResult(Success: true, 0, guildIdInTx.Value, 0L);
					}
				}
				finally
				{
					((IDisposable)val3)?.Dispose();
				}
				bool bagOrGoldChanged = false;
				if (coinCost > 0)
				{
					if (!TryConsumeCharacterInventoryItem(val, val2, actorCharacterId, 490011648u, (uint)coinCost))
					{
						return new NativeGuildOpResult(Success: false, 2, guildIdInTx.Value, 0L);
					}
					bagOrGoldChanged = true;
				}
				if (goldCost > 0)
				{
					SqliteCommand val4 = val.CreateCommand();
					try
					{
						val4.Transaction = val2;
						((DbCommand)(object)val4).CommandText = "UPDATE character_wallet SET gold=gold-$g WHERE character_id=$c AND gold>=$g";
						val4.Parameters.AddWithValue("$g", (object)goldCost);
						val4.Parameters.AddWithValue("$c", (object)actorCharacterId);
						if (((DbCommand)(object)val4).ExecuteNonQuery() != 1)
						{
							return new NativeGuildOpResult(Success: false, 2, guildIdInTx.Value, 0L);
						}
						bagOrGoldChanged = true;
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
					((DbCommand)(object)val5).CommandText = "INSERT INTO cn110_guild_trainer_buff_r30(guild_id,character_id,slot_index,state)\nVALUES($g,$c,$s,2)\nON CONFLICT(guild_id,character_id,slot_index) DO UPDATE SET state=MAX(state, 2)";
					val5.Parameters.AddWithValue("$g", (object)guildIdInTx.Value);
					val5.Parameters.AddWithValue("$c", (object)actorCharacterId);
					val5.Parameters.AddWithValue("$s", (object)slotIndex);
					((DbCommand)(object)val5).ExecuteNonQuery();
				}
				finally
				{
					((IDisposable)val5)?.Dispose();
				}
				((DbTransaction)(object)val2).Commit();
				return new NativeGuildOpResult(Success: true, 0, guildIdInTx.Value, 0L, "", bagOrGoldChanged);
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

	public NativeGuildOpResult SaveTrainerBuffSelection(long actorCharacterId, IReadOnlyList<int> selectedSlotIndices)
	{
		long num = Math.Max(1L, clock.GetUtcNow().ToUnixTimeSeconds());
		SqliteConnection val = factory.Open();
		try
		{
			EnsureTables(val);
			SqliteTransaction val2 = val.BeginTransaction(false);
			try
			{
				long? guildIdInTx = GetGuildIdInTx(val, val2, actorCharacterId);
				if (!guildIdInTx.HasValue)
				{
					return new NativeGuildOpResult(Success: false, 1, 0L, 0L);
				}
				SettleFinishedUpgrades(val, val2, guildIdInTx.Value, num);
				NativeGuildNpcState nativeGuildNpcState = ReadHallNpcs(val, val2, guildIdInTx.Value).First((NativeGuildNpcState n) => n.NpcId == 400001064);
				if (nativeGuildNpcState.ContractEndTime <= num)
				{
					return new NativeGuildOpResult(Success: false, 3, guildIdInTx.Value, 0L);
				}
				Dictionary<int, int> dictionary = new Dictionary<int, int>();
				foreach (int selectedSlotIndex in selectedSlotIndices)
				{
					bool flag = ((selectedSlotIndex < 0 || selectedSlotIndex >= 16) ? true : false);
					if (!flag && selectedSlotIndex % 4 + 1 <= nativeGuildNpcState.Level)
					{
						dictionary[selectedSlotIndex / 4] = selectedSlotIndex;
					}
				}
				SqliteCommand val3 = val.CreateCommand();
				try
				{
					val3.Transaction = val2;
					((DbCommand)(object)val3).CommandText = "UPDATE cn110_guild_trainer_buff_r30 SET state=2 WHERE guild_id=$g AND character_id=$c AND state=3";
					val3.Parameters.AddWithValue("$g", (object)guildIdInTx.Value);
					val3.Parameters.AddWithValue("$c", (object)actorCharacterId);
					((DbCommand)(object)val3).ExecuteNonQuery();
				}
				finally
				{
					((IDisposable)val3)?.Dispose();
				}
				foreach (int value in dictionary.Values)
				{
					SqliteCommand val4 = val.CreateCommand();
					try
					{
						val4.Transaction = val2;
						((DbCommand)(object)val4).CommandText = "UPDATE cn110_guild_trainer_buff_r30 SET state=3 WHERE guild_id=$g AND character_id=$c AND slot_index=$s AND state>=2";
						val4.Parameters.AddWithValue("$g", (object)guildIdInTx.Value);
						val4.Parameters.AddWithValue("$c", (object)actorCharacterId);
						val4.Parameters.AddWithValue("$s", (object)value);
						((DbCommand)(object)val4).ExecuteNonQuery();
					}
					finally
					{
						((IDisposable)val4)?.Dispose();
					}
				}
				((DbTransaction)(object)val2).Commit();
				return new NativeGuildOpResult(Success: true, 0, guildIdInTx.Value, 0L);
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

	public NativeGuildOpResult ActivateNativeHallBenefit(long actorCharacterId, int benefitId, int npcId, int requiredNpcLevel, bool isCommon, int publicFundsCost, int memberCoinCost, int goldCost, int durationMinutes, int crystalGrant, out NativeGuildBenefitState updatedBenefit, GuildItemDeliveryPlan? craftedDelivery = null)
	{
		updatedBenefit = new NativeGuildBenefitState(benefitId, 0, 0L);
		long num = Math.Max(1L, clock.GetUtcNow().ToUnixTimeSeconds());
		SqliteConnection val = factory.Open();
		try
		{
			EnsureTables(val);
			SqliteTransaction val2 = val.BeginTransaction(false);
			try
			{
				long? guildIdInTx = GetGuildIdInTx(val, val2, actorCharacterId);
				if (!guildIdInTx.HasValue)
				{
					return new NativeGuildOpResult(Success: false, 1, 0L, 0L);
				}
				if (isCommon && !HasGuildOfficerPermission(val, val2, guildIdInTx.Value, actorCharacterId))
				{
					return new NativeGuildOpResult(Success: false, 1, guildIdInTx.Value, 0L);
				}
				SettleFinishedUpgrades(val, val2, guildIdInTx.Value, num);
				NativeGuildNpcState nativeGuildNpcState = ReadHallNpcs(val, val2, guildIdInTx.Value).FirstOrDefault((NativeGuildNpcState n) => n.NpcId == npcId) ?? new NativeGuildNpcState(npcId, 1, 0L, 0L);
				if (nativeGuildNpcState.UpgradeFinishTime > num)
				{
					return new NativeGuildOpResult(Success: false, 4, guildIdInTx.Value, 0L);
				}
				if (nativeGuildNpcState.Level < requiredNpcLevel || (npcId >= 400001064 && nativeGuildNpcState.ContractEndTime <= num))
				{
					return new NativeGuildOpResult(Success: false, 3, guildIdInTx.Value, 0L);
				}
				bool bagOrGoldChanged = false;
				if (publicFundsCost > 0)
				{
					SqliteCommand val3 = val.CreateCommand();
					try
					{
						val3.Transaction = val2;
						((DbCommand)(object)val3).CommandText = "UPDATE cn110_guild_hall_r30 SET funds=funds-$f WHERE guild_id=$g AND funds>=$f";
						val3.Parameters.AddWithValue("$f", (object)publicFundsCost);
						val3.Parameters.AddWithValue("$g", (object)guildIdInTx.Value);
						if (((DbCommand)(object)val3).ExecuteNonQuery() != 1)
						{
							return new NativeGuildOpResult(Success: false, 2, guildIdInTx.Value, 0L);
						}
					}
					finally
					{
						((IDisposable)val3)?.Dispose();
					}
				}
				if (memberCoinCost > 0)
				{
					if (!TryConsumeCharacterInventoryItem(val, val2, actorCharacterId, 490011648u, (uint)memberCoinCost))
					{
						return new NativeGuildOpResult(Success: false, 2, guildIdInTx.Value, 0L);
					}
					bagOrGoldChanged = true;
				}
				if (goldCost > 0)
				{
					SqliteCommand val4 = val.CreateCommand();
					try
					{
						val4.Transaction = val2;
						((DbCommand)(object)val4).CommandText = "UPDATE character_wallet SET gold=gold-$g WHERE character_id=$c AND gold>=$g";
						val4.Parameters.AddWithValue("$g", (object)goldCost);
						val4.Parameters.AddWithValue("$c", (object)actorCharacterId);
						if (((DbCommand)(object)val4).ExecuteNonQuery() != 1)
						{
							return new NativeGuildOpResult(Success: false, 2, guildIdInTx.Value, 0L);
						}
						bagOrGoldChanged = true;
					}
					finally
					{
						((IDisposable)val4)?.Dispose();
					}
				}
				if (crystalGrant > 0)
				{
					SqliteCommand val5 = val.CreateCommand();
					try
					{
						val5.Transaction = val2;
						((DbCommand)(object)val5).CommandText = "UPDATE cn110_guild_hall_r30 SET crystal=MIN(5000, crystal+$cry) WHERE guild_id=$g";
						val5.Parameters.AddWithValue("$cry", (object)crystalGrant);
						val5.Parameters.AddWithValue("$g", (object)guildIdInTx.Value);
						((DbCommand)(object)val5).ExecuteNonQuery();
					}
					finally
					{
						((IDisposable)val5)?.Dispose();
					}
				}
				long num2 = ((durationMinutes > 0) ? (num + (long)durationMinutes * 60L) : (num + 1800));
				long num3 = (isCommon ? 0 : actorCharacterId);
				SqliteCommand val6 = val.CreateCommand();
				try
				{
					val6.Transaction = val2;
					((DbCommand)(object)val6).CommandText = "INSERT INTO cn110_guild_benefit_r30(guild_id,character_id,benefit_id,count_val,expire_at)\nVALUES($g,$c,$b,1,$e)\nON CONFLICT(guild_id,character_id,benefit_id) DO UPDATE SET count_val=count_val+1, expire_at=$e";
					val6.Parameters.AddWithValue("$g", (object)guildIdInTx.Value);
					val6.Parameters.AddWithValue("$c", (object)num3);
					val6.Parameters.AddWithValue("$b", (object)benefitId);
					val6.Parameters.AddWithValue("$e", (object)num2);
					((DbCommand)(object)val6).ExecuteNonQuery();
				}
				finally
				{
					((IDisposable)val6)?.Dispose();
				}
				if (craftedDelivery != null)
				{
					if (!TryDeliverGuildItemInTx(val, val2, actorCharacterId, craftedDelivery, num, out bool craftedToBag))
					{
						return new NativeGuildOpResult(Success: false, 2, guildIdInTx.Value, 0L);
					}
					if (craftedToBag)
					{
						bagOrGoldChanged = true;
					}
				}
				updatedBenefit = new NativeGuildBenefitState(benefitId, 1, num2);
				((DbTransaction)(object)val2).Commit();
				return new NativeGuildOpResult(Success: true, 0, guildIdInTx.Value, 0L, "", bagOrGoldChanged);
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

	public NativeGuildOpResult DeactivateNativeHallBenefit(long actorCharacterId, int benefitId)
	{
		SqliteConnection val = factory.Open();
		try
		{
			EnsureTables(val);
			SqliteTransaction val2 = val.BeginTransaction(false);
			try
			{
				long? guildIdInTx = GetGuildIdInTx(val, val2, actorCharacterId);
				if (!guildIdInTx.HasValue)
				{
					return new NativeGuildOpResult(Success: false, 1, 0L, 0L);
				}
				SqliteCommand val3 = val.CreateCommand();
				try
				{
					val3.Transaction = val2;
					((DbCommand)(object)val3).CommandText = "DELETE FROM cn110_guild_benefit_r30 WHERE guild_id=$g AND benefit_id=$b AND (character_id=$c OR character_id=0)";
					val3.Parameters.AddWithValue("$g", (object)guildIdInTx.Value);
					val3.Parameters.AddWithValue("$b", (object)benefitId);
					val3.Parameters.AddWithValue("$c", (object)actorCharacterId);
					((DbCommand)(object)val3).ExecuteNonQuery();
				}
				finally
				{
					((IDisposable)val3)?.Dispose();
				}
				((DbTransaction)(object)val2).Commit();
				return new NativeGuildOpResult(Success: true, 0, guildIdInTx.Value, 0L);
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

	public NativeGuildOpResult BuyNativeGuildContent(long actorCharacterId, int kind, int value, int days, int cost, int currencyType = 0, GuildItemDeliveryPlan? itemDelivery = null)
	{
		long num = Math.Max(1L, clock.GetUtcNow().ToUnixTimeSeconds());
		SqliteConnection val = factory.Open();
		try
		{
			EnsureTables(val);
			SqliteTransaction val2 = val.BeginTransaction(false);
			try
			{
				long? guildIdInTx = GetGuildIdInTx(val, val2, actorCharacterId);
				if (!guildIdInTx.HasValue)
				{
					return new NativeGuildOpResult(Success: false, 36, 0L, 0L);
				}
				if (currencyType != 2 && !HasGuildOfficerPermission(val, val2, guildIdInTx.Value, actorCharacterId))
				{
					return new NativeGuildOpResult(Success: false, 36, 0L, 0L);
				}
				SqliteCommand val3 = val.CreateCommand();
				try
				{
					val3.Transaction = val2;
					((DbCommand)(object)val3).CommandText = "INSERT OR IGNORE INTO cn110_guild_hall_r30(guild_id) VALUES($g)";
					val3.Parameters.AddWithValue("$g", (object)guildIdInTx.Value);
					((DbCommand)(object)val3).ExecuteNonQuery();
				}
				finally
				{
					((IDisposable)val3)?.Dispose();
				}
				bool bagOrGoldChanged = false;
				switch (currencyType)
				{
				case 2:
					if (cost > 0 && !TryConsumeCharacterInventoryItem(val, val2, actorCharacterId, 490011648u, (uint)cost))
					{
						return new NativeGuildOpResult(Success: false, 22, guildIdInTx.Value, 0L);
					}
					bagOrGoldChanged = cost > 0;
					break;
				case 1:
				{
					SqliteCommand val5 = val.CreateCommand();
					try
					{
						val5.Transaction = val2;
						((DbCommand)(object)val5).CommandText = "UPDATE cn110_guild_hall_ext_r30 SET mileage=mileage-$m WHERE guild_id=$g AND mileage>=$m";
						val5.Parameters.AddWithValue("$m", (object)Math.Max(0, cost));
						val5.Parameters.AddWithValue("$g", (object)guildIdInTx.Value);
						if (((DbCommand)(object)val5).ExecuteNonQuery() == 1)
						{
							break;
						}
						SqliteCommand val6 = val.CreateCommand();
						try
						{
							val6.Transaction = val2;
							((DbCommand)(object)val6).CommandText = "UPDATE cn110_guild_hall_r30 SET funds=funds-$f WHERE guild_id=$g AND funds>=$f";
							val6.Parameters.AddWithValue("$f", (object)Math.Max(0, cost));
							val6.Parameters.AddWithValue("$g", (object)guildIdInTx.Value);
							if (((DbCommand)(object)val6).ExecuteNonQuery() != 1)
							{
								return new NativeGuildOpResult(Success: false, 22, guildIdInTx.Value, 0L);
							}
						}
						finally
						{
							((IDisposable)val6)?.Dispose();
						}
					}
					finally
					{
						((IDisposable)val5)?.Dispose();
					}
					break;
				}
				default:
				{
					SqliteCommand val4 = val.CreateCommand();
					try
					{
						val4.Transaction = val2;
						((DbCommand)(object)val4).CommandText = "UPDATE cn110_guild_hall_r30 SET funds=funds-$f WHERE guild_id=$g AND funds>=$f";
						val4.Parameters.AddWithValue("$f", (object)Math.Max(0, cost));
						val4.Parameters.AddWithValue("$g", (object)guildIdInTx.Value);
						if (((DbCommand)(object)val4).ExecuteNonQuery() != 1)
						{
							return new NativeGuildOpResult(Success: false, 22, guildIdInTx.Value, 0L);
						}
					}
					finally
					{
						((IDisposable)val4)?.Dispose();
					}
					break;
				}
				}
				if (kind == 1)
				{
					int num2 = ((days > 0) ? days : 30);
					SqliteCommand val7 = val.CreateCommand();
					try
					{
						val7.Transaction = val2;
						((DbCommand)(object)val7).CommandText = "INSERT OR IGNORE INTO cn110_guild_buff_r30(guild_id) VALUES($g)";
						val7.Parameters.AddWithValue("$g", (object)guildIdInTx.Value);
						((DbCommand)(object)val7).ExecuteNonQuery();
						SqliteCommand val8 = val.CreateCommand();
						try
						{
							val8.Transaction = val2;
							((DbCommand)(object)val8).CommandText = "UPDATE cn110_guild_buff_r30 SET exp_until=MAX($now, COALESCE(exp_until, 0))+$sec WHERE guild_id=$g";
							val8.Parameters.AddWithValue("$now", (object)num);
							val8.Parameters.AddWithValue("$sec", (object)((long)num2 * 86400L));
							val8.Parameters.AddWithValue("$g", (object)guildIdInTx.Value);
							((DbCommand)(object)val8).ExecuteNonQuery();
						}
						finally
						{
							((IDisposable)val8)?.Dispose();
						}
					}
					finally
					{
						((IDisposable)val7)?.Dispose();
					}
				}
				else if (kind == 3 || kind == 5)
				{
					int num3 = ((days > 0) ? days : 30);
					SqliteCommand val9 = val.CreateCommand();
					try
					{
						val9.Transaction = val2;
						((DbCommand)(object)val9).CommandText = "INSERT OR IGNORE INTO cn110_guild_buff_r30(guild_id) VALUES($g)";
						val9.Parameters.AddWithValue("$g", (object)guildIdInTx.Value);
						((DbCommand)(object)val9).ExecuteNonQuery();
						SqliteCommand val10 = val.CreateCommand();
						try
						{
							val10.Transaction = val2;
							((DbCommand)(object)val10).CommandText = "UPDATE cn110_guild_buff_r30 SET stat_until=MAX($now, stat_until)+$sec WHERE guild_id=$g";
							val10.Parameters.AddWithValue("$now", (object)num);
							val10.Parameters.AddWithValue("$sec", (object)((long)num3 * 86400L));
							val10.Parameters.AddWithValue("$g", (object)guildIdInTx.Value);
							((DbCommand)(object)val10).ExecuteNonQuery();
						}
						finally
						{
							((IDisposable)val10)?.Dispose();
						}
					}
					finally
					{
						((IDisposable)val9)?.Dispose();
					}
				}
				else if (kind == 6 && value > 0)
				{
					SqliteCommand val11 = val.CreateCommand();
					try
					{
						val11.Transaction = val2;
						((DbCommand)(object)val11).CommandText = "UPDATE cn110_guild_r28 SET max_members=MAX(max_members, $v) WHERE guild_id=$g";
						val11.Parameters.AddWithValue("$v", (object)Math.Clamp(value, 300, 1000));
						val11.Parameters.AddWithValue("$g", (object)guildIdInTx.Value);
						((DbCommand)(object)val11).ExecuteNonQuery();
					}
					finally
					{
						((IDisposable)val11)?.Dispose();
					}
				}
				else if (kind == 4 && value > 0)
				{
					SqliteCommand val12 = val.CreateCommand();
					try
					{
						val12.Transaction = val2;
						((DbCommand)(object)val12).CommandText = "UPDATE cn110_guild_r28 SET cargo_slots=MIN(128, cargo_slots+$v) WHERE guild_id=$g";
						val12.Parameters.AddWithValue("$v", (object)value);
						val12.Parameters.AddWithValue("$g", (object)guildIdInTx.Value);
						((DbCommand)(object)val12).ExecuteNonQuery();
					}
					finally
					{
						((IDisposable)val12)?.Dispose();
					}
				}
				else if (kind == 7 && value > 0)
				{
					SqliteCommand val13 = val.CreateCommand();
					try
					{
						val13.Transaction = val2;
						((DbCommand)(object)val13).CommandText = "UPDATE cn110_guild_hall_r30 SET crystal=MIN(5000, crystal+$v) WHERE guild_id=$g";
						val13.Parameters.AddWithValue("$v", (object)value);
						val13.Parameters.AddWithValue("$g", (object)guildIdInTx.Value);
						((DbCommand)(object)val13).ExecuteNonQuery();
					}
					finally
					{
						((IDisposable)val13)?.Dispose();
					}
				}
				if (itemDelivery != null)
				{
					if (!TryDeliverGuildItemInTx(val, val2, actorCharacterId, itemDelivery, num, out bool itemToBag))
					{
						return new NativeGuildOpResult(Success: false, 22, guildIdInTx.Value, 0L);
					}
					if (itemToBag)
					{
						bagOrGoldChanged = true;
					}
				}
				((DbTransaction)(object)val2).Commit();
				return new NativeGuildOpResult(Success: true, 0, guildIdInTx.Value, 0L, "", bagOrGoldChanged);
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

	private static void SaveHallNpcState(SqliteConnection db, SqliteTransaction tx, long guildId, int npcId, int level, long finish, long contract)
	{
		string text = LegacyNpcKey(npcId);
		if (text != null)
		{
			SqliteCommand val = db.CreateCommand();
			try
			{
				val.Transaction = tx;
				((DbCommand)(object)val).CommandText = "INSERT INTO cn110_guild_npc_r30(guild_id,npc,level,finish,contract)\nVALUES($g,$k,$lv,$fin,$ct)\nON CONFLICT(guild_id,npc) DO UPDATE SET level=$lv, finish=$fin, contract=$ct";
				val.Parameters.AddWithValue("$g", (object)guildId);
				val.Parameters.AddWithValue("$k", (object)text);
				val.Parameters.AddWithValue("$lv", (object)level);
				val.Parameters.AddWithValue("$fin", (object)finish);
				val.Parameters.AddWithValue("$ct", (object)contract);
				((DbCommand)(object)val).ExecuteNonQuery();
			}
			finally
			{
				((IDisposable)val)?.Dispose();
			}
		}
		SqliteCommand val2 = db.CreateCommand();
		try
		{
			val2.Transaction = tx;
			((DbCommand)(object)val2).CommandText = "INSERT INTO cn110_guild_npc_ext_r30(guild_id,npc_id,level,finish,contract)\nVALUES($g,$id,$lv,$fin,$ct)\nON CONFLICT(guild_id,npc_id) DO UPDATE SET level=$lv, finish=$fin, contract=$ct";
			val2.Parameters.AddWithValue("$g", (object)guildId);
			val2.Parameters.AddWithValue("$id", (object)npcId);
			val2.Parameters.AddWithValue("$lv", (object)level);
			val2.Parameters.AddWithValue("$fin", (object)finish);
			val2.Parameters.AddWithValue("$ct", (object)contract);
			((DbCommand)(object)val2).ExecuteNonQuery();
		}
		finally
		{
			((IDisposable)val2)?.Dispose();
		}
	}

	// C347 is a preflight only. Recheck inside C348/C350 transactions: a
	// successful preflight is not permission to join later or on another character.
	public ushort CheckJoinEligibility(long character)
	{
		using var db = factory.Open();
		EnsureTables(db);
		using var tx = db.BeginTransaction(deferred: true);
		return CheckJoinEligibility(db, tx, character);
	}

	private ushort CheckJoinEligibility(SqliteConnection db, SqliteTransaction tx, long character)
	{
		using var cmd = db.CreateCommand();
		cmd.Transaction = tx;
		cmd.CommandText = """
			SELECT CASE
			 WHEN NOT EXISTS(SELECT 1 FROM character WHERE character_id=$c) THEN 45
			 WHEN EXISTS(SELECT 1 FROM cn110_guild_member_r28 WHERE character_id=$c) THEN 21
			 WHEN EXISTS(SELECT 1 FROM cn110_guild_wait_r28 WHERE character_id=$c AND until_day>$day) THEN 104
			 ELSE 0 END
			""";
		cmd.Parameters.AddWithValue("$c", character);
		cmd.Parameters.AddWithValue("$day", CurrentDayString());
		return Convert.ToUInt16(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
	}

	private static void ClearJoinState(SqliteConnection db, SqliteTransaction tx, long character)
	{
		using var cmd = db.CreateCommand();
		cmd.Transaction = tx;
		cmd.CommandText = """
			DELETE FROM cn110_guild_request_r28 WHERE character_id=$c;
			DELETE FROM cn110_guild_request_msg_r30 WHERE character_id=$c;
			DELETE FROM cn110_guild_proposal_r28 WHERE character_id=$c;
			DELETE FROM cn110_guild_wait_r28 WHERE character_id=$c;
			""";
		cmd.Parameters.AddWithValue("$c", character);
		cmd.ExecuteNonQuery();
	}

	public (bool Success, ushort ErrorCode, bool InstantJoined, long GuildId, string GuildName) SubmitJoinRequest(long applicantCharacterId, long guildId, string guildName, string applyMessage)
	{
		SqliteConnection val = factory.Open();
		try
		{
			EnsureTables(val);
			SqliteTransaction val2 = val.BeginTransaction(false);
			try
			{
				ushort eligibility = CheckJoinEligibility(val, val2, applicantCharacterId);
				if (eligibility != 0)
				{
					return (Success: false, ErrorCode: eligibility, InstantJoined: false, GuildId: 0L, GuildName: "");
				}
				long num = guildId;
				string item = guildName;
				bool flag = false;
				byte b = 1;
				SqliteCommand val3 = val.CreateCommand();
				try
				{
					val3.Transaction = val2;
					if (num > 0)
					{
						((DbCommand)(object)val3).CommandText = "SELECT guild_id, name, open, COALESCE(join_type, CASE WHEN open=1 THEN 0 ELSE 1 END) FROM cn110_guild_r28 WHERE guild_id=$g";
						val3.Parameters.AddWithValue("$g", (object)num);
					}
					else
					{
						((DbCommand)(object)val3).CommandText = "SELECT guild_id, name, open, COALESCE(join_type, CASE WHEN open=1 THEN 0 ELSE 1 END) FROM cn110_guild_r28 WHERE name=$n COLLATE NOCASE";
						val3.Parameters.AddWithValue("$n", (object)guildName);
					}
					SqliteDataReader val4 = val3.ExecuteReader();
					try
					{
						if (!((DbDataReader)(object)val4).Read())
						{
							return (Success: false, ErrorCode: 2, InstantJoined: false, GuildId: 0L, GuildName: "");
						}
						num = ((DbDataReader)(object)val4).GetInt64(0);
						item = ((DbDataReader)(object)val4).GetString(1);
						flag = ((DbDataReader)(object)val4).GetInt32(2) != 0;
						b = (byte)Math.Clamp(((DbDataReader)(object)val4).GetInt32(3), 0, 2);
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
				if (b == 2)
				{
					return (Success: false, ErrorCode: 18, InstantJoined: false, GuildId: num, GuildName: item);
				}
				long num2 = Math.Max(1L, clock.GetUtcNow().ToUnixTimeSeconds());
				if (flag || b == 0)
				{
					SqliteCommand val5 = val.CreateCommand();
					try
					{
						val5.Transaction = val2;
						((DbCommand)(object)val5).CommandText = "INSERT INTO cn110_guild_member_r28(character_id,guild_id,deputy,representative,rank,last_login) VALUES($c,$g,0,0,5,$now)";
						val5.Parameters.AddWithValue("$c", (object)applicantCharacterId);
						val5.Parameters.AddWithValue("$g", (object)num);
						val5.Parameters.AddWithValue("$now", (object)num2);
						((DbCommand)(object)val5).ExecuteNonQuery();
						ClearJoinState(val, val2, applicantCharacterId);
						((DbTransaction)(object)val2).Commit();
						return (Success: true, ErrorCode: 0, InstantJoined: true, GuildId: num, GuildName: item);
					}
					finally
					{
						((IDisposable)val5)?.Dispose();
					}
				}
				SqliteCommand val6 = val.CreateCommand();
				try
				{
					val6.Transaction = val2;
					((DbCommand)(object)val6).CommandText = "INSERT OR IGNORE INTO cn110_guild_request_r28(guild_id,character_id,invite) VALUES($g,$c,0)";
					val6.Parameters.AddWithValue("$g", (object)num);
					val6.Parameters.AddWithValue("$c", (object)applicantCharacterId);
					((DbCommand)(object)val6).ExecuteNonQuery();
				}
				finally
				{
					((IDisposable)val6)?.Dispose();
				}
				SqliteCommand val7 = val.CreateCommand();
				try
				{
					val7.Transaction = val2;
					((DbCommand)(object)val7).CommandText = "INSERT INTO cn110_guild_request_msg_r30(guild_id,character_id,message,created_at)\nVALUES($g,$c,$m,$now)\nON CONFLICT(guild_id,character_id) DO UPDATE SET message=$m, created_at=$now";
					val7.Parameters.AddWithValue("$g", (object)num);
					val7.Parameters.AddWithValue("$c", (object)applicantCharacterId);
					val7.Parameters.AddWithValue("$m", (object)(applyMessage ?? string.Empty).Trim());
					val7.Parameters.AddWithValue("$now", (object)num2);
					((DbCommand)(object)val7).ExecuteNonQuery();
				}
				finally
				{
					((IDisposable)val7)?.Dispose();
				}
				((DbTransaction)(object)val2).Commit();
				return (Success: true, ErrorCode: 0, InstantJoined: false, GuildId: num, GuildName: item);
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

	public bool CancelJoinRequest(long applicantCharacterId, long guildId)
	{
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
					((DbCommand)(object)val3).CommandText = ((guildId > 0) ? "DELETE FROM cn110_guild_request_r28 WHERE guild_id=$g AND character_id=$c AND invite=0" : "DELETE FROM cn110_guild_request_r28 WHERE character_id=$c AND invite=0");
					val3.Parameters.AddWithValue("$g", (object)guildId);
					val3.Parameters.AddWithValue("$c", (object)applicantCharacterId);
					if (((DbCommand)(object)val3).ExecuteNonQuery() == 0) return false;
				}
				finally
				{
					((IDisposable)val3)?.Dispose();
				}
				SqliteCommand val4 = val.CreateCommand();
				try
				{
					val4.Transaction = val2;
					((DbCommand)(object)val4).CommandText = ((guildId > 0) ? "DELETE FROM cn110_guild_request_msg_r30 WHERE guild_id=$g AND character_id=$c" : "DELETE FROM cn110_guild_request_msg_r30 WHERE character_id=$c");
					val4.Parameters.AddWithValue("$g", (object)guildId);
					val4.Parameters.AddWithValue("$c", (object)applicantCharacterId);
					((DbCommand)(object)val4).ExecuteNonQuery();
				}
				finally
				{
					((IDisposable)val4)?.Dispose();
				}
				((DbTransaction)(object)val2).Commit();
				return true;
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

	public List<NativeGuildJoinRequestInfo> ListJoinRequests(long guildId)
	{
		List<NativeGuildJoinRequestInfo> list = new List<NativeGuildJoinRequestInfo>();
		SqliteConnection val = factory.Open();
		try
		{
			EnsureTables(val);
			SqliteCommand val2 = val.CreateCommand();
			try
			{
				((DbCommand)(object)val2).CommandText = "SELECT c.character_id, c.name, c.job, c.growth, c.awakening, c.level,\n       COALESCE(rm.message, ''), COALESCE(rm.created_at, 0)\nFROM cn110_guild_request_r28 r\nJOIN character c ON c.character_id = r.character_id\nLEFT JOIN cn110_guild_request_msg_r30 rm ON rm.guild_id=r.guild_id AND rm.character_id=r.character_id\nWHERE r.guild_id=$g AND r.invite=0\nORDER BY COALESCE(rm.created_at, 0) DESC, c.character_id";
				val2.Parameters.AddWithValue("$g", (object)guildId);
				SqliteDataReader val3 = val2.ExecuteReader();
				try
				{
					while (((DbDataReader)(object)val3).Read())
					{
						list.Add(checked(new NativeGuildJoinRequestInfo(((DbDataReader)(object)val3).GetInt64(0), ((DbDataReader)(object)val3).GetString(1), (byte)((DbDataReader)(object)val3).GetInt32(2), (byte)((DbDataReader)(object)val3).GetInt32(3), (byte)((DbDataReader)(object)val3).GetInt32(4), (byte)((DbDataReader)(object)val3).GetInt32(5), ((DbDataReader)(object)val3).GetString(6), 0u, ((DbDataReader)(object)val3).GetInt64(7))));
					}
					return list;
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

	public NativeGuildOpResult ApproveJoinRequest(long officerCharacterId, long applicantCharacterId)
	{
		SqliteConnection val = factory.Open();
		try
		{
			EnsureTables(val);
			SqliteTransaction val2 = val.BeginTransaction(false);
			try
			{
				long? guildIdInTx = GetGuildIdInTx(val, val2, officerCharacterId);
				if (!guildIdInTx.HasValue)
				{
					return new NativeGuildOpResult(Success: false, 38, 0L, 0L);
				}
				if (!HasGuildOfficerPermission(val, val2, guildIdInTx.Value, officerCharacterId))
				{
					return new NativeGuildOpResult(Success: false, 38, 0L, 0L);
				}
				using (var pending = val.CreateCommand())
				{
					pending.Transaction = val2;
					pending.CommandText = "SELECT 1 FROM cn110_guild_request_r28 WHERE guild_id=$g AND character_id=$c AND invite=0";
					pending.Parameters.AddWithValue("$g", guildIdInTx.Value);
					pending.Parameters.AddWithValue("$c", applicantCharacterId);
					if (pending.ExecuteScalar() == null) return new(false, 45, guildIdInTx.Value, applicantCharacterId);
				}
				ushort eligibility = CheckJoinEligibility(val, val2, applicantCharacterId);
				if (eligibility != 0)
				{
					if (eligibility == 21)
					{
						ClearJoinState(val, val2, applicantCharacterId);
						val2.Commit();
						eligibility = 39;
					}
					return new(false, eligibility, guildIdInTx.Value, applicantCharacterId);
				}
				long num = Math.Max(1L, clock.GetUtcNow().ToUnixTimeSeconds());
				SqliteCommand val4 = val.CreateCommand();
				try
				{
					val4.Transaction = val2;
					((DbCommand)(object)val4).CommandText = "INSERT OR IGNORE INTO cn110_guild_member_r28(character_id,guild_id,deputy,representative,rank,last_login) VALUES($c,$g,0,0,5,$now)";
					val4.Parameters.AddWithValue("$c", (object)applicantCharacterId);
					val4.Parameters.AddWithValue("$g", (object)guildIdInTx.Value);
					val4.Parameters.AddWithValue("$now", (object)num);
					if (((DbCommand)(object)val4).ExecuteNonQuery() != 1)
					{
						return new NativeGuildOpResult(Success: false, 45, guildIdInTx.Value, applicantCharacterId);
					}
				}
				finally
				{
					((IDisposable)val4)?.Dispose();
				}
				ClearJoinState(val, val2, applicantCharacterId);
				((DbTransaction)(object)val2).Commit();
				return new NativeGuildOpResult(Success: true, 0, guildIdInTx.Value, applicantCharacterId);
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

	public NativeGuildOpResult DenyJoinRequest(long officerCharacterId, long applicantCharacterId)
	{
		SqliteConnection val = factory.Open();
		try
		{
			EnsureTables(val);
			SqliteTransaction val2 = val.BeginTransaction(false);
			try
			{
				long? guildIdInTx = GetGuildIdInTx(val, val2, officerCharacterId);
				if (!guildIdInTx.HasValue)
				{
					return new NativeGuildOpResult(Success: false, 38, 0L, 0L);
				}
				if (!HasGuildOfficerPermission(val, val2, guildIdInTx.Value, officerCharacterId))
				{
					return new NativeGuildOpResult(Success: false, 38, 0L, 0L);
				}
				SqliteCommand val3 = val.CreateCommand();
				try
				{
					val3.Transaction = val2;
					((DbCommand)(object)val3).CommandText = "DELETE FROM cn110_guild_request_r28 WHERE guild_id=$g AND character_id=$c AND invite=0";
					val3.Parameters.AddWithValue("$g", (object)guildIdInTx.Value);
					val3.Parameters.AddWithValue("$c", (object)applicantCharacterId);
					if (((DbCommand)(object)val3).ExecuteNonQuery() == 0) return new(false, 45, guildIdInTx.Value, applicantCharacterId);
				}
				finally
				{
					((IDisposable)val3)?.Dispose();
				}
				SqliteCommand val4 = val.CreateCommand();
				try
				{
					val4.Transaction = val2;
					((DbCommand)(object)val4).CommandText = "DELETE FROM cn110_guild_request_msg_r30 WHERE guild_id=$g AND character_id=$c";
					val4.Parameters.AddWithValue("$g", (object)guildIdInTx.Value);
					val4.Parameters.AddWithValue("$c", (object)applicantCharacterId);
					((DbCommand)(object)val4).ExecuteNonQuery();
				}
				finally
				{
					((IDisposable)val4)?.Dispose();
				}
				((DbTransaction)(object)val2).Commit();
				return new NativeGuildOpResult(Success: true, 0, guildIdInTx.Value, applicantCharacterId);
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

	public List<NativeGuildSearchEntry> SearchGuilds(string? keyword, int limit = 20)
	{
		List<NativeGuildSearchEntry> list = new List<NativeGuildSearchEntry>();
		SqliteConnection val = factory.Open();
		try
		{
			EnsureTables(val);
			SqliteCommand val2 = val.CreateCommand();
			try
			{
				string text = (keyword ?? string.Empty).Trim();
				((DbCommand)(object)val2).CommandText = "SELECT g.guild_id, g.name, lc.name, g.about,\n       COALESCE((SELECT level FROM cn110_guild_npc_r30 n WHERE n.guild_id=g.guild_id AND n.npc='stone'), 1),\n       COALESCE(h.exp, 0),\n       (SELECT COUNT(*) FROM cn110_guild_member_r28 m WHERE m.guild_id=g.guild_id),\n       COALESCE(g.mark, 0), COALESCE(g.tags, 0), g.open,\n       COALESCE(g.join_type, CASE WHEN g.open=1 THEN 0 ELSE 1 END)\nFROM cn110_guild_r28 g\nJOIN character lc ON lc.character_id = g.leader\nLEFT JOIN cn110_guild_hall_r30 h ON h.guild_id = g.guild_id\nWHERE ($q='' OR instr(lower(g.name), lower($q))>0 OR instr(lower(lc.name), lower($q))>0)\nORDER BY COALESCE(h.exp, 0) DESC, g.guild_id\nLIMIT $lim";
				val2.Parameters.AddWithValue("$q", (object)text);
				val2.Parameters.AddWithValue("$lim", (object)Math.Clamp(limit, 1, 50));
				SqliteDataReader val3 = val2.ExecuteReader();
				try
				{
					while (((DbDataReader)(object)val3).Read())
					{
						list.Add(new NativeGuildSearchEntry(((DbDataReader)(object)val3).GetInt64(0), ((DbDataReader)(object)val3).GetString(1), ((DbDataReader)(object)val3).GetString(2), ((DbDataReader)(object)val3).GetString(3), Math.Clamp(((DbDataReader)(object)val3).GetInt32(4), 1, 5), ((DbDataReader)(object)val3).GetInt32(5), checked((ushort)Math.Clamp(((DbDataReader)(object)val3).GetInt32(6), 0, 65535)), (uint)((DbDataReader)(object)val3).GetInt64(7), (uint)((DbDataReader)(object)val3).GetInt64(8), ((DbDataReader)(object)val3).GetInt32(9) != 0, (byte)Math.Clamp(((DbDataReader)(object)val3).GetInt32(10), 0, 2)));
					}
					return list;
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

	public (List<NativeGuildSearchEntry> Guilds, List<NativeAccountGuildCharEntry> Characters) ReadAccountGuilds(long accountId)
	{
		List<NativeGuildSearchEntry> list = new List<NativeGuildSearchEntry>();
		List<NativeAccountGuildCharEntry> list2 = new List<NativeAccountGuildCharEntry>();
		SqliteConnection val = factory.Open();
		try
		{
			EnsureTables(val);
			HashSet<long> hashSet = new HashSet<long>();
			SqliteCommand val2 = val.CreateCommand();
			try
			{
				((DbCommand)(object)val2).CommandText = "SELECT g.guild_id, g.name, lc.name, g.about,\n       COALESCE((SELECT level FROM cn110_guild_npc_r30 n WHERE n.guild_id=g.guild_id AND n.npc='stone'), 1),\n       COALESCE(h.exp, 0),\n       (SELECT COUNT(*) FROM cn110_guild_member_r28 m2 WHERE m2.guild_id=g.guild_id),\n       COALESCE(g.mark, 0), COALESCE(g.tags, 0), g.open,\n       COALESCE(g.join_type, CASE WHEN g.open=1 THEN 0 ELSE 1 END),\n       c.name\nFROM character c\nJOIN cn110_guild_member_r28 m ON m.character_id = c.character_id\nJOIN cn110_guild_r28 g ON g.guild_id = m.guild_id\nJOIN character lc ON lc.character_id = g.leader\nLEFT JOIN cn110_guild_hall_r30 h ON h.guild_id = g.guild_id\nWHERE c.account_id=$a\nORDER BY g.guild_id, c.character_id";
				val2.Parameters.AddWithValue("$a", (object)accountId);
				SqliteDataReader val3 = val2.ExecuteReader();
				try
				{
					while (((DbDataReader)(object)val3).Read())
					{
						long @int = ((DbDataReader)(object)val3).GetInt64(0);
						if (hashSet.Add(@int))
						{
							list.Add(new NativeGuildSearchEntry(@int, ((DbDataReader)(object)val3).GetString(1), ((DbDataReader)(object)val3).GetString(2), ((DbDataReader)(object)val3).GetString(3), Math.Clamp(((DbDataReader)(object)val3).GetInt32(4), 1, 5), ((DbDataReader)(object)val3).GetInt32(5), checked((ushort)Math.Clamp(((DbDataReader)(object)val3).GetInt32(6), 0, 65535)), (uint)((DbDataReader)(object)val3).GetInt64(7), (uint)((DbDataReader)(object)val3).GetInt64(8), ((DbDataReader)(object)val3).GetInt32(9) != 0, (byte)Math.Clamp(((DbDataReader)(object)val3).GetInt32(10), 0, 2)));
						}
						list2.Add(new NativeAccountGuildCharEntry(@int, ((DbDataReader)(object)val3).GetString(11)));
					}
					return (Guilds: list, Characters: list2);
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

	public List<string> ReadTodayAttendanceNames(long guildId)
	{
		List<string> list = new List<string>();
		string text = CurrentDayString();
		SqliteConnection val = factory.Open();
		try
		{
			EnsureTables(val);
			SqliteCommand val2 = val.CreateCommand();
			try
			{
				((DbCommand)(object)val2).CommandText = "SELECT c.name\nFROM cn110_guild_member_r28 m\nJOIN character c ON c.character_id = m.character_id\nWHERE m.guild_id=$g AND m.sign_day=$day\nORDER BY c.character_id";
				val2.Parameters.AddWithValue("$g", (object)guildId);
				val2.Parameters.AddWithValue("$day", (object)text);
				SqliteDataReader val3 = val2.ExecuteReader();
				try
				{
					while (((DbDataReader)(object)val3).Read())
					{
						list.Add(((DbDataReader)(object)val3).GetString(0));
					}
					return list;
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

	public List<NativeGuildRankingSummary> ComputeAllGuildRankings()
	{
		SqliteConnection val = factory.Open();
		try
		{
			SqliteCommand val2 = val.CreateCommand();
			try
			{
				((DbCommand)(object)val2).CommandText = "SELECT EXISTS(SELECT 1 FROM sqlite_master WHERE type='table' AND name='cn110_guild_r28')";
				if (Convert.ToInt32(((DbCommand)(object)val2).ExecuteScalar(), CultureInfo.InvariantCulture) != 1)
				{
					return new List<NativeGuildRankingSummary>();
				}
				EnsureTables(val);
				long num = Math.Max(0L, clock.GetUtcNow().ToUnixTimeSeconds() - 604800);
				string text = CurrentWeekString();
				List<NativeGuildRankingSummary> list = new List<NativeGuildRankingSummary>();
				SqliteCommand val3 = val.CreateCommand();
				try
				{
					((DbCommand)(object)val3).CommandText = "SELECT g.guild_id, g.name, lc.name, COALESCE(g.mark, 0),\n       COUNT(m.character_id) AS member_cnt,\n       SUM(CASE WHEN COALESCE(m.last_login, 0) >= $wk OR m.sign_day <> '' THEN 1 ELSE 0 END) AS active_cnt,\n       COALESCE(SUM(CASE WHEN COALESCE(m.contrib_week, '')='' OR m.contrib_week=$week THEN COALESCE(m.weekly_contrib, 0) ELSE 0 END), 0) AS sum_contrib,\n       COALESCE((SELECT level FROM cn110_guild_npc_r30 n WHERE n.guild_id=g.guild_id AND n.npc='stone'), 1) AS stone_lv,\n       COALESCE(SUM(1 + MIN(50, COALESCE(e.earned_experience, 0) / 1000000)), 0) AS sum_explorer_lv,\n       COALESCE(SUM(c.level), 0) AS sum_char_lv\nFROM cn110_guild_r28 g\nJOIN character lc ON lc.character_id = g.leader\nJOIN cn110_guild_member_r28 m ON m.guild_id = g.guild_id\nJOIN character c ON c.character_id = m.character_id\nLEFT JOIN account_explorer e ON e.account_id = c.account_id\nGROUP BY g.guild_id";
					val3.Parameters.AddWithValue("$wk", (object)num);
					val3.Parameters.AddWithValue("$week", (object)text);
					SqliteDataReader val4 = val3.ExecuteReader();
					try
					{
						while (((DbDataReader)(object)val4).Read())
						{
							long @int = ((DbDataReader)(object)val4).GetInt64(0);
							string guildName = ((DbDataReader)(object)val4).GetString(1);
							string leaderName = ((DbDataReader)(object)val4).GetString(2);
							uint mark = (uint)((DbDataReader)(object)val4).GetInt64(3);
							int num2 = Math.Max(1, ((DbDataReader)(object)val4).GetInt32(4));
							int num3 = Math.Max(1, ((DbDataReader)(object)val4).GetInt32(5));
							long num4 = Math.Max(0L, ((DbDataReader)(object)val4).GetInt64(6));
							int num5 = Math.Clamp(((DbDataReader)(object)val4).GetInt32(7), 1, 5);
							long num6 = Math.Max(1L, ((DbDataReader)(object)val4).GetInt64(8));
							long num7 = Math.Max(1L, ((DbDataReader)(object)val4).GetInt64(9));
							float num8 = Math.Min(100f, (float)num2 * 10f);
							float num9 = Math.Min(90f, (float)num3 * 10f);
							float num10 = Math.Min(1000f, num4);
							float num11 = Math.Min(120f, (float)num5 * 24f);
							float num12 = Math.Min(9450f, (float)num6 * 5f);
							float num13 = Math.Min(7000f, num7);
							float num14 = num8 + num9 + num10 + num11 + num12 + num13;
							list.Add(new NativeGuildRankingSummary(@int, guildName, leaderName, mark, checked((ushort)Math.Min(num2, 65535)), 0, num14, 0, num14, num8, num9, num10, num11, num12, num13));
						}
					}
					finally
					{
						((IDisposable)val4)?.Dispose();
					}
					return (from x in list
						orderby x.CurrentScore descending, x.GuildId
						select x).Select((NativeGuildRankingSummary x, int idx) => x with
					{
						CurrentRank = idx + 1,
						LastMonthRank = idx + 1
					}).ToList();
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

	public (ushort Capacity, List<NativeGuildCargoItem> Items) ReadGuildCargo(long guildId)
	{
		SqliteConnection val = factory.Open();
		checked
		{
			try
			{
				EnsureTables(val);
				ushort item = 56;
				SqliteCommand val2 = val.CreateCommand();
				try
				{
					((DbCommand)(object)val2).CommandText = "SELECT COALESCE(cargo_slots, 56) FROM cn110_guild_r28 WHERE guild_id=$g";
					val2.Parameters.AddWithValue("$g", (object)guildId);
					object obj = ((DbCommand)(object)val2).ExecuteScalar();
					if (obj != null && obj != DBNull.Value)
					{
						item = (ushort)Math.Clamp(Convert.ToInt32(obj, CultureInfo.InvariantCulture), 8, 128);
					}
				}
				finally
				{
					((IDisposable)val2)?.Dispose();
				}
				List<NativeGuildCargoItem> list = new List<NativeGuildCargoItem>();
				SqliteCommand val3 = val.CreateCommand();
				try
				{
					((DbCommand)(object)val3).CommandText = "SELECT slot, item_id, state FROM cn110_guild_storage_item_r152 WHERE guild_id=$g ORDER BY slot";
					val3.Parameters.AddWithValue("$g", (object)guildId);
					SqliteDataReader val4 = val3.ExecuteReader();
					try
					{
						while (((DbDataReader)(object)val4).Read())
						{
							byte[] array = (byte[])((DbDataReader)(object)val4)[2];
							if (array.Length == 212)
							{
								list.Add(new NativeGuildCargoItem((short)((DbDataReader)(object)val4).GetInt32(0), (uint)((DbDataReader)(object)val4).GetInt64(1), array));
							}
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
				return (Capacity: item, Items: list);
			}
			finally
			{
				((IDisposable)val)?.Dispose();
			}
		}
	}

	public List<NativeGuildCargoLog> ReadGuildCargoHistory(long guildId, int limit = 50)
	{
		List<NativeGuildCargoLog> list = new List<NativeGuildCargoLog>();
		SqliteConnection val = factory.Open();
		try
		{
			EnsureTables(val);
			SqliteCommand val2 = val.CreateCommand();
			try
			{
				((DbCommand)(object)val2).CommandText = "SELECT log_id, at, action, character_id, name, item_id, count FROM cn110_guild_storage_log_r152 WHERE guild_id=$g ORDER BY log_id DESC LIMIT $lim";
				val2.Parameters.AddWithValue("$g", (object)guildId);
				val2.Parameters.AddWithValue("$lim", (object)Math.Clamp(limit, 1, 100));
				SqliteDataReader val3 = val2.ExecuteReader();
				try
				{
					while (((DbDataReader)(object)val3).Read())
					{
						list.Add(checked(new NativeGuildCargoLog(((DbDataReader)(object)val3).GetInt64(0), ((DbDataReader)(object)val3).GetInt64(1), ((DbDataReader)(object)val3).GetInt32(2), ((DbDataReader)(object)val3).GetInt64(3), ((DbDataReader)(object)val3).GetString(4), (uint)((DbDataReader)(object)val3).GetInt64(5), (uint)((DbDataReader)(object)val3).GetInt64(6))));
					}
					return list;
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

	private static long? GetGuildIdInTx(SqliteConnection db, SqliteTransaction tx, long characterId)
	{
		SqliteCommand val = db.CreateCommand();
		try
		{
			val.Transaction = tx;
			((DbCommand)(object)val).CommandText = "SELECT guild_id FROM cn110_guild_member_r28 WHERE character_id=$c";
			val.Parameters.AddWithValue("$c", (object)characterId);
			object obj = ((DbCommand)(object)val).ExecuteScalar();
			return (obj == null || obj == DBNull.Value) ? ((long?)null) : new long?(Convert.ToInt64(obj, CultureInfo.InvariantCulture));
		}
		finally
		{
			((IDisposable)val)?.Dispose();
		}
	}

	private static long FindMemberIdByNameInTx(SqliteConnection db, SqliteTransaction tx, long guildId, string name)
	{
		if (string.IsNullOrWhiteSpace(name))
		{
			return 0L;
		}
		SqliteCommand val = db.CreateCommand();
		try
		{
			val.Transaction = tx;
			((DbCommand)(object)val).CommandText = "SELECT m.character_id\nFROM cn110_guild_member_r28 m\nJOIN character c ON c.character_id = m.character_id\nWHERE m.guild_id=$g AND c.name=$n COLLATE NOCASE\nLIMIT 1";
			val.Parameters.AddWithValue("$g", (object)guildId);
			val.Parameters.AddWithValue("$n", (object)name.Trim());
			object obj = ((DbCommand)(object)val).ExecuteScalar();
			return (obj == null || obj == DBNull.Value) ? 0 : Convert.ToInt64(obj, CultureInfo.InvariantCulture);
		}
		finally
		{
			((IDisposable)val)?.Dispose();
		}
	}
}

public enum NativeGuildCreateStatus
{
    Created,
    InvalidCharacter,
    AlreadyInGuild,
    WaitingCooldown,
    NameTaken,
    InsufficientGold
}

public sealed record NativeGuildCreateResult(NativeGuildCreateStatus Status, long GuildId);

public enum NativeGuildJoinStatus
{
    Joined,
    InvalidTarget,
    AlreadyInGuild,
    WaitingCooldown,
    GuildMissing
}

public sealed record NativeGuildRankInfo(int Rank, uint Mask, string Name);

public sealed record NativeGuildNpcState(int NpcId, int Level, long UpgradeFinishTime, long ContractEndTime);

public sealed record NativeGuildBenefitState(int BenefitId, ushort Value, long ExpireAt);

public sealed record NativeGuildMemberInfo(
    long CharacterId,
    string Name,
    byte[] NameBytes,
    byte Level,
    byte Job,
    byte Growth,
    byte Awakening,
    int Rank,
    bool Representative,
    string SignDay,
    byte[] ExplorerNameBytes,
    string Memo = "",
    string Title = "",
    uint WeeklyContrib = 0,
    uint TotalContrib = 0,
    long LastLogin = 0,
    uint GuildCoins = 0,
    uint ExplorerLevel = 1,
    uint Fame = 0);

public sealed record NativeGuildSnapshot(
    long GuildId,
    string Name,
    string Motto,
    string About,
    bool Open,
    long LeaderId,
    string LeaderName,
    int MyRank,
    int HallRank,
    int Exp,
    int Funds,
    int Crystal,
    string TodayDay,
    IReadOnlyList<NativeGuildMemberInfo> Members,
    long CreatedAt = 0,
    uint Mark = 0,
    uint Tags = 0,
    byte JoinType = 1,
    ushort MaxMembers = 300,
    ushort CargoSlots = 56,
    string MyMemberTitle = "",
    uint MyGuildCoins = 0,
    long StatBuffUntil = 0,
    IReadOnlyList<NativeGuildRankInfo>? Ranks = null,
    IReadOnlyList<NativeGuildNpcState>? Npcs = null,
    IReadOnlyList<NativeGuildBenefitState>? GuildBenefits = null,
    IReadOnlyList<NativeGuildBenefitState>? PersonalBenefits = null,
    byte[]? TrainerBuffStates = null,
    uint FlagId = 0,
    uint AuraId = 0,
    uint TodayExp = 0,
    uint Mileage = 0,
    long ExpBuffUntil = 0);

public sealed record NativeGuildJoinRequestInfo(
    long CharacterId,
    string Name,
    byte Job,
    byte Growth,
    byte Awakening,
    byte Level,
    string Message,
    uint Fame,
    long CreatedAt);

public sealed record NativeGuildSearchEntry(
    long GuildId,
    string Name,
    string LeaderName,
    string About,
    int HallRank,
    int Exp,
    ushort MemberCount,
    uint Mark,
    uint Tags,
    bool Open,
    byte JoinType);

public sealed record NativeAccountGuildCharEntry(long GuildId, string CharacterName);

public sealed record NativeGuildRankingSummary(
    long GuildId,
    string GuildName,
    string LeaderName,
    uint Mark,
    ushort MemberCount,
    int CurrentRank,
    float CurrentScore,
    int LastMonthRank,
    float LastMonthScore,
    float MemberCountScore,
    float WeeklyActiveScore,
    float WeeklyContribScore,
    float DungeonProgressScore,
    float ExplorerLevelScore,
    float PvpLevelScore);

public sealed record NativeGuildLeaveResult(
    bool Success,
    ushort ErrorCode,
    bool IsSelfLeave,
    long GuildId,
    string GuildName,
    long TargetCharacterId,
    string TargetName);

public sealed record NativeGuildOpResult(
    bool Success,
    ushort ErrorCode,
    long GuildId = 0,
    long TargetCharacterId = 0,
    string TargetName = "",
    bool BagOrGoldChanged = false);

public sealed record NativeGuildCargoItem(short Slot, uint ItemId, byte[] State);

public sealed record NativeGuildCargoLog(long LogId, long At, int Action, long CharacterId, string Name, uint ItemId, uint Count);

public sealed record NativeGuildEntityIdentity(uint GuildId, string Name, uint Mark, byte Rank);
