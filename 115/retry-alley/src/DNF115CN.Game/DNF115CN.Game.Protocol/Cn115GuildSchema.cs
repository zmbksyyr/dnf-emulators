using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;











public sealed class Cn115GuildSchema(string path)
{
	public const string ModuleName = "guild";

	public const int ModuleVersion = 10;

	public static readonly string[] Tables =
	{
		"guild", "guild_member", "guild_application", "guild_chat", "guild_hall",
		"guild_npc", "character_guild_training", "character_guild_training_loadout", "character_guild_honor", "guild_base_site", "guild_dale_supply", "guild_leave", "guild_point", "guild_rank", "guild_visit",
		"guild_representative", "guild_storage_item", "guild_storage_log", "guild_settings_receipt", "guild_hall_receipt", "guild_notice_receipt",
	};

	public string Path { get; } = path;

	public string ConnectionString { get; } =
		new SqliteConnectionStringBuilder
		{
			DataSource = path,
			Mode = SqliteOpenMode.ReadWriteCreate,
			Cache = SqliteCacheMode.Shared,
			Pooling = true,
		}.ToString();

	public SqliteConnection Open()
	{
		SqliteConnection connection = new SqliteConnection(ConnectionString);
		connection.Open();
		using SqliteCommand pragma = connection.CreateCommand();
		pragma.CommandText = "PRAGMA foreign_keys = ON; PRAGMA journal_mode = WAL; PRAGMA busy_timeout = 5000;";
		pragma.ExecuteNonQuery();
		return connection;
	}

	/// <summary>Read-only connections cannot create a missing DB or change its journal mode.</summary>
	public SqliteConnection OpenReadOnly()
	{
		var builder = new SqliteConnectionStringBuilder(ConnectionString)
		{
			Mode = SqliteOpenMode.ReadOnly,
			Cache = SqliteCacheMode.Private,
		};
		var connection = new SqliteConnection(builder.ToString());
		connection.Open();
		using SqliteCommand pragma = connection.CreateCommand();
		pragma.CommandText = "PRAGMA foreign_keys = ON; PRAGMA query_only = ON; PRAGMA busy_timeout = 5000;";
		pragma.ExecuteNonQuery();
		return connection;
	}

	/// <summary>建库 + 幂等迁移。缺表直接抛，不静默降级。</summary>
	public void EnsureCreated() => EnsureCreated(null, null);

