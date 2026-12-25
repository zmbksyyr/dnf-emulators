using System;
using System.IO;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class SqliteBootstrapStore(SqliteConnectionFactory factory) : IBootstrapStore
{
	public const int CurrentVersion = 72;

	public int Migrate()
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using (SqliteCommand sqliteCommand = sqliteConnection.CreateCommand())
		{
			sqliteCommand.CommandText = ReadSchemaScript();
			sqliteCommand.ExecuteNonQuery();
		}
		int num = ReadVersion(sqliteConnection);
		if (num > 72)
		{
			throw new InvalidOperationException("Database schema is newer than this server");
		}
		if (num < 2)
		{
			using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction();
			using SqliteCommand sqliteCommand2 = sqliteConnection.CreateCommand();
			sqliteCommand2.Transaction = sqliteTransaction;
			sqliteCommand2.CommandText = "CREATE TABLE character (\r\n    character_id INTEGER PRIMARY KEY AUTOINCREMENT CHECK(character_id BETWEEN 1 AND 65535),\r\n    account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,\r\n    slot INTEGER NOT NULL CHECK(slot >= 0 AND slot < 1024),\r\n    name TEXT NOT NULL COLLATE NOCASE UNIQUE,\r\n    name_bytes BLOB NOT NULL CHECK(length(name_bytes) BETWEEN 1 AND 12),\r\n    job INTEGER NOT NULL CHECK(job BETWEEN 0 AND 255),\r\n    growth INTEGER NOT NULL CHECK(growth BETWEEN 0 AND 255),\r\n    level INTEGER NOT NULL DEFAULT 1 CHECK(level BETWEEN 1 AND 255),\r\n    created_at TEXT NOT NULL,\r\n    UNIQUE(account_id, slot)\r\n);";
			sqliteCommand2.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 2, sqliteTransaction);
			sqliteTransaction.Commit();
		}
		if (num < 3)
		{
			using SqliteTransaction sqliteTransaction2 = sqliteConnection.BeginTransaction();
			using SqliteCommand sqliteCommand3 = sqliteConnection.CreateCommand();
			sqliteCommand3.Transaction = sqliteTransaction2;
			sqliteCommand3.CommandText = "ALTER TABLE character ADD COLUMN experience INTEGER NOT NULL DEFAULT 0 CHECK(experience >= 0);\r\nALTER TABLE character ADD COLUMN tutorial_completed INTEGER NOT NULL DEFAULT 0 CHECK(tutorial_completed IN (0,1));\r\nCREATE TABLE character_reward (\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    event_key TEXT NOT NULL,\r\n    experience INTEGER NOT NULL CHECK(experience >= 0),\r\n    PRIMARY KEY(character_id,event_key)\r\n);\r\nCREATE TABLE character_quest (\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    quest_id INTEGER NOT NULL CHECK(quest_id BETWEEN 1 AND 65534),\r\n    remaining INTEGER NOT NULL CHECK(remaining >= 0),\r\n    PRIMARY KEY(character_id,quest_id)\r\n);";
			sqliteCommand3.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 3, sqliteTransaction2);
			sqliteTransaction2.Commit();
		}
		if (num < 4)
		{
			using SqliteTransaction sqliteTransaction3 = sqliteConnection.BeginTransaction();
			using SqliteCommand sqliteCommand4 = sqliteConnection.CreateCommand();
			sqliteCommand4.Transaction = sqliteTransaction3;
			sqliteCommand4.CommandText = "CREATE TABLE character_finished_quest (\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    quest_id INTEGER NOT NULL CHECK(quest_id BETWEEN 1 AND 65534),\r\n    response BLOB NOT NULL,\r\n    PRIMARY KEY(character_id,quest_id)\r\n);\r\nCREATE TABLE character_quest_reward (\r\n    character_id INTEGER NOT NULL,\r\n    quest_id INTEGER NOT NULL,\r\n    ordinal INTEGER NOT NULL,\r\n    item_id INTEGER NOT NULL,\r\n    state BLOB NOT NULL CHECK(length(state)=13),\r\n    PRIMARY KEY(character_id,quest_id,ordinal),\r\n    FOREIGN KEY(character_id,quest_id) REFERENCES character_finished_quest(character_id,quest_id) ON DELETE CASCADE\r\n);";
			sqliteCommand4.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 4, sqliteTransaction3);
			sqliteTransaction3.Commit();
		}
		if (num < 5)
		{
			using SqliteTransaction sqliteTransaction4 = sqliteConnection.BeginTransaction();
			using SqliteCommand sqliteCommand5 = sqliteConnection.CreateCommand();
			sqliteCommand5.Transaction = sqliteTransaction4;
			sqliteCommand5.CommandText = "CREATE TABLE character_item (\r\n    instance_id INTEGER PRIMARY KEY AUTOINCREMENT,\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    grant_key TEXT NOT NULL,\r\n    item_id INTEGER NOT NULL CHECK(item_id BETWEEN 1 AND 4294967294),\r\n    space INTEGER NOT NULL CHECK(space BETWEEN 0 AND 255),\r\n    slot INTEGER NOT NULL CHECK(slot BETWEEN 0 AND 32767),\r\n    state BLOB NOT NULL,\r\n    sockets BLOB NOT NULL,\r\n    auxiliary BLOB NOT NULL,\r\n    UNIQUE(character_id,space,slot),\r\n    UNIQUE(character_id,grant_key)\r\n);";
			sqliteCommand5.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 5, sqliteTransaction4);
			sqliteTransaction4.Commit();
		}
		if (num < 6)
		{
			using SqliteTransaction sqliteTransaction5 = sqliteConnection.BeginTransaction();
			using SqliteCommand sqliteCommand6 = sqliteConnection.CreateCommand();
			sqliteCommand6.Transaction = sqliteTransaction5;
			sqliteCommand6.CommandText = "CREATE TABLE character_item_appearance (\r\n    base_instance INTEGER PRIMARY KEY REFERENCES character_item(instance_id) ON DELETE CASCADE,\r\n    look_instance INTEGER NOT NULL UNIQUE REFERENCES character_item(instance_id) ON DELETE CASCADE,\r\n    CHECK(base_instance <> look_instance)\r\n);";
			sqliteCommand6.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 6, sqliteTransaction5);
			sqliteTransaction5.Commit();
		}
		if (num < 7)
		{
			using SqliteTransaction sqliteTransaction6 = sqliteConnection.BeginTransaction();
			using SqliteCommand sqliteCommand7 = sqliteConnection.CreateCommand();
			sqliteCommand7.Transaction = sqliteTransaction6;
			sqliteCommand7.CommandText = "CREATE TABLE character_wallet (\r\n    character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,\r\n    gold INTEGER NOT NULL CHECK(typeof(gold)='integer' AND gold BETWEEN 0 AND 4294967295)\r\n);";
			sqliteCommand7.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 7, sqliteTransaction6);
			sqliteTransaction6.Commit();
		}
		if (num < 8)
		{
			using SqliteTransaction sqliteTransaction7 = sqliteConnection.BeginTransaction();
			using SqliteCommand sqliteCommand8 = sqliteConnection.CreateCommand();
			sqliteCommand8.Transaction = sqliteTransaction7;
			sqliteCommand8.CommandText = "CREATE TABLE character_inventory_grant (\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    grant_key TEXT NOT NULL,\r\n    PRIMARY KEY(character_id,grant_key)\r\n);";
			sqliteCommand8.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 8, sqliteTransaction7);
			sqliteTransaction7.Commit();
		}
		if (num < 9)
		{
			using SqliteTransaction sqliteTransaction8 = sqliteConnection.BeginTransaction();
			using SqliteCommand sqliteCommand9 = sqliteConnection.CreateCommand();
			sqliteCommand9.Transaction = sqliteTransaction8;
			sqliteCommand9.CommandText = "CREATE TABLE character_quest_event (\r\n    character_id INTEGER NOT NULL,\r\n    quest_id INTEGER NOT NULL,\r\n    event_key TEXT NOT NULL,\r\n    PRIMARY KEY(character_id,quest_id,event_key),\r\n    FOREIGN KEY(character_id,quest_id) REFERENCES character_quest(character_id,quest_id) ON DELETE CASCADE\r\n);";
			sqliteCommand9.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 9, sqliteTransaction8);
			sqliteTransaction8.Commit();
		}
		if (num < 10)
		{
			using SqliteTransaction sqliteTransaction9 = sqliteConnection.BeginTransaction();
			using SqliteCommand sqliteCommand10 = sqliteConnection.CreateCommand();
			sqliteCommand10.Transaction = sqliteTransaction9;
			sqliteCommand10.CommandText = "CREATE TABLE character_dungeon_run (\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    run_id TEXT NOT NULL,\r\n    dungeon_id INTEGER NOT NULL,\r\n    experience INTEGER NOT NULL CHECK(experience>=0),\r\n    PRIMARY KEY(character_id,run_id)\r\n);";
			sqliteCommand10.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 10, sqliteTransaction9);
			sqliteTransaction9.Commit();
		}
		if (num < 11)
		{
			using SqliteTransaction sqliteTransaction10 = sqliteConnection.BeginTransaction();
			using SqliteCommand sqliteCommand11 = sqliteConnection.CreateCommand();
			sqliteCommand11.Transaction = sqliteTransaction10;
			sqliteCommand11.CommandText = "CREATE TABLE account_cash (\r\n    account_id INTEGER PRIMARY KEY REFERENCES account(account_id) ON DELETE CASCADE,\r\n    balance INTEGER NOT NULL CHECK(typeof(balance)='integer' AND balance BETWEEN 0 AND 2147483647)\r\n);\r\nCREATE TABLE account_cash_receipt (\r\n    account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,\r\n    operation_key TEXT NOT NULL,\r\n    fingerprint TEXT NOT NULL,\r\n    delta INTEGER NOT NULL,\r\n    balance_after INTEGER NOT NULL,\r\n    created_at TEXT NOT NULL,\r\n    PRIMARY KEY(account_id,operation_key)\r\n);\r\nCREATE TABLE character_item_use (\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    operation_key TEXT NOT NULL,\r\n    request_hash BLOB NOT NULL,\r\n    response BLOB NOT NULL,\r\n    PRIMARY KEY(character_id,operation_key)\r\n);";
			sqliteCommand11.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 11, sqliteTransaction10);
			sqliteTransaction10.Commit();
		}
		if (num < 12)
		{
			using SqliteTransaction sqliteTransaction11 = sqliteConnection.BeginTransaction();
			using SqliteCommand sqliteCommand12 = sqliteConnection.CreateCommand();
			sqliteCommand12.Transaction = sqliteTransaction11;
			sqliteCommand12.CommandText = "CREATE TABLE character_item_cooldown (\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    cooldown_key TEXT NOT NULL,\r\n    until_ms INTEGER NOT NULL CHECK(until_ms >= 0),\r\n    PRIMARY KEY(character_id,cooldown_key)\r\n);\r\nCREATE TABLE shop_purchase_limit (\r\n    account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,\r\n    scope_character INTEGER NOT NULL,\r\n    commodity INTEGER NOT NULL,\r\n    window_key TEXT NOT NULL,\r\n    quantity INTEGER NOT NULL CHECK(quantity >= 0),\r\n    PRIMARY KEY(account_id,scope_character,commodity,window_key)\r\n);";
			sqliteCommand12.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 12, sqliteTransaction11);
			sqliteTransaction11.Commit();
		}
		if (num < 13)
		{
			using SqliteTransaction sqliteTransaction12 = sqliteConnection.BeginTransaction();
			using SqliteCommand sqliteCommand13 = sqliteConnection.CreateCommand();
			sqliteCommand13.Transaction = sqliteTransaction12;
			sqliteCommand13.CommandText = "CREATE TABLE account_premium (\r\n    account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,\r\n    premium_type INTEGER NOT NULL CHECK(premium_type BETWEEN 1 AND 255),\r\n    until_seconds INTEGER NOT NULL CHECK(until_seconds >= 0),\r\n    PRIMARY KEY(account_id,premium_type)\r\n);";
			sqliteCommand13.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 13, sqliteTransaction12);
			sqliteTransaction12.Commit();
		}
		if (num < 14)
		{
			using SqliteTransaction sqliteTransaction13 = sqliteConnection.BeginTransaction();
			using SqliteCommand sqliteCommand14 = sqliteConnection.CreateCommand();
			sqliteCommand14.Transaction = sqliteTransaction13;
			sqliteCommand14.CommandText = "CREATE TABLE character_inventory_capacity(character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE, expansion INTEGER NOT NULL CHECK(expansion IN (0,8,16,24)))";
			sqliteCommand14.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 14, sqliteTransaction13);
			sqliteTransaction13.Commit();
		}
		if (num < 15)
		{
			using SqliteTransaction sqliteTransaction14 = sqliteConnection.BeginTransaction();
			using SqliteCommand sqliteCommand15 = sqliteConnection.CreateCommand();
			sqliteCommand15.Transaction = sqliteTransaction14;
			sqliteCommand15.CommandText = "CREATE TABLE account_material(account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,\r\n    item_id INTEGER NOT NULL, count INTEGER NOT NULL CHECK(count BETWEEN 0 AND 2147483647),\r\n    PRIMARY KEY(account_id,item_id));\r\nCREATE TABLE account_material_source(character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    grant_key TEXT NOT NULL, item_id INTEGER NOT NULL, PRIMARY KEY(character_id,grant_key));";
			sqliteCommand15.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 15, sqliteTransaction14);
			sqliteTransaction14.Commit();
		}
		if (num < 16)
		{
			using SqliteTransaction sqliteTransaction15 = sqliteConnection.BeginTransaction();
			using SqliteCommand sqliteCommand16 = sqliteConnection.CreateCommand();
			sqliteCommand16.Transaction = sqliteTransaction15;
			sqliteCommand16.CommandText = "CREATE TABLE gm_mail_request(request_id TEXT PRIMARY KEY, fingerprint TEXT NOT NULL,\r\n    character_id INTEGER NOT NULL, created_at INTEGER NOT NULL);\r\nCREATE TABLE character_mail(mail_id INTEGER PRIMARY KEY AUTOINCREMENT,\r\n    request_id TEXT NOT NULL REFERENCES gm_mail_request(request_id),\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    item_id INTEGER NOT NULL, quantity INTEGER NOT NULL CHECK(quantity > 0),\r\n    state BLOB NOT NULL CHECK(length(state)=212), sockets BLOB NOT NULL, auxiliary BLOB NOT NULL,\r\n    sender TEXT NOT NULL, created_at INTEGER NOT NULL, expires_at INTEGER NOT NULL,\r\n    status INTEGER NOT NULL DEFAULT 0 CHECK(status IN (0,1,2)), claimed_at INTEGER);\r\nCREATE INDEX character_mail_owner ON character_mail(character_id,status,mail_id);";
			sqliteCommand16.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 16, sqliteTransaction15);
			sqliteTransaction15.Commit();
		}
		if (num < 17)
		{
			using SqliteTransaction sqliteTransaction16 = sqliteConnection.BeginTransaction();
			using SqliteCommand sqliteCommand17 = sqliteConnection.CreateCommand();
			sqliteCommand17.Transaction = sqliteTransaction16;
			sqliteCommand17.CommandText = "CREATE TABLE character_star_emblem(\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    star_group INTEGER NOT NULL CHECK(star_group BETWEEN 0 AND 6),\r\n    star_slot INTEGER NOT NULL CHECK(star_slot >= 0 AND star_slot < CASE\r\n        WHEN star_group < 4 THEN 4 WHEN star_group=4 THEN 6 ELSE 2 END),\r\n    item_id INTEGER NOT NULL CHECK(item_id > 0 AND item_id < 4294967295),\r\n    state BLOB NOT NULL CHECK(length(state)=212),\r\n    PRIMARY KEY(character_id,star_group,star_slot));";
			sqliteCommand17.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 17, sqliteTransaction16);
			sqliteTransaction16.Commit();
		}
		if (num < 18)
		{
			using SqliteTransaction sqliteTransaction17 = sqliteConnection.BeginTransaction();
			using SqliteCommand sqliteCommand18 = sqliteConnection.CreateCommand();
			sqliteCommand18.Transaction = sqliteTransaction17;
			sqliteCommand18.CommandText = "CREATE TABLE character_skill_slot(\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    page INTEGER NOT NULL CHECK(page BETWEEN 0 AND 1),\r\n    slot INTEGER NOT NULL CHECK(slot BETWEEN 0 AND 255),\r\n    skill_id INTEGER NOT NULL CHECK(skill_id BETWEEN 1 AND 65535),\r\n    PRIMARY KEY(character_id,page,slot), UNIQUE(character_id,page,skill_id));";
			sqliteCommand18.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 18, sqliteTransaction17);
			sqliteTransaction17.Commit();
		}
		if (num < 19)
		{
			using SqliteTransaction sqliteTransaction18 = sqliteConnection.BeginTransaction();
			using SqliteCommand sqliteCommand19 = sqliteConnection.CreateCommand();
			sqliteCommand19.Transaction = sqliteTransaction18;
			sqliteCommand19.CommandText = "CREATE TABLE character_skill_state(character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE, state TEXT NOT NULL)";
			sqliteCommand19.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 19, sqliteTransaction18);
			sqliteTransaction18.Commit();
		}
		if (num < 20)
		{
			using SqliteTransaction sqliteTransaction19 = sqliteConnection.BeginTransaction();
			using SqliteCommand sqliteCommand20 = sqliteConnection.CreateCommand();
			sqliteCommand20.Transaction = sqliteTransaction19;
			sqliteCommand20.CommandText = "ALTER TABLE character ADD COLUMN awakening INTEGER NOT NULL DEFAULT 0 CHECK(awakening BETWEEN 0 AND 3)";
			sqliteCommand20.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 20, sqliteTransaction19);
			sqliteTransaction19.Commit();
		}
		if (num < 21)
		{
			using SqliteTransaction sqliteTransaction20 = sqliteConnection.BeginTransaction();
			using SqliteCommand sqliteCommand21 = sqliteConnection.CreateCommand();
			sqliteCommand21.Transaction = sqliteTransaction20;
			sqliteCommand21.CommandText = "CREATE TABLE account_client_setting(\r\n    account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,\r\n    setting_key INTEGER NOT NULL CHECK(setting_key BETWEEN 0 AND 65535),\r\n    setting_value INTEGER NOT NULL CHECK(setting_value BETWEEN 0 AND 65535),\r\n    PRIMARY KEY(account_id,setting_key));";
			sqliteCommand21.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 21, sqliteTransaction20);
			sqliteTransaction20.Commit();
		}
		if (num < 22)
		{
			using SqliteTransaction sqliteTransaction21 = sqliteConnection.BeginTransaction();
			using SqliteCommand sqliteCommand22 = sqliteConnection.CreateCommand();
			sqliteCommand22.Transaction = sqliteTransaction21;
			sqliteCommand22.CommandText = "CREATE TABLE character_tutorial_flag(character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE, flag_index INTEGER NOT NULL CHECK(flag_index BETWEEN 0 AND 101), PRIMARY KEY(character_id,flag_index))";
			sqliteCommand22.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 22, sqliteTransaction21);
			sqliteTransaction21.Commit();
		}
		if (num < 23)
		{
			using SqliteTransaction sqliteTransaction22 = sqliteConnection.BeginTransaction();
			using SqliteCommand sqliteCommand23 = sqliteConnection.CreateCommand();
			sqliteCommand23.Transaction = sqliteTransaction22;
			sqliteCommand23.CommandText = "CREATE TABLE character_ui_guide(character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE, guide_index INTEGER NOT NULL CHECK(guide_index BETWEEN 0 AND 127), PRIMARY KEY(character_id,guide_index))";
			sqliteCommand23.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 23, sqliteTransaction22);
			sqliteTransaction22.Commit();
		}
		if (num < 24)
		{
			using SqliteTransaction sqliteTransaction23 = sqliteConnection.BeginTransaction();
			using SqliteCommand sqliteCommand24 = sqliteConnection.CreateCommand();
			sqliteCommand24.Transaction = sqliteTransaction23;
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
				if (!HasColumn(sqliteConnection, "character", text, sqliteTransaction23))
				{
					sqliteCommand24.CommandText = "ALTER TABLE character ADD COLUMN " + text + " " + text2;
					sqliteCommand24.ExecuteNonQuery();
				}
			}
			WriteVersion(sqliteConnection, 24, sqliteTransaction23);
			sqliteTransaction23.Commit();
		}
		if (num < 25)
		{
			using SqliteTransaction sqliteTransaction24 = sqliteConnection.BeginTransaction();
			using SqliteCommand sqliteCommand25 = sqliteConnection.CreateCommand();
			sqliteCommand25.Transaction = sqliteTransaction24;
			if (!HasColumn(sqliteConnection, "character", "equipment_slot_flags", sqliteTransaction24))
			{
				sqliteCommand25.CommandText = "ALTER TABLE character ADD COLUMN equipment_slot_flags INTEGER NOT NULL DEFAULT 0 CHECK(equipment_slot_flags BETWEEN 0 AND 255)";
				sqliteCommand25.ExecuteNonQuery();
			}
			WriteVersion(sqliteConnection, 25, sqliteTransaction24);
			sqliteTransaction24.Commit();
		}
		if (num < 26)
		{
			using SqliteTransaction sqliteTransaction25 = sqliteConnection.BeginTransaction();
			using SqliteCommand sqliteCommand26 = sqliteConnection.CreateCommand();
			sqliteCommand26.Transaction = sqliteTransaction25;
			sqliteCommand26.CommandText = "CREATE TABLE IF NOT EXISTS character_armory_state(\r\n    character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,\r\n    initialized INTEGER NOT NULL CHECK(initialized=1));\r\nCREATE TABLE IF NOT EXISTS character_armory_item(\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    item_id INTEGER NOT NULL CHECK(item_id BETWEEN 1 AND 2147483647),\r\n    quantity INTEGER NOT NULL CHECK(quantity BETWEEN 0 AND 2147483647),\r\n    PRIMARY KEY(character_id,item_id));";
			sqliteCommand26.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 26, sqliteTransaction25);
			sqliteTransaction25.Commit();
		}
		if (num < 27)
		{
			using SqliteTransaction sqliteTransaction26 = sqliteConnection.BeginTransaction();
			using SqliteCommand sqliteCommand27 = sqliteConnection.CreateCommand();
			sqliteCommand27.Transaction = sqliteTransaction26;
			sqliteCommand27.CommandText = "CREATE TABLE character_gm_bonus(character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,\r\n    sp INTEGER NOT NULL DEFAULT 0 CHECK(sp BETWEEN 0 AND 65535),\r\n    customization INTEGER NOT NULL DEFAULT 0 CHECK(customization BETWEEN 0 AND 5));\r\nALTER TABLE character_mail ADD COLUMN deleted_at INTEGER;\r\nCREATE TABLE gm_operation(request_id TEXT PRIMARY KEY,account_id INTEGER NOT NULL,character_id INTEGER NOT NULL,\r\n    action TEXT NOT NULL,fingerprint TEXT NOT NULL,before_revision TEXT NOT NULL,after_revision TEXT NOT NULL,\r\n    response TEXT NOT NULL,before_state TEXT NOT NULL,created_at INTEGER NOT NULL);";
			sqliteCommand27.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 27, sqliteTransaction26);
			sqliteTransaction26.Commit();
		}
		if (num < 28)
		{
			using SqliteTransaction sqliteTransaction27 = sqliteConnection.BeginTransaction();
			using SqliteCommand sqliteCommand28 = sqliteConnection.CreateCommand();
			sqliteCommand28.Transaction = sqliteTransaction27;
			sqliteCommand28.CommandText = "CREATE TABLE character_read_synopsis(\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    synopsis_index INTEGER NOT NULL CHECK(synopsis_index >= 0),\r\n    PRIMARY KEY(character_id,synopsis_index));";
			sqliteCommand28.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 28, sqliteTransaction27);
			sqliteTransaction27.Commit();
		}
		if (num < 29)
		{
			using SqliteTransaction sqliteTransaction28 = sqliteConnection.BeginTransaction();
			using SqliteCommand sqliteCommand29 = sqliteConnection.CreateCommand();
			sqliteCommand29.Transaction = sqliteTransaction28;
			sqliteCommand29.CommandText = "CREATE TABLE character_adventure_state(\r\n    character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,\r\n    run_id TEXT NOT NULL CHECK(length(run_id) BETWEEN 1 AND 64),\r\n    revision INTEGER NOT NULL CHECK(revision>=0),\r\n    payload BLOB NOT NULL CHECK(length(payload) BETWEEN 1 AND 2097152),\r\n    closed INTEGER NOT NULL CHECK(closed IN(0,1)));";
			sqliteCommand29.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 29, sqliteTransaction28);
			sqliteTransaction28.Commit();
		}
		if (num < 30)
		{
			using SqliteTransaction sqliteTransaction29 = sqliteConnection.BeginTransaction();
			using SqliteCommand sqliteCommand30 = sqliteConnection.CreateCommand();
			sqliteCommand30.Transaction = sqliteTransaction29;
			sqliteCommand30.CommandText = "CREATE TABLE character_story_digest(\r\n    character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,\r\n    last_level INTEGER NOT NULL CHECK(last_level BETWEEN 1 AND 255),\r\n    updated_at INTEGER NOT NULL);";
			sqliteCommand30.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 30, sqliteTransaction29);
			sqliteTransaction29.Commit();
		}
		if (num < 31)
		{
			using SqliteTransaction sqliteTransaction30 = sqliteConnection.BeginTransaction();
			using SqliteCommand sqliteCommand31 = sqliteConnection.CreateCommand();
			sqliteCommand31.Transaction = sqliteTransaction30;
			sqliteCommand31.CommandText = "CREATE TABLE shop_purchase_gift(\r\n    account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,\r\n    event_key TEXT NOT NULL, operation_key TEXT NOT NULL, character_id INTEGER NOT NULL,\r\n    commodity INTEGER NOT NULL CHECK(commodity>0), quantity INTEGER NOT NULL CHECK(quantity>0),\r\n    count_before INTEGER NOT NULL CHECK(count_before>=0),\r\n    count_after INTEGER NOT NULL CHECK(count_after=count_before+quantity), created_at INTEGER NOT NULL, evidence TEXT NOT NULL,\r\n    PRIMARY KEY(account_id,event_key,operation_key),\r\n    FOREIGN KEY(account_id,operation_key) REFERENCES account_cash_receipt(account_id,operation_key)\r\n        ON DELETE CASCADE DEFERRABLE INITIALLY DEFERRED\r\n);";
			sqliteCommand31.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 31, sqliteTransaction30);
			sqliteTransaction30.Commit();
		}
		if (num < 32)
		{
			using SqliteTransaction sqliteTransaction31 = sqliteConnection.BeginTransaction();
			SqliteExplorerSchema.Apply(sqliteConnection, sqliteTransaction31);
			WriteVersion(sqliteConnection, 32, sqliteTransaction31);
			sqliteTransaction31.Commit();
		}
		if (num < 33)
		{
			using SqliteTransaction sqliteTransaction32 = sqliteConnection.BeginTransaction();
			using SqliteCommand sqliteCommand32 = sqliteConnection.CreateCommand();
			sqliteCommand32.Transaction = sqliteTransaction32;
			sqliteCommand32.CommandText = "CREATE TABLE character_quest_answer(\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    quest_id INTEGER NOT NULL CHECK(quest_id BETWEEN 1 AND 65534),\r\n    answer INTEGER NOT NULL CHECK(answer BETWEEN 0 AND 255),\r\n    PRIMARY KEY(character_id,quest_id));";
			sqliteCommand32.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 33, sqliteTransaction32);
			sqliteTransaction32.Commit();
		}
		if (num < 34)
		{
			using SqliteTransaction sqliteTransaction33 = sqliteConnection.BeginTransaction();
			SqliteStorageSchema.Apply(sqliteConnection, sqliteTransaction33);
			WriteVersion(sqliteConnection, 34, sqliteTransaction33);
			sqliteTransaction33.Commit();
		}
		if (num < 35)
		{
			using SqliteTransaction sqliteTransaction34 = sqliteConnection.BeginTransaction();
			SqliteSkinStore.Migrate(sqliteConnection, sqliteTransaction34);
			WriteVersion(sqliteConnection, 35, sqliteTransaction34);
			sqliteTransaction34.Commit();
		}
		if (num < 36)
		{
			using SqliteTransaction sqliteTransaction35 = sqliteConnection.BeginTransaction();
			SqliteHotkeyStore.Migrate(sqliteConnection, sqliteTransaction35);
			WriteVersion(sqliteConnection, 36, sqliteTransaction35);
			sqliteTransaction35.Commit();
		}
		if (num < 37)
		{
			using SqliteTransaction sqliteTransaction36 = sqliteConnection.BeginTransaction();
			SqliteSkinStore.MigrateCutscenes(sqliteConnection, sqliteTransaction36);
			WriteVersion(sqliteConnection, 37, sqliteTransaction36);
			sqliteTransaction36.Commit();
		}
		if (num < 38)
		{
			using SqliteTransaction sqliteTransaction37 = sqliteConnection.BeginTransaction();
			using SqliteCommand sqliteCommand33 = sqliteConnection.CreateCommand();
			sqliteCommand33.Transaction = sqliteTransaction37;
			sqliteCommand33.CommandText = "CREATE TABLE character_option_collection(\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    part INTEGER NOT NULL CHECK(part BETWEEN 14 AND 25 AND part<>24),\r\n    option_id INTEGER NOT NULL CHECK(option_id BETWEEN 1 AND 65535),\r\n    quantity INTEGER NOT NULL CHECK(quantity BETWEEN 0 AND 2147483647),\r\n    PRIMARY KEY(character_id,part,option_id));";
			sqliteCommand33.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 38, sqliteTransaction37);
			sqliteTransaction37.Commit();
		}
		if (num < 39)
		{
			using SqliteTransaction sqliteTransaction38 = sqliteConnection.BeginTransaction();
			using SqliteCommand sqliteCommand34 = sqliteConnection.CreateCommand();
			sqliteCommand34.Transaction = sqliteTransaction38;
			sqliteCommand34.CommandText = "ALTER TABLE character_item ADD COLUMN fusion BLOB NOT NULL DEFAULT X'' CHECK(length(fusion)<=262144);\r\nALTER TABLE account_storage_item ADD COLUMN fusion BLOB NOT NULL DEFAULT X'' CHECK(length(fusion)<=262144);\r\nALTER TABLE character_mail ADD COLUMN fusion BLOB NOT NULL DEFAULT X'' CHECK(length(fusion)<=262144);";
			sqliteCommand34.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 39, sqliteTransaction38);
			sqliteTransaction38.Commit();
		}
		if (num < 40)
		{
			using SqliteTransaction sqliteTransaction39 = sqliteConnection.BeginTransaction();
			SqliteSpecialDungeonStore.Migrate(sqliteConnection, sqliteTransaction39);
			WriteVersion(sqliteConnection, 40, sqliteTransaction39);
			sqliteTransaction39.Commit();
		}
		if (num < 41)
		{
			using SqliteTransaction sqliteTransaction40 = sqliteConnection.BeginTransaction();
			SqliteFatigueStore.Migrate(sqliteConnection, sqliteTransaction40);
			WriteVersion(sqliteConnection, 41, sqliteTransaction40);
			sqliteTransaction40.Commit();
		}
		if (num < 42)
		{
			using SqliteTransaction sqliteTransaction41 = sqliteConnection.BeginTransaction();
			SqliteSpecialDungeonStore.MigrateAccountUsage(sqliteConnection, sqliteTransaction41);
			WriteVersion(sqliteConnection, 42, sqliteTransaction41);
			sqliteTransaction41.Commit();
		}
		if (num < 43)
		{
			using SqliteTransaction sqliteTransaction42 = sqliteConnection.BeginTransaction();
			SqliteDungeonGuideStore.Migrate(sqliteConnection, sqliteTransaction42);
			WriteVersion(sqliteConnection, 43, sqliteTransaction42);
			sqliteTransaction42.Commit();
		}
		if (num < 44)
		{
			using SqliteTransaction sqliteTransaction43 = sqliteConnection.BeginTransaction();
			SqliteSpecialDungeonBindings.Migrate(sqliteConnection, sqliteTransaction43);
			WriteVersion(sqliteConnection, 44, sqliteTransaction43);
			sqliteTransaction43.Commit();
		}
		if (num < 45)
		{
			using SqliteTransaction sqliteTransaction44 = sqliteConnection.BeginTransaction();
			SqliteClientSettingsStore.Migrate(sqliteConnection, sqliteTransaction44);
			WriteVersion(sqliteConnection, 45, sqliteTransaction44);
			sqliteTransaction44.Commit();
		}
		if (num < 46)
		{
			using SqliteTransaction sqliteTransaction45 = sqliteConnection.BeginTransaction();
			SqliteRubyCurseStore.Migrate(sqliteConnection, sqliteTransaction45);
			WriteVersion(sqliteConnection, 46, sqliteTransaction45);
			sqliteTransaction45.Commit();
		}
		if (num < 47)
		{
			using SqliteTransaction sqliteTransaction46 = sqliteConnection.BeginTransaction();
			SqliteWatcherGaugeStore.Migrate(sqliteConnection, sqliteTransaction46);
			WriteVersion(sqliteConnection, 47, sqliteTransaction46);
			sqliteTransaction46.Commit();
		}
		if (num < 48)
		{
			using SqliteTransaction sqliteTransaction47 = sqliteConnection.BeginTransaction();
			SqliteArbitratorProgressStore.Migrate(sqliteConnection, sqliteTransaction47);
			WriteVersion(sqliteConnection, 48, sqliteTransaction47);
			sqliteTransaction47.Commit();
		}
		if (num < 49)
		{
			using SqliteTransaction sqliteTransaction48 = sqliteConnection.BeginTransaction();
			SqliteDazzlementStore.Migrate(sqliteConnection, sqliteTransaction48);
			WriteVersion(sqliteConnection, 49, sqliteTransaction48);
			sqliteTransaction48.Commit();
		}
		if (num < 50)
		{
			using SqliteTransaction sqliteTransaction49 = sqliteConnection.BeginTransaction();
			SqliteAsrahanLibraryProgressStore.Migrate(sqliteConnection, sqliteTransaction49);
			WriteVersion(sqliteConnection, 50, sqliteTransaction49);
			sqliteTransaction49.Commit();
		}
		if (num < 51)
		{
			using SqliteTransaction sqliteTransaction50 = sqliteConnection.BeginTransaction();
			SqliteArbitratorEntitlementStore.Migrate(sqliteConnection, sqliteTransaction50);
			WriteVersion(sqliteConnection, 51, sqliteTransaction50);
			sqliteTransaction50.Commit();
		}
		if (num < 52)
		{
			using SqliteTransaction sqliteTransaction51 = sqliteConnection.BeginTransaction();
			SqliteDungeonUsageStore.Migrate(sqliteConnection, sqliteTransaction51);
			WriteVersion(sqliteConnection, 52, sqliteTransaction51);
			sqliteTransaction51.Commit();
		}
		if (num < 53)
		{
			using SqliteTransaction sqliteTransaction52 = sqliteConnection.BeginTransaction();
			using SqliteCommand sqliteCommand35 = sqliteConnection.CreateCommand();
			sqliteCommand35.Transaction = sqliteTransaction52;
			sqliteCommand35.CommandText = "CREATE TABLE character_previous_village(\r\n    character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,\r\n    town_id INTEGER NOT NULL, area_id INTEGER NOT NULL,\r\n    x INTEGER NOT NULL, y INTEGER NOT NULL, state INTEGER NOT NULL);";
			sqliteCommand35.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 53, sqliteTransaction52);
			sqliteTransaction52.Commit();
		}
		if (num < 54)
		{
			using SqliteTransaction sqliteTransaction53 = sqliteConnection.BeginTransaction();
			SqliteNpcFavorStore.Migrate(sqliteConnection, sqliteTransaction53);
			WriteVersion(sqliteConnection, 54, sqliteTransaction53);
			sqliteTransaction53.Commit();
		}
		if (num < 55)
		{
			using SqliteTransaction sqliteTransaction54 = sqliteConnection.BeginTransaction();
			SqliteCubeContractStore.Migrate(sqliteConnection, sqliteTransaction54);
			WriteVersion(sqliteConnection, 55, sqliteTransaction54);
			sqliteTransaction54.Commit();
		}
		if (num < 56)
		{
			using SqliteTransaction sqliteTransaction55 = sqliteConnection.BeginTransaction();
			SqliteCreatureStore.Migrate(sqliteConnection, sqliteTransaction55);
			WriteVersion(sqliteConnection, 56, sqliteTransaction55);
			sqliteTransaction55.Commit();
		}
		if (num < 57)
		{
			using SqliteTransaction sqliteTransaction56 = sqliteConnection.BeginTransaction();
			SqliteOathSelectionStore.Migrate(sqliteConnection, sqliteTransaction56);
			WriteVersion(sqliteConnection, 57, sqliteTransaction56);
			sqliteTransaction56.Commit();
		}
		if (num < 58)
		{
			using SqliteTransaction sqliteTransaction57 = sqliteConnection.BeginTransaction();
			SqliteBuffSwapStore.Migrate(sqliteConnection, sqliteTransaction57);
			WriteVersion(sqliteConnection, 58, sqliteTransaction57);
			sqliteTransaction57.Commit();
		}
		if (num < 59)
		{
			using SqliteTransaction sqliteTransaction58 = sqliteConnection.BeginTransaction();
			SqliteAccountCommonItemStore.Migrate(sqliteConnection, sqliteTransaction58, 45);
			WriteVersion(sqliteConnection, 59, sqliteTransaction58);
			sqliteTransaction58.Commit();
		}
		if (num < 60)
		{
			using SqliteTransaction sqliteTransaction59 = sqliteConnection.BeginTransaction();
			SqliteEmblemUpgradeStore.Migrate(sqliteConnection, sqliteTransaction59);
			WriteVersion(sqliteConnection, 60, sqliteTransaction59);
			sqliteTransaction59.Commit();
		}
		if (num < 61)
		{
			using SqliteTransaction sqliteTransaction60 = sqliteConnection.BeginTransaction();
			SqliteCharacterOptionStore.Migrate(sqliteConnection, sqliteTransaction60);
			WriteVersion(sqliteConnection, 61, sqliteTransaction60);
			sqliteTransaction60.Commit();
		}
		if (num < 62)
		{
			using SqliteTransaction sqliteTransaction61 = sqliteConnection.BeginTransaction();
			SqliteRosterBackgroundStore.Migrate(sqliteConnection, sqliteTransaction61);
			WriteVersion(sqliteConnection, 62, sqliteTransaction61);
			sqliteTransaction61.Commit();
		}
		if (num < 63)
		{
			using SqliteTransaction sqliteTransaction62 = sqliteConnection.BeginTransaction();
			SqliteFatigueStore.MigrateRecovery(sqliteConnection, sqliteTransaction62);
			WriteVersion(sqliteConnection, 63, sqliteTransaction62);
			sqliteTransaction62.Commit();
		}
		if (num < 64)
		{
			using SqliteTransaction sqliteTransaction63 = sqliteConnection.BeginTransaction();
			using SqliteCommand sqliteCommand36 = sqliteConnection.CreateCommand();
			sqliteCommand36.Transaction = sqliteTransaction63;
			sqliteCommand36.CommandText = "CREATE TABLE IF NOT EXISTS character_previous_village(\r\n    character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,\r\n    town_id INTEGER NOT NULL, area_id INTEGER NOT NULL,\r\n    x INTEGER NOT NULL, y INTEGER NOT NULL, state INTEGER NOT NULL);";
			sqliteCommand36.ExecuteNonQuery();
			if (!HasColumn(sqliteConnection, "character", "odyssey_created", sqliteTransaction63))
			{
				SqliteOdysseyStore.Migrate(sqliteConnection, sqliteTransaction63);
			}
			WriteVersion(sqliteConnection, 64, sqliteTransaction63);
			sqliteTransaction63.Commit();
		}
		if (num < 65)
		{
			using SqliteTransaction sqliteTransaction64 = sqliteConnection.BeginTransaction();
			SqliteBlackDiamondStore.Migrate(sqliteConnection, sqliteTransaction64);
			WriteVersion(sqliteConnection, 65, sqliteTransaction64);
			sqliteTransaction64.Commit();
		}
		if (num < 66)
		{
			using SqliteTransaction sqliteTransaction65 = sqliteConnection.BeginTransaction();
			SqliteDevilContractStore.Migrate(sqliteConnection, sqliteTransaction65);
			WriteVersion(sqliteConnection, 66, sqliteTransaction65);
			sqliteTransaction65.Commit();
		}
		if (num < 67)
		{
			using SqliteTransaction sqliteTransaction66 = sqliteConnection.BeginTransaction();
			SqliteWishStore.Migrate(sqliteConnection, sqliteTransaction66);
			WriteVersion(sqliteConnection, 67, sqliteTransaction66);
			sqliteTransaction66.Commit();
		}
		if (num < 68)
		{
			using SqliteTransaction sqliteTransaction67 = sqliteConnection.BeginTransaction();
			if (!HasTable(sqliteConnection, "account_black_diamond", sqliteTransaction67))
			{
				SqliteBlackDiamondStore.Migrate(sqliteConnection, sqliteTransaction67);
			}
			bool flag = HasTable(sqliteConnection, "character_boostup_training", sqliteTransaction67);
			bool flag2 = HasTable(sqliteConnection, "character_boostup_training_claim", sqliteTransaction67);
			if (flag != flag2)
			{
				throw new InvalidDataException("Incomplete training schema lineage");
			}
			if (!flag)
			{
				SqliteBoostUpTrainingStore.Migrate(sqliteConnection, sqliteTransaction67);
			}
			WriteVersion(sqliteConnection, 68, sqliteTransaction67);
			sqliteTransaction67.Commit();
		}
		if (num < 69)
		{
			using SqliteTransaction sqliteTransaction68 = sqliteConnection.BeginTransaction();
			bool flag3 = HasTable(sqliteConnection, "character_boostup_training", sqliteTransaction68);
			bool flag4 = HasTable(sqliteConnection, "character_boostup_training_claim", sqliteTransaction68);
			if (flag3 != flag4)
			{
				throw new InvalidDataException("Incomplete training schema lineage");
			}
			if (!flag3)
			{
				SqliteBoostUpTrainingStore.Migrate(sqliteConnection, sqliteTransaction68);
			}
			SqliteGmPointSchema.Migrate(sqliteConnection, sqliteTransaction68);
			WriteVersion(sqliteConnection, 69, sqliteTransaction68);
			sqliteTransaction68.Commit();
		}
		if (num < 70)
		{
			using SqliteTransaction sqliteTransaction69 = sqliteConnection.BeginTransaction();
			SqliteActivityEventStore.Migrate(sqliteConnection, sqliteTransaction69);
			WriteVersion(sqliteConnection, 70, sqliteTransaction69);
			sqliteTransaction69.Commit();
		}
		if (num < 71)
		{
			using SqliteTransaction sqliteTransaction70 = sqliteConnection.BeginTransaction();
			string[] array2 = new string[3] { "character_item", "account_storage_item", "character_mail" };
			foreach (string text3 in array2)
			{
				if (!HasColumn(sqliteConnection, text3, "avatar_suffix", sqliteTransaction70))
				{
					using SqliteCommand sqliteCommand37 = sqliteConnection.CreateCommand();
					sqliteCommand37.Transaction = sqliteTransaction70;
					sqliteCommand37.CommandText = "ALTER TABLE " + text3 + " ADD COLUMN avatar_suffix INTEGER NOT NULL DEFAULT 0 CHECK(avatar_suffix BETWEEN 0 AND 4294967295)";
					sqliteCommand37.ExecuteNonQuery();
				}
			}
			if (!HasTable(sqliteConnection, "account_inventory_item", sqliteTransaction70))
			{
				SqliteAccountCommonItemStore.Migrate(sqliteConnection, sqliteTransaction70, 44);
			}
			WriteVersion(sqliteConnection, 71, sqliteTransaction70);
			sqliteTransaction70.Commit();
		}
		if (num < 72)
		{
			using SqliteTransaction sqliteTransaction71 = sqliteConnection.BeginTransaction();
			using SqliteCommand sqliteCommand38 = sqliteConnection.CreateCommand();
			sqliteCommand38.Transaction = sqliteTransaction71;
			if (!HasColumn(sqliteConnection, "character", "fixed_slot", sqliteTransaction71))
			{
				sqliteCommand38.CommandText = "ALTER TABLE character ADD COLUMN fixed_slot INTEGER NOT NULL DEFAULT 0 CHECK(fixed_slot BETWEEN 0 AND 255)";
				sqliteCommand38.ExecuteNonQuery();
			}
			sqliteCommand38.CommandText = "CREATE UNIQUE INDEX IF NOT EXISTS character_fixed_slot ON character(account_id,fixed_slot) WHERE fixed_slot > 0";
			sqliteCommand38.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 72, sqliteTransaction71);
			sqliteTransaction71.Commit();
		}
		return 72;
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
