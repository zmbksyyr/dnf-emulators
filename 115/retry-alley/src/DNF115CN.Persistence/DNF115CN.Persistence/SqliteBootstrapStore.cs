using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class SqliteBootstrapStore(SqliteConnectionFactory factory) : IBootstrapStore
{
	public const int CurrentVersion = 117;

	public int Migrate()
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using (SqliteCommand sqliteCommand = sqliteConnection.CreateCommand())
		{
			sqliteCommand.CommandText = ReadSchemaScript();
			sqliteCommand.ExecuteNonQuery();
		}
		int num = ReadVersion(sqliteConnection);
		if (num > CurrentVersion)
		{
			throw new InvalidOperationException("Database schema is newer than this server");
		}
		if (num >= 64)
		{
			using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction();
			if (!HasCompleteOdysseySchema(sqliteConnection, sqliteTransaction))
			{
				throw new InvalidDataException("Incomplete Odyssey schema lineage");
			}
			sqliteTransaction.Commit();
		}
		if (num >= 68)
		{
			using SqliteTransaction sqliteTransaction2 = sqliteConnection.BeginTransaction();
			if (!HasCompleteBlackDiamondSchema(sqliteConnection, sqliteTransaction2))
			{
				throw new InvalidDataException("Incomplete Black Diamond schema lineage");
			}
			sqliteTransaction2.Commit();
		}
		if (num >= 70)
		{
			using SqliteTransaction activityTransaction = sqliteConnection.BeginTransaction();
			// Progress receipts are introduced by V77, after the original V70 tables.
			if (!HasCompleteActivityEventSchema(sqliteConnection, activityTransaction, requireProgress: num >= 77))
			{
				throw new InvalidDataException("Incomplete activity event schema lineage");
			}
			activityTransaction.Commit();
		}
		if (num >= 72)
		{
			using SqliteTransaction sqliteTransaction3 = sqliteConnection.BeginTransaction();
			if (!HasCompleteFixedSlotIndex(sqliteConnection, sqliteTransaction3))
			{
				throw new InvalidDataException("Incomplete fixed-slot index lineage");
			}
			sqliteTransaction3.Commit();
		}
		if (num >= 73)
		{
			using SqliteTransaction sqliteTransaction5 = sqliteConnection.BeginTransaction();
			if (!HasCompleteExpertJobSchema(sqliteConnection, sqliteTransaction5))
			{
				throw new InvalidDataException("Incomplete expert-job schema lineage");
			}
			sqliteTransaction5.Commit();
		}
		if (num >= 74)
		{
			using SqliteTransaction sqliteTransaction4 = sqliteConnection.BeginTransaction();
			if (!HasCompleteOrdinaryRoomFatigueReceipt(sqliteConnection, sqliteTransaction4))
			{
				throw new InvalidDataException("Incomplete ordinary room fatigue receipt lineage");
			}
			sqliteTransaction4.Commit();
		}
		if (num >= 75)
		{
			using SqliteTransaction accountStateTransaction = sqliteConnection.BeginTransaction();
			if (!HasCompleteAccountQuestSeasonSchema(sqliteConnection, accountStateTransaction))
			{
				throw new InvalidDataException("Incomplete account quest/season schema lineage");
			}
			accountStateTransaction.Commit();
		}
		if (num >= 76)
		{
			using SqliteTransaction v76Transaction = sqliteConnection.BeginTransaction();
			if (!HasCompleteV76Schema(sqliteConnection, v76Transaction))
			{
				throw new InvalidDataException("Incomplete V76 schema lineage");
			}
			v76Transaction.Commit();
		}
		if (num >= 78)
		{
			using SqliteTransaction v78Transaction = sqliteConnection.BeginTransaction();
			if (!HasCompleteV78Schema(sqliteConnection, v78Transaction))
			{
				throw new InvalidDataException("Incomplete V78 quest-cycle schema lineage");
			}
			v78Transaction.Commit();
		}
		if (num >= 79)
		{
			using SqliteTransaction v79Transaction = sqliteConnection.BeginTransaction();
			if (!HasCompleteV79Schema(sqliteConnection, v79Transaction))
			{
				throw new InvalidDataException("Incomplete V79 server-group quest schema lineage");
			}
			v79Transaction.Commit();
		}
		if (num >= 80)
		{
			using SqliteTransaction v80Transaction = sqliteConnection.BeginTransaction();
			if (!HasCompleteV80Schema(sqliteConnection, v80Transaction))
				throw new InvalidDataException("Incomplete V80 skin storage schema lineage");
			v80Transaction.Commit();
		}
		if (num >= 81)
		{
			using SqliteTransaction v81Transaction = sqliteConnection.BeginTransaction();
			if (!HasCompleteV81Schema(sqliteConnection, v81Transaction))
				throw new InvalidDataException("Incomplete V81 token currency schema lineage");
			v81Transaction.Commit();
		}
		if (num >= 82)
		{
			using SqliteTransaction v82Transaction = sqliteConnection.BeginTransaction();
			if (!HasCompleteV81Schema(sqliteConnection, v82Transaction) || !HasColumn(sqliteConnection, "character_mail", "body", v82Transaction))
				throw new InvalidDataException("Incomplete V82 mail body schema lineage");
			v82Transaction.Commit();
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
			(string, string)[] array = new(string, string)[5]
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
			bool hasOdysseyCreated = HasColumn(sqliteConnection, "character", "odyssey_created", sqliteTransaction63);
			bool hasOdysseyGraduated = HasColumn(sqliteConnection, "character", "odyssey_graduated", sqliteTransaction63);
			bool hasCreationOptions = HasColumn(sqliteConnection, "character", "creation_options", sqliteTransaction63);
			bool hasAccountOdysseyCreation = HasTable(sqliteConnection, "account_odyssey_creation", sqliteTransaction63);
			bool hasCharacterOdysseyCompleted = HasTable(sqliteConnection, "character_odyssey_completed", sqliteTransaction63);
			bool hasCharacterOdysseyReward = HasTable(sqliteConnection, "character_odyssey_reward", sqliteTransaction63);
			int odysseyObjects = Convert.ToInt32(hasOdysseyCreated) + Convert.ToInt32(hasOdysseyGraduated)
				+ Convert.ToInt32(hasCreationOptions) + Convert.ToInt32(hasAccountOdysseyCreation)
				+ Convert.ToInt32(hasCharacterOdysseyCompleted) + Convert.ToInt32(hasCharacterOdysseyReward);
			if (odysseyObjects == 0)
			{
				SqliteOdysseyStore.Migrate(sqliteConnection, sqliteTransaction63);
			}
			if (!HasCompleteOdysseySchema(sqliteConnection, sqliteTransaction63))
			{
				throw new InvalidDataException("Incomplete Odyssey schema lineage");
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
			bool hasAccountBlackDiamond = HasTable(sqliteConnection, "account_black_diamond", sqliteTransaction67);
			bool hasFatigueBonusUsed = HasColumn(sqliteConnection, "character_fatigue", "bonus_used", sqliteTransaction67);
			if (!hasAccountBlackDiamond && !hasFatigueBonusUsed)
			{
				SqliteBlackDiamondStore.Migrate(sqliteConnection, sqliteTransaction67);
			}
			if (!HasCompleteBlackDiamondSchema(sqliteConnection, sqliteTransaction67))
			{
				throw new InvalidDataException("Incomplete Black Diamond schema lineage");
			}
			bool num2 = HasTable(sqliteConnection, "character_boostup_training", sqliteTransaction67);
			bool flag = HasTable(sqliteConnection, "character_boostup_training_claim", sqliteTransaction67);
			if (num2 != flag)
			{
				throw new InvalidDataException("Incomplete training schema lineage");
			}
			if (!num2)
			{
				SqliteBoostUpTrainingStore.Migrate(sqliteConnection, sqliteTransaction67);
			}
			WriteVersion(sqliteConnection, 68, sqliteTransaction67);
			sqliteTransaction67.Commit();
		}
		if (num < 69)
		{
			using SqliteTransaction sqliteTransaction68 = sqliteConnection.BeginTransaction();
			bool num3 = HasTable(sqliteConnection, "character_boostup_training", sqliteTransaction68);
			bool flag2 = HasTable(sqliteConnection, "character_boostup_training_claim", sqliteTransaction68);
			if (num3 != flag2)
			{
				throw new InvalidDataException("Incomplete training schema lineage");
			}
			if (!num3)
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
			if (!HasCompleteActivityEventSchema(sqliteConnection, sqliteTransaction69))
			{
				throw new InvalidDataException("Incomplete activity event schema lineage");
			}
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
			if (!HasCompleteFixedSlotIndex(sqliteConnection, sqliteTransaction71))
			{
				throw new InvalidDataException("Incomplete fixed-slot index lineage");
			}
			WriteVersion(sqliteConnection, 72, sqliteTransaction71);
			sqliteTransaction71.Commit();
		}
		if (num < 73)
		{
			using SqliteTransaction sqliteTransaction72 = sqliteConnection.BeginTransaction();
			using SqliteCommand sqliteCommand39 = sqliteConnection.CreateCommand();
			sqliteCommand39.Transaction = sqliteTransaction72;
			sqliteCommand39.CommandText = "CREATE TABLE IF NOT EXISTS character_expert_job(\r\n    character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,\r\n    job INTEGER NOT NULL CHECK(job BETWEEN 1 AND 4),\r\n    level INTEGER NOT NULL CHECK(level BETWEEN 1 AND 255),\r\n    experience INTEGER NOT NULL CHECK(experience >= 0),\r\n    updated_at INTEGER NOT NULL\r\n);";
			sqliteCommand39.ExecuteNonQuery();
			if (!HasCompleteExpertJobSchema(sqliteConnection, sqliteTransaction72))
			{
				throw new InvalidDataException("Incomplete expert-job schema lineage");
			}
			WriteVersion(sqliteConnection, 73, sqliteTransaction72);
			sqliteTransaction72.Commit();
		}
		if (num < 74)
		{
			using SqliteTransaction sqliteTransaction73 = sqliteConnection.BeginTransaction();
			SqliteFatigueStore.MigrateOrdinaryRooms(sqliteConnection, sqliteTransaction73);
			if (!HasCompleteOrdinaryRoomFatigueReceipt(sqliteConnection, sqliteTransaction73))
			{
				throw new InvalidDataException("Incomplete ordinary room fatigue receipt lineage");
			}
			WriteVersion(sqliteConnection, 74, sqliteTransaction73);
			sqliteTransaction73.Commit();
		}
		if (num < 75)
		{
			using SqliteTransaction sqliteTransaction74 = sqliteConnection.BeginTransaction();
			using SqliteCommand sqliteCommand40 = sqliteConnection.CreateCommand();
			sqliteCommand40.Transaction = sqliteTransaction74;
			sqliteCommand40.CommandText = "CREATE TABLE IF NOT EXISTS account_finished_quest(\r\n    account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,\r\n    quest_id INTEGER NOT NULL CHECK(quest_id BETWEEN 1 AND 65534),\r\n    response BLOB NOT NULL CHECK(length(response)>0),\r\n    PRIMARY KEY(account_id,quest_id));\r\nCREATE TABLE IF NOT EXISTS account_season_level(\r\n    account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,\r\n    season INTEGER NOT NULL CHECK(season>0),\r\n    experience INTEGER NOT NULL CHECK(experience BETWEEN 0 AND 4294967295),\r\n    claimed_rewards INTEGER NOT NULL CHECK(claimed_rewards BETWEEN 0 AND 4294967295),\r\n    acquisitions INTEGER NOT NULL CHECK(acquisitions>=0), revision INTEGER NOT NULL CHECK(revision>=0),\r\n    PRIMARY KEY(account_id,season));\r\nCREATE TABLE IF NOT EXISTS account_season_week(\r\n    account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,\r\n    season INTEGER NOT NULL CHECK(season>0),\r\n    week TEXT NOT NULL,\r\n    source_id INTEGER NOT NULL CHECK(source_id BETWEEN 1 AND 4294967294),\r\n    source_type INTEGER NOT NULL CHECK(source_type BETWEEN 1 AND 6),\r\n    client_source INTEGER NOT NULL CHECK(client_source IN(0,1)),\r\n    count INTEGER NOT NULL CHECK(count BETWEEN 0 AND 4294967295),\r\n    experience INTEGER NOT NULL CHECK(experience BETWEEN 0 AND 4294967295),\r\n    bonus_experience INTEGER NOT NULL CHECK(bonus_experience BETWEEN 0 AND 4294967295),\r\n    PRIMARY KEY(account_id,season,week,source_id,source_type,client_source),\r\n    FOREIGN KEY(account_id,season) REFERENCES account_season_level(account_id,season) ON DELETE CASCADE);";
			sqliteCommand40.ExecuteNonQuery();
			if (!HasCompleteAccountQuestSeasonSchema(sqliteConnection, sqliteTransaction74))
			{
				throw new InvalidDataException("Incomplete account quest/season schema lineage");
			}
			WriteVersion(sqliteConnection, 75, sqliteTransaction74);
			sqliteTransaction74.Commit();
		}
		if (num < 76)
		{
			using SqliteTransaction sqliteTransaction75 = sqliteConnection.BeginTransaction();
			using SqliteCommand sqliteCommand41 = sqliteConnection.CreateCommand();
			sqliteCommand41.Transaction = sqliteTransaction75;
			sqliteCommand41.CommandText = "CREATE TABLE IF NOT EXISTS account_crimson_mine(\r\n    account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,\r\n    period TEXT NOT NULL, revision INTEGER NOT NULL CHECK(revision>=0),\r\n    payload BLOB NOT NULL CHECK(length(payload) BETWEEN 1 AND 2097152),\r\n    PRIMARY KEY(account_id,period));\r\nCREATE TABLE IF NOT EXISTS account_paradox_state(\r\n    account_id INTEGER PRIMARY KEY REFERENCES account(account_id) ON DELETE CASCADE,\r\n    revision INTEGER NOT NULL CHECK(revision>=0),\r\n    rules_hash TEXT NOT NULL CHECK(length(rules_hash)=64),\r\n    region INTEGER NOT NULL CHECK(region BETWEEN 0 AND 255),\r\n    payload BLOB NOT NULL CHECK(length(payload) BETWEEN 1 AND 2097152));\r\nCREATE TABLE IF NOT EXISTS character_proficiency(\r\n    character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,\r\n    level INTEGER NOT NULL CHECK(level>=0), experience INTEGER NOT NULL CHECK(experience>=0));";
			sqliteCommand41.ExecuteNonQuery();
			if (!HasCompleteV76Schema(sqliteConnection, sqliteTransaction75))
			{
				throw new InvalidDataException("Incomplete V76 schema lineage");
			}
			WriteVersion(sqliteConnection, 76, sqliteTransaction75);
			sqliteTransaction75.Commit();
		}
		if (num < 77)
		{
			using SqliteTransaction sqliteTransaction76 = sqliteConnection.BeginTransaction();
			SqliteActivityEventStore.Migrate(sqliteConnection, sqliteTransaction76);
			if (!HasCompleteActivityEventSchema(sqliteConnection, sqliteTransaction76))
			{
				throw new InvalidDataException("Incomplete activity event schema lineage");
			}
			WriteVersion(sqliteConnection, 77, sqliteTransaction76);
			sqliteTransaction76.Commit();
		}
		if (num < 78)
		{
			using SqliteTransaction sqliteTransaction77 = sqliteConnection.BeginTransaction();
			using SqliteCommand sqliteCommand42 = sqliteConnection.CreateCommand();
			sqliteCommand42.Transaction = sqliteTransaction77;
			sqliteCommand42.CommandText = "ALTER TABLE character_quest ADD COLUMN cycle_key TEXT;\r\nCREATE TABLE character_quest_cycle_completion(\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    quest_id INTEGER NOT NULL CHECK(quest_id BETWEEN 1 AND 65534),\r\n    cycle_key TEXT NOT NULL CHECK(length(cycle_key) BETWEEN 1 AND 64),\r\n    response BLOB NOT NULL CHECK(length(response)>0),\r\n    completed_at INTEGER NOT NULL,\r\n    PRIMARY KEY(character_id,quest_id,cycle_key));\r\nCREATE TABLE account_quest_cycle_completion(\r\n    account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,\r\n    quest_id INTEGER NOT NULL CHECK(quest_id BETWEEN 1 AND 65534),\r\n    cycle_key TEXT NOT NULL CHECK(length(cycle_key) BETWEEN 1 AND 64),\r\n    completed_by_character INTEGER NOT NULL,\r\n    response BLOB NOT NULL CHECK(length(response)>0),\r\n    completed_at INTEGER NOT NULL,\r\n    PRIMARY KEY(account_id,quest_id,cycle_key));\r\nCREATE TABLE character_quest_cycle_reward(\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    quest_id INTEGER NOT NULL CHECK(quest_id BETWEEN 1 AND 65534),\r\n    cycle_key TEXT NOT NULL CHECK(length(cycle_key) BETWEEN 1 AND 64),\r\n    ordinal INTEGER NOT NULL CHECK(ordinal BETWEEN 0 AND 255),\r\n    item_id INTEGER NOT NULL CHECK(item_id BETWEEN 0 AND 4294967294),\r\n    state BLOB NOT NULL CHECK(length(state)=13),\r\n    PRIMARY KEY(character_id,quest_id,cycle_key,ordinal));";
			sqliteCommand42.ExecuteNonQuery();
			if (!HasCompleteV78Schema(sqliteConnection, sqliteTransaction77))
			{
				throw new InvalidDataException("Incomplete V78 quest-cycle schema lineage");
			}
			WriteVersion(sqliteConnection, 78, sqliteTransaction77);
			sqliteTransaction77.Commit();
		}
		if (num < 79)
		{
			using SqliteTransaction sqliteTransaction78 = sqliteConnection.BeginTransaction();
			using SqliteCommand sqliteCommand43 = sqliteConnection.CreateCommand();
			sqliteCommand43.Transaction = sqliteTransaction78;
			sqliteCommand43.CommandText = "CREATE TABLE server_group_quest_active(\r\n    server_group INTEGER NOT NULL CHECK(server_group BETWEEN 0 AND 255),\r\n    account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    quest_id INTEGER NOT NULL CHECK(quest_id BETWEEN 1 AND 65534),\r\n    remaining INTEGER NOT NULL CHECK(remaining>=0),\r\n    cycle_key TEXT,\r\n    PRIMARY KEY(server_group,character_id,quest_id));\r\nCREATE TABLE server_group_quest_completion(\r\n    server_group INTEGER NOT NULL CHECK(server_group BETWEEN 0 AND 255),\r\n    account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,\r\n    quest_id INTEGER NOT NULL CHECK(quest_id BETWEEN 1 AND 65534),\r\n    cycle_key TEXT NOT NULL CHECK(length(cycle_key)<=64),\r\n    completed_by_character INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    response BLOB NOT NULL CHECK(length(response)>0),\r\n    completed_at INTEGER NOT NULL,\r\n    PRIMARY KEY(server_group,account_id,quest_id,cycle_key));\r\nCREATE TABLE server_group_quest_reward(\r\n    server_group INTEGER NOT NULL CHECK(server_group BETWEEN 0 AND 255),\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    quest_id INTEGER NOT NULL CHECK(quest_id BETWEEN 1 AND 65534),\r\n    cycle_key TEXT NOT NULL CHECK(length(cycle_key)<=64),\r\n    ordinal INTEGER NOT NULL CHECK(ordinal BETWEEN 0 AND 255),\r\n    item_id INTEGER NOT NULL CHECK(item_id BETWEEN 0 AND 4294967294),\r\n    state BLOB NOT NULL CHECK(length(state)=13),\r\n    PRIMARY KEY(server_group,character_id,quest_id,cycle_key,ordinal));\r\nCREATE TABLE server_group_quest_answer(\r\n    server_group INTEGER NOT NULL CHECK(server_group BETWEEN 0 AND 255),\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    quest_id INTEGER NOT NULL CHECK(quest_id BETWEEN 1 AND 65534),\r\n    answer INTEGER NOT NULL CHECK(answer BETWEEN 0 AND 255),\r\n    PRIMARY KEY(server_group,character_id,quest_id));\r\nCREATE TABLE server_group_quest_event(\r\n    server_group INTEGER NOT NULL CHECK(server_group BETWEEN 0 AND 255),\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    quest_id INTEGER NOT NULL CHECK(quest_id BETWEEN 1 AND 65534),\r\n    event_key TEXT NOT NULL,\r\n    PRIMARY KEY(server_group,character_id,quest_id,event_key));\r\nCREATE INDEX server_group_quest_account_completion ON server_group_quest_completion(server_group,account_id,quest_id,cycle_key);";
			sqliteCommand43.ExecuteNonQuery();
			if (!HasCompleteV79Schema(sqliteConnection, sqliteTransaction78))
			{
				throw new InvalidDataException("Incomplete V79 server-group quest schema lineage");
			}
			WriteVersion(sqliteConnection, 79, sqliteTransaction78);
			sqliteTransaction78.Commit();
		}
		if (num < 80)
		{
			using SqliteTransaction v80Transaction = sqliteConnection.BeginTransaction();
			SqliteSkinStore.MigrateFullStorage(sqliteConnection, v80Transaction);
			if (!HasCompleteV80Schema(sqliteConnection, v80Transaction))
				throw new InvalidDataException("Incomplete V80 skin storage schema lineage");
			WriteVersion(sqliteConnection, 80, v80Transaction);
			v80Transaction.Commit();
		}
		if (num < 81)
		{
			using SqliteTransaction v81Transaction = sqliteConnection.BeginTransaction();
			using SqliteCommand v81Command = sqliteConnection.CreateCommand();
			v81Command.Transaction = v81Transaction;
			v81Command.CommandText = """
				CREATE TABLE account_token(
				    account_id INTEGER NOT NULL PRIMARY KEY REFERENCES account(account_id) ON DELETE CASCADE,
				    balance INTEGER NOT NULL CHECK(typeof(balance)='integer' AND balance BETWEEN 0 AND 2147483647));
				CREATE TABLE account_token_receipt(
				    account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
				    operation_key TEXT NOT NULL CHECK(length(operation_key) BETWEEN 1 AND 128),
				    fingerprint TEXT NOT NULL CHECK(length(fingerprint)=64),
				    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
				    mail_id INTEGER NOT NULL,
				    amount INTEGER NOT NULL CHECK(typeof(amount)='integer' AND amount BETWEEN 1 AND 2147483647),
				    created_at TEXT NOT NULL,
				    PRIMARY KEY(account_id,operation_key));
				CREATE UNIQUE INDEX account_token_receipt_mail ON account_token_receipt(mail_id);
				ALTER TABLE character_mail ADD COLUMN token_amount INTEGER NOT NULL DEFAULT 0 CHECK(typeof(token_amount)='integer' AND token_amount BETWEEN 0 AND 2147483647);
				""";
			v81Command.ExecuteNonQuery();
			if (!HasCompleteV81Schema(sqliteConnection, v81Transaction))
				throw new InvalidDataException("Incomplete V81 token currency schema lineage");
			WriteVersion(sqliteConnection, 81, v81Transaction);
			v81Transaction.Commit();
		}
		if (num < 82)
		{
			using SqliteTransaction v82Transaction = sqliteConnection.BeginTransaction();
			using SqliteCommand v82Command = sqliteConnection.CreateCommand();
			v82Command.Transaction = v82Transaction;
			v82Command.CommandText = "ALTER TABLE character_mail ADD COLUMN body TEXT NOT NULL DEFAULT '' CHECK(length(CAST(body AS BLOB))<=65536);";
			v82Command.ExecuteNonQuery();
			if (!HasCompleteV81Schema(sqliteConnection, v82Transaction) || !HasColumn(sqliteConnection, "character_mail", "body", v82Transaction))
				throw new InvalidDataException("Incomplete V82 mail body schema lineage");
			WriteVersion(sqliteConnection, 82, v82Transaction);
			v82Transaction.Commit();
		}
		if (num < 83)
		{
			using SqliteTransaction desktopTransaction = sqliteConnection.BeginTransaction();
			using SqliteCommand desktopCommand = sqliteConnection.CreateCommand();
			desktopCommand.Transaction = desktopTransaction;
			desktopCommand.CommandText = SqliteReturnSystemStore.Schema;
			desktopCommand.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 83, desktopTransaction);
			desktopTransaction.Commit();
		}
		if (num >= 83)
		{
			using SqliteCommand desktopCheck = sqliteConnection.CreateCommand();
			desktopCheck.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name IN ('desktop_growth_state','desktop_growth_clear','return_system_state','return_system_mission','return_system_receipt');";
			if (Convert.ToInt32(desktopCheck.ExecuteScalar()) != 5) throw new InvalidDataException("Incomplete V83 desktop system schema lineage");
		}
		if (num < 84)
		{
			using SqliteTransaction timingTransaction = sqliteConnection.BeginTransaction();
			using SqliteCommand timingCommand = sqliteConnection.CreateCommand();
			timingCommand.Transaction = timingTransaction;
			timingCommand.CommandText = SqliteClientTimingStore.Schema;
			timingCommand.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 84, timingTransaction);
			timingTransaction.Commit();
		}
		using (SqliteCommand timingCheck = sqliteConnection.CreateCommand())
		{
			timingCheck.CommandText = "SELECT COUNT(*) FROM pragma_table_info('client_timing_state') WHERE name IN ('account_id','character_id','marker','opaque_tag','elapsed','min_elapsed','max_elapsed','samples','first_seen','last_seen');";
			if (Convert.ToInt32(timingCheck.ExecuteScalar()) != 10)
				throw new InvalidDataException("Incomplete V84 client timing schema lineage");
		}
		if (num < 85)
		{
			using SqliteTransaction noticeTransaction = sqliteConnection.BeginTransaction();
			using SqliteCommand noticeCommand = sqliteConnection.CreateCommand();
			noticeCommand.Transaction = noticeTransaction;
			noticeCommand.CommandText = SqliteClientNoticeFlagStore.Schema;
			noticeCommand.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 85, noticeTransaction);
			noticeTransaction.Commit();
		}
		using (SqliteCommand noticeCheck = sqliteConnection.CreateCommand())
		{
			noticeCheck.CommandText = "SELECT COUNT(*) FROM pragma_table_info('client_notice_flag') WHERE name IN ('account_id','character_id','flag_index');";
			if (Convert.ToInt32(noticeCheck.ExecuteScalar()) != 3)
				throw new InvalidDataException("Incomplete V85 client notice flag schema lineage");
		}
		if (num < 86)
		{
			using SqliteTransaction reportTransaction = sqliteConnection.BeginTransaction();
			using SqliteCommand reportCommand = sqliteConnection.CreateCommand();
			reportCommand.Transaction = reportTransaction;
			reportCommand.CommandText = SqliteClientReport1563Store.Schema;
			reportCommand.ExecuteNonQuery();
			WriteVersion(sqliteConnection, 86, reportTransaction);
			reportTransaction.Commit();
		}
		using (SqliteCommand reportCheck = sqliteConnection.CreateCommand())
		{
			reportCheck.CommandText = "SELECT COUNT(*) FROM pragma_table_info('client_report_1563') WHERE name IN ('account_id','character_id','metric_key','metric_value','min_value','max_value','samples','first_seen','last_seen');";
			if (Convert.ToInt32(reportCheck.ExecuteScalar()) != 9)
				throw new InvalidDataException("Incomplete V86 client report schema lineage");
		}
		if (num < 87)
        {
            using var networkTransaction = sqliteConnection.BeginTransaction();
            using var networkCommand = sqliteConnection.CreateCommand();
            networkCommand.Transaction = networkTransaction;
            networkCommand.CommandText = SqliteNetworkReport2Store.Schema;
            networkCommand.ExecuteNonQuery();
            WriteVersion(sqliteConnection, 87, networkTransaction);
            networkTransaction.Commit();
        }
        using (var networkCheck = sqliteConnection.CreateCommand())
        {
            networkCheck.CommandText = "SELECT COUNT(*) FROM pragma_table_info('network_report_2') WHERE name IN ('account_id','kind','field_a','field_b','field_c','field_d','text_bytes','text_sha256','revisions','first_seen','last_seen')";
            if (Convert.ToInt32(networkCheck.ExecuteScalar()) != 11)
                throw new InvalidDataException("Incomplete V87 network report schema lineage");
        }
        if (num < 88)
        {
            using var snapshotTransaction = sqliteConnection.BeginTransaction();
            using var snapshotCommand = sqliteConnection.CreateCommand();
            snapshotCommand.Transaction = snapshotTransaction;
            snapshotCommand.CommandText = SqliteStateSnapshot117Store.Schema;
            snapshotCommand.ExecuteNonQuery();
            WriteVersion(sqliteConnection, 88, snapshotTransaction);
            snapshotTransaction.Commit();
        }
        using (var snapshotCheck = sqliteConnection.CreateCommand())
        {
            snapshotCheck.CommandText = "SELECT COUNT(*) FROM pragma_table_info('client_state_snapshot_117') WHERE name IN ('account_id','character_id','snapshot','snapshot_sha256','revisions','first_seen','last_seen')";
            if (Convert.ToInt32(snapshotCheck.ExecuteScalar()) != 7)
                throw new InvalidDataException("Incomplete V88 state snapshot schema lineage");
        }
        if (num < 89)
        {
            using var batchTransaction = sqliteConnection.BeginTransaction();
            using var batchCommand = sqliteConnection.CreateCommand();
            batchCommand.Transaction = batchTransaction;
            batchCommand.CommandText = SqliteBatchSnapshot744Store.Schema;
            batchCommand.ExecuteNonQuery();
            WriteVersion(sqliteConnection, 89, batchTransaction);
            batchTransaction.Commit();
        }
        using (var batchCheck = sqliteConnection.CreateCommand())
        {
            batchCheck.CommandText = "SELECT COUNT(*) FROM pragma_table_info('client_batch_snapshot_744') WHERE name IN ('account_id','character_id','snapshot','snapshot_sha256','revisions','first_seen','last_seen')";
            if (Convert.ToInt32(batchCheck.ExecuteScalar()) != 7)
                throw new InvalidDataException("Incomplete V89 C744 batch snapshot schema lineage");
        }
        if (num < 90)
        {
            using var selectionTransaction = sqliteConnection.BeginTransaction();
            using var selectionCommand = sqliteConnection.CreateCommand();
            selectionCommand.Transaction = selectionTransaction;
            selectionCommand.CommandText = SqliteSelectionListSnapshot2257Store.Schema;
            selectionCommand.ExecuteNonQuery();
            WriteVersion(sqliteConnection, 90, selectionTransaction);
            selectionTransaction.Commit();
        }
        using (var selectionCheck = sqliteConnection.CreateCommand())
        {
            selectionCheck.CommandText = "SELECT COUNT(*) FROM pragma_table_info('client_selection_snapshot_2257') WHERE name IN ('account_id','character_id','snapshot','snapshot_sha256','revisions','first_seen','last_seen')";
            if (Convert.ToInt32(selectionCheck.ExecuteScalar()) != 7)
                throw new InvalidDataException("Incomplete V90 C2257 selection snapshot schema lineage");
        }
        if (num < 91)
        {
            using var metricsTransaction = sqliteConnection.BeginTransaction();
            using var metricsCommand = sqliteConnection.CreateCommand();
            metricsCommand.Transaction = metricsTransaction;
            metricsCommand.CommandText = SqliteRuntimeMetricsSnapshot194Store.Schema;
            metricsCommand.ExecuteNonQuery();
            WriteVersion(sqliteConnection, 91, metricsTransaction);
            metricsTransaction.Commit();
        }
        using (var metricsCheck = sqliteConnection.CreateCommand())
        {
            metricsCheck.CommandText = "SELECT COUNT(*) FROM pragma_table_info('client_runtime_metrics_snapshot_194') WHERE name IN ('account_id','character_id','snapshot','snapshot_sha256','revisions','first_seen','last_seen')";
            if (Convert.ToInt32(metricsCheck.ExecuteScalar()) != 7)
                throw new InvalidDataException("Incomplete V91 C194 runtime metrics snapshot schema lineage");
        }
        if (num < 92)
        {
            using var timingTransaction = sqliteConnection.BeginTransaction();
            using var timingCommand = sqliteConnection.CreateCommand();
            timingCommand.Transaction = timingTransaction;
            timingCommand.CommandText = SqliteTimingReport250Store.Schema;
            timingCommand.ExecuteNonQuery();
            WriteVersion(sqliteConnection, 92, timingTransaction);
            timingTransaction.Commit();
        }
        using (var timingCheck = sqliteConnection.CreateCommand())
        {
            timingCheck.CommandText = "SELECT COUNT(*) FROM pragma_table_info('client_timing_report_250') WHERE name IN ('account_id','character_id','snapshot','snapshot_sha256','count7','count8','revisions','first_seen','last_seen')";
            if (Convert.ToInt32(timingCheck.ExecuteScalar()) != 9)
                throw new InvalidDataException("Incomplete V92 C250 timing report schema lineage");
        }
        if (num < 93)
        {
            using var phaseTransaction = sqliteConnection.BeginTransaction();
            using var phaseCommand = sqliteConnection.CreateCommand();
            phaseCommand.Transaction = phaseTransaction;
            phaseCommand.CommandText = SqlitePhaseTimingReport279Store.Schema;
            phaseCommand.ExecuteNonQuery();
            WriteVersion(sqliteConnection, 93, phaseTransaction);
            phaseTransaction.Commit();
        }
        using (var phaseCheck = sqliteConnection.CreateCommand())
        {
            phaseCheck.CommandText = "SELECT COUNT(*) FROM pragma_table_info('client_phase_timing_report_279') WHERE name IN ('account_id','character_id','snapshot','snapshot_sha256','phase_count','nested_count','has_key1','revisions','first_seen','last_seen')";
            if (Convert.ToInt32(phaseCheck.ExecuteScalar()) != 10)
                throw new InvalidDataException("Incomplete V93 C279 phase timing report schema lineage");
        }
        if (num < 94)
        {
            using var inputTransaction = sqliteConnection.BeginTransaction();
            using var inputCommand = sqliteConnection.CreateCommand();
            inputCommand.Transaction = inputTransaction;
            inputCommand.CommandText = SqliteInputCounterReport465Store.Schema;
            inputCommand.ExecuteNonQuery();
            WriteVersion(sqliteConnection, 94, inputTransaction);
            inputTransaction.Commit();
        }
        using (var inputCheck = sqliteConnection.CreateCommand())
        {
            inputCheck.CommandText = "SELECT COUNT(*) FROM pragma_table_info('client_input_counter_report_465') WHERE name IN ('account_id','character_id','snapshot','snapshot_sha256','report_mode','counter_value','elapsed_seconds','revisions','first_seen','last_seen')";
            if (Convert.ToInt32(inputCheck.ExecuteScalar()) != 10)
                throw new InvalidDataException("Incomplete V94 C465 input counter report schema lineage");
        }
        if (num < 95)
        {
            using var weeklyTransaction = sqliteConnection.BeginTransaction();
            using var weeklyCommand = sqliteConnection.CreateCommand();
            weeklyCommand.Transaction = weeklyTransaction;
            weeklyCommand.CommandText = SqliteWeeklyDungeonLayoutStore.Schema;
            weeklyCommand.ExecuteNonQuery();
            WriteVersion(sqliteConnection, 95, weeklyTransaction);
            weeklyTransaction.Commit();
        }
        using (var weeklyCheck = sqliteConnection.CreateCommand())
        {
            weeklyCheck.CommandText = "SELECT COUNT(*) FROM pragma_table_info('account_weekly_dungeon_layout') WHERE name IN ('account_id','slots','slots_sha256','revisions','first_seen','last_seen')";
            if (Convert.ToInt32(weeklyCheck.ExecuteScalar()) != 6)
                throw new InvalidDataException("Incomplete V95 weekly dungeon layout schema lineage");
        }
        if (num < 96)
        {
            using var reportTransaction = sqliteConnection.BeginTransaction();
            using var reportCommand = sqliteConnection.CreateCommand();
            reportCommand.Transaction = reportTransaction;
            reportCommand.CommandText = SqliteDiagnosticReport585Store.Schema;
            reportCommand.ExecuteNonQuery();
            WriteVersion(sqliteConnection, 96, reportTransaction);
            reportTransaction.Commit();
        }
        using (var reportCheck = sqliteConnection.CreateCommand())
        {
            reportCheck.CommandText = "SELECT COUNT(*) FROM pragma_table_info('client_diagnostic_report_585') WHERE name IN ('account_id','character_id','report_type','snapshot','snapshot_sha256','revisions','first_seen','last_seen')";
            if (Convert.ToInt32(reportCheck.ExecuteScalar()) != 8)
                throw new InvalidDataException("Incomplete V96 C585 diagnostic report schema lineage");
        }
        if (num < 97)
        {
            using var skillUseTransaction = sqliteConnection.BeginTransaction();
            using var skillUseCommand = sqliteConnection.CreateCommand();
            skillUseCommand.Transaction = skillUseTransaction;
            skillUseCommand.CommandText = SqliteSkillUseStore.Schema;
            skillUseCommand.ExecuteNonQuery();
            WriteVersion(sqliteConnection, 97, skillUseTransaction);
            skillUseTransaction.Commit();
        }
        using (var skillUseCheck = sqliteConnection.CreateCommand())
        {
            skillUseCheck.CommandText = "SELECT COUNT(*) FROM pragma_table_info('character_skill_use') WHERE name IN ('account_id','character_id','skill_id','learned_level','cooldown_ms','uses','last_request','first_used_at','last_used_at','ready_at')";
            if (Convert.ToInt32(skillUseCheck.ExecuteScalar()) != 10)
                throw new InvalidDataException("Incomplete V97 skill-use schema lineage");
        }
        if (num < 98)
        {
            using var probeTransaction = sqliteConnection.BeginTransaction();
            using var probeCommand = sqliteConnection.CreateCommand();
            probeCommand.Transaction = probeTransaction;
            probeCommand.CommandText = SqlitePeriodicProbe1270Store.Schema;
            probeCommand.ExecuteNonQuery();
            WriteVersion(sqliteConnection, 98, probeTransaction);
            probeTransaction.Commit();
        }
        using (var probeCheck = sqliteConnection.CreateCommand())
        {
            probeCheck.CommandText = "SELECT COUNT(*) FROM pragma_table_info('client_periodic_probe_1270') WHERE name IN ('account_id','character_id','received_count','first_seen_ms','last_seen_ms')";
            if (Convert.ToInt32(probeCheck.ExecuteScalar()) != 5)
                throw new InvalidDataException("Incomplete V98 periodic probe schema lineage");
        }
        if (num < 99)
        {
            using var epicTransaction = sqliteConnection.BeginTransaction();
            using var epicCommand = sqliteConnection.CreateCommand();
            epicCommand.Transaction = epicTransaction;
            epicCommand.CommandText = SqliteEpicCollect1907Store.Schema;
            epicCommand.ExecuteNonQuery();
            WriteVersion(sqliteConnection, 99, epicTransaction);
            epicTransaction.Commit();
        }
        using (var epicCheck = sqliteConnection.CreateCommand())
        {
            epicCheck.CommandText = "SELECT COUNT(*) FROM pragma_table_info('client_epic_collect_request_1907') WHERE name IN ('account_id','character_id','mode','last_value','last_request','received_count','first_seen_ms','last_seen_ms')";
            if (Convert.ToInt32(epicCheck.ExecuteScalar()) != 8)
                throw new InvalidDataException("Incomplete V99 epic-event receipt schema lineage");
        }
        if (num < 100)
        {
            using var appearanceTransaction = sqliteConnection.BeginTransaction();
            using var appearanceCommand = sqliteConnection.CreateCommand();
            appearanceCommand.Transaction = appearanceTransaction;
            appearanceCommand.CommandText = SqliteWeaponAppearance1592Store.Schema;
            appearanceCommand.ExecuteNonQuery();
            WriteVersion(sqliteConnection, 100, appearanceTransaction);
            appearanceTransaction.Commit();
        }
        using (var appearanceCheck = sqliteConnection.CreateCommand())
        {
            appearanceCheck.CommandText = "SELECT COUNT(*) FROM pragma_table_info('client_weapon_appearance_request_1592') WHERE name IN ('account_id','character_id','mode','last_slot','last_request','received_count','first_seen_ms','last_seen_ms')";
            if (Convert.ToInt32(appearanceCheck.ExecuteScalar()) != 8)
                throw new InvalidDataException("Incomplete V100 weapon-appearance receipt schema lineage");
        }
        if (num < 101)
        {
            using var illusionTransaction = sqliteConnection.BeginTransaction();
            using var illusionCommand = sqliteConnection.CreateCommand();
            illusionCommand.Transaction = illusionTransaction;
            illusionCommand.CommandText = SqliteIllusion1317Store.Schema;
            illusionCommand.ExecuteNonQuery();
            WriteVersion(sqliteConnection, 101, illusionTransaction);
            illusionTransaction.Commit();
        }
        using (var illusionCheck = sqliteConnection.CreateCommand())
        {
            illusionCheck.CommandText = "SELECT COUNT(*) FROM pragma_table_info('client_illusion_request_1317') WHERE name IN ('account_id','character_id','last_request','received_count','first_seen_ms','last_seen_ms')";
            if (Convert.ToInt32(illusionCheck.ExecuteScalar()) != 6)
                throw new InvalidDataException("Incomplete V101 illusion receipt schema lineage");
        }
        if (num < 102)
        {
            using var missionTransaction = sqliteConnection.BeginTransaction();
            using var missionCommand = sqliteConnection.CreateCommand();
            missionCommand.Transaction = missionTransaction;
            missionCommand.CommandText = SqliteMissionRequest1982Store.Schema;
            missionCommand.ExecuteNonQuery();
            WriteVersion(sqliteConnection, 102, missionTransaction);
            missionTransaction.Commit();
        }
        using (var missionCheck = sqliteConnection.CreateCommand())
        {
            missionCheck.CommandText = "SELECT COUNT(*) FROM pragma_table_info('client_mission_request_1982') WHERE name IN ('account_id','character_id','request_key','last_request','received_count','first_seen_ms','last_seen_ms')";
            if (Convert.ToInt32(missionCheck.ExecuteScalar()) != 7)
                throw new InvalidDataException("Incomplete V102 mission request schema lineage");
        }
        if (num < 103)
        {
            using var favoriteTransaction = sqliteConnection.BeginTransaction();
            using var favoriteCommand = sqliteConnection.CreateCommand();
            favoriteCommand.Transaction = favoriteTransaction;
            favoriteCommand.CommandText = SqliteReplayFavoriteStore.Schema;
            favoriteCommand.ExecuteNonQuery();
            WriteVersion(sqliteConnection, 103, favoriteTransaction);
            favoriteTransaction.Commit();
        }
        using (var favoriteCheck = sqliteConnection.CreateCommand())
        {
            favoriteCheck.CommandText = "SELECT COUNT(*) FROM pragma_table_info('character_replay_favorite') WHERE name IN ('account_id','character_id','server_id','name','context','created_ms','updated_ms')";
            if (Convert.ToInt32(favoriteCheck.ExecuteScalar()) != 7)
                throw new InvalidDataException("Incomplete V103 replay favorite schema lineage");
        }
        if (num < 104)
        {
            using var optionTransaction = sqliteConnection.BeginTransaction();
            using var optionCommand = sqliteConnection.CreateCommand();
            optionCommand.Transaction = optionTransaction;
            optionCommand.CommandText = SqliteRawOption1394Store.Schema;
            optionCommand.ExecuteNonQuery();
            WriteVersion(sqliteConnection, 104, optionTransaction);
            optionTransaction.Commit();
        }
        using (var optionCheck = sqliteConnection.CreateCommand())
        {
            optionCheck.CommandText = "SELECT COUNT(*) FROM pragma_table_info('character_raw_option_1394') WHERE name IN ('account_id','character_id','enabled','updated_ms')";
            if (Convert.ToInt32(optionCheck.ExecuteScalar()) != 4)
                throw new InvalidDataException("Incomplete V104 raw option1394 schema lineage");
        }
        if (num < 105)
        {
            using var intakeTransaction = sqliteConnection.BeginTransaction();
            using var intakeCommand = sqliteConnection.CreateCommand();
            intakeCommand.Transaction = intakeTransaction;
            intakeCommand.CommandText = SqliteReport137Store.Schema + SqliteUserReport2157Store.Schema;
            intakeCommand.ExecuteNonQuery();
            WriteVersion(sqliteConnection, 105, intakeTransaction);
            intakeTransaction.Commit();
        }
        using (var intakeCheck = sqliteConnection.CreateCommand())
        {
            intakeCheck.CommandText = "SELECT COUNT(*) FROM pragma_table_info('user_report_2157') WHERE name IN ('report_id','account_id','character_id','raw_kind','reason0','reason1','reason2','payload','payload_sha256','state','created_ms','reviewed_ms','resolution')";
            if (Convert.ToInt32(intakeCheck.ExecuteScalar()) != 13)
                throw new InvalidDataException("Incomplete V105 user-report intake schema lineage");
        }
        if (num < 106)
        {
            using var fatigueRewardTransaction = sqliteConnection.BeginTransaction();
            using var fatigueRewardCommand = sqliteConnection.CreateCommand();
            fatigueRewardCommand.Transaction = fatigueRewardTransaction;
            fatigueRewardCommand.CommandText = SqliteFatigueRewardStore.Schema;
            fatigueRewardCommand.ExecuteNonQuery();
            WriteVersion(sqliteConnection, 106, fatigueRewardTransaction);
            fatigueRewardTransaction.Commit();
        }
        using (var fatigueRewardCheck = sqliteConnection.CreateCommand())
        {
            fatigueRewardCheck.CommandText = "SELECT COUNT(*) FROM pragma_table_info('account_fatigue_reward') WHERE name IN ('account_id','day','used','claimed_at','claimed_by')";
            if (Convert.ToInt32(fatigueRewardCheck.ExecuteScalar()) != 5)
                throw new InvalidDataException("Incomplete V106 account fatigue reward schema lineage");
        }
        if (num < 107)
        {
            using var machineTransaction = sqliteConnection.BeginTransaction();
            using var machineCommand = sqliteConnection.CreateCommand();
            machineCommand.Transaction = machineTransaction;
            machineCommand.CommandText = """
                CREATE TABLE IF NOT EXISTS cn115_expert_machine(
                    character_id INTEGER NOT NULL, job INTEGER NOT NULL,
                    durability INTEGER NOT NULL DEFAULT 0,
                    level INTEGER NOT NULL DEFAULT 1 CHECK(level BETWEEN 1 AND 255),
                    updated_at INTEGER NOT NULL, PRIMARY KEY(character_id,job));
                CREATE TABLE IF NOT EXISTS cn115_expert_repair(
                    account_id INTEGER NOT NULL, operation_key TEXT NOT NULL,
                    character_id INTEGER NOT NULL, job INTEGER NOT NULL,
                    request_hash BLOB NOT NULL, cost INTEGER NOT NULL,
                    gold_after INTEGER NOT NULL, durability INTEGER NOT NULL,
                    updated_at INTEGER NOT NULL,
                    machine_level INTEGER NULL CHECK(machine_level IS NULL OR machine_level BETWEEN 1 AND 255),
                    PRIMARY KEY(account_id,operation_key));
                """;
            machineCommand.ExecuteNonQuery();
            machineCommand.CommandText = "SELECT COUNT(*) FROM pragma_table_info('cn115_expert_machine') WHERE name='level'";
            if (Convert.ToInt32(machineCommand.ExecuteScalar()) == 0)
            {
                // No previous persisted machine level exists. Preserve independent expert progress.
                machineCommand.CommandText = "ALTER TABLE cn115_expert_machine ADD COLUMN level INTEGER NOT NULL DEFAULT 1 CHECK(level BETWEEN 1 AND 255)";
                machineCommand.ExecuteNonQuery();
            }
            machineCommand.CommandText = "SELECT COUNT(*) FROM pragma_table_info('cn115_expert_repair') WHERE name='machine_level'";
            if (Convert.ToInt32(machineCommand.ExecuteScalar()) == 0)
            {
                machineCommand.CommandText = "ALTER TABLE cn115_expert_repair ADD COLUMN machine_level INTEGER NULL CHECK(machine_level IS NULL OR machine_level BETWEEN 1 AND 255)";
                machineCommand.ExecuteNonQuery();
            }
            WriteVersion(sqliteConnection, 107, machineTransaction);
            machineTransaction.Commit();
        }
        using (var machineCheck = sqliteConnection.CreateCommand())
        {
            machineCheck.CommandText = "SELECT (SELECT COUNT(*) FROM pragma_table_info('cn115_expert_machine') WHERE name='level')+(SELECT COUNT(*) FROM pragma_table_info('cn115_expert_repair') WHERE name='machine_level')";
            if (Convert.ToInt32(machineCheck.ExecuteScalar()) != 2)
                throw new InvalidDataException("Incomplete V107 independent expert machine schema lineage");
        }
        using (var missionTx = sqliteConnection.BeginTransaction())
        {
            if (num < 108)
            {
                using var create = sqliteConnection.CreateCommand();
                create.Transaction = missionTx;
                create.CommandText = SqliteMainMissionStore.Schema;
                create.ExecuteNonQuery();
            }
            SqliteMainMissionStore.CheckSchema(sqliteConnection, missionTx);
            if (num < 108) WriteVersion(sqliteConnection, 108, missionTx);
            missionTx.Commit();
        }
        using (var giftTx = sqliteConnection.BeginTransaction())
        {
            QuestAcceptanceGift.Migrate(sqliteConnection, giftTx, num < 109);
            if (num < 109) WriteVersion(sqliteConnection, 109, giftTx);
            giftTx.Commit();
        }
        using (var windowTx = sqliteConnection.BeginTransaction())
        {
            SqliteWindowActivityStore.Migrate(sqliteConnection, windowTx, num < 110);
            if (num < 110) WriteVersion(sqliteConnection, 110, windowTx);
            windowTx.Commit();
        }
        using (var collectionTx = sqliteConnection.BeginTransaction())
        {
            SqliteWindowActivityStore.MigrateEscrow(sqliteConnection, collectionTx, num < 111);
            if (num < 111) WriteVersion(sqliteConnection, 111, collectionTx);
            collectionTx.Commit();
        }
        using (var endkeeperTx = sqliteConnection.BeginTransaction())
        {
            SqliteEndkeeperAdmission.Migrate(sqliteConnection, endkeeperTx, num < 112);
            if (num < 112) WriteVersion(sqliteConnection, 112, endkeeperTx);
            endkeeperTx.Commit();
        }
        using (var omenTx = sqliteConnection.BeginTransaction())
        {
            SqliteWindowActivityStore.MigrateOmen(sqliteConnection, omenTx, num < 113);
            if (num < 113) WriteVersion(sqliteConnection, 113, omenTx);
            omenTx.Commit();
        }
        using (var upgradeBuffTx = sqliteConnection.BeginTransaction())
        {
            SqliteInventoryStore.MigrateUpgradeBuffs(sqliteConnection, upgradeBuffTx);
            SqliteInventoryStore.MigrateFameBlessings(sqliteConnection, upgradeBuffTx);
            SqliteInventoryStore.MigrateQuestDropBlessings(sqliteConnection, upgradeBuffTx);
            SqliteInventoryStore.MigrateSacredBlessings(sqliteConnection, upgradeBuffTx);
            SqliteInventoryStore.MigrateDivineProtections(sqliteConnection, upgradeBuffTx);
            if (num < 114) WriteVersion(sqliteConnection, 114, upgradeBuffTx);
            upgradeBuffTx.Commit();
        }
        using (var epicTx = sqliteConnection.BeginTransaction())
        {
            SqliteWindowActivityStore.MigrateEpic(sqliteConnection, epicTx, num < 115);
            if (num < 115) WriteVersion(sqliteConnection, 115, epicTx);
            epicTx.Commit();
        }
        using (var rouletteTx = sqliteConnection.BeginTransaction())
        {
            SqliteWindowActivityStore.MigrateEpicRoulette(sqliteConnection, rouletteTx, num < 116);
            if (num < 116) WriteVersion(sqliteConnection, 116, rouletteTx);
            rouletteTx.Commit();
        }
        using (var guildCoinTx = sqliteConnection.BeginTransaction())
        {
            SqliteWindowActivityStore.MigrateGuildClearCoins(sqliteConnection, guildCoinTx, num < 117);
            if (num < 117) WriteVersion(sqliteConnection, 117, guildCoinTx);
            guildCoinTx.Commit();
        }
		// [SERVER_POLICY] Independent account honor. No conversion to seasonal or guild progress.
        using (var honor = sqliteConnection.CreateCommand())
        {
            honor.CommandText = "CREATE TABLE IF NOT EXISTS account_gm_honor(account_id INTEGER PRIMARY KEY REFERENCES account(account_id) ON DELETE CASCADE,level INTEGER NOT NULL CHECK(level BETWEEN 0 AND 255))";
            honor.ExecuteNonQuery();
        }
        return CurrentVersion;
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

	private static bool HasCompleteOdysseySchema(SqliteConnection connection, SqliteTransaction transaction)
	{
		return HasColumn(connection, "character", "odyssey_created", transaction)
			&& HasColumn(connection, "character", "odyssey_graduated", transaction)
			&& HasColumn(connection, "character", "creation_options", transaction)
			&& HasTable(connection, "account_odyssey_creation", transaction)
			&& HasColumn(connection, "account_odyssey_creation", "creation_id", transaction)
			&& HasColumn(connection, "account_odyssey_creation", "account_id", transaction)
			&& HasColumn(connection, "account_odyssey_creation", "month", transaction)
			&& HasColumn(connection, "account_odyssey_creation", "character_id", transaction)
			&& HasTable(connection, "character_odyssey_completed", transaction)
			&& HasColumn(connection, "character_odyssey_completed", "character_id", transaction)
			&& HasColumn(connection, "character_odyssey_completed", "dungeon_id", transaction)
			&& HasColumn(connection, "character_odyssey_completed", "run_id", transaction)
			&& HasColumn(connection, "character_odyssey_completed", "source", transaction)
			&& HasTable(connection, "character_odyssey_reward", transaction)
			&& HasColumn(connection, "character_odyssey_reward", "character_id", transaction)
			&& HasColumn(connection, "character_odyssey_reward", "reward_key", transaction)
			&& HasColumn(connection, "character_odyssey_reward", "item_id", transaction)
			&& HasColumn(connection, "character_odyssey_reward", "quantity", transaction)
			&& HasColumn(connection, "character_odyssey_reward", "mail", transaction)
			&& HasColumn(connection, "character_odyssey_reward", "equipment_grade", transaction)
			&& HasColumn(connection, "character_odyssey_reward", "paid", transaction);
	}

	private static bool HasCompleteBlackDiamondSchema(SqliteConnection connection, SqliteTransaction transaction)
	{
		return HasTable(connection, "account_black_diamond", transaction)
			&& HasColumn(connection, "account_black_diamond", "account_id", transaction)
			&& HasColumn(connection, "account_black_diamond", "until_seconds", transaction)
			&& HasColumn(connection, "character_fatigue", "character_id", transaction)
			&& HasColumn(connection, "character_fatigue", "day", transaction)
			&& HasColumn(connection, "character_fatigue", "used", transaction)
			&& HasColumn(connection, "character_fatigue", "daily_limit", transaction)
			&& HasColumn(connection, "character_fatigue", "bonus_used", transaction);
	}

	private static bool HasCompleteFixedSlotIndex(SqliteConnection connection, SqliteTransaction transaction)
	{
		if (!HasTable(connection, "character", transaction)
			|| !HasColumn(connection, "character", "account_id", transaction)
			|| !HasColumn(connection, "character", "fixed_slot", transaction))
		{
			return false;
		}
		using SqliteCommand list = connection.CreateCommand();
		list.Transaction = transaction;
		list.CommandText = "PRAGMA index_list(character)";
		bool found = false;
		using (SqliteDataReader reader = list.ExecuteReader())
		{
			while (reader.Read())
			{
				if (!string.Equals(reader.GetString(1), "character_fixed_slot", StringComparison.Ordinal))
				{
					continue;
				}
				if (reader.GetInt32(2) != 1 || reader.GetInt32(4) != 1)
				{
					return false;
				}
				found = true;
				break;
			}
		}
		if (!found)
		{
			return false;
		}
		using SqliteCommand columns = connection.CreateCommand();
		columns.Transaction = transaction;
		columns.CommandText = "PRAGMA index_info(character_fixed_slot)";
		using (SqliteDataReader reader = columns.ExecuteReader())
		{
			string[] expected = { "account_id", "fixed_slot" };
			int index = 0;
			while (reader.Read())
			{
				if (index >= expected.Length || reader.GetInt32(0) != index || reader.IsDBNull(2)
					|| !string.Equals(reader.GetString(2), expected[index], StringComparison.Ordinal))
				{
					return false;
				}
				index++;
			}
			if (index != expected.Length)
			{
				return false;
			}
		}
		using SqliteCommand definition = connection.CreateCommand();
		definition.Transaction = transaction;
		definition.CommandText = "SELECT sql FROM sqlite_master WHERE type='index' AND name='character_fixed_slot' AND tbl_name='character'";
		if (definition.ExecuteScalar() is not string sql)
		{
			return false;
		}
		int where = sql.IndexOf("WHERE", StringComparison.OrdinalIgnoreCase);
		if (where < 0)
		{
			return false;
		}
		string predicate = new string(sql[(where + 5)..].Where(character => !char.IsWhiteSpace(character)
			&& character != '"' && character != '`' && character != '[' && character != ']' && character != ';').ToArray());
		return string.Equals(predicate, "fixed_slot>0", StringComparison.OrdinalIgnoreCase);
	}

	private static bool HasCompleteExpertJobSchema(SqliteConnection connection, SqliteTransaction transaction)
	{
		if (!HasTable(connection, "character_expert_job", transaction))
		{
			return false;
		}
		(string Name, string Type, int NotNull, int PrimaryKeyOrder)[] expected =
		{
			("character_id", "INTEGER", 0, 1),
			("job", "INTEGER", 1, 0),
			("level", "INTEGER", 1, 0),
			("experience", "INTEGER", 1, 0),
			("updated_at", "INTEGER", 1, 0)
		};
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = "PRAGMA table_info(character_expert_job)";
		using SqliteDataReader reader = command.ExecuteReader();
		int index = 0;
		while (reader.Read())
		{
			if (index >= expected.Length)
			{
				return false;
			}
			(string name, string type, int notNull, int primaryKeyOrder) = expected[index];
			if (!string.Equals(reader.GetString(1), name, StringComparison.Ordinal)
				|| !string.Equals(reader.GetString(2), type, StringComparison.OrdinalIgnoreCase)
				|| reader.GetInt32(3) != notNull
				|| reader.GetInt32(5) != primaryKeyOrder)
			{
				return false;
			}
			index++;
		}
		return index == expected.Length;
	}

	private static bool HasCompleteActivityEventSchema(SqliteConnection connection, SqliteTransaction transaction, bool requireProgress = true)
	{
		return HasExactTableShape(connection, transaction, "account_activity_event", new (string Name, string Type, int NotNull, int PrimaryKeyOrder)[]
			{
				("account_id", "INTEGER", 1, 1),
				("event_id", "INTEGER", 1, 2),
				("edition", "TEXT", 1, 0),
				("state", "TEXT", 1, 0),
				("revision", "INTEGER", 1, 0),
				("updated_at", "INTEGER", 1, 0)
			})
			&& HasAccountCascadeForeignKey(connection, transaction, "account_activity_event")
			&& HasExactTableShape(connection, transaction, "account_activity_event_claim", new (string Name, string Type, int NotNull, int PrimaryKeyOrder)[]
			{
				("account_id", "INTEGER", 1, 1),
				("event_id", "INTEGER", 1, 2),
				("edition", "TEXT", 1, 3),
				("claim_key", "TEXT", 1, 4),
				("character_id", "INTEGER", 1, 0),
				("fingerprint", "TEXT", 1, 0),
				("created_at", "INTEGER", 1, 0)
			})
			&& HasAccountCascadeForeignKey(connection, transaction, "account_activity_event_claim")
			&& ((!requireProgress && !HasTable(connection, "account_activity_event_progress", transaction))
			|| (HasExactTableShape(connection, transaction, "account_activity_event_progress", new (string Name, string Type, int NotNull, int PrimaryKeyOrder)[]
			{
				("account_id", "INTEGER", 1, 1),
				("event_id", "INTEGER", 1, 2),
				("edition", "TEXT", 1, 3),
				("record_key", "TEXT", 1, 4),
				("fingerprint", "TEXT", 1, 0),
				("created_at", "INTEGER", 1, 0)
			})
			&& HasAccountCascadeForeignKey(connection, transaction, "account_activity_event_progress")));
	}

	private static bool HasCompleteAccountQuestSeasonSchema(SqliteConnection connection, SqliteTransaction transaction)
	{
		return HasExactTableShape(connection, transaction, "account_finished_quest", new (string Name, string Type, int NotNull, int PrimaryKeyOrder)[]
			{
				("account_id", "INTEGER", 1, 1),
				("quest_id", "INTEGER", 1, 2),
				("response", "BLOB", 1, 0)
			})
			&& HasAccountCascadeForeignKey(connection, transaction, "account_finished_quest")
			&& HasExactTableShape(connection, transaction, "account_season_level", new (string Name, string Type, int NotNull, int PrimaryKeyOrder)[]
			{
				("account_id", "INTEGER", 1, 1),
				("season", "INTEGER", 1, 2),
				("experience", "INTEGER", 1, 0),
				("claimed_rewards", "INTEGER", 1, 0),
				("acquisitions", "INTEGER", 1, 0),
				("revision", "INTEGER", 1, 0)
			})
			&& HasAccountCascadeForeignKey(connection, transaction, "account_season_level")
			&& HasExactTableShape(connection, transaction, "account_season_week", new (string Name, string Type, int NotNull, int PrimaryKeyOrder)[]
			{
				("account_id", "INTEGER", 1, 1),
				("season", "INTEGER", 1, 2),
				("week", "TEXT", 1, 3),
				("source_id", "INTEGER", 1, 4),
				("source_type", "INTEGER", 1, 5),
				("client_source", "INTEGER", 1, 6),
				("count", "INTEGER", 1, 0),
				("experience", "INTEGER", 1, 0),
				("bonus_experience", "INTEGER", 1, 0)
			})
			&& HasAccountSeasonWeekForeignKeys(connection, transaction);
	}

	private static bool HasAccountSeasonWeekForeignKeys(SqliteConnection connection, SqliteTransaction transaction)
	{
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = "PRAGMA foreign_key_list(account_season_week)";
		using SqliteDataReader reader = command.ExecuteReader();
		int accountReferences = 0;
		int seasonLevelReferences = 0;
		int seasonLevelId = -1;
		bool accountIdColumn = false;
		bool seasonColumn = false;
		while (reader.Read())
		{
			int id = reader.GetInt32(0);
			int sequence = reader.GetInt32(1);
			string table = reader.GetString(2);
			string from = reader.GetString(3);
			string to = reader.GetString(4);
			string onDelete = reader.GetString(6);
			if (string.Equals(table, "account", StringComparison.Ordinal))
			{
				if (sequence != 0 || from != "account_id" || to != "account_id"
					|| !string.Equals(onDelete, "CASCADE", StringComparison.OrdinalIgnoreCase))
				{
					return false;
				}
				accountReferences++;
				continue;
			}
			if (!string.Equals(table, "account_season_level", StringComparison.Ordinal)
				|| !string.Equals(onDelete, "CASCADE", StringComparison.OrdinalIgnoreCase))
			{
				return false;
			}
			if (seasonLevelId < 0)
			{
				seasonLevelId = id;
			}
			if (id != seasonLevelId)
			{
				return false;
			}
			if (sequence == 0 && from == "account_id" && to == "account_id")
			{
				accountIdColumn = true;
			}
			else if (sequence == 1 && from == "season" && to == "season")
			{
				seasonColumn = true;
			}
			else
			{
				return false;
			}
			seasonLevelReferences++;
		}
		return accountReferences == 1 && seasonLevelReferences == 2 && accountIdColumn && seasonColumn;
	}

	private static bool HasExactTableShape(SqliteConnection connection, SqliteTransaction transaction, string table, (string Name, string Type, int NotNull, int PrimaryKeyOrder)[] expected)
	{
		if (!HasTable(connection, table, transaction))
		{
			return false;
		}
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = "PRAGMA table_info(" + table + ")";
		using SqliteDataReader reader = command.ExecuteReader();
		int index = 0;
		while (reader.Read())
		{
			if (index >= expected.Length)
			{
				return false;
			}
			(string name, string type, int notNull, int primaryKeyOrder) = expected[index];
			if (!string.Equals(reader.GetString(1), name, StringComparison.Ordinal)
				|| !string.Equals(reader.GetString(2), type, StringComparison.OrdinalIgnoreCase)
				|| reader.GetInt32(3) != notNull
				|| reader.GetInt32(5) != primaryKeyOrder)
			{
				return false;
			}
			index++;
		}
		return index == expected.Length;
	}

	private static bool HasExactTableShapeWithoutDefaults(SqliteConnection connection, SqliteTransaction transaction, string table, (string Name, string Type, int NotNull, int PrimaryKeyOrder)[] expected)
	{
		return HasExactTableShape(connection, transaction, table, expected)
			&& HasNoColumnDefaults(connection, transaction, table);
	}

	private static bool HasNoColumnDefaults(SqliteConnection connection, SqliteTransaction transaction, string table)
	{
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = "PRAGMA table_info(" + table + ")";
		using SqliteDataReader reader = command.ExecuteReader();
		int count = 0;
		while (reader.Read())
		{
			if (!reader.IsDBNull(4))
			{
				return false;
			}
			count++;
		}
		return count > 0;
	}

	private static bool HasAccountCascadeForeignKey(SqliteConnection connection, SqliteTransaction transaction, string table)
	{
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = "PRAGMA foreign_key_list(" + table + ")";
		using SqliteDataReader reader = command.ExecuteReader();
		if (!reader.Read())
		{
			return false;
		}
		bool valid = string.Equals(reader.GetString(2), "account", StringComparison.Ordinal)
			&& string.Equals(reader.GetString(3), "account_id", StringComparison.Ordinal)
			&& string.Equals(reader.GetString(4), "account_id", StringComparison.Ordinal)
			&& string.Equals(reader.GetString(6), "CASCADE", StringComparison.OrdinalIgnoreCase);
		return valid && !reader.Read();
	}

	private static bool HasCompleteOrdinaryRoomFatigueReceipt(SqliteConnection connection, SqliteTransaction transaction)
	{
		if (!HasTable(connection, "ordinary_room_fatigue_receipt", transaction))
		{
			return false;
		}
		(string Name, string Type, int PrimaryKeyOrder)[] expected =
		{
			("character_id", "INTEGER", 1),
			("run_id", "TEXT", 2),
			("room", "INTEGER", 3),
			("layer", "INTEGER", 4),
			("day", "TEXT", 0),
			("charged", "INTEGER", 0),
			("cost", "INTEGER", 0)
		};
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = "PRAGMA table_info(ordinary_room_fatigue_receipt)";
		using SqliteDataReader reader = command.ExecuteReader();
		int index = 0;
		while (reader.Read())
		{
			if (index >= expected.Length)
			{
				return false;
			}
			(string name, string type, int primaryKeyOrder) = expected[index];
			if (!string.Equals(reader.GetString(1), name, StringComparison.Ordinal)
				|| !string.Equals(reader.GetString(2), type, StringComparison.OrdinalIgnoreCase)
				|| reader.GetInt32(3) != 1
				|| reader.GetInt32(5) != primaryKeyOrder)
			{
				return false;
			}
			index++;
		}
		return index == expected.Length;
	}

	private static bool HasCompleteV76Schema(SqliteConnection connection, SqliteTransaction transaction)
	{
		return HasExactTableShapeWithoutDefaults(connection, transaction, "account_crimson_mine", new (string Name, string Type, int NotNull, int PrimaryKeyOrder)[]
			{
				("account_id", "INTEGER", 1, 1), ("period", "TEXT", 1, 2), ("revision", "INTEGER", 1, 0), ("payload", "BLOB", 1, 0)
			})
			&& HasExactForeignKeys(connection, transaction, "account_crimson_mine", ("account", "account_id", "account_id", "CASCADE"))
			&& HasExactCheckConstraints(connection, transaction, "account_crimson_mine", "revision>=0", "length(payload) BETWEEN 1 AND 2097152")
			&& HasExactTableShapeWithoutDefaults(connection, transaction, "account_paradox_state", new (string Name, string Type, int NotNull, int PrimaryKeyOrder)[]
			{
				("account_id", "INTEGER", 0, 1), ("revision", "INTEGER", 1, 0), ("rules_hash", "TEXT", 1, 0),
				("region", "INTEGER", 1, 0), ("payload", "BLOB", 1, 0)
			})
			&& HasExactForeignKeys(connection, transaction, "account_paradox_state", ("account", "account_id", "account_id", "CASCADE"))
			&& HasExactCheckConstraints(connection, transaction, "account_paradox_state", "revision>=0", "length(rules_hash)=64", "region BETWEEN 0 AND 255", "length(payload) BETWEEN 1 AND 2097152")
			&& HasExactTableShapeWithoutDefaults(connection, transaction, "character_proficiency", new (string Name, string Type, int NotNull, int PrimaryKeyOrder)[]
			{
				("character_id", "INTEGER", 0, 1), ("level", "INTEGER", 1, 0), ("experience", "INTEGER", 1, 0)
			})
			&& HasExactForeignKeys(connection, transaction, "character_proficiency", ("character", "character_id", "character_id", "CASCADE"))
			&& HasExactCheckConstraints(connection, transaction, "character_proficiency", "level>=0", "experience>=0");
	}

	private static bool HasCompleteV78Schema(SqliteConnection connection, SqliteTransaction transaction)
	{
		return HasColumnDefinition(connection, transaction, "character_quest", "cycle_key", "TEXT", 0, 0)
			&& HasExactTableShapeWithoutDefaults(connection, transaction, "character_quest_cycle_completion", new (string Name, string Type, int NotNull, int PrimaryKeyOrder)[]
			{
				("character_id", "INTEGER", 1, 1), ("quest_id", "INTEGER", 1, 2), ("cycle_key", "TEXT", 1, 3),
				("response", "BLOB", 1, 0), ("completed_at", "INTEGER", 1, 0)
			})
			&& HasExactForeignKeys(connection, transaction, "character_quest_cycle_completion", ("character", "character_id", "character_id", "CASCADE"))
			&& HasExactCheckConstraints(connection, transaction, "character_quest_cycle_completion", "quest_id BETWEEN 1 AND 65534", "length(cycle_key) BETWEEN 1 AND 64", "length(response)>0")
			&& HasExactTableShapeWithoutDefaults(connection, transaction, "account_quest_cycle_completion", new (string Name, string Type, int NotNull, int PrimaryKeyOrder)[]
			{
				("account_id", "INTEGER", 1, 1), ("quest_id", "INTEGER", 1, 2), ("cycle_key", "TEXT", 1, 3),
				("completed_by_character", "INTEGER", 1, 0), ("response", "BLOB", 1, 0), ("completed_at", "INTEGER", 1, 0)
			})
			&& HasExactForeignKeys(connection, transaction, "account_quest_cycle_completion", ("account", "account_id", "account_id", "CASCADE"))
			&& HasExactCheckConstraints(connection, transaction, "account_quest_cycle_completion", "quest_id BETWEEN 1 AND 65534", "length(cycle_key) BETWEEN 1 AND 64", "length(response)>0")
			&& HasExactTableShapeWithoutDefaults(connection, transaction, "character_quest_cycle_reward", new (string Name, string Type, int NotNull, int PrimaryKeyOrder)[]
			{
				("character_id", "INTEGER", 1, 1), ("quest_id", "INTEGER", 1, 2), ("cycle_key", "TEXT", 1, 3),
				("ordinal", "INTEGER", 1, 4), ("item_id", "INTEGER", 1, 0), ("state", "BLOB", 1, 0)
			})
			&& HasExactForeignKeys(connection, transaction, "character_quest_cycle_reward", ("character", "character_id", "character_id", "CASCADE"))
			&& HasExactCheckConstraints(connection, transaction, "character_quest_cycle_reward", "quest_id BETWEEN 1 AND 65534", "length(cycle_key) BETWEEN 1 AND 64", "ordinal BETWEEN 0 AND 255", "item_id BETWEEN 0 AND 4294967294", "length(state)=13");
	}

	private static bool HasCompleteV81Schema(SqliteConnection connection, SqliteTransaction transaction)
	{
		if (!HasExactTableShapeWithoutDefaults(connection, transaction, "account_token", new (string Name, string Type, int NotNull, int PrimaryKeyOrder)[]
			{
				("account_id", "INTEGER", 1, 1), ("balance", "INTEGER", 1, 0)
			})
			|| !HasExactForeignKeys(connection, transaction, "account_token", ("account", "account_id", "account_id", "CASCADE"))
			|| !HasExactCheckConstraints(connection, transaction, "account_token", "typeof(balance)='integer' AND balance BETWEEN 0 AND 2147483647")
			|| !HasExactTableShapeWithoutDefaults(connection, transaction, "account_token_receipt", new (string Name, string Type, int NotNull, int PrimaryKeyOrder)[]
			{
				("account_id", "INTEGER", 1, 1), ("operation_key", "TEXT", 1, 2), ("fingerprint", "TEXT", 1, 0),
				("character_id", "INTEGER", 1, 0), ("mail_id", "INTEGER", 1, 0), ("amount", "INTEGER", 1, 0), ("created_at", "TEXT", 1, 0)
			})
			|| !HasExactForeignKeys(connection, transaction, "account_token_receipt", ("account", "account_id", "account_id", "CASCADE"), ("character", "character_id", "character_id", "CASCADE"))
			|| !HasExactCheckConstraints(connection, transaction, "account_token_receipt", "length(operation_key) BETWEEN 1 AND 128", "length(fingerprint)=64", "typeof(amount)='integer' AND amount BETWEEN 1 AND 2147483647")
			|| !HasIndexShape(connection, transaction, "account_token_receipt_mail", "account_token_receipt", true, "mail_id")) return false;
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = "PRAGMA table_info(character_mail)";
		bool found = false;
		using (SqliteDataReader reader = command.ExecuteReader())
		{
			while (reader.Read())
			{
				if (reader.GetString(1) != "token_amount") continue;
				if (reader.GetString(2) != "INTEGER" || reader.GetInt32(3) != 1 || reader.GetInt32(5) != 0
					|| reader.IsDBNull(4) || reader.GetString(4) != "0") return false;
				found = true;
			}
		}
		command.CommandText = "SELECT sql FROM sqlite_master WHERE type='table' AND name='character_mail'";
		return found && command.ExecuteScalar() is string sql && TryReadCheckExpressions(sql, out string[] checks)
			&& checks.Select(NormalizeSchemaSql).Count(check => check == NormalizeSchemaSql("typeof(token_amount)='integer' AND token_amount BETWEEN 0 AND 2147483647")) == 1;
	}

	private static bool HasCompleteV80Schema(SqliteConnection connection, SqliteTransaction transaction)
	{
		return Ownership("account_skin", "account", "account_id")
			&& Ownership("character_skin", "character", "character_id")
			&& HasExactTableShapeWithoutDefaults(connection, transaction, "character_skin_selection_v2", new (string Name, string Type, int NotNull, int PrimaryKeyOrder)[]
			{
				("character_id", "INTEGER", 1, 1), ("category", "INTEGER", 1, 2), ("skin_ids", "BLOB", 1, 0)
			})
			&& HasExactForeignKeys(connection, transaction, "character_skin_selection_v2", ("character", "character_id", "character_id", "CASCADE"))
			&& HasExactCheckConstraints(connection, transaction, "character_skin_selection_v2", "typeof(skin_ids)='blob'", SqliteSkinStore.FullSelectionCheck);

		bool Ownership(string table, string owner, string ownerColumn)
		{
			if (!HasExactTableShape(connection, transaction, table, new (string Name, string Type, int NotNull, int PrimaryKeyOrder)[]
				{
					(ownerColumn, "INTEGER", 1, 1), ("skin_id", "INTEGER", 1, 2), ("expires_at", "INTEGER", 1, 0)
				})
				|| !HasExactForeignKeys(connection, transaction, table, (owner, ownerColumn, ownerColumn, "CASCADE"))
				|| !HasExactCheckConstraints(connection, transaction, table, "skin_id BETWEEN 1 AND 4294967294", "expires_at BETWEEN 0 AND 2147483647")) return false;
			using SqliteCommand command = connection.CreateCommand();
			command.Transaction = transaction;
			command.CommandText = "PRAGMA table_info(" + table + ")";
			using SqliteDataReader reader = command.ExecuteReader();
			while (reader.Read())
			{
				if (reader.GetString(1) == "expires_at")
				{
					if (reader.IsDBNull(4) || reader.GetString(4) != "0") return false;
				}
				else if (!reader.IsDBNull(4)) return false;
			}
			return true;
		}
	}

	private static bool HasCompleteV79Schema(SqliteConnection connection, SqliteTransaction transaction)
	{
		return HasExactTableShapeWithoutDefaults(connection, transaction, "server_group_quest_active", new (string Name, string Type, int NotNull, int PrimaryKeyOrder)[]
			{
				("server_group", "INTEGER", 1, 1), ("account_id", "INTEGER", 1, 0), ("character_id", "INTEGER", 1, 2),
				("quest_id", "INTEGER", 1, 3), ("remaining", "INTEGER", 1, 0), ("cycle_key", "TEXT", 0, 0)
			})
			&& HasExactForeignKeys(connection, transaction, "server_group_quest_active", ("account", "account_id", "account_id", "CASCADE"), ("character", "character_id", "character_id", "CASCADE"))
			&& HasExactCheckConstraints(connection, transaction, "server_group_quest_active", "server_group BETWEEN 0 AND 255", "quest_id BETWEEN 1 AND 65534", "remaining>=0")
			&& HasExactTableShapeWithoutDefaults(connection, transaction, "server_group_quest_completion", new (string Name, string Type, int NotNull, int PrimaryKeyOrder)[]
			{
				("server_group", "INTEGER", 1, 1), ("account_id", "INTEGER", 1, 2), ("quest_id", "INTEGER", 1, 3),
				("cycle_key", "TEXT", 1, 4), ("completed_by_character", "INTEGER", 1, 0), ("response", "BLOB", 1, 0), ("completed_at", "INTEGER", 1, 0)
			})
			&& HasExactForeignKeys(connection, transaction, "server_group_quest_completion", ("account", "account_id", "account_id", "CASCADE"), ("character", "completed_by_character", "character_id", "CASCADE"))
			&& HasExactCheckConstraints(connection, transaction, "server_group_quest_completion", "server_group BETWEEN 0 AND 255", "quest_id BETWEEN 1 AND 65534", "length(cycle_key)<=64", "length(response)>0")
			&& HasExactTableShapeWithoutDefaults(connection, transaction, "server_group_quest_reward", new (string Name, string Type, int NotNull, int PrimaryKeyOrder)[]
			{
				("server_group", "INTEGER", 1, 1), ("character_id", "INTEGER", 1, 2), ("quest_id", "INTEGER", 1, 3),
				("cycle_key", "TEXT", 1, 4), ("ordinal", "INTEGER", 1, 5), ("item_id", "INTEGER", 1, 0), ("state", "BLOB", 1, 0)
			})
			&& HasExactForeignKeys(connection, transaction, "server_group_quest_reward", ("character", "character_id", "character_id", "CASCADE"))
			&& HasExactCheckConstraints(connection, transaction, "server_group_quest_reward", "server_group BETWEEN 0 AND 255", "quest_id BETWEEN 1 AND 65534", "length(cycle_key)<=64", "ordinal BETWEEN 0 AND 255", "item_id BETWEEN 0 AND 4294967294", "length(state)=13")
			&& HasExactTableShapeWithoutDefaults(connection, transaction, "server_group_quest_answer", new (string Name, string Type, int NotNull, int PrimaryKeyOrder)[]
			{
				("server_group", "INTEGER", 1, 1), ("character_id", "INTEGER", 1, 2), ("quest_id", "INTEGER", 1, 3), ("answer", "INTEGER", 1, 0)
			})
			&& HasExactForeignKeys(connection, transaction, "server_group_quest_answer", ("character", "character_id", "character_id", "CASCADE"))
			&& HasExactCheckConstraints(connection, transaction, "server_group_quest_answer", "server_group BETWEEN 0 AND 255", "quest_id BETWEEN 1 AND 65534", "answer BETWEEN 0 AND 255")
			&& HasExactTableShapeWithoutDefaults(connection, transaction, "server_group_quest_event", new (string Name, string Type, int NotNull, int PrimaryKeyOrder)[]
			{
				("server_group", "INTEGER", 1, 1), ("character_id", "INTEGER", 1, 2), ("quest_id", "INTEGER", 1, 3), ("event_key", "TEXT", 1, 4)
			})
			&& HasExactForeignKeys(connection, transaction, "server_group_quest_event", ("character", "character_id", "character_id", "CASCADE"))
			&& HasExactCheckConstraints(connection, transaction, "server_group_quest_event", "server_group BETWEEN 0 AND 255", "quest_id BETWEEN 1 AND 65534")
			&& HasIndexShape(connection, transaction, "server_group_quest_account_completion", "server_group_quest_completion", false, "server_group", "account_id", "quest_id", "cycle_key");
	}

	private static bool HasColumnDefinition(SqliteConnection connection, SqliteTransaction transaction, string table, string column, string type, int notNull, int primaryKeyOrder)
	{
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = "PRAGMA table_info(" + table + ")";
		using SqliteDataReader reader = command.ExecuteReader();
		while (reader.Read())
		{
			if (string.Equals(reader.GetString(1), column, StringComparison.Ordinal))
			{
				return string.Equals(reader.GetString(2), type, StringComparison.OrdinalIgnoreCase)
					&& reader.GetInt32(3) == notNull && reader.GetInt32(5) == primaryKeyOrder
					&& reader.IsDBNull(4);
			}
		}
		return false;
	}

	private static bool HasExactForeignKeys(SqliteConnection connection, SqliteTransaction transaction, string table, params (string Table, string From, string To, string OnDelete)[] expected)
	{
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = "PRAGMA foreign_key_list(" + table + ")";
		using SqliteDataReader reader = command.ExecuteReader();
		List<(string Table, string From, string To, string OnDelete)> actual = new();
		while (reader.Read())
		{
			actual.Add((reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.GetString(6).ToUpperInvariant()));
		}
		(string Table, string From, string To, string OnDelete)[] orderedExpected = expected
			.Select(foreignKey => (foreignKey.Table, foreignKey.From, foreignKey.To, foreignKey.OnDelete.ToUpperInvariant()))
			.OrderBy(foreignKey => foreignKey.Table, StringComparer.Ordinal)
			.ThenBy(foreignKey => foreignKey.From, StringComparer.Ordinal)
			.ToArray();
		return actual.OrderBy(foreignKey => foreignKey.Table, StringComparer.Ordinal)
			.ThenBy(foreignKey => foreignKey.From, StringComparer.Ordinal)
			.SequenceEqual(orderedExpected);
	}

	private static bool HasExactCheckConstraints(SqliteConnection connection, SqliteTransaction transaction, string table, params string[] expectedExpressions)
	{
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = "SELECT sql FROM sqlite_master WHERE type='table' AND name=$name";
		command.Parameters.AddWithValue("$name", table);
		if (command.ExecuteScalar() is not string sql)
		{
			return false;
		}
		if (!TryReadCheckExpressions(sql, out string[] actualExpressions))
		{
			return false;
		}
		string[] expected = expectedExpressions.Select(NormalizeSchemaSql).OrderBy(expression => expression, StringComparer.Ordinal).ToArray();
		string[] actual = actualExpressions.Select(NormalizeSchemaSql).OrderBy(expression => expression, StringComparer.Ordinal).ToArray();
		return actual.SequenceEqual(expected, StringComparer.Ordinal);
	}

	private static bool TryReadCheckExpressions(string sql, out string[] expressions)
	{
		List<string> found = new();
		for (int index = 0; index < sql.Length; index++)
		{
			if (sql[index] is '\'' or '"' or '`' or '[')
			{
				index = SkipSqlQuoted(sql, index);
				if (index < 0)
				{
					expressions = Array.Empty<string>();
					return false;
				}
				continue;
			}
			if (StartsSqlComment(sql, index))
			{
				index = SkipSqlComment(sql, index);
				continue;
			}
			if (!MatchesSqlKeyword(sql, index, "CHECK"))
			{
				continue;
			}

			int open = SkipSqlWhitespaceAndComments(sql, index + 5);
			if (open < 0 || open >= sql.Length || sql[open] != '(')
			{
				expressions = Array.Empty<string>();
				return false;
			}
			int depth = 1;
			int cursor = open + 1;
			while (cursor < sql.Length && depth > 0)
			{
				char current = sql[cursor];
				if (current is '\'' or '"' or '`' or '[')
				{
					int quotedEnd = SkipSqlQuoted(sql, cursor);
					if (quotedEnd < 0)
					{
						expressions = Array.Empty<string>();
						return false;
					}
					cursor = quotedEnd + 1;
					continue;
				}
				if (StartsSqlComment(sql, cursor))
				{
					int commentEnd = SkipSqlComment(sql, cursor);
					if (commentEnd < 0)
					{
						expressions = Array.Empty<string>();
						return false;
					}
					cursor = commentEnd + 1;
					continue;
				}
				if (current == '(') depth++;
				else if (current == ')') depth--;
				cursor++;
			}
			if (depth != 0)
			{
				expressions = Array.Empty<string>();
				return false;
			}
			found.Add(sql[(open + 1)..(cursor - 1)]);
			index = cursor - 1;
		}
		expressions = found.ToArray();
		return true;
	}

	private static bool MatchesSqlKeyword(string sql, int index, string keyword)
	{
		if (index > 0 && IsSqlIdentifierPart(sql[index - 1])) return false;
		if (index + keyword.Length > sql.Length || !sql.AsSpan(index, keyword.Length).Equals(keyword, StringComparison.OrdinalIgnoreCase)) return false;
		int end = index + keyword.Length;
		return end == sql.Length || !IsSqlIdentifierPart(sql[end]);
	}

	private static bool IsSqlIdentifierPart(char value)
		=> char.IsLetterOrDigit(value) || value is '_' or '$';

	private static bool StartsSqlComment(string sql, int index)
		=> index + 1 < sql.Length && ((sql[index] == '-' && sql[index + 1] == '-') || (sql[index] == '/' && sql[index + 1] == '*'));

	private static int SkipSqlComment(string sql, int index)
	{
		if (sql[index] == '-')
		{
			int newline = sql.IndexOf('\n', index + 2);
			return newline < 0 ? sql.Length - 1 : newline;
		}
		int end = sql.IndexOf("*/", index + 2, StringComparison.Ordinal);
		return end < 0 ? -1 : end + 1;
	}

	private static int SkipSqlWhitespaceAndComments(string sql, int index)
	{
		while (index < sql.Length)
		{
			if (char.IsWhiteSpace(sql[index]))
			{
				index++;
				continue;
			}
			if (StartsSqlComment(sql, index))
			{
				int commentEnd = SkipSqlComment(sql, index);
				if (commentEnd < 0) return -1;
				index = commentEnd + 1;
				continue;
			}
			break;
		}
		return index;
	}

	private static int SkipSqlQuoted(string sql, int index)
	{
		char open = sql[index];
		char close = open == '[' ? ']' : open;
		for (int cursor = index + 1; cursor < sql.Length; cursor++)
		{
			if (sql[cursor] != close) continue;
			if (open != '[' && cursor + 1 < sql.Length && sql[cursor + 1] == close)
			{
				cursor++;
				continue;
			}
			return cursor;
		}
		return -1;
	}

	private static string NormalizeSchemaSql(string sql)
	{
		return new string(sql.Where(character => !char.IsWhiteSpace(character)
			&& character != '"' && character != '`' && character != '[' && character != ']' && character != ';').ToArray())
			.ToUpperInvariant();
	}

	private static bool HasIndexShape(SqliteConnection connection, SqliteTransaction transaction, string index, string table, bool unique, params string[] expectedColumns)
	{
		using SqliteCommand list = connection.CreateCommand();
		list.Transaction = transaction;
		list.CommandText = "PRAGMA index_list(" + table + ")";
		bool found = false;
		using (SqliteDataReader reader = list.ExecuteReader())
		{
			while (reader.Read())
			{
				if (!string.Equals(reader.GetString(1), index, StringComparison.Ordinal))
				{
					continue;
				}
				if ((reader.GetInt32(2) != 0) != unique || reader.GetInt32(4) != 0)
				{
					return false;
				}
				found = true;
				break;
			}
		}
		if (!found)
		{
			return false;
		}
		using SqliteCommand columns = connection.CreateCommand();
		columns.Transaction = transaction;
		columns.CommandText = "PRAGMA index_info(" + index + ")";
		using SqliteDataReader columnReader = columns.ExecuteReader();
		int position = 0;
		while (columnReader.Read())
		{
			if (position >= expectedColumns.Length || columnReader.GetInt32(0) != position || columnReader.IsDBNull(2)
				|| !string.Equals(columnReader.GetString(2), expectedColumns[position], StringComparison.Ordinal))
			{
				return false;
			}
			position++;
		}
		return position == expectedColumns.Length;
	}
}