    public void EnsureCreated(Action<string>? boundary, Action<SqliteConnection, SqliteTransaction>? initialize)
	{
		string? directory = System.IO.Path.GetDirectoryName(Path);
		if (!string.IsNullOrEmpty(directory))
		{
			Directory.CreateDirectory(directory);
		}

		using SqliteConnection connection = Open();
		using (var durability = connection.CreateCommand())
		{ durability.CommandText = "PRAGMA synchronous=FULL;"; durability.ExecuteNonQuery(); }
		using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
        boundary?.Invoke("schema-begin");
		using (SqliteCommand create = connection.CreateCommand())
		{
			create.Transaction = transaction;
			create.CommandText = Ddl;
			create.ExecuteNonQuery();
		}

		// A v1 database has no authority for these values. NULL is deliberately
		// different from "accept after approval" / "no inclinations" (both zero).
		var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		using (SqliteCommand info = connection.CreateCommand())
		{
			info.Transaction = transaction;
			info.CommandText = "PRAGMA table_info(guild);";
			using SqliteDataReader reader = info.ExecuteReader();
			while (reader.Read()) columns.Add(reader.GetString(1));
		}
		if (!columns.Contains("join_mode"))
		{
			using SqliteCommand add = connection.CreateCommand();
			add.Transaction = transaction;
			add.CommandText = "ALTER TABLE guild ADD COLUMN join_mode INTEGER CHECK(join_mode IS NULL OR (typeof(join_mode)='integer' AND join_mode IN (0,1)));";
			add.ExecuteNonQuery();
		}
		if (!columns.Contains("inclination_mask"))
		{
			using SqliteCommand add = connection.CreateCommand();
			add.Transaction = transaction;
			add.CommandText = "ALTER TABLE guild ADD COLUMN inclination_mask INTEGER CHECK(inclination_mask IS NULL OR (typeof(inclination_mask)='integer' AND inclination_mask BETWEEN 0 AND 4294967295));";
			add.ExecuteNonQuery();
		}
		// C732 promotion is not the C154 notice. An old database does not tell us
		// either value, so migration must not manufacture an empty/false default.
		if (!columns.Contains("promotion_text"))
		{
			using SqliteCommand add = connection.CreateCommand();
			add.Transaction = transaction;
			add.CommandText = "ALTER TABLE guild ADD COLUMN promotion_text BLOB CHECK(promotion_text IS NULL OR (typeof(promotion_text)='blob' AND length(promotion_text)<=4096));";
			add.ExecuteNonQuery();
		}
		if (!columns.Contains("web_promotion"))
		{
			using SqliteCommand add = connection.CreateCommand();
			add.Transaction = transaction;
			add.CommandText = "ALTER TABLE guild ADD COLUMN web_promotion INTEGER CHECK(web_promotion IS NULL OR (typeof(web_promotion)='integer' AND web_promotion IN (0,1)));";
			add.ExecuteNonQuery();
		}

		MigrateNoticeReceiptPrimaryKey(connection, transaction);

		using (SqliteCommand stamp = connection.CreateCommand())
		{
			stamp.Transaction = transaction;
			stamp.CommandText =
				"INSERT OR IGNORE INTO origin_migration(module,version,applied_at) VALUES($m,$v,$at);";
			stamp.Parameters.AddWithValue("$m", ModuleName);
			stamp.Parameters.AddWithValue("$v", ModuleVersion);
			stamp.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
			stamp.ExecuteNonQuery();
		}

		List<string> missing = new List<string>();
		foreach (string table in Tables)
		{
			using SqliteCommand probe = connection.CreateCommand();
			probe.Transaction = transaction;
			probe.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name=$n;";
			probe.Parameters.AddWithValue("$n", table);
			if (Convert.ToInt64(probe.ExecuteScalar(), CultureInfo.InvariantCulture) == 0L)
			{
				missing.Add(table);
			}
		}

		if (missing.Count != 0)
		{
			throw new InvalidOperationException(
				$"guild schema incomplete, missing: {string.Join(",", missing)}");
		}
        initialize?.Invoke(connection, transaction);
        boundary?.Invoke("schema-before-commit");
		transaction.Commit();
        boundary?.Invoke("schema-after-commit");
	}

