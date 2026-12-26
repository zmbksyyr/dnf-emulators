using System;
using System.IO;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class SqliteBootstrapStore(SqliteConnectionFactory factory) : IBootstrapStore
{
	public const int CurrentVersion = 83;

	public int Migrate()
	{
		string script = ReadSchemaScript();
		using SqliteConnection db = factory.Open();
		// BEGIN IMMEDIATE prevents another writer changing the save between the snapshot
		// and the last DDL. Never commit a schema number without all of its tables.
		using SqliteTransaction tx = db.BeginTransaction(deferred: false);
		bool existing = HasTable(db, "schema_version", tx);
		int version = existing ? ReadVersion(db) : 0;
		if (version > CurrentVersion)
		{
			throw new InvalidOperationException("Database schema is newer than this server");
		}
		if (existing && version < CurrentVersion)
		{
			BackupSave(version);
		}
		using (SqliteCommand cmd = db.CreateCommand())
		{
			cmd.Transaction = tx;
			if (!existing)
			{
				cmd.CommandText = "SELECT EXISTS (SELECT 1 FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%')";
				if (Convert.ToInt32(cmd.ExecuteScalar()) != 0)
				{
					throw new InvalidDataException("Unrecognized save: missing schema_version");
				}
			}
			cmd.CommandText = script;
			cmd.ExecuteNonQuery();
		}
		MigrateBase(db, tx, version);
		MigrateExpanded(db, tx, version);
		EnsureExpandedTables(db, tx);
		if (ReadVersion(db) != CurrentVersion)
		{
			throw new InvalidDataException("Incomplete save migration");
		}
		tx.Commit();

		Cn110EconomicWireReplayR130.ConfigureScoped(factory);
		Cn110CharacterLifecycleReplayR143.ConfigureScoped(factory);
		Cn110SkillWireReplayR139.ConfigureScoped(factory);
		Cn110SkillAtomicReplayR140.ConfigureScoped(factory);
		return CurrentVersion;
	}

	private void BackupSave(int version)
	{
		// A separate reader sees committed WAL frames. SQLite backup cannot use the
		// writer connection itself while its transaction is open.
		string directory = Path.Combine(Path.GetDirectoryName(factory.DatabasePath)!, "backups");
		Directory.CreateDirectory(directory);
		string backup = Path.Combine(directory, $"before-expanded-v{version}-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.db");
		string temporary = backup + ".partial";
		using var source = new SqliteConnection(new SqliteConnectionStringBuilder
		{
			DataSource = factory.DatabasePath, Mode = SqliteOpenMode.ReadOnly, Cache = SqliteCacheMode.Private, Pooling = false
		}.ToString());
		source.Open();
		try
		{
			using (var destination = new SqliteConnection(new SqliteConnectionStringBuilder
			{
				DataSource = temporary, Pooling = false
			}.ToString()))
			{
				destination.Open();
				source.BackupDatabase(destination);
				if (ReadVersion(destination) != version)
				{
					throw new InvalidDataException("Save backup version mismatch");
				}
			}
			File.Move(temporary, backup);
		}
		catch
		{
			File.Delete(temporary);
			throw;
		}
	}

	// Same 1.0.3 migrations through v72, using the caller's transaction.
	private static void MigrateBase(SqliteConnection sqliteConnection, SqliteTransaction sqliteTransaction, int num)
	{
		if (num < 2)
		{
			using SqliteCommand sqliteCommand2 = sqliteConnection.CreateCommand();
			sqliteCommand2.Transaction = sqliteTransaction;
			sqliteCommand2.CommandText = "CREATE TABLE character (\r\n    character_id INTEGER PRIMARY KEY AUTOINCREMENT CHECK(character_id BETWEEN 1 AND 65535),\r\n    account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,\r\n    slot INTEGER NOT NULL CHECK(slot >= 0 AND slot < 1024),\r\n    name TEXT NOT NULL COLLATE NOCASE UNIQUE,\r\n    name_bytes BLOB NOT NULL CHECK(length(name_bytes) BETWEEN 1 AND 12),\r\n    job INTEGER NOT NULL CHECK(job BETWEEN 0 AND 255),\r\n    growth INTEGER NOT NULL CHECK(growth BETWEEN 0 AND 255),\r\n    level INTEGER NOT NULL DEFAULT 1 CHECK(level BETWEEN 1 AND 255),\r\n    created_at TEXT NOT NULL,\r\n    UNIQUE(account_id, slot)\r\n);";
			sqliteCommand2.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 2, sqliteTransaction);
		}
		if (num < 3)
		{
			using SqliteCommand sqliteCommand3 = sqliteConnection.CreateCommand();
			sqliteCommand3.Transaction = sqliteTransaction;
			sqliteCommand3.CommandText = "ALTER TABLE character ADD COLUMN experience INTEGER NOT NULL DEFAULT 0 CHECK(experience >= 0);\r\nALTER TABLE character ADD COLUMN tutorial_completed INTEGER NOT NULL DEFAULT 0 CHECK(tutorial_completed IN (0,1));\r\nCREATE TABLE character_reward (\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    event_key TEXT NOT NULL,\r\n    experience INTEGER NOT NULL CHECK(experience >= 0),\r\n    PRIMARY KEY(character_id,event_key)\r\n);\r\nCREATE TABLE character_quest (\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    quest_id INTEGER NOT NULL CHECK(quest_id BETWEEN 1 AND 65534),\r\n    remaining INTEGER NOT NULL CHECK(remaining >= 0),\r\n    PRIMARY KEY(character_id,quest_id)\r\n);";
			sqliteCommand3.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 3, sqliteTransaction);
		}
		if (num < 4)
		{
			using SqliteCommand sqliteCommand4 = sqliteConnection.CreateCommand();
			sqliteCommand4.Transaction = sqliteTransaction;
			sqliteCommand4.CommandText = "CREATE TABLE character_finished_quest (\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    quest_id INTEGER NOT NULL CHECK(quest_id BETWEEN 1 AND 65534),\r\n    response BLOB NOT NULL,\r\n    PRIMARY KEY(character_id,quest_id)\r\n);\r\nCREATE TABLE character_quest_reward (\r\n    character_id INTEGER NOT NULL,\r\n    quest_id INTEGER NOT NULL,\r\n    ordinal INTEGER NOT NULL,\r\n    item_id INTEGER NOT NULL,\r\n    state BLOB NOT NULL CHECK(length(state)=13),\r\n    PRIMARY KEY(character_id,quest_id,ordinal),\r\n    FOREIGN KEY(character_id,quest_id) REFERENCES character_finished_quest(character_id,quest_id) ON DELETE CASCADE\r\n);";
			sqliteCommand4.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 4, sqliteTransaction);
		}
		if (num < 5)
		{
			using SqliteCommand sqliteCommand5 = sqliteConnection.CreateCommand();
			sqliteCommand5.Transaction = sqliteTransaction;
			sqliteCommand5.CommandText = "CREATE TABLE character_item (\r\n    instance_id INTEGER PRIMARY KEY AUTOINCREMENT,\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    grant_key TEXT NOT NULL,\r\n    item_id INTEGER NOT NULL CHECK(item_id BETWEEN 1 AND 4294967294),\r\n    space INTEGER NOT NULL CHECK(space BETWEEN 0 AND 255),\r\n    slot INTEGER NOT NULL CHECK(slot BETWEEN 0 AND 32767),\r\n    state BLOB NOT NULL,\r\n    sockets BLOB NOT NULL,\r\n    auxiliary BLOB NOT NULL,\r\n    UNIQUE(character_id,space,slot),\r\n    UNIQUE(character_id,grant_key)\r\n);";
			sqliteCommand5.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 5, sqliteTransaction);
		}
		if (num < 6)
		{
			using SqliteCommand sqliteCommand6 = sqliteConnection.CreateCommand();
			sqliteCommand6.Transaction = sqliteTransaction;
			sqliteCommand6.CommandText = "CREATE TABLE character_item_appearance (\r\n    base_instance INTEGER PRIMARY KEY REFERENCES character_item(instance_id) ON DELETE CASCADE,\r\n    look_instance INTEGER NOT NULL UNIQUE REFERENCES character_item(instance_id) ON DELETE CASCADE,\r\n    CHECK(base_instance <> look_instance)\r\n);";
			sqliteCommand6.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 6, sqliteTransaction);
		}
		if (num < 7)
		{
			using SqliteCommand sqliteCommand7 = sqliteConnection.CreateCommand();
			sqliteCommand7.Transaction = sqliteTransaction;
			sqliteCommand7.CommandText = "CREATE TABLE character_wallet (\r\n    character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,\r\n    gold INTEGER NOT NULL CHECK(typeof(gold)='integer' AND gold BETWEEN 0 AND 4294967295)\r\n);";
			sqliteCommand7.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 7, sqliteTransaction);
		}
		if (num < 8)
		{
			using SqliteCommand sqliteCommand8 = sqliteConnection.CreateCommand();
			sqliteCommand8.Transaction = sqliteTransaction;
			sqliteCommand8.CommandText = "CREATE TABLE character_inventory_grant (\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    grant_key TEXT NOT NULL,\r\n    PRIMARY KEY(character_id,grant_key)\r\n);";
			sqliteCommand8.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 8, sqliteTransaction);
		}
		if (num < 9)
		{
			using SqliteCommand sqliteCommand9 = sqliteConnection.CreateCommand();
			sqliteCommand9.Transaction = sqliteTransaction;
			sqliteCommand9.CommandText = "CREATE TABLE character_quest_event (\r\n    character_id INTEGER NOT NULL,\r\n    quest_id INTEGER NOT NULL,\r\n    event_key TEXT NOT NULL,\r\n    PRIMARY KEY(character_id,quest_id,event_key),\r\n    FOREIGN KEY(character_id,quest_id) REFERENCES character_quest(character_id,quest_id) ON DELETE CASCADE\r\n);";
			sqliteCommand9.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 9, sqliteTransaction);
		}
		if (num < 10)
		{
			using SqliteCommand sqliteCommand10 = sqliteConnection.CreateCommand();
			sqliteCommand10.Transaction = sqliteTransaction;
			sqliteCommand10.CommandText = "CREATE TABLE character_dungeon_run (\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    run_id TEXT NOT NULL,\r\n    dungeon_id INTEGER NOT NULL,\r\n    experience INTEGER NOT NULL CHECK(experience>=0),\r\n    PRIMARY KEY(character_id,run_id)\r\n);";
			sqliteCommand10.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 10, sqliteTransaction);
		}
		if (num < 11)
		{
			using SqliteCommand sqliteCommand11 = sqliteConnection.CreateCommand();
			sqliteCommand11.Transaction = sqliteTransaction;
			sqliteCommand11.CommandText = "CREATE TABLE account_cash (\r\n    account_id INTEGER PRIMARY KEY REFERENCES account(account_id) ON DELETE CASCADE,\r\n    balance INTEGER NOT NULL CHECK(typeof(balance)='integer' AND balance BETWEEN 0 AND 2147483647)\r\n);\r\nCREATE TABLE account_cash_receipt (\r\n    account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,\r\n    operation_key TEXT NOT NULL,\r\n    fingerprint TEXT NOT NULL,\r\n    delta INTEGER NOT NULL,\r\n    balance_after INTEGER NOT NULL,\r\n    created_at TEXT NOT NULL,\r\n    PRIMARY KEY(account_id,operation_key)\r\n);\r\nCREATE TABLE character_item_use (\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    operation_key TEXT NOT NULL,\r\n    request_hash BLOB NOT NULL,\r\n    response BLOB NOT NULL,\r\n    PRIMARY KEY(character_id,operation_key)\r\n);";
			sqliteCommand11.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 11, sqliteTransaction);
		}
		if (num < 12)
		{
			using SqliteCommand sqliteCommand12 = sqliteConnection.CreateCommand();
			sqliteCommand12.Transaction = sqliteTransaction;
			sqliteCommand12.CommandText = "CREATE TABLE character_item_cooldown (\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    cooldown_key TEXT NOT NULL,\r\n    until_ms INTEGER NOT NULL CHECK(until_ms >= 0),\r\n    PRIMARY KEY(character_id,cooldown_key)\r\n);\r\nCREATE TABLE shop_purchase_limit (\r\n    account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,\r\n    scope_character INTEGER NOT NULL,\r\n    commodity INTEGER NOT NULL,\r\n    window_key TEXT NOT NULL,\r\n    quantity INTEGER NOT NULL CHECK(quantity >= 0),\r\n    PRIMARY KEY(account_id,scope_character,commodity,window_key)\r\n);";
			sqliteCommand12.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 12, sqliteTransaction);
		}
		if (num < 13)
		{
			using SqliteCommand sqliteCommand13 = sqliteConnection.CreateCommand();
			sqliteCommand13.Transaction = sqliteTransaction;
			sqliteCommand13.CommandText = "CREATE TABLE account_premium (\r\n    account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,\r\n    premium_type INTEGER NOT NULL CHECK(premium_type BETWEEN 1 AND 255),\r\n    until_seconds INTEGER NOT NULL CHECK(until_seconds >= 0),\r\n    PRIMARY KEY(account_id,premium_type)\r\n);";
			sqliteCommand13.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 13, sqliteTransaction);
		}
		if (num < 14)
		{
			using SqliteCommand sqliteCommand14 = sqliteConnection.CreateCommand();
			sqliteCommand14.Transaction = sqliteTransaction;
			sqliteCommand14.CommandText = "CREATE TABLE character_inventory_capacity(character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE, expansion INTEGER NOT NULL CHECK(expansion IN (0,8,16,24)))";
			sqliteCommand14.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 14, sqliteTransaction);
		}
		if (num < 15)
		{
			using SqliteCommand sqliteCommand15 = sqliteConnection.CreateCommand();
			sqliteCommand15.Transaction = sqliteTransaction;
			sqliteCommand15.CommandText = "CREATE TABLE account_material(account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,\r\n    item_id INTEGER NOT NULL, count INTEGER NOT NULL CHECK(count BETWEEN 0 AND 2147483647),\r\n    PRIMARY KEY(account_id,item_id));\r\nCREATE TABLE account_material_source(character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    grant_key TEXT NOT NULL, item_id INTEGER NOT NULL, PRIMARY KEY(character_id,grant_key));";
			sqliteCommand15.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 15, sqliteTransaction);
		}
		if (num < 16)
		{
			using SqliteCommand sqliteCommand16 = sqliteConnection.CreateCommand();
			sqliteCommand16.Transaction = sqliteTransaction;
			sqliteCommand16.CommandText = "CREATE TABLE gm_mail_request(request_id TEXT PRIMARY KEY, fingerprint TEXT NOT NULL,\r\n    character_id INTEGER NOT NULL, created_at INTEGER NOT NULL);\r\nCREATE TABLE character_mail(mail_id INTEGER PRIMARY KEY AUTOINCREMENT,\r\n    request_id TEXT NOT NULL REFERENCES gm_mail_request(request_id),\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    item_id INTEGER NOT NULL, quantity INTEGER NOT NULL CHECK(quantity > 0),\r\n    state BLOB NOT NULL CHECK(length(state)=212), sockets BLOB NOT NULL, auxiliary BLOB NOT NULL,\r\n    sender TEXT NOT NULL, created_at INTEGER NOT NULL, expires_at INTEGER NOT NULL,\r\n    status INTEGER NOT NULL DEFAULT 0 CHECK(status IN (0,1,2)), claimed_at INTEGER);\r\nCREATE INDEX character_mail_owner ON character_mail(character_id,status,mail_id);";
			sqliteCommand16.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 16, sqliteTransaction);
		}
		if (num < 17)
		{
			using SqliteCommand sqliteCommand17 = sqliteConnection.CreateCommand();
			sqliteCommand17.Transaction = sqliteTransaction;
			sqliteCommand17.CommandText = "CREATE TABLE character_star_emblem(\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    star_group INTEGER NOT NULL CHECK(star_group BETWEEN 0 AND 6),\r\n    star_slot INTEGER NOT NULL CHECK(star_slot >= 0 AND star_slot < CASE\r\n        WHEN star_group < 4 THEN 4 WHEN star_group=4 THEN 6 ELSE 2 END),\r\n    item_id INTEGER NOT NULL CHECK(item_id > 0 AND item_id < 4294967295),\r\n    state BLOB NOT NULL CHECK(length(state)=212),\r\n    PRIMARY KEY(character_id,star_group,star_slot));";
			sqliteCommand17.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 17, sqliteTransaction);
		}
		if (num < 18)
		{
			using SqliteCommand sqliteCommand18 = sqliteConnection.CreateCommand();
			sqliteCommand18.Transaction = sqliteTransaction;
			sqliteCommand18.CommandText = "CREATE TABLE character_skill_slot(\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    page INTEGER NOT NULL CHECK(page BETWEEN 0 AND 1),\r\n    slot INTEGER NOT NULL CHECK(slot BETWEEN 0 AND 255),\r\n    skill_id INTEGER NOT NULL CHECK(skill_id BETWEEN 1 AND 65535),\r\n    PRIMARY KEY(character_id,page,slot), UNIQUE(character_id,page,skill_id));";
			sqliteCommand18.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 18, sqliteTransaction);
		}
		if (num < 19)
		{
			using SqliteCommand sqliteCommand19 = sqliteConnection.CreateCommand();
			sqliteCommand19.Transaction = sqliteTransaction;
			sqliteCommand19.CommandText = "CREATE TABLE character_skill_state(character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE, state TEXT NOT NULL)";
			sqliteCommand19.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 19, sqliteTransaction);
		}
		if (num < 20)
		{
			using SqliteCommand sqliteCommand20 = sqliteConnection.CreateCommand();
			sqliteCommand20.Transaction = sqliteTransaction;
			sqliteCommand20.CommandText = "ALTER TABLE character ADD COLUMN awakening INTEGER NOT NULL DEFAULT 0 CHECK(awakening BETWEEN 0 AND 3)";
			sqliteCommand20.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 20, sqliteTransaction);
		}
		if (num < 21)
		{
			using SqliteCommand sqliteCommand21 = sqliteConnection.CreateCommand();
			sqliteCommand21.Transaction = sqliteTransaction;
			sqliteCommand21.CommandText = "CREATE TABLE account_client_setting(\r\n    account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,\r\n    setting_key INTEGER NOT NULL CHECK(setting_key BETWEEN 0 AND 65535),\r\n    setting_value INTEGER NOT NULL CHECK(setting_value BETWEEN 0 AND 65535),\r\n    PRIMARY KEY(account_id,setting_key));";
			sqliteCommand21.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 21, sqliteTransaction);
		}
		if (num < 22)
		{
			using SqliteCommand sqliteCommand22 = sqliteConnection.CreateCommand();
			sqliteCommand22.Transaction = sqliteTransaction;
			sqliteCommand22.CommandText = "CREATE TABLE character_tutorial_flag(character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE, flag_index INTEGER NOT NULL CHECK(flag_index BETWEEN 0 AND 101), PRIMARY KEY(character_id,flag_index))";
			sqliteCommand22.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 22, sqliteTransaction);
		}
		if (num < 23)
		{
			using SqliteCommand sqliteCommand23 = sqliteConnection.CreateCommand();
			sqliteCommand23.Transaction = sqliteTransaction;
			sqliteCommand23.CommandText = "CREATE TABLE character_ui_guide(character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE, guide_index INTEGER NOT NULL CHECK(guide_index BETWEEN 0 AND 127), PRIMARY KEY(character_id,guide_index))";
			sqliteCommand23.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 23, sqliteTransaction);
		}
		if (num < 24)
		{
			using SqliteCommand sqliteCommand24 = sqliteConnection.CreateCommand();
			sqliteCommand24.Transaction = sqliteTransaction;
			(string, string)[] array = new (string, string)[5]
			{
				("town_id", "INTEGER NOT NULL DEFAULT 38 CHECK(town_id BETWEEN 1 AND 4294967294)"),
				("area_id", "INTEGER NOT NULL DEFAULT 0 CHECK(area_id BETWEEN 0 AND 4294967294)"),
				("town_x", "INTEGER NOT NULL DEFAULT 1677 CHECK(town_x BETWEEN 0 AND 65535)"),
				("town_y", "INTEGER NOT NULL DEFAULT 222 CHECK(town_y BETWEEN 0 AND 65535)"),
				("town_state", "INTEGER NOT NULL DEFAULT 5 CHECK(town_state BETWEEN 0 AND 255)")
			};
			for (int i = 0; i < array.Length; i++)
			{
				var (text, text2) = array[i];
				if (!HasColumn(sqliteConnection, "character", text, sqliteTransaction))
				{
					sqliteCommand24.CommandText = "ALTER TABLE character ADD COLUMN " + text + " " + text2;
					sqliteCommand24.ExecuteNonQuery();
				}
			}
			WriteVersion(sqliteConnection, 24, sqliteTransaction);
		}
		if (num < 25)
		{
			using SqliteCommand sqliteCommand25 = sqliteConnection.CreateCommand();
			sqliteCommand25.Transaction = sqliteTransaction;
			if (!HasColumn(sqliteConnection, "character", "equipment_slot_flags", sqliteTransaction))
			{
				sqliteCommand25.CommandText = "ALTER TABLE character ADD COLUMN equipment_slot_flags INTEGER NOT NULL DEFAULT 0 CHECK(equipment_slot_flags BETWEEN 0 AND 255)";
				sqliteCommand25.ExecuteNonQuery();
			}
			WriteVersion(sqliteConnection, 25, sqliteTransaction);
		}
		if (num < 26)
		{
			using SqliteCommand sqliteCommand26 = sqliteConnection.CreateCommand();
			sqliteCommand26.Transaction = sqliteTransaction;
			sqliteCommand26.CommandText = "CREATE TABLE IF NOT EXISTS character_armory_state(\r\n    character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,\r\n    initialized INTEGER NOT NULL CHECK(initialized=1));\r\nCREATE TABLE IF NOT EXISTS character_armory_item(\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    item_id INTEGER NOT NULL CHECK(item_id BETWEEN 1 AND 2147483647),\r\n    quantity INTEGER NOT NULL CHECK(quantity BETWEEN 0 AND 2147483647),\r\n    PRIMARY KEY(character_id,item_id));";
			sqliteCommand26.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 26, sqliteTransaction);
		}
		if (num < 27)
		{
			using SqliteCommand sqliteCommand27 = sqliteConnection.CreateCommand();
			sqliteCommand27.Transaction = sqliteTransaction;
			sqliteCommand27.CommandText = "CREATE TABLE character_gm_bonus(character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,\r\n    sp INTEGER NOT NULL DEFAULT 0 CHECK(sp BETWEEN 0 AND 65535),\r\n    customization INTEGER NOT NULL DEFAULT 0 CHECK(customization BETWEEN 0 AND 5));\r\nALTER TABLE character_mail ADD COLUMN deleted_at INTEGER;\r\nCREATE TABLE gm_operation(request_id TEXT PRIMARY KEY,account_id INTEGER NOT NULL,character_id INTEGER NOT NULL,\r\n    action TEXT NOT NULL,fingerprint TEXT NOT NULL,before_revision TEXT NOT NULL,after_revision TEXT NOT NULL,\r\n    response TEXT NOT NULL,before_state TEXT NOT NULL,created_at INTEGER NOT NULL);";
			sqliteCommand27.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 27, sqliteTransaction);
		}
		if (num < 28)
		{
			using SqliteCommand sqliteCommand28 = sqliteConnection.CreateCommand();
			sqliteCommand28.Transaction = sqliteTransaction;
			sqliteCommand28.CommandText = "CREATE TABLE character_read_synopsis(\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    synopsis_index INTEGER NOT NULL CHECK(synopsis_index >= 0),\r\n    PRIMARY KEY(character_id,synopsis_index));";
			sqliteCommand28.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 28, sqliteTransaction);
		}
		if (num < 29)
		{
			using SqliteCommand sqliteCommand29 = sqliteConnection.CreateCommand();
			sqliteCommand29.Transaction = sqliteTransaction;
			sqliteCommand29.CommandText = "CREATE TABLE character_adventure_state(\r\n    character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,\r\n    run_id TEXT NOT NULL CHECK(length(run_id) BETWEEN 1 AND 64),\r\n    revision INTEGER NOT NULL CHECK(revision>=0),\r\n    payload BLOB NOT NULL CHECK(length(payload) BETWEEN 1 AND 2097152),\r\n    closed INTEGER NOT NULL CHECK(closed IN(0,1)));";
			sqliteCommand29.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 29, sqliteTransaction);
		}
		if (num < 30)
		{
			using SqliteCommand sqliteCommand30 = sqliteConnection.CreateCommand();
			sqliteCommand30.Transaction = sqliteTransaction;
			sqliteCommand30.CommandText = "CREATE TABLE character_story_digest(\r\n    character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,\r\n    last_level INTEGER NOT NULL CHECK(last_level BETWEEN 1 AND 255),\r\n    updated_at INTEGER NOT NULL);";
			sqliteCommand30.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 30, sqliteTransaction);
		}
		if (num < 31)
		{
			using SqliteCommand sqliteCommand31 = sqliteConnection.CreateCommand();
			sqliteCommand31.Transaction = sqliteTransaction;
			sqliteCommand31.CommandText = "CREATE TABLE shop_purchase_gift(\r\n    account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,\r\n    event_key TEXT NOT NULL, operation_key TEXT NOT NULL, character_id INTEGER NOT NULL,\r\n    commodity INTEGER NOT NULL CHECK(commodity>0), quantity INTEGER NOT NULL CHECK(quantity>0),\r\n    count_before INTEGER NOT NULL CHECK(count_before>=0),\r\n    count_after INTEGER NOT NULL CHECK(count_after=count_before+quantity), created_at INTEGER NOT NULL, evidence TEXT NOT NULL,\r\n    PRIMARY KEY(account_id,event_key,operation_key),\r\n    FOREIGN KEY(account_id,operation_key) REFERENCES account_cash_receipt(account_id,operation_key)\r\n        ON DELETE CASCADE DEFERRABLE INITIALLY DEFERRED\r\n);";
			sqliteCommand31.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 31, sqliteTransaction);
		}
		if (num < 32)
		{
			SqliteExplorerSchema.Apply(sqliteConnection, sqliteTransaction);
			WriteVersion(sqliteConnection, 32, sqliteTransaction);
		}
		if (num < 33)
		{
			using SqliteCommand sqliteCommand32 = sqliteConnection.CreateCommand();
			sqliteCommand32.Transaction = sqliteTransaction;
			sqliteCommand32.CommandText = "CREATE TABLE character_quest_answer(\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    quest_id INTEGER NOT NULL CHECK(quest_id BETWEEN 1 AND 65534),\r\n    answer INTEGER NOT NULL CHECK(answer BETWEEN 0 AND 255),\r\n    PRIMARY KEY(character_id,quest_id));";
			sqliteCommand32.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 33, sqliteTransaction);
		}
		if (num < 34)
		{
			SqliteStorageSchema.Apply(sqliteConnection, sqliteTransaction);
			WriteVersion(sqliteConnection, 34, sqliteTransaction);
		}
		if (num < 35)
		{
			SqliteSkinStore.Migrate(sqliteConnection, sqliteTransaction);
			WriteVersion(sqliteConnection, 35, sqliteTransaction);
		}
		if (num < 36)
		{
			SqliteHotkeyStore.Migrate(sqliteConnection, sqliteTransaction);
			WriteVersion(sqliteConnection, 36, sqliteTransaction);
		}
		if (num < 37)
		{
			SqliteSkinStore.MigrateCutscenes(sqliteConnection, sqliteTransaction);
			WriteVersion(sqliteConnection, 37, sqliteTransaction);
		}
		if (num < 38)
		{
			using SqliteCommand sqliteCommand33 = sqliteConnection.CreateCommand();
			sqliteCommand33.Transaction = sqliteTransaction;
			sqliteCommand33.CommandText = "CREATE TABLE character_option_collection(\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    part INTEGER NOT NULL CHECK(part BETWEEN 14 AND 25 AND part<>24),\r\n    option_id INTEGER NOT NULL CHECK(option_id BETWEEN 1 AND 65535),\r\n    quantity INTEGER NOT NULL CHECK(quantity BETWEEN 0 AND 2147483647),\r\n    PRIMARY KEY(character_id,part,option_id));";
			sqliteCommand33.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 38, sqliteTransaction);
		}
		if (num < 39)
		{
			using SqliteCommand sqliteCommand34 = sqliteConnection.CreateCommand();
			sqliteCommand34.Transaction = sqliteTransaction;
			sqliteCommand34.CommandText = "ALTER TABLE character_item ADD COLUMN fusion BLOB NOT NULL DEFAULT X'' CHECK(length(fusion)<=262144);\r\nALTER TABLE account_storage_item ADD COLUMN fusion BLOB NOT NULL DEFAULT X'' CHECK(length(fusion)<=262144);\r\nALTER TABLE character_mail ADD COLUMN fusion BLOB NOT NULL DEFAULT X'' CHECK(length(fusion)<=262144);";
			sqliteCommand34.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 39, sqliteTransaction);
		}
		if (num < 40)
		{
			SqliteSpecialDungeonStore.Migrate(sqliteConnection, sqliteTransaction);
			WriteVersion(sqliteConnection, 40, sqliteTransaction);
		}
		if (num < 41)
		{
			SqliteFatigueStore.Migrate(sqliteConnection, sqliteTransaction);
			WriteVersion(sqliteConnection, 41, sqliteTransaction);
		}
		if (num < 42)
		{
			SqliteSpecialDungeonStore.MigrateAccountUsage(sqliteConnection, sqliteTransaction);
			WriteVersion(sqliteConnection, 42, sqliteTransaction);
		}
		if (num < 43)
		{
			SqliteDungeonGuideStore.Migrate(sqliteConnection, sqliteTransaction);
			WriteVersion(sqliteConnection, 43, sqliteTransaction);
		}
		if (num < 44)
		{
			SqliteSpecialDungeonBindings.Migrate(sqliteConnection, sqliteTransaction);
			WriteVersion(sqliteConnection, 44, sqliteTransaction);
		}
		if (num < 45)
		{
			SqliteClientSettingsStore.Migrate(sqliteConnection, sqliteTransaction);
			WriteVersion(sqliteConnection, 45, sqliteTransaction);
		}
		if (num < 46)
		{
			SqliteRubyCurseStore.Migrate(sqliteConnection, sqliteTransaction);
			WriteVersion(sqliteConnection, 46, sqliteTransaction);
		}
		if (num < 47)
		{
			SqliteWatcherGaugeStore.Migrate(sqliteConnection, sqliteTransaction);
			WriteVersion(sqliteConnection, 47, sqliteTransaction);
		}
		if (num < 48)
		{
			SqliteArbitratorProgressStore.Migrate(sqliteConnection, sqliteTransaction);
			WriteVersion(sqliteConnection, 48, sqliteTransaction);
		}
		if (num < 49)
		{
			SqliteDazzlementStore.Migrate(sqliteConnection, sqliteTransaction);
			WriteVersion(sqliteConnection, 49, sqliteTransaction);
		}
		if (num < 50)
		{
			SqliteAsrahanLibraryProgressStore.Migrate(sqliteConnection, sqliteTransaction);
			WriteVersion(sqliteConnection, 50, sqliteTransaction);
		}
		if (num < 51)
		{
			SqliteArbitratorEntitlementStore.Migrate(sqliteConnection, sqliteTransaction);
			WriteVersion(sqliteConnection, 51, sqliteTransaction);
		}
		if (num < 52)
		{
			SqliteDungeonUsageStore.Migrate(sqliteConnection, sqliteTransaction);
			WriteVersion(sqliteConnection, 52, sqliteTransaction);
		}
		if (num < 53)
		{
			using SqliteCommand sqliteCommand35 = sqliteConnection.CreateCommand();
			sqliteCommand35.Transaction = sqliteTransaction;
			sqliteCommand35.CommandText = "CREATE TABLE character_previous_village(\r\n    character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,\r\n    town_id INTEGER NOT NULL, area_id INTEGER NOT NULL,\r\n    x INTEGER NOT NULL, y INTEGER NOT NULL, state INTEGER NOT NULL);";
			sqliteCommand35.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 53, sqliteTransaction);
		}
		if (num < 54)
		{
			SqliteNpcFavorStore.Migrate(sqliteConnection, sqliteTransaction);
			WriteVersion(sqliteConnection, 54, sqliteTransaction);
		}
		if (num < 55)
		{
			SqliteCubeContractStore.Migrate(sqliteConnection, sqliteTransaction);
			WriteVersion(sqliteConnection, 55, sqliteTransaction);
		}
		if (num < 56)
		{
			SqliteCreatureStore.Migrate(sqliteConnection, sqliteTransaction);
			WriteVersion(sqliteConnection, 56, sqliteTransaction);
		}
		if (num < 57)
		{
			SqliteOathSelectionStore.Migrate(sqliteConnection, sqliteTransaction);
			WriteVersion(sqliteConnection, 57, sqliteTransaction);
		}
		if (num < 58)
		{
			SqliteBuffSwapStore.Migrate(sqliteConnection, sqliteTransaction);
			WriteVersion(sqliteConnection, 58, sqliteTransaction);
		}
		if (num < 59)
		{
			SqliteAccountCommonItemStore.Migrate(sqliteConnection, sqliteTransaction, 45);
			WriteVersion(sqliteConnection, 59, sqliteTransaction);
		}
		if (num < 60)
		{
			SqliteEmblemUpgradeStore.Migrate(sqliteConnection, sqliteTransaction);
			WriteVersion(sqliteConnection, 60, sqliteTransaction);
		}
		if (num < 61)
		{
			SqliteCharacterOptionStore.Migrate(sqliteConnection, sqliteTransaction);
			WriteVersion(sqliteConnection, 61, sqliteTransaction);
		}
		if (num < 62)
		{
			SqliteRosterBackgroundStore.Migrate(sqliteConnection, sqliteTransaction);
			WriteVersion(sqliteConnection, 62, sqliteTransaction);
		}
		if (num < 63)
		{
			SqliteFatigueStore.MigrateRecovery(sqliteConnection, sqliteTransaction);
			WriteVersion(sqliteConnection, 63, sqliteTransaction);
		}
		if (num < 64)
		{
			using SqliteCommand sqliteCommand36 = sqliteConnection.CreateCommand();
			sqliteCommand36.Transaction = sqliteTransaction;
			sqliteCommand36.CommandText = "CREATE TABLE IF NOT EXISTS character_previous_village(\r\n    character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,\r\n    town_id INTEGER NOT NULL, area_id INTEGER NOT NULL,\r\n    x INTEGER NOT NULL, y INTEGER NOT NULL, state INTEGER NOT NULL);";
			sqliteCommand36.ExecuteNonQuery();
			if (!HasColumn(sqliteConnection, "character", "odyssey_created", sqliteTransaction))
			{
				SqliteOdysseyStore.Migrate(sqliteConnection, sqliteTransaction);
			}
			WriteVersion(sqliteConnection, 64, sqliteTransaction);
		}
		if (num < 65)
		{
			SqliteBlackDiamondStore.Migrate(sqliteConnection, sqliteTransaction);
			WriteVersion(sqliteConnection, 65, sqliteTransaction);
		}
		if (num < 66)
		{
			SqliteDevilContractStore.Migrate(sqliteConnection, sqliteTransaction);
			WriteVersion(sqliteConnection, 66, sqliteTransaction);
		}
		if (num < 67)
		{
			SqliteWishStore.Migrate(sqliteConnection, sqliteTransaction);
			WriteVersion(sqliteConnection, 67, sqliteTransaction);
		}
		if (num < 68)
		{
			if (!HasTable(sqliteConnection, "account_black_diamond", sqliteTransaction))
			{
				SqliteBlackDiamondStore.Migrate(sqliteConnection, sqliteTransaction);
			}
			bool flag = HasTable(sqliteConnection, "character_boostup_training", sqliteTransaction);
			bool flag2 = HasTable(sqliteConnection, "character_boostup_training_claim", sqliteTransaction);
			if (flag != flag2)
			{
				throw new InvalidDataException("Incomplete training schema lineage");
			}
			if (!flag)
			{
				SqliteBoostUpTrainingStore.Migrate(sqliteConnection, sqliteTransaction);
			}
			WriteVersion(sqliteConnection, 68, sqliteTransaction);
		}
		if (num < 69)
		{
			bool flag3 = HasTable(sqliteConnection, "character_boostup_training", sqliteTransaction);
			bool flag4 = HasTable(sqliteConnection, "character_boostup_training_claim", sqliteTransaction);
			if (flag3 != flag4)
			{
				throw new InvalidDataException("Incomplete training schema lineage");
			}
			if (!flag3)
			{
				SqliteBoostUpTrainingStore.Migrate(sqliteConnection, sqliteTransaction);
			}
			SqliteGmPointSchema.Migrate(sqliteConnection, sqliteTransaction);
			WriteVersion(sqliteConnection, 69, sqliteTransaction);
		}
		if (num < 70)
		{
			SqliteActivityEventStore.Migrate(sqliteConnection, sqliteTransaction);
			WriteVersion(sqliteConnection, 70, sqliteTransaction);
		}
		if (num < 71)
		{
			string[] array2 = new string[3] { "character_item", "account_storage_item", "character_mail" };
			foreach (string text3 in array2)
			{
				if (!HasColumn(sqliteConnection, text3, "avatar_suffix", sqliteTransaction))
				{
					using SqliteCommand sqliteCommand37 = sqliteConnection.CreateCommand();
					sqliteCommand37.Transaction = sqliteTransaction;
					sqliteCommand37.CommandText = "ALTER TABLE " + text3 + " ADD COLUMN avatar_suffix INTEGER NOT NULL DEFAULT 0 CHECK(avatar_suffix BETWEEN 0 AND 4294967295)";
					sqliteCommand37.ExecuteNonQuery();
				}
			}
			if (!HasTable(sqliteConnection, "account_inventory_item", sqliteTransaction))
			{
				SqliteAccountCommonItemStore.Migrate(sqliteConnection, sqliteTransaction, 44);
			}
			WriteVersion(sqliteConnection, 71, sqliteTransaction);
		}
		if (num < 72)
		{
			using SqliteCommand sqliteCommand38 = sqliteConnection.CreateCommand();
			sqliteCommand38.Transaction = sqliteTransaction;
			if (!HasColumn(sqliteConnection, "character", "fixed_slot", sqliteTransaction))
			{
				sqliteCommand38.CommandText = "ALTER TABLE character ADD COLUMN fixed_slot INTEGER NOT NULL DEFAULT 0 CHECK(fixed_slot BETWEEN 0 AND 255)";
				sqliteCommand38.ExecuteNonQuery();
			}
			sqliteCommand38.CommandText = "CREATE UNIQUE INDEX IF NOT EXISTS character_fixed_slot ON character(account_id,fixed_slot) WHERE fixed_slot > 0";
			sqliteCommand38.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 72, sqliteTransaction);
		}
	}

	private static void MigrateExpanded(SqliteConnection db, SqliteTransaction tx, int version)
	{
		if (version < 73)
		{
			if (!HasColumn(db, "login_session", "redeemed_at", tx))
			{
				using var cmd = db.CreateCommand();
				cmd.Transaction = tx;
				cmd.CommandText = "ALTER TABLE login_session ADD COLUMN redeemed_at TEXT;";
				cmd.ExecuteNonQuery();
			}
			WriteVersion(db, 73, tx);
		}
		if (version < 74)
		{
			Cn110CharacterNameStore.Migrate(db, tx);
			WriteVersion(db, 74, tx);
		}
		if (version < 75)
		{
			Cn110PreferenceStore.Migrate(db, tx);
			WriteVersion(db, 75, tx);
		}
		// Older expanded saves may already be v76 but lack the mood tables.
		Cn110MoodStore.Migrate(db, tx);
		if (version < 76)
		{
			WriteVersion(db, 76, tx);
		}
		if (version < 77)
		{
			Cn110AvatarCapacityStore.Migrate(db, tx);
			WriteVersion(db, 77, tx);
		}
		if (version < 78)
		{
			Cn110GoldCarryStore.Migrate(db, tx);
			WriteVersion(db, 78, tx);
		}
		if (version < 79)
		{
			Cn110AvatarPresetStore.Migrate(db, tx);
			WriteVersion(db, 79, tx);
		}
		if (version < 80)
		{
			Cn110ExpertJobStore.Migrate(db, tx);
			WriteVersion(db, 80, tx);
		}
		if (version < 81)
		{
			Cn110StoryBookStore.Migrate(db, tx);
			WriteVersion(db, 81, tx);
		}
		if (version < 82)
		{
			Cn110DungeonEntryLedger.Migrate(db, tx);
			WriteVersion(db, 82, tx);
		}
		if (version < 83)
		{
			Cn110OrdinaryTime.Migrate(db, tx);
			WriteVersion(db, 83, tx);
		}
	}

	private static void EnsureExpandedTables(SqliteConnection db, SqliteTransaction tx)
	{
		Cn110GuildR28.EnsureTables(db);
		Cn110PlayClubR26.EnsureTables(db);
		Cn110PlayTasksR28.EnsureTables(db);
		Cn110MaterialMarketR30.EnsureTables(db);
		Cn110ScriptShopStoreR122.EnsureTables(db);
		Cn110FriendGiftStoreR124.EnsureTables(db);
		Cn110SocialReplayStoreR125.EnsureTables(db);
		Cn110MailReplayStoreR126.EnsureTables(db);
		SqliteInventoryStore.EnsureNativeMailReplayTablesR1220(db);
		Cn110CommandProjectionR1240.EnsureTables(db);
		Cn110MarketBagListingR127.EnsureTables(db);
		Cn110EconomicWireReplayR130.EnsureTables(db);
		Cn110PreferenceStore.EnsureReplayTablesR146(db);
		Cn110CharacterLifecycleReplayR143.EnsureTables(db);
		Cn110SkillWireReplayR139.EnsureTables(db);
		Cn110SkillAtomicReplayR140.EnsureTables(db);
		Cn110FriendsR27.EnsureTables(db);
		Cn110ChatShortcutStore.EnsureTables(db, tx);
		Cn110ParadoxStoreR25.EnsureTables(db);
		Cn110ParadoxBattleStoreR26.EnsureTables(db);
		Cn110MercenaryGroupStore.EnsureTables(db);
		Cn110BufferRentalStore.EnsureTables(db);
		Cn110MineWeekStoreR33.EnsureTables(db);
		SqliteEndkeeperProgressStore.EnsureTables(db);

		SqliteActivityEventStore.Migrate(db, tx);
		SqliteDiregieUnlockStore.Migrate(db, tx);
		SqliteSeasonStore.EnsureTables(db, tx);
		using var cmd = db.CreateCommand();
		cmd.Transaction = tx;
		if (HasTable(db, "character_armory_state", tx) && !HasColumn(db, "character_armory_state", "holy_part_set", tx))
		{
			cmd.CommandText = "ALTER TABLE character_armory_state ADD COLUMN holy_part_set INTEGER NOT NULL DEFAULT 0 CHECK(holy_part_set>=0);";
			cmd.ExecuteNonQuery();
		}
		cmd.CommandText = "CREATE TABLE IF NOT EXISTS character_oath_reinforce(\r\n    character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,\r\n    level INTEGER NOT NULL CHECK(level BETWEEN 0 AND 9),\r\n    choices BLOB NOT NULL CHECK(length(choices)=9));\r\nCREATE TABLE IF NOT EXISTS character_emblem_resonance(\r\n    character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,\r\n    revision INTEGER NOT NULL CHECK(revision>0),\r\n    rules_hash TEXT NOT NULL CHECK(length(rules_hash)=64),\r\n    symbols BLOB NOT NULL CHECK(length(symbols)=15),\r\n    board BLOB NOT NULL CHECK(length(board)=136));";
		cmd.ExecuteNonQuery();
	}

	private static string ReadSchemaScript()
	{
		string text = Path.Combine(AppContext.BaseDirectory, "Schema", "BootstrapSchema.sql");
		if (!File.Exists(text))
		{
			throw new FileNotFoundException("缺少存档结构脚本：" + text, text);
		}
		return File.ReadAllText(text);
	}

	private static int ReadVersion(SqliteConnection connection)
	{
		using SqliteCommand sqliteCommand = connection.CreateCommand();
		sqliteCommand.CommandText = "SELECT COALESCE(MAX(version), 0) FROM schema_version;";
		return Convert.ToInt32(sqliteCommand.ExecuteScalar() ?? ((object)0));
	}

	private static void WriteVersion(SqliteConnection connection, int version, SqliteTransaction transaction)
	{
		using SqliteCommand sqliteCommand = connection.CreateCommand();
		sqliteCommand.Transaction = transaction;
		sqliteCommand.CommandText = "INSERT OR IGNORE INTO schema_version (version, applied_at) VALUES ($v, $t);";
		sqliteCommand.Parameters.AddWithValue("$v", version);
		sqliteCommand.Parameters.AddWithValue("$t", DateTimeOffset.Now.ToString("O"));
		sqliteCommand.ExecuteNonQuery();
	}

	private static bool HasTable(SqliteConnection connection, string table, SqliteTransaction transaction)
	{
		using SqliteCommand sqliteCommand = connection.CreateCommand();
		sqliteCommand.Transaction = transaction;
		sqliteCommand.CommandText = "SELECT EXISTS(SELECT 1 FROM sqlite_master WHERE type='table' AND name=$name)";
		sqliteCommand.Parameters.AddWithValue("$name", table);
		return Convert.ToInt32(sqliteCommand.ExecuteScalar()) != 0;
	}

	private static bool HasColumn(SqliteConnection connection, string table, string column, SqliteTransaction transaction)
	{
		using SqliteCommand sqliteCommand = connection.CreateCommand();
		sqliteCommand.Transaction = transaction;
		sqliteCommand.CommandText = "PRAGMA table_info(" + table + ")";
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		while (sqliteDataReader.Read())
		{
			if (sqliteDataReader.GetString(1) == column)
			{
				return true;
			}
		}
		return false;
	}
}