	private static void MigrateNoticeReceiptPrimaryKey(SqliteConnection connection,
		SqliteTransaction transaction)
	{
		var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		var primaryKey = new List<(int Order, string Name)>();
		using (SqliteCommand info = connection.CreateCommand())
		{
			info.Transaction = transaction;
			info.CommandText = "PRAGMA table_info(guild_notice_receipt);";
			using SqliteDataReader reader = info.ExecuteReader();
			while (reader.Read())
			{
				string name = reader.GetString(1);
				columns.Add(name);
				int order = reader.GetInt32(5);
				if (order > 0) primaryKey.Add((order, name));
			}
		}

		string[] required = { "account_id", "character_id", "session_digest", "sequence",
			"selection_epoch", "guild_id", "request", "committed_at" };
		if (required.Any(name => !columns.Contains(name)))
			throw new InvalidOperationException("guild_notice_receipt does not match the supported v5 layout");

		string[] actualKey = primaryKey.OrderBy(key => key.Order).Select(key => key.Name).ToArray();
		string[] epochKey = { "account_id", "character_id", "session_digest", "sequence", "selection_epoch" };
		if (actualKey.SequenceEqual(epochKey, StringComparer.OrdinalIgnoreCase)) return;
		if (columns.Count != required.Length)
			throw new InvalidOperationException("guild_notice_receipt contains unsupported columns");

		string[] legacyKey = { "account_id", "character_id", "session_digest", "sequence" };
		if (!actualKey.SequenceEqual(legacyKey, StringComparer.OrdinalIgnoreCase))
			throw new InvalidOperationException("guild_notice_receipt has an unsupported primary key");

		using (SqliteCommand version = connection.CreateCommand())
		{
			version.Transaction = transaction;
			version.CommandText = "SELECT COUNT(*) FROM origin_migration WHERE module=$m AND version=5;";
			version.Parameters.AddWithValue("$m", ModuleName);
			if (Convert.ToInt64(version.ExecuteScalar(), CultureInfo.InvariantCulture) != 1L)
				throw new InvalidOperationException("legacy guild_notice_receipt layout is not stamped as guild v5");
		}

		using (SqliteCommand probe = connection.CreateCommand())
		{
			probe.Transaction = transaction;
			probe.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='guild_notice_receipt_v6';";
			if (Convert.ToInt64(probe.ExecuteScalar(), CultureInfo.InvariantCulture) != 0L)
				throw new InvalidOperationException("guild_notice_receipt_v6 already exists; refusing to replace unknown data");
		}
		int primaryIndexCount = 0;
		using (SqliteCommand indexes = connection.CreateCommand())
		{
			indexes.Transaction = transaction;
			indexes.CommandText = "PRAGMA index_list(guild_notice_receipt);";
			using SqliteDataReader reader = indexes.ExecuteReader();
			while (reader.Read())
			{
				string origin = reader.GetString(3);
				if (!string.Equals(origin, "pk", StringComparison.OrdinalIgnoreCase))
					throw new InvalidOperationException("guild_notice_receipt has custom indexes or unique constraints; refusing a lossy table rebuild");
				primaryIndexCount++;
			}
		}
		if (primaryIndexCount != 1)
			throw new InvalidOperationException("guild_notice_receipt has an unsupported primary index layout");
		using (SqliteCommand triggers = connection.CreateCommand())
		{
			triggers.Transaction = transaction;
			triggers.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE tbl_name='guild_notice_receipt' AND type='trigger';";
			if (Convert.ToInt64(triggers.ExecuteScalar(), CultureInfo.InvariantCulture) != 0L)
				throw new InvalidOperationException("guild_notice_receipt has custom triggers; refusing a lossy table rebuild");
		}

		using (SqliteCommand create = connection.CreateCommand())
		{
			create.Transaction = transaction;
			create.CommandText = """
CREATE TABLE guild_notice_receipt_v6(
    account_id INTEGER NOT NULL CHECK(account_id>0),
    character_id INTEGER NOT NULL CHECK(character_id>0),
    session_digest BLOB NOT NULL CHECK(typeof(session_digest)='blob' AND length(session_digest)=32),
    sequence INTEGER NOT NULL CHECK(sequence BETWEEN 0 AND 65535),
    selection_epoch INTEGER NOT NULL CHECK(selection_epoch>=0),
    guild_id INTEGER NOT NULL CHECK(guild_id BETWEEN 1 AND 2147483647),
    request BLOB NOT NULL CHECK(typeof(request)='blob' AND length(request) BETWEEN 5 AND 259),
    committed_at TEXT NOT NULL,
    PRIMARY KEY(account_id,character_id,session_digest,sequence,selection_epoch));
""";
			create.ExecuteNonQuery();
		}

		long oldCount;
		using (SqliteCommand count = connection.CreateCommand())
		{
			count.Transaction = transaction;
			count.CommandText = "SELECT COUNT(*) FROM guild_notice_receipt;";
			oldCount = Convert.ToInt64(count.ExecuteScalar(), CultureInfo.InvariantCulture);
		}
		using (SqliteCommand copy = connection.CreateCommand())
		{
			copy.Transaction = transaction;
			copy.CommandText = """
INSERT INTO guild_notice_receipt_v6(account_id,character_id,session_digest,sequence,selection_epoch,guild_id,request,committed_at)
SELECT account_id,character_id,session_digest,sequence,selection_epoch,guild_id,request,committed_at
FROM guild_notice_receipt;
""";
			copy.ExecuteNonQuery();
		}
		using (SqliteCommand verify = connection.CreateCommand())
		{
			verify.Transaction = transaction;
			verify.CommandText = "SELECT COUNT(*) FROM guild_notice_receipt_v6;";
			long copiedCount = Convert.ToInt64(verify.ExecuteScalar(), CultureInfo.InvariantCulture);
			if (copiedCount != oldCount)
				throw new InvalidOperationException("guild notice receipt migration row count mismatch");
		}
		using (SqliteCommand replace = connection.CreateCommand())
		{
			replace.Transaction = transaction;
			replace.CommandText = "DROP TABLE guild_notice_receipt; ALTER TABLE guild_notice_receipt_v6 RENAME TO guild_notice_receipt;";
			replace.ExecuteNonQuery();
		}
	}

	/// <summary>
	/// 13 张表 + 2 索引 + 2 触发器 + 迁移账本。
	/// 基础表来源为 <c>work/rebuild/guild/evidence/guild_schema_5617.sql</c>；
	/// v2 追加可空入会方式/倾向字段，旧库通过上方事务迁移保留历史未知值。
	/// </summary>
	public const string Ddl = """
CREATE TABLE IF NOT EXISTS guild(
    guild_id     INTEGER PRIMARY KEY AUTOINCREMENT CHECK(guild_id BETWEEN 1 AND 2147483647),
    name         TEXT NOT NULL COLLATE NOCASE UNIQUE,
    name_bytes   BLOB NOT NULL UNIQUE CHECK(length(name_bytes) BETWEEN 1 AND 14),
    introduction BLOB NOT NULL CHECK(length(introduction) <= 510),
    created_at   TEXT NOT NULL,
    join_mode    INTEGER CHECK(join_mode IS NULL OR (typeof(join_mode)='integer' AND join_mode IN (0,1))),
    inclination_mask INTEGER CHECK(inclination_mask IS NULL OR (typeof(inclination_mask)='integer' AND inclination_mask BETWEEN 0 AND 4294967295)),
    promotion_text BLOB CHECK(promotion_text IS NULL OR (typeof(promotion_text)='blob' AND length(promotion_text)<=4096)),
    web_promotion INTEGER CHECK(web_promotion IS NULL OR (typeof(web_promotion)='integer' AND web_promotion IN (0,1))));

-- A session digest avoids persisting a bearer token. Sequence identity intentionally
-- survives same-character reselection/reconnection within that authenticated session.
-- No guild FK: deleting a guild must not free its already committed replay identity.
CREATE TABLE IF NOT EXISTS guild_settings_receipt(
    account_id INTEGER NOT NULL CHECK(account_id>0),
    character_id INTEGER NOT NULL CHECK(character_id>0),
    session_digest BLOB NOT NULL CHECK(typeof(session_digest)='blob' AND length(session_digest)=32),
    sequence INTEGER NOT NULL CHECK(sequence BETWEEN 0 AND 65535),
    selection_epoch INTEGER NOT NULL CHECK(selection_epoch>=0),
    guild_id INTEGER NOT NULL CHECK(guild_id BETWEEN 1 AND 2147483647),
    request BLOB NOT NULL CHECK(typeof(request)='blob' AND length(request) BETWEEN 14 AND 4110),
    committed_at TEXT NOT NULL,
    PRIMARY KEY(account_id,character_id,session_digest,sequence));

-- C1763 has its own namespace; a hall request must never reuse a C732 receipt.
-- Keep committed identities after a guild is deleted, without storing a bearer token.
CREATE TABLE IF NOT EXISTS guild_hall_receipt(
    account_id INTEGER NOT NULL CHECK(account_id>0),
    character_id INTEGER NOT NULL CHECK(character_id>0),
    session_digest BLOB NOT NULL CHECK(typeof(session_digest)='blob' AND length(session_digest)=32),
    sequence INTEGER NOT NULL CHECK(sequence BETWEEN 0 AND 65535),
    selection_epoch INTEGER NOT NULL CHECK(selection_epoch>=0),
    guild_id INTEGER NOT NULL CHECK(guild_id BETWEEN 1 AND 2147483647),
    request BLOB NOT NULL CHECK(typeof(request)='blob' AND length(request) IN (57,64)),
    committed_at TEXT NOT NULL,
    PRIMARY KEY(account_id,character_id,session_digest,sequence));

-- C154 notice has its own receipt namespace, separate from C732 promotion.
CREATE TABLE IF NOT EXISTS guild_notice_receipt(
    account_id INTEGER NOT NULL CHECK(account_id>0),
    character_id INTEGER NOT NULL CHECK(character_id>0),
    session_digest BLOB NOT NULL CHECK(typeof(session_digest)='blob' AND length(session_digest)=32),
    sequence INTEGER NOT NULL CHECK(sequence BETWEEN 0 AND 65535),
    selection_epoch INTEGER NOT NULL CHECK(selection_epoch>=0),
    guild_id INTEGER NOT NULL CHECK(guild_id BETWEEN 1 AND 2147483647),
    request BLOB NOT NULL CHECK(typeof(request)='blob' AND length(request) BETWEEN 5 AND 259),
    committed_at TEXT NOT NULL,
    PRIMARY KEY(account_id,character_id,session_digest,sequence,selection_epoch));

CREATE TABLE IF NOT EXISTS guild_member(
    character_id INTEGER PRIMARY KEY CHECK(character_id > 0),
    guild_id     INTEGER NOT NULL REFERENCES guild(guild_id) ON DELETE CASCADE,
    rank         INTEGER NOT NULL CHECK(rank BETWEEN 1 AND 5),
    joined_at    TEXT NOT NULL,
    memo         BLOB NOT NULL DEFAULT X'' CHECK(length(memo) <= 40));

CREATE INDEX IF NOT EXISTS guild_member_by_guild ON guild_member(guild_id, joined_at);
CREATE UNIQUE INDEX IF NOT EXISTS guild_single_master ON guild_member(guild_id) WHERE rank = 1;

CREATE TABLE IF NOT EXISTS guild_application(
    character_id INTEGER PRIMARY KEY CHECK(character_id > 0),
    guild_id     INTEGER NOT NULL REFERENCES guild(guild_id) ON DELETE CASCADE,
    message      BLOB NOT NULL CHECK(length(message) <= 120),
    applied_at   TEXT NOT NULL);

CREATE TABLE IF NOT EXISTS guild_chat(
    message_id   INTEGER PRIMARY KEY AUTOINCREMENT,
    guild_id     INTEGER NOT NULL REFERENCES guild(guild_id) ON DELETE CASCADE,
    character_id INTEGER NOT NULL CHECK(character_id > 0),
    name         BLOB NOT NULL CHECK(length(name) BETWEEN 1 AND 30),
    server       INTEGER NOT NULL CHECK(server BETWEEN 0 AND 255),
    text         BLOB NOT NULL CHECK(length(text) BETWEEN 1 AND 255),
    adventure    BLOB NOT NULL DEFAULT X'' CHECK(length(adventure) <= 16),
    created_at   INTEGER NOT NULL);

CREATE TABLE IF NOT EXISTS guild_hall(
    guild_id   INTEGER PRIMARY KEY REFERENCES guild(guild_id) ON DELETE CASCADE,
    experience INTEGER NOT NULL DEFAULT 0 CHECK(experience >= 0),
    fund       INTEGER NOT NULL DEFAULT 0 CHECK(fund BETWEEN 0 AND 4294967295),
    crystal    INTEGER NOT NULL DEFAULT 0 CHECK(crystal BETWEEN 0 AND 4294967295));

CREATE TABLE IF NOT EXISTS guild_npc(
    guild_id     INTEGER NOT NULL REFERENCES guild(guild_id) ON DELETE CASCADE,
    npc_id       INTEGER NOT NULL CHECK(npc_id BETWEEN 1 AND 4294967295),
    level        INTEGER NOT NULL CHECK(level BETWEEN 1 AND 255),
    upgrade_end  INTEGER NOT NULL DEFAULT 0 CHECK(upgrade_end BETWEEN 0 AND 4294967295),
    contract_end INTEGER NOT NULL DEFAULT 0 CHECK(contract_end BETWEEN 0 AND 4294967295),
    PRIMARY KEY(guild_id, npc_id));

CREATE TABLE IF NOT EXISTS character_guild_honor(
    character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,
    used INTEGER NOT NULL CHECK(typeof(used)='integer' AND used BETWEEN 0 AND 2147483647),
    points INTEGER NOT NULL CHECK(typeof(points)='integer' AND points BETWEEN 0 AND 2147483647 AND points<=10*used));

-- A site is a guild asset, not a character buff. Preserve the builder ID when that role leaves.
CREATE TABLE IF NOT EXISTS guild_base_site(
    guild_id INTEGER PRIMARY KEY REFERENCES guild(guild_id) ON DELETE CASCADE,
    level INTEGER NOT NULL CHECK(level=1), builder INTEGER NOT NULL CHECK(builder>0),
    created_at INTEGER NOT NULL CHECK(created_at>0),
    gold INTEGER NOT NULL CHECK(gold=2000000), points INTEGER NOT NULL CHECK(points=6000),
    tickets INTEGER NOT NULL CHECK(tickets=3500));

CREATE TABLE IF NOT EXISTS character_guild_training(
    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
    guild_id INTEGER NOT NULL REFERENCES guild(guild_id) ON DELETE CASCADE,
    category INTEGER NOT NULL CHECK(category BETWEEN 0 AND 3),
    training_id INTEGER NOT NULL CHECK(training_id BETWEEN 5001 AND 5016),
    tier INTEGER NOT NULL CHECK(tier BETWEEN 1 AND 4),
    effect_value INTEGER NOT NULL CHECK(effect_value>0),
    learned_at INTEGER NOT NULL CHECK(learned_at>=0),
    PRIMARY KEY(character_id,guild_id,category));

CREATE TABLE IF NOT EXISTS character_guild_training_loadout(
    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
    guild_id INTEGER NOT NULL REFERENCES guild(guild_id) ON DELETE CASCADE,
    active_mask INTEGER NOT NULL CHECK(typeof(active_mask)='integer' AND active_mask BETWEEN 0 AND 65535),
    PRIMARY KEY(character_id,guild_id));

CREATE TABLE IF NOT EXISTS guild_dale_supply(
    character_id INTEGER NOT NULL,
    run_id TEXT NOT NULL,
    dungeon_id INTEGER NOT NULL CHECK(dungeon_id=400002079),
    guild_id INTEGER CHECK(guild_id IS NULL OR guild_id>0),
    tickets INTEGER NOT NULL CHECK(tickets IN(0,350)),
    honor INTEGER NOT NULL CHECK(honor IN(0,60)),
    outcome TEXT NOT NULL CHECK(outcome IN('dale','guild-victory','inventory-full')),
    PRIMARY KEY(character_id,run_id),
    FOREIGN KEY(character_id,run_id) REFERENCES guild_clear_coin_receipt(character_id,run_id) ON DELETE CASCADE,
    CHECK((outcome='inventory-full' AND tickets=0 AND honor=0)
        OR (outcome='dale' AND guild_id IS NULL AND tickets=350 AND honor=0)
        OR (outcome='guild-victory' AND guild_id IS NOT NULL AND tickets=350 AND honor=60)));

CREATE TABLE IF NOT EXISTS guild_leave(
    character_id INTEGER PRIMARY KEY CHECK(character_id > 0),
    left_at      INTEGER NOT NULL);

CREATE TABLE IF NOT EXISTS guild_point(
    guild_id INTEGER PRIMARY KEY REFERENCES guild(guild_id) ON DELETE CASCADE,
    points   INTEGER NOT NULL CHECK(points BETWEEN 0 AND 2147483647));

CREATE TABLE IF NOT EXISTS guild_rank(
    guild_id INTEGER NOT NULL REFERENCES guild(guild_id) ON DELETE CASCADE,
    rank     INTEGER NOT NULL CHECK(rank BETWEEN 1 AND 5),
    mask     INTEGER CHECK(mask BETWEEN 0 AND 4294967295),
    name     BLOB CHECK(name IS NULL OR length(name) BETWEEN 1 AND 23),
    PRIMARY KEY(guild_id, rank));

CREATE TABLE IF NOT EXISTS guild_visit(
    guild_id     INTEGER NOT NULL REFERENCES guild(guild_id) ON DELETE CASCADE,
    character_id INTEGER NOT NULL CHECK(character_id > 0),
    day          TEXT NOT NULL,
    visited_at   TEXT NOT NULL,
    PRIMARY KEY(guild_id, character_id, day));

CREATE TABLE IF NOT EXISTS guild_representative(
    guild_id     INTEGER NOT NULL REFERENCES guild(guild_id) ON DELETE CASCADE,
    account_id   INTEGER NOT NULL CHECK(account_id > 0),
    character_id INTEGER NOT NULL UNIQUE,
    PRIMARY KEY(guild_id, account_id));

CREATE TABLE IF NOT EXISTS guild_storage_item(
    instance_id   INTEGER PRIMARY KEY,
    guild_id      INTEGER NOT NULL REFERENCES guild(guild_id) ON DELETE CASCADE,
    item_id       INTEGER NOT NULL CHECK(item_id BETWEEN 1 AND 4294967294),
    slot          INTEGER NOT NULL CHECK(slot BETWEEN 0 AND 32767),
    state         BLOB NOT NULL CHECK(length(state) BETWEEN 1 AND 65536),
    sockets       BLOB NOT NULL DEFAULT X'' CHECK(length(sockets) <= 65536),
    auxiliary     BLOB NOT NULL DEFAULT X'' CHECK(length(auxiliary) <= 65536),
    fusion        BLOB NOT NULL DEFAULT X'' CHECK(length(fusion) <= 262144),
    avatar_suffix INTEGER NOT NULL DEFAULT 0,
    UNIQUE(guild_id, slot));

CREATE TABLE IF NOT EXISTS guild_storage_log(
    log_id     INTEGER PRIMARY KEY AUTOINCREMENT,
    guild_id   INTEGER NOT NULL REFERENCES guild(guild_id) ON DELETE CASCADE,
    at         INTEGER NOT NULL,
    action     INTEGER NOT NULL CHECK(action IN (1, 2)),
    name       BLOB NOT NULL CHECK(length(name) BETWEEN 1 AND 64),
    item_id    INTEGER NOT NULL,
    count      INTEGER NOT NULL CHECK(count BETWEEN 1 AND 4294967295));

CREATE TRIGGER IF NOT EXISTS guild_master_departed
AFTER DELETE ON guild_member
WHEN OLD.rank = 1
BEGIN
    UPDATE guild_member SET rank = 1
     WHERE character_id = (SELECT character_id FROM guild_member
                            WHERE guild_id = OLD.guild_id
                            ORDER BY joined_at ASC, character_id ASC
                            LIMIT 1);
END;

CREATE TRIGGER IF NOT EXISTS guild_last_member_departed
AFTER DELETE ON guild_member
WHEN (SELECT COUNT(*) FROM guild_member WHERE guild_id = OLD.guild_id) = 0
BEGIN
    DELETE FROM guild WHERE guild_id = OLD.guild_id;
END;

CREATE TABLE IF NOT EXISTS origin_migration(
    module     TEXT NOT NULL,
    version    INTEGER NOT NULL,
    applied_at TEXT NOT NULL,
    PRIMARY KEY(module, version));
""";
}
