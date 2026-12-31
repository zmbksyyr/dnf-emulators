using System;
using System.Data.Common;
using System.IO;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class SqliteBootstrapStore(SqliteConnectionFactory factory) : IBootstrapStore
{
	public const int CurrentVersion = 83;

	public int Migrate()
	{
		SqliteConnection val = factory.Open();
		try
		{
			SqliteCommand val2 = val.CreateCommand();
			try
			{
				((DbCommand)(object)val2).CommandText = ReadSchemaScript();
				((DbCommand)(object)val2).ExecuteNonQuery();
			}
			finally
			{
				((IDisposable)val2)?.Dispose();
			}
			int num = ReadVersion(val);
			if (num > 83)
			{
				throw new InvalidOperationException("Database schema is newer than this server");
			}
			if (num >= 76)
			{
				SqliteTransaction val3 = val.BeginTransaction();
				try
				{
					Cn110MoodStore.Migrate(val, val3);
					((DbTransaction)(object)val3).Commit();
				}
				finally
				{
					((IDisposable)val3)?.Dispose();
				}
			}
			if (num < 2)
			{
				SqliteTransaction val4 = val.BeginTransaction();
				try
				{
					SqliteCommand val5 = val.CreateCommand();
					try
					{
						val5.Transaction = val4;
						((DbCommand)(object)val5).CommandText = "CREATE TABLE character (\r\n    character_id INTEGER PRIMARY KEY AUTOINCREMENT CHECK(character_id BETWEEN 1 AND 65535),\r\n    account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,\r\n    slot INTEGER NOT NULL CHECK(slot >= 0 AND slot < 1024),\r\n    name TEXT NOT NULL COLLATE NOCASE UNIQUE,\r\n    name_bytes BLOB NOT NULL CHECK(length(name_bytes) BETWEEN 1 AND 12),\r\n    job INTEGER NOT NULL CHECK(job BETWEEN 0 AND 255),\r\n    growth INTEGER NOT NULL CHECK(growth BETWEEN 0 AND 255),\r\n    level INTEGER NOT NULL DEFAULT 1 CHECK(level BETWEEN 1 AND 255),\r\n    created_at TEXT NOT NULL,\r\n    UNIQUE(account_id, slot)\r\n);";
						((DbCommand)(object)val5).ExecuteNonQuery();
						WriteVersion(val, 2, val4);
						((DbTransaction)(object)val4).Commit();
					}
					finally
					{
						((IDisposable)val5)?.Dispose();
					}
				}
				finally
				{
					((IDisposable)val4)?.Dispose();
				}
			}
			if (num < 3)
			{
				SqliteTransaction val6 = val.BeginTransaction();
				try
				{
					SqliteCommand val7 = val.CreateCommand();
					try
					{
						val7.Transaction = val6;
						((DbCommand)(object)val7).CommandText = "ALTER TABLE character ADD COLUMN experience INTEGER NOT NULL DEFAULT 0 CHECK(experience >= 0);\r\nALTER TABLE character ADD COLUMN tutorial_completed INTEGER NOT NULL DEFAULT 0 CHECK(tutorial_completed IN (0,1));\r\nCREATE TABLE character_reward (\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    event_key TEXT NOT NULL,\r\n    experience INTEGER NOT NULL CHECK(experience >= 0),\r\n    PRIMARY KEY(character_id,event_key)\r\n);\r\nCREATE TABLE character_quest (\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    quest_id INTEGER NOT NULL CHECK(quest_id BETWEEN 1 AND 65534),\r\n    remaining INTEGER NOT NULL CHECK(remaining >= 0),\r\n    PRIMARY KEY(character_id,quest_id)\r\n);";
						((DbCommand)(object)val7).ExecuteNonQuery();
						WriteVersion(val, 3, val6);
						((DbTransaction)(object)val6).Commit();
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
			}
			if (num < 4)
			{
				SqliteTransaction val8 = val.BeginTransaction();
				try
				{
					SqliteCommand val9 = val.CreateCommand();
					try
					{
						val9.Transaction = val8;
						((DbCommand)(object)val9).CommandText = "CREATE TABLE character_finished_quest (\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    quest_id INTEGER NOT NULL CHECK(quest_id BETWEEN 1 AND 65534),\r\n    response BLOB NOT NULL,\r\n    PRIMARY KEY(character_id,quest_id)\r\n);\r\nCREATE TABLE character_quest_reward (\r\n    character_id INTEGER NOT NULL,\r\n    quest_id INTEGER NOT NULL,\r\n    ordinal INTEGER NOT NULL,\r\n    item_id INTEGER NOT NULL,\r\n    state BLOB NOT NULL CHECK(length(state)=13),\r\n    PRIMARY KEY(character_id,quest_id,ordinal),\r\n    FOREIGN KEY(character_id,quest_id) REFERENCES character_finished_quest(character_id,quest_id) ON DELETE CASCADE\r\n);";
						((DbCommand)(object)val9).ExecuteNonQuery();
						WriteVersion(val, 4, val8);
						((DbTransaction)(object)val8).Commit();
					}
					finally
					{
						((IDisposable)val9)?.Dispose();
					}
				}
				finally
				{
					((IDisposable)val8)?.Dispose();
				}
			}
			if (num < 5)
			{
				SqliteTransaction val10 = val.BeginTransaction();
				try
				{
					SqliteCommand val11 = val.CreateCommand();
					try
					{
						val11.Transaction = val10;
						((DbCommand)(object)val11).CommandText = "CREATE TABLE character_item (\r\n    instance_id INTEGER PRIMARY KEY AUTOINCREMENT,\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    grant_key TEXT NOT NULL,\r\n    item_id INTEGER NOT NULL CHECK(item_id BETWEEN 1 AND 4294967294),\r\n    space INTEGER NOT NULL CHECK(space BETWEEN 0 AND 255),\r\n    slot INTEGER NOT NULL CHECK(slot BETWEEN 0 AND 32767),\r\n    state BLOB NOT NULL,\r\n    sockets BLOB NOT NULL,\r\n    auxiliary BLOB NOT NULL,\r\n    UNIQUE(character_id,space,slot),\r\n    UNIQUE(character_id,grant_key)\r\n);";
						((DbCommand)(object)val11).ExecuteNonQuery();
						WriteVersion(val, 5, val10);
						((DbTransaction)(object)val10).Commit();
					}
					finally
					{
						((IDisposable)val11)?.Dispose();
					}
				}
				finally
				{
					((IDisposable)val10)?.Dispose();
				}
			}
			if (num < 6)
			{
				SqliteTransaction val12 = val.BeginTransaction();
				try
				{
					SqliteCommand val13 = val.CreateCommand();
					try
					{
						val13.Transaction = val12;
						((DbCommand)(object)val13).CommandText = "CREATE TABLE character_item_appearance (\r\n    base_instance INTEGER PRIMARY KEY REFERENCES character_item(instance_id) ON DELETE CASCADE,\r\n    look_instance INTEGER NOT NULL UNIQUE REFERENCES character_item(instance_id) ON DELETE CASCADE,\r\n    CHECK(base_instance <> look_instance)\r\n);";
						((DbCommand)(object)val13).ExecuteNonQuery();
						WriteVersion(val, 6, val12);
						((DbTransaction)(object)val12).Commit();
					}
					finally
					{
						((IDisposable)val13)?.Dispose();
					}
				}
				finally
				{
					((IDisposable)val12)?.Dispose();
				}
			}
			if (num < 7)
			{
				SqliteTransaction val14 = val.BeginTransaction();
				try
				{
					SqliteCommand val15 = val.CreateCommand();
					try
					{
						val15.Transaction = val14;
						((DbCommand)(object)val15).CommandText = "CREATE TABLE character_wallet (\r\n    character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,\r\n    gold INTEGER NOT NULL CHECK(typeof(gold)='integer' AND gold BETWEEN 0 AND 4294967295)\r\n);";
						((DbCommand)(object)val15).ExecuteNonQuery();
						WriteVersion(val, 7, val14);
						((DbTransaction)(object)val14).Commit();
					}
					finally
					{
						((IDisposable)val15)?.Dispose();
					}
				}
				finally
				{
					((IDisposable)val14)?.Dispose();
				}
			}
			if (num < 8)
			{
				SqliteTransaction val16 = val.BeginTransaction();
				try
				{
					SqliteCommand val17 = val.CreateCommand();
					try
					{
						val17.Transaction = val16;
						((DbCommand)(object)val17).CommandText = "CREATE TABLE character_inventory_grant (\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    grant_key TEXT NOT NULL,\r\n    PRIMARY KEY(character_id,grant_key)\r\n);";
						((DbCommand)(object)val17).ExecuteNonQuery();
						WriteVersion(val, 8, val16);
						((DbTransaction)(object)val16).Commit();
					}
					finally
					{
						((IDisposable)val17)?.Dispose();
					}
				}
				finally
				{
					((IDisposable)val16)?.Dispose();
				}
			}
			if (num < 9)
			{
				SqliteTransaction val18 = val.BeginTransaction();
				try
				{
					SqliteCommand val19 = val.CreateCommand();
					try
					{
						val19.Transaction = val18;
						((DbCommand)(object)val19).CommandText = "CREATE TABLE character_quest_event (\r\n    character_id INTEGER NOT NULL,\r\n    quest_id INTEGER NOT NULL,\r\n    event_key TEXT NOT NULL,\r\n    PRIMARY KEY(character_id,quest_id,event_key),\r\n    FOREIGN KEY(character_id,quest_id) REFERENCES character_quest(character_id,quest_id) ON DELETE CASCADE\r\n);";
						((DbCommand)(object)val19).ExecuteNonQuery();
						WriteVersion(val, 9, val18);
						((DbTransaction)(object)val18).Commit();
					}
					finally
					{
						((IDisposable)val19)?.Dispose();
					}
				}
				finally
				{
					((IDisposable)val18)?.Dispose();
				}
			}
			if (num < 10)
			{
				SqliteTransaction val20 = val.BeginTransaction();
				try
				{
					SqliteCommand val21 = val.CreateCommand();
					try
					{
						val21.Transaction = val20;
						((DbCommand)(object)val21).CommandText = "CREATE TABLE character_dungeon_run (\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    run_id TEXT NOT NULL,\r\n    dungeon_id INTEGER NOT NULL,\r\n    experience INTEGER NOT NULL CHECK(experience>=0),\r\n    PRIMARY KEY(character_id,run_id)\r\n);";
						((DbCommand)(object)val21).ExecuteNonQuery();
						WriteVersion(val, 10, val20);
						((DbTransaction)(object)val20).Commit();
					}
					finally
					{
						((IDisposable)val21)?.Dispose();
					}
				}
				finally
				{
					((IDisposable)val20)?.Dispose();
				}
			}
			if (num < 11)
			{
				SqliteTransaction val22 = val.BeginTransaction();
				try
				{
					SqliteCommand val23 = val.CreateCommand();
					try
					{
						val23.Transaction = val22;
						((DbCommand)(object)val23).CommandText = "CREATE TABLE account_cash (\r\n    account_id INTEGER PRIMARY KEY REFERENCES account(account_id) ON DELETE CASCADE,\r\n    balance INTEGER NOT NULL CHECK(typeof(balance)='integer' AND balance BETWEEN 0 AND 2147483647)\r\n);\r\nCREATE TABLE account_cash_receipt (\r\n    account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,\r\n    operation_key TEXT NOT NULL,\r\n    fingerprint TEXT NOT NULL,\r\n    delta INTEGER NOT NULL,\r\n    balance_after INTEGER NOT NULL,\r\n    created_at TEXT NOT NULL,\r\n    PRIMARY KEY(account_id,operation_key)\r\n);\r\nCREATE TABLE character_item_use (\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    operation_key TEXT NOT NULL,\r\n    request_hash BLOB NOT NULL,\r\n    response BLOB NOT NULL,\r\n    PRIMARY KEY(character_id,operation_key)\r\n);";
						((DbCommand)(object)val23).ExecuteNonQuery();
						WriteVersion(val, 11, val22);
						((DbTransaction)(object)val22).Commit();
					}
					finally
					{
						((IDisposable)val23)?.Dispose();
					}
				}
				finally
				{
					((IDisposable)val22)?.Dispose();
				}
			}
			if (num < 12)
			{
				SqliteTransaction val24 = val.BeginTransaction();
				try
				{
					SqliteCommand val25 = val.CreateCommand();
					try
					{
						val25.Transaction = val24;
						((DbCommand)(object)val25).CommandText = "CREATE TABLE character_item_cooldown (\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    cooldown_key TEXT NOT NULL,\r\n    until_ms INTEGER NOT NULL CHECK(until_ms >= 0),\r\n    PRIMARY KEY(character_id,cooldown_key)\r\n);\r\nCREATE TABLE shop_purchase_limit (\r\n    account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,\r\n    scope_character INTEGER NOT NULL,\r\n    commodity INTEGER NOT NULL,\r\n    window_key TEXT NOT NULL,\r\n    quantity INTEGER NOT NULL CHECK(quantity >= 0),\r\n    PRIMARY KEY(account_id,scope_character,commodity,window_key)\r\n);";
						((DbCommand)(object)val25).ExecuteNonQuery();
						WriteVersion(val, 12, val24);
						((DbTransaction)(object)val24).Commit();
					}
					finally
					{
						((IDisposable)val25)?.Dispose();
					}
				}
				finally
				{
					((IDisposable)val24)?.Dispose();
				}
			}
			if (num < 13)
			{
				SqliteTransaction val26 = val.BeginTransaction();
				try
				{
					SqliteCommand val27 = val.CreateCommand();
					try
					{
						val27.Transaction = val26;
						((DbCommand)(object)val27).CommandText = "CREATE TABLE account_premium (\r\n    account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,\r\n    premium_type INTEGER NOT NULL CHECK(premium_type BETWEEN 1 AND 255),\r\n    until_seconds INTEGER NOT NULL CHECK(until_seconds >= 0),\r\n    PRIMARY KEY(account_id,premium_type)\r\n);";
						((DbCommand)(object)val27).ExecuteNonQuery();
						WriteVersion(val, 13, val26);
						((DbTransaction)(object)val26).Commit();
					}
					finally
					{
						((IDisposable)val27)?.Dispose();
					}
				}
				finally
				{
					((IDisposable)val26)?.Dispose();
				}
			}
			if (num < 14)
			{
				SqliteTransaction val28 = val.BeginTransaction();
				try
				{
					SqliteCommand val29 = val.CreateCommand();
					try
					{
						val29.Transaction = val28;
						((DbCommand)(object)val29).CommandText = "CREATE TABLE character_inventory_capacity(character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE, expansion INTEGER NOT NULL CHECK(expansion IN (0,8,16,24)))";
						((DbCommand)(object)val29).ExecuteNonQuery();
						WriteVersion(val, 14, val28);
						((DbTransaction)(object)val28).Commit();
					}
					finally
					{
						((IDisposable)val29)?.Dispose();
					}
				}
				finally
				{
					((IDisposable)val28)?.Dispose();
				}
			}
			if (num < 15)
			{
				SqliteTransaction val30 = val.BeginTransaction();
				try
				{
					SqliteCommand val31 = val.CreateCommand();
					try
					{
						val31.Transaction = val30;
						((DbCommand)(object)val31).CommandText = "CREATE TABLE account_material(account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,\r\n    item_id INTEGER NOT NULL, count INTEGER NOT NULL CHECK(count BETWEEN 0 AND 2147483647),\r\n    PRIMARY KEY(account_id,item_id));\r\nCREATE TABLE account_material_source(character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    grant_key TEXT NOT NULL, item_id INTEGER NOT NULL, PRIMARY KEY(character_id,grant_key));";
						((DbCommand)(object)val31).ExecuteNonQuery();
						WriteVersion(val, 15, val30);
						((DbTransaction)(object)val30).Commit();
					}
					finally
					{
						((IDisposable)val31)?.Dispose();
					}
				}
				finally
				{
					((IDisposable)val30)?.Dispose();
				}
			}
			if (num < 16)
			{
				SqliteTransaction val32 = val.BeginTransaction();
				try
				{
					SqliteCommand val33 = val.CreateCommand();
					try
					{
						val33.Transaction = val32;
						((DbCommand)(object)val33).CommandText = "CREATE TABLE gm_mail_request(request_id TEXT PRIMARY KEY, fingerprint TEXT NOT NULL,\r\n    character_id INTEGER NOT NULL, created_at INTEGER NOT NULL);\r\nCREATE TABLE character_mail(mail_id INTEGER PRIMARY KEY AUTOINCREMENT,\r\n    request_id TEXT NOT NULL REFERENCES gm_mail_request(request_id),\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    item_id INTEGER NOT NULL, quantity INTEGER NOT NULL CHECK(quantity > 0),\r\n    state BLOB NOT NULL CHECK(length(state)=212), sockets BLOB NOT NULL, auxiliary BLOB NOT NULL,\r\n    sender TEXT NOT NULL, created_at INTEGER NOT NULL, expires_at INTEGER NOT NULL,\r\n    status INTEGER NOT NULL DEFAULT 0 CHECK(status IN (0,1,2)), claimed_at INTEGER);\r\nCREATE INDEX character_mail_owner ON character_mail(character_id,status,mail_id);";
						((DbCommand)(object)val33).ExecuteNonQuery();
						WriteVersion(val, 16, val32);
						((DbTransaction)(object)val32).Commit();
					}
					finally
					{
						((IDisposable)val33)?.Dispose();
					}
				}
				finally
				{
					((IDisposable)val32)?.Dispose();
				}
			}
			if (num < 17)
			{
				SqliteTransaction val34 = val.BeginTransaction();
				try
				{
					SqliteCommand val35 = val.CreateCommand();
					try
					{
						val35.Transaction = val34;
						((DbCommand)(object)val35).CommandText = "CREATE TABLE character_star_emblem(\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    star_group INTEGER NOT NULL CHECK(star_group BETWEEN 0 AND 6),\r\n    star_slot INTEGER NOT NULL CHECK(star_slot >= 0 AND star_slot < CASE\r\n        WHEN star_group < 4 THEN 4 WHEN star_group=4 THEN 6 ELSE 2 END),\r\n    item_id INTEGER NOT NULL CHECK(item_id > 0 AND item_id < 4294967295),\r\n    state BLOB NOT NULL CHECK(length(state)=212),\r\n    PRIMARY KEY(character_id,star_group,star_slot));";
						((DbCommand)(object)val35).ExecuteNonQuery();
						WriteVersion(val, 17, val34);
						((DbTransaction)(object)val34).Commit();
					}
					finally
					{
						((IDisposable)val35)?.Dispose();
					}
				}
				finally
				{
					((IDisposable)val34)?.Dispose();
				}
			}
			if (num < 18)
			{
				SqliteTransaction val36 = val.BeginTransaction();
				try
				{
					SqliteCommand val37 = val.CreateCommand();
					try
					{
						val37.Transaction = val36;
						((DbCommand)(object)val37).CommandText = "CREATE TABLE character_skill_slot(\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    page INTEGER NOT NULL CHECK(page BETWEEN 0 AND 1),\r\n    slot INTEGER NOT NULL CHECK(slot BETWEEN 0 AND 255),\r\n    skill_id INTEGER NOT NULL CHECK(skill_id BETWEEN 1 AND 65535),\r\n    PRIMARY KEY(character_id,page,slot), UNIQUE(character_id,page,skill_id));";
						((DbCommand)(object)val37).ExecuteNonQuery();
						WriteVersion(val, 18, val36);
						((DbTransaction)(object)val36).Commit();
					}
					finally
					{
						((IDisposable)val37)?.Dispose();
					}
				}
				finally
				{
					((IDisposable)val36)?.Dispose();
				}
			}
			if (num < 19)
			{
				SqliteTransaction val38 = val.BeginTransaction();
				try
				{
					SqliteCommand val39 = val.CreateCommand();
					try
					{
						val39.Transaction = val38;
						((DbCommand)(object)val39).CommandText = "CREATE TABLE character_skill_state(character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE, state TEXT NOT NULL)";
						((DbCommand)(object)val39).ExecuteNonQuery();
						WriteVersion(val, 19, val38);
						((DbTransaction)(object)val38).Commit();
					}
					finally
					{
						((IDisposable)val39)?.Dispose();
					}
				}
				finally
				{
					((IDisposable)val38)?.Dispose();
				}
			}
			if (num < 20)
			{
				SqliteTransaction val40 = val.BeginTransaction();
				try
				{
					SqliteCommand val41 = val.CreateCommand();
					try
					{
						val41.Transaction = val40;
						((DbCommand)(object)val41).CommandText = "ALTER TABLE character ADD COLUMN awakening INTEGER NOT NULL DEFAULT 0 CHECK(awakening BETWEEN 0 AND 3)";
						((DbCommand)(object)val41).ExecuteNonQuery();
						WriteVersion(val, 20, val40);
						((DbTransaction)(object)val40).Commit();
					}
					finally
					{
						((IDisposable)val41)?.Dispose();
					}
				}
				finally
				{
					((IDisposable)val40)?.Dispose();
				}
			}
			if (num < 21)
			{
				SqliteTransaction val42 = val.BeginTransaction();
				try
				{
					SqliteCommand val43 = val.CreateCommand();
					try
					{
						val43.Transaction = val42;
						((DbCommand)(object)val43).CommandText = "CREATE TABLE account_client_setting(\r\n    account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,\r\n    setting_key INTEGER NOT NULL CHECK(setting_key BETWEEN 0 AND 65535),\r\n    setting_value INTEGER NOT NULL CHECK(setting_value BETWEEN 0 AND 65535),\r\n    PRIMARY KEY(account_id,setting_key));";
						((DbCommand)(object)val43).ExecuteNonQuery();
						WriteVersion(val, 21, val42);
						((DbTransaction)(object)val42).Commit();
					}
					finally
					{
						((IDisposable)val43)?.Dispose();
					}
				}
				finally
				{
					((IDisposable)val42)?.Dispose();
				}
			}
			if (num < 22)
			{
				SqliteTransaction val44 = val.BeginTransaction();
				try
				{
					SqliteCommand val45 = val.CreateCommand();
					try
					{
						val45.Transaction = val44;
						((DbCommand)(object)val45).CommandText = "CREATE TABLE character_tutorial_flag(character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE, flag_index INTEGER NOT NULL CHECK(flag_index BETWEEN 0 AND 101), PRIMARY KEY(character_id,flag_index))";
						((DbCommand)(object)val45).ExecuteNonQuery();
						WriteVersion(val, 22, val44);
						((DbTransaction)(object)val44).Commit();
					}
					finally
					{
						((IDisposable)val45)?.Dispose();
					}
				}
				finally
				{
					((IDisposable)val44)?.Dispose();
				}
			}
			if (num < 23)
			{
				SqliteTransaction val46 = val.BeginTransaction();
				try
				{
					SqliteCommand val47 = val.CreateCommand();
					try
					{
						val47.Transaction = val46;
						((DbCommand)(object)val47).CommandText = "CREATE TABLE character_ui_guide(character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE, guide_index INTEGER NOT NULL CHECK(guide_index BETWEEN 0 AND 127), PRIMARY KEY(character_id,guide_index))";
						((DbCommand)(object)val47).ExecuteNonQuery();
						WriteVersion(val, 23, val46);
						((DbTransaction)(object)val46).Commit();
					}
					finally
					{
						((IDisposable)val47)?.Dispose();
					}
				}
				finally
				{
					((IDisposable)val46)?.Dispose();
				}
			}
			if (num < 24)
			{
				SqliteTransaction val48 = val.BeginTransaction();
				try
				{
					SqliteCommand val49 = val.CreateCommand();
					try
					{
						val49.Transaction = val48;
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
							if (!HasColumn(val, "character", text, val48))
							{
								((DbCommand)(object)val49).CommandText = "ALTER TABLE character ADD COLUMN " + text + " " + text2;
								((DbCommand)(object)val49).ExecuteNonQuery();
							}
						}
						WriteVersion(val, 24, val48);
						((DbTransaction)(object)val48).Commit();
					}
					finally
					{
						((IDisposable)val49)?.Dispose();
					}
				}
				finally
				{
					((IDisposable)val48)?.Dispose();
				}
			}
			if (num < 25)
			{
				SqliteTransaction val50 = val.BeginTransaction();
				try
				{
					SqliteCommand val51 = val.CreateCommand();
					try
					{
						val51.Transaction = val50;
						if (!HasColumn(val, "character", "equipment_slot_flags", val50))
						{
							((DbCommand)(object)val51).CommandText = "ALTER TABLE character ADD COLUMN equipment_slot_flags INTEGER NOT NULL DEFAULT 0 CHECK(equipment_slot_flags BETWEEN 0 AND 255)";
							((DbCommand)(object)val51).ExecuteNonQuery();
						}
						WriteVersion(val, 25, val50);
						((DbTransaction)(object)val50).Commit();
					}
					finally
					{
						((IDisposable)val51)?.Dispose();
					}
				}
				finally
				{
					((IDisposable)val50)?.Dispose();
				}
			}
			if (num < 26)
			{
				SqliteTransaction val52 = val.BeginTransaction();
				try
				{
					SqliteCommand val53 = val.CreateCommand();
					try
					{
						val53.Transaction = val52;
						((DbCommand)(object)val53).CommandText = "CREATE TABLE IF NOT EXISTS character_armory_state(\r\n    character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,\r\n    initialized INTEGER NOT NULL CHECK(initialized=1));\r\nCREATE TABLE IF NOT EXISTS character_armory_item(\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    item_id INTEGER NOT NULL CHECK(item_id BETWEEN 1 AND 2147483647),\r\n    quantity INTEGER NOT NULL CHECK(quantity BETWEEN 0 AND 2147483647),\r\n    PRIMARY KEY(character_id,item_id));";
						((DbCommand)(object)val53).ExecuteNonQuery();
						WriteVersion(val, 26, val52);
						((DbTransaction)(object)val52).Commit();
					}
					finally
					{
						((IDisposable)val53)?.Dispose();
					}
				}
				finally
				{
					((IDisposable)val52)?.Dispose();
				}
			}
			if (num < 27)
			{
				SqliteTransaction val54 = val.BeginTransaction();
				try
				{
					SqliteCommand val55 = val.CreateCommand();
					try
					{
						val55.Transaction = val54;
						((DbCommand)(object)val55).CommandText = "CREATE TABLE character_gm_bonus(character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,\r\n    sp INTEGER NOT NULL DEFAULT 0 CHECK(sp BETWEEN 0 AND 65535),\r\n    customization INTEGER NOT NULL DEFAULT 0 CHECK(customization BETWEEN 0 AND 5));\r\nALTER TABLE character_mail ADD COLUMN deleted_at INTEGER;\r\nCREATE TABLE gm_operation(request_id TEXT PRIMARY KEY,account_id INTEGER NOT NULL,character_id INTEGER NOT NULL,\r\n    action TEXT NOT NULL,fingerprint TEXT NOT NULL,before_revision TEXT NOT NULL,after_revision TEXT NOT NULL,\r\n    response TEXT NOT NULL,before_state TEXT NOT NULL,created_at INTEGER NOT NULL);";
						((DbCommand)(object)val55).ExecuteNonQuery();
						WriteVersion(val, 27, val54);
						((DbTransaction)(object)val54).Commit();
					}
					finally
					{
						((IDisposable)val55)?.Dispose();
					}
				}
				finally
				{
					((IDisposable)val54)?.Dispose();
				}
			}
			if (num < 28)
			{
				SqliteTransaction val56 = val.BeginTransaction();
				try
				{
					SqliteCommand val57 = val.CreateCommand();
					try
					{
						val57.Transaction = val56;
						((DbCommand)(object)val57).CommandText = "CREATE TABLE character_read_synopsis(\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    synopsis_index INTEGER NOT NULL CHECK(synopsis_index >= 0),\r\n    PRIMARY KEY(character_id,synopsis_index));";
						((DbCommand)(object)val57).ExecuteNonQuery();
						WriteVersion(val, 28, val56);
						((DbTransaction)(object)val56).Commit();
					}
					finally
					{
						((IDisposable)val57)?.Dispose();
					}
				}
				finally
				{
					((IDisposable)val56)?.Dispose();
				}
			}
			if (num < 29)
			{
				SqliteTransaction val58 = val.BeginTransaction();
				try
				{
					SqliteCommand val59 = val.CreateCommand();
					try
					{
						val59.Transaction = val58;
						((DbCommand)(object)val59).CommandText = "CREATE TABLE character_adventure_state(\r\n    character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,\r\n    run_id TEXT NOT NULL CHECK(length(run_id) BETWEEN 1 AND 64),\r\n    revision INTEGER NOT NULL CHECK(revision>=0),\r\n    payload BLOB NOT NULL CHECK(length(payload) BETWEEN 1 AND 2097152),\r\n    closed INTEGER NOT NULL CHECK(closed IN(0,1)));";
						((DbCommand)(object)val59).ExecuteNonQuery();
						WriteVersion(val, 29, val58);
						((DbTransaction)(object)val58).Commit();
					}
					finally
					{
						((IDisposable)val59)?.Dispose();
					}
				}
				finally
				{
					((IDisposable)val58)?.Dispose();
				}
			}
			if (num < 30)
			{
				SqliteTransaction val60 = val.BeginTransaction();
				try
				{
					SqliteCommand val61 = val.CreateCommand();
					try
					{
						val61.Transaction = val60;
						((DbCommand)(object)val61).CommandText = "CREATE TABLE character_story_digest(\r\n    character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,\r\n    last_level INTEGER NOT NULL CHECK(last_level BETWEEN 1 AND 255),\r\n    updated_at INTEGER NOT NULL);";
						((DbCommand)(object)val61).ExecuteNonQuery();
						WriteVersion(val, 30, val60);
						((DbTransaction)(object)val60).Commit();
					}
					finally
					{
						((IDisposable)val61)?.Dispose();
					}
				}
				finally
				{
					((IDisposable)val60)?.Dispose();
				}
			}
			if (num < 31)
			{
				SqliteTransaction val62 = val.BeginTransaction();
				try
				{
					SqliteCommand val63 = val.CreateCommand();
					try
					{
						val63.Transaction = val62;
						((DbCommand)(object)val63).CommandText = "CREATE TABLE shop_purchase_gift(\r\n    account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,\r\n    event_key TEXT NOT NULL, operation_key TEXT NOT NULL, character_id INTEGER NOT NULL,\r\n    commodity INTEGER NOT NULL CHECK(commodity>0), quantity INTEGER NOT NULL CHECK(quantity>0),\r\n    count_before INTEGER NOT NULL CHECK(count_before>=0),\r\n    count_after INTEGER NOT NULL CHECK(count_after=count_before+quantity), created_at INTEGER NOT NULL, evidence TEXT NOT NULL,\r\n    PRIMARY KEY(account_id,event_key,operation_key),\r\n    FOREIGN KEY(account_id,operation_key) REFERENCES account_cash_receipt(account_id,operation_key)\r\n        ON DELETE CASCADE DEFERRABLE INITIALLY DEFERRED\r\n);";
						((DbCommand)(object)val63).ExecuteNonQuery();
						WriteVersion(val, 31, val62);
						((DbTransaction)(object)val62).Commit();
					}
					finally
					{
						((IDisposable)val63)?.Dispose();
					}
				}
				finally
				{
					((IDisposable)val62)?.Dispose();
				}
			}
			if (num < 32)
			{
				SqliteTransaction val64 = val.BeginTransaction();
				try
				{
					SqliteExplorerSchema.Apply(val, val64);
					WriteVersion(val, 32, val64);
					((DbTransaction)(object)val64).Commit();
				}
				finally
				{
					((IDisposable)val64)?.Dispose();
				}
			}
			if (num < 33)
			{
				SqliteTransaction val65 = val.BeginTransaction();
				try
				{
					SqliteCommand val66 = val.CreateCommand();
					try
					{
						val66.Transaction = val65;
						((DbCommand)(object)val66).CommandText = "CREATE TABLE character_quest_answer(\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    quest_id INTEGER NOT NULL CHECK(quest_id BETWEEN 1 AND 65534),\r\n    answer INTEGER NOT NULL CHECK(answer BETWEEN 0 AND 255),\r\n    PRIMARY KEY(character_id,quest_id));";
						((DbCommand)(object)val66).ExecuteNonQuery();
						WriteVersion(val, 33, val65);
						((DbTransaction)(object)val65).Commit();
					}
					finally
					{
						((IDisposable)val66)?.Dispose();
					}
				}
				finally
				{
					((IDisposable)val65)?.Dispose();
				}
			}
			if (num < 34)
			{
				SqliteTransaction val67 = val.BeginTransaction();
				try
				{
					SqliteStorageSchema.Apply(val, val67);
					WriteVersion(val, 34, val67);
					((DbTransaction)(object)val67).Commit();
				}
				finally
				{
					((IDisposable)val67)?.Dispose();
				}
			}
			if (num < 35)
			{
				SqliteTransaction val68 = val.BeginTransaction();
				try
				{
					SqliteSkinStore.Migrate(val, val68);
					WriteVersion(val, 35, val68);
					((DbTransaction)(object)val68).Commit();
				}
				finally
				{
					((IDisposable)val68)?.Dispose();
				}
			}
			if (num < 36)
			{
				SqliteTransaction val69 = val.BeginTransaction();
				try
				{
					SqliteHotkeyStore.Migrate(val, val69);
					WriteVersion(val, 36, val69);
					((DbTransaction)(object)val69).Commit();
				}
				finally
				{
					((IDisposable)val69)?.Dispose();
				}
			}
			if (num < 37)
			{
				SqliteTransaction val70 = val.BeginTransaction();
				try
				{
					SqliteSkinStore.MigrateCutscenes(val, val70);
					WriteVersion(val, 37, val70);
					((DbTransaction)(object)val70).Commit();
				}
				finally
				{
					((IDisposable)val70)?.Dispose();
				}
			}
			if (num < 38)
			{
				SqliteTransaction val71 = val.BeginTransaction();
				try
				{
					SqliteCommand val72 = val.CreateCommand();
					try
					{
						val72.Transaction = val71;
						((DbCommand)(object)val72).CommandText = "CREATE TABLE character_option_collection(\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    part INTEGER NOT NULL CHECK(part BETWEEN 14 AND 25 AND part<>24),\r\n    option_id INTEGER NOT NULL CHECK(option_id BETWEEN 1 AND 65535),\r\n    quantity INTEGER NOT NULL CHECK(quantity BETWEEN 0 AND 2147483647),\r\n    PRIMARY KEY(character_id,part,option_id));";
						((DbCommand)(object)val72).ExecuteNonQuery();
						WriteVersion(val, 38, val71);
						((DbTransaction)(object)val71).Commit();
					}
					finally
					{
						((IDisposable)val72)?.Dispose();
					}
				}
				finally
				{
					((IDisposable)val71)?.Dispose();
				}
			}
			if (num < 39)
			{
				SqliteTransaction val73 = val.BeginTransaction();
				try
				{
					SqliteCommand val74 = val.CreateCommand();
					try
					{
						val74.Transaction = val73;
						((DbCommand)(object)val74).CommandText = "ALTER TABLE character_item ADD COLUMN fusion BLOB NOT NULL DEFAULT X'' CHECK(length(fusion)<=262144);\r\nALTER TABLE account_storage_item ADD COLUMN fusion BLOB NOT NULL DEFAULT X'' CHECK(length(fusion)<=262144);\r\nALTER TABLE character_mail ADD COLUMN fusion BLOB NOT NULL DEFAULT X'' CHECK(length(fusion)<=262144);";
						((DbCommand)(object)val74).ExecuteNonQuery();
						WriteVersion(val, 39, val73);
						((DbTransaction)(object)val73).Commit();
					}
					finally
					{
						((IDisposable)val74)?.Dispose();
					}
				}
				finally
				{
					((IDisposable)val73)?.Dispose();
				}
			}
			if (num < 40)
			{
				SqliteTransaction val75 = val.BeginTransaction();
				try
				{
					SqliteSpecialDungeonStore.Migrate(val, val75);
					WriteVersion(val, 40, val75);
					((DbTransaction)(object)val75).Commit();
				}
				finally
				{
					((IDisposable)val75)?.Dispose();
				}
			}
			if (num < 41)
			{
				SqliteTransaction val76 = val.BeginTransaction();
				try
				{
					SqliteFatigueStore.Migrate(val, val76);
					WriteVersion(val, 41, val76);
					((DbTransaction)(object)val76).Commit();
				}
				finally
				{
					((IDisposable)val76)?.Dispose();
				}
			}
			if (num < 42)
			{
				SqliteTransaction val77 = val.BeginTransaction();
				try
				{
					SqliteSpecialDungeonStore.MigrateAccountUsage(val, val77);
					WriteVersion(val, 42, val77);
					((DbTransaction)(object)val77).Commit();
				}
				finally
				{
					((IDisposable)val77)?.Dispose();
				}
			}
			if (num < 43)
			{
				SqliteTransaction val78 = val.BeginTransaction();
				try
				{
					SqliteDungeonGuideStore.Migrate(val, val78);
					WriteVersion(val, 43, val78);
					((DbTransaction)(object)val78).Commit();
				}
				finally
				{
					((IDisposable)val78)?.Dispose();
				}
			}
			if (num < 44)
			{
				SqliteTransaction val79 = val.BeginTransaction();
				try
				{
					SqliteSpecialDungeonBindings.Migrate(val, val79);
					WriteVersion(val, 44, val79);
					((DbTransaction)(object)val79).Commit();
				}
				finally
				{
					((IDisposable)val79)?.Dispose();
				}
			}
			if (num < 45)
			{
				SqliteTransaction val80 = val.BeginTransaction();
				try
				{
					SqliteClientSettingsStore.Migrate(val, val80);
					WriteVersion(val, 45, val80);
					((DbTransaction)(object)val80).Commit();
				}
				finally
				{
					((IDisposable)val80)?.Dispose();
				}
			}
			if (num < 46)
			{
				SqliteTransaction val81 = val.BeginTransaction();
				try
				{
					SqliteRubyCurseStore.Migrate(val, val81);
					WriteVersion(val, 46, val81);
					((DbTransaction)(object)val81).Commit();
				}
				finally
				{
					((IDisposable)val81)?.Dispose();
				}
			}
			if (num < 47)
			{
				SqliteTransaction val82 = val.BeginTransaction();
				try
				{
					SqliteWatcherGaugeStore.Migrate(val, val82);
					WriteVersion(val, 47, val82);
					((DbTransaction)(object)val82).Commit();
				}
				finally
				{
					((IDisposable)val82)?.Dispose();
				}
			}
			if (num < 48)
			{
				SqliteTransaction val83 = val.BeginTransaction();
				try
				{
					SqliteArbitratorProgressStore.Migrate(val, val83);
					WriteVersion(val, 48, val83);
					((DbTransaction)(object)val83).Commit();
				}
				finally
				{
					((IDisposable)val83)?.Dispose();
				}
			}
			if (num < 49)
			{
				SqliteTransaction val84 = val.BeginTransaction();
				try
				{
					SqliteDazzlementStore.Migrate(val, val84);
					WriteVersion(val, 49, val84);
					((DbTransaction)(object)val84).Commit();
				}
				finally
				{
					((IDisposable)val84)?.Dispose();
				}
			}
			if (num < 50)
			{
				SqliteTransaction val85 = val.BeginTransaction();
				try
				{
					SqliteAsrahanLibraryProgressStore.Migrate(val, val85);
					WriteVersion(val, 50, val85);
					((DbTransaction)(object)val85).Commit();
				}
				finally
				{
					((IDisposable)val85)?.Dispose();
				}
			}
			if (num < 51)
			{
				SqliteTransaction val86 = val.BeginTransaction();
				try
				{
					SqliteArbitratorEntitlementStore.Migrate(val, val86);
					WriteVersion(val, 51, val86);
					((DbTransaction)(object)val86).Commit();
				}
				finally
				{
					((IDisposable)val86)?.Dispose();
				}
			}
			if (num < 52)
			{
				SqliteTransaction val87 = val.BeginTransaction();
				try
				{
					SqliteDungeonUsageStore.Migrate(val, val87);
					WriteVersion(val, 52, val87);
					((DbTransaction)(object)val87).Commit();
				}
				finally
				{
					((IDisposable)val87)?.Dispose();
				}
			}
			if (num < 53)
			{
				SqliteTransaction val88 = val.BeginTransaction();
				try
				{
					SqliteCommand val89 = val.CreateCommand();
					try
					{
						val89.Transaction = val88;
						((DbCommand)(object)val89).CommandText = "CREATE TABLE character_previous_village(\r\n    character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,\r\n    town_id INTEGER NOT NULL, area_id INTEGER NOT NULL,\r\n    x INTEGER NOT NULL, y INTEGER NOT NULL, state INTEGER NOT NULL);";
						((DbCommand)(object)val89).ExecuteNonQuery();
						WriteVersion(val, 53, val88);
						((DbTransaction)(object)val88).Commit();
					}
					finally
					{
						((IDisposable)val89)?.Dispose();
					}
				}
				finally
				{
					((IDisposable)val88)?.Dispose();
				}
			}
			if (num < 54)
			{
				SqliteTransaction val90 = val.BeginTransaction();
				try
				{
					SqliteNpcFavorStore.Migrate(val, val90);
					WriteVersion(val, 54, val90);
					((DbTransaction)(object)val90).Commit();
				}
				finally
				{
					((IDisposable)val90)?.Dispose();
				}
			}
			if (num < 55)
			{
				SqliteTransaction val91 = val.BeginTransaction();
				try
				{
					SqliteCubeContractStore.Migrate(val, val91);
					WriteVersion(val, 55, val91);
					((DbTransaction)(object)val91).Commit();
				}
				finally
				{
					((IDisposable)val91)?.Dispose();
				}
			}
			if (num < 56)
			{
				SqliteTransaction val92 = val.BeginTransaction();
				try
				{
					SqliteCreatureStore.Migrate(val, val92);
					WriteVersion(val, 56, val92);
					((DbTransaction)(object)val92).Commit();
				}
				finally
				{
					((IDisposable)val92)?.Dispose();
				}
			}
			if (num < 57)
			{
				SqliteTransaction val93 = val.BeginTransaction();
				try
				{
					SqliteOathSelectionStore.Migrate(val, val93);
					WriteVersion(val, 57, val93);
					((DbTransaction)(object)val93).Commit();
				}
				finally
				{
					((IDisposable)val93)?.Dispose();
				}
			}
			if (num < 58)
			{
				SqliteTransaction val94 = val.BeginTransaction();
				try
				{
					SqliteBuffSwapStore.Migrate(val, val94);
					WriteVersion(val, 58, val94);
					((DbTransaction)(object)val94).Commit();
				}
				finally
				{
					((IDisposable)val94)?.Dispose();
				}
			}
			if (num < 59)
			{
				SqliteTransaction val95 = val.BeginTransaction();
				try
				{
					SqliteAccountCommonItemStore.Migrate(val, val95, 45);
					WriteVersion(val, 59, val95);
					((DbTransaction)(object)val95).Commit();
				}
				finally
				{
					((IDisposable)val95)?.Dispose();
				}
			}
			if (num < 60)
			{
				SqliteTransaction val96 = val.BeginTransaction();
				try
				{
					SqliteEmblemUpgradeStore.Migrate(val, val96);
					WriteVersion(val, 60, val96);
					((DbTransaction)(object)val96).Commit();
				}
				finally
				{
					((IDisposable)val96)?.Dispose();
				}
			}
			if (num < 61)
			{
				SqliteTransaction val97 = val.BeginTransaction();
				try
				{
					SqliteCharacterOptionStore.Migrate(val, val97);
					WriteVersion(val, 61, val97);
					((DbTransaction)(object)val97).Commit();
				}
				finally
				{
					((IDisposable)val97)?.Dispose();
				}
			}
			if (num < 62)
			{
				SqliteTransaction val98 = val.BeginTransaction();
				try
				{
					SqliteRosterBackgroundStore.Migrate(val, val98);
					WriteVersion(val, 62, val98);
					((DbTransaction)(object)val98).Commit();
				}
				finally
				{
					((IDisposable)val98)?.Dispose();
				}
			}
			if (num < 63)
			{
				SqliteTransaction val99 = val.BeginTransaction();
				try
				{
					SqliteFatigueStore.MigrateRecovery(val, val99);
					WriteVersion(val, 63, val99);
					((DbTransaction)(object)val99).Commit();
				}
				finally
				{
					((IDisposable)val99)?.Dispose();
				}
			}
			if (num < 64)
			{
				SqliteTransaction val100 = val.BeginTransaction();
				try
				{
					SqliteCommand val101 = val.CreateCommand();
					try
					{
						val101.Transaction = val100;
						((DbCommand)(object)val101).CommandText = "CREATE TABLE IF NOT EXISTS character_previous_village(\r\n    character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,\r\n    town_id INTEGER NOT NULL, area_id INTEGER NOT NULL,\r\n    x INTEGER NOT NULL, y INTEGER NOT NULL, state INTEGER NOT NULL);";
						((DbCommand)(object)val101).ExecuteNonQuery();
						if (!HasColumn(val, "character", "odyssey_created", val100))
						{
							SqliteOdysseyStore.Migrate(val, val100);
						}
						WriteVersion(val, 64, val100);
						((DbTransaction)(object)val100).Commit();
					}
					finally
					{
						((IDisposable)val101)?.Dispose();
					}
				}
				finally
				{
					((IDisposable)val100)?.Dispose();
				}
			}
			if (num < 65)
			{
				SqliteTransaction val102 = val.BeginTransaction();
				try
				{
					SqliteBlackDiamondStore.Migrate(val, val102);
					WriteVersion(val, 65, val102);
					((DbTransaction)(object)val102).Commit();
				}
				finally
				{
					((IDisposable)val102)?.Dispose();
				}
			}
			if (num < 66)
			{
				SqliteTransaction val103 = val.BeginTransaction();
				try
				{
					SqliteDevilContractStore.Migrate(val, val103);
					WriteVersion(val, 66, val103);
					((DbTransaction)(object)val103).Commit();
				}
				finally
				{
					((IDisposable)val103)?.Dispose();
				}
			}
			if (num < 67)
			{
				SqliteTransaction val104 = val.BeginTransaction();
				try
				{
					SqliteWishStore.Migrate(val, val104);
					WriteVersion(val, 67, val104);
					((DbTransaction)(object)val104).Commit();
				}
				finally
				{
					((IDisposable)val104)?.Dispose();
				}
			}
			if (num < 68)
			{
				SqliteTransaction val105 = val.BeginTransaction();
				try
				{
					if (!HasTable(val, "account_black_diamond", val105))
					{
						SqliteBlackDiamondStore.Migrate(val, val105);
					}
					bool flag = HasTable(val, "character_boostup_training", val105);
					bool flag2 = HasTable(val, "character_boostup_training_claim", val105);
					if (flag != flag2)
					{
						throw new InvalidDataException("Incomplete training schema lineage");
					}
					if (!flag)
					{
						SqliteBoostUpTrainingStore.Migrate(val, val105);
					}
					WriteVersion(val, 68, val105);
					((DbTransaction)(object)val105).Commit();
				}
				finally
				{
					((IDisposable)val105)?.Dispose();
				}
			}
			if (num < 69)
			{
				SqliteTransaction val106 = val.BeginTransaction();
				try
				{
					bool flag3 = HasTable(val, "character_boostup_training", val106);
					bool flag4 = HasTable(val, "character_boostup_training_claim", val106);
					if (flag3 != flag4)
					{
						throw new InvalidDataException("Incomplete training schema lineage");
					}
					if (!flag3)
					{
						SqliteBoostUpTrainingStore.Migrate(val, val106);
					}
					SqliteGmPointSchema.Migrate(val, val106);
					WriteVersion(val, 69, val106);
					((DbTransaction)(object)val106).Commit();
				}
				finally
				{
					((IDisposable)val106)?.Dispose();
				}
			}
			if (num < 70)
			{
				SqliteTransaction val107 = val.BeginTransaction();
				try
				{
					SqliteActivityEventStore.Migrate(val, val107);
					WriteVersion(val, 70, val107);
					((DbTransaction)(object)val107).Commit();
				}
				finally
				{
					((IDisposable)val107)?.Dispose();
				}
			}
			if (num < 71)
			{
				SqliteTransaction val108 = val.BeginTransaction();
				try
				{
					string[] array2 = new string[3] { "character_item", "account_storage_item", "character_mail" };
					foreach (string text3 in array2)
					{
						if (!HasColumn(val, text3, "avatar_suffix", val108))
						{
							SqliteCommand val109 = val.CreateCommand();
							try
							{
								val109.Transaction = val108;
								((DbCommand)(object)val109).CommandText = "ALTER TABLE " + text3 + " ADD COLUMN avatar_suffix INTEGER NOT NULL DEFAULT 0 CHECK(avatar_suffix BETWEEN 0 AND 4294967295)";
								((DbCommand)(object)val109).ExecuteNonQuery();
							}
							finally
							{
								((IDisposable)val109)?.Dispose();
							}
						}
					}
					if (!HasTable(val, "account_inventory_item", val108))
					{
						SqliteAccountCommonItemStore.Migrate(val, val108, 44);
					}
					WriteVersion(val, 71, val108);
					((DbTransaction)(object)val108).Commit();
				}
				finally
				{
					((IDisposable)val108)?.Dispose();
				}
			}
			if (num < 72)
			{
				SqliteTransaction val110 = val.BeginTransaction();
				try
				{
					SqliteCommand val111 = val.CreateCommand();
					try
					{
						val111.Transaction = val110;
						if (!HasColumn(val, "character", "fixed_slot", val110))
						{
							((DbCommand)(object)val111).CommandText = "ALTER TABLE character ADD COLUMN fixed_slot INTEGER NOT NULL DEFAULT 0 CHECK(fixed_slot BETWEEN 0 AND 255)";
							((DbCommand)(object)val111).ExecuteNonQuery();
						}
						((DbCommand)(object)val111).CommandText = "CREATE UNIQUE INDEX IF NOT EXISTS character_fixed_slot ON character(account_id,fixed_slot) WHERE fixed_slot > 0";
						((DbCommand)(object)val111).ExecuteNonQuery();
						WriteVersion(val, 72, val110);
						((DbTransaction)(object)val110).Commit();
					}
					finally
					{
						((IDisposable)val111)?.Dispose();
					}
				}
				finally
				{
					((IDisposable)val110)?.Dispose();
				}
			}
			if (num < 73)
			{
				SqliteTransaction val112 = val.BeginTransaction();
				try
				{
					SqliteCommand val113 = val.CreateCommand();
					try
					{
						val113.Transaction = val112;
						if (!HasColumn(val, "login_session", "redeemed_at", val112))
						{
							((DbCommand)(object)val113).CommandText = "ALTER TABLE login_session ADD COLUMN redeemed_at TEXT;";
							((DbCommand)(object)val113).ExecuteNonQuery();
						}
						WriteVersion(val, 73, val112);
						((DbTransaction)(object)val112).Commit();
					}
					finally
					{
						((IDisposable)val113)?.Dispose();
					}
				}
				finally
				{
					((IDisposable)val112)?.Dispose();
				}
			}
			if (num < 74)
			{
				SqliteTransaction val114 = val.BeginTransaction();
				try
				{
					Cn110CharacterNameStore.Migrate(val, val114);
					WriteVersion(val, 74, val114);
					((DbTransaction)(object)val114).Commit();
				}
				finally
				{
					((IDisposable)val114)?.Dispose();
				}
			}
			if (num < 75)
			{
				SqliteTransaction val115 = val.BeginTransaction();
				try
				{
					Cn110PreferenceStore.Migrate(val, val115);
					WriteVersion(val, 75, val115);
					((DbTransaction)(object)val115).Commit();
				}
				finally
				{
					((IDisposable)val115)?.Dispose();
				}
			}
			if (num < 76)
			{
				SqliteTransaction val116 = val.BeginTransaction();
				try
				{
					Cn110MoodStore.Migrate(val, val116);
					WriteVersion(val, 76, val116);
					((DbTransaction)(object)val116).Commit();
				}
				finally
				{
					((IDisposable)val116)?.Dispose();
				}
			}
			if (num < 77)
			{
				SqliteTransaction val117 = val.BeginTransaction();
				try
				{
					Cn110AvatarCapacityStore.Migrate(val, val117);
					WriteVersion(val, 77, val117);
					((DbTransaction)(object)val117).Commit();
				}
				finally
				{
					((IDisposable)val117)?.Dispose();
				}
			}
			if (num < 78)
			{
				SqliteTransaction val118 = val.BeginTransaction();
				try
				{
					Cn110GoldCarryStore.Migrate(val, val118);
					WriteVersion(val, 78, val118);
					((DbTransaction)(object)val118).Commit();
				}
				finally
				{
					((IDisposable)val118)?.Dispose();
				}
			}
			if (num < 79)
			{
				SqliteTransaction val119 = val.BeginTransaction();
				try
				{
					Cn110AvatarPresetStore.Migrate(val, val119);
					WriteVersion(val, 79, val119);
					((DbTransaction)(object)val119).Commit();
				}
				finally
				{
					((IDisposable)val119)?.Dispose();
				}
			}
			if (num < 80)
			{
				SqliteTransaction val120 = val.BeginTransaction();
				try
				{
					Cn110ExpertJobStore.Migrate(val, val120);
					WriteVersion(val, 80, val120);
					((DbTransaction)(object)val120).Commit();
				}
				finally
				{
					((IDisposable)val120)?.Dispose();
				}
			}
			if (num < 81)
			{
				SqliteTransaction val121 = val.BeginTransaction();
				try
				{
					Cn110StoryBookStore.Migrate(val, val121);
					WriteVersion(val, 81, val121);
					((DbTransaction)(object)val121).Commit();
				}
				finally
				{
					((IDisposable)val121)?.Dispose();
				}
			}
			if (num < 82)
			{
				SqliteTransaction val122 = val.BeginTransaction();
				try
				{
					Cn110DungeonEntryLedger.Migrate(val, val122);
					WriteVersion(val, 82, val122);
					((DbTransaction)(object)val122).Commit();
				}
				finally
				{
					((IDisposable)val122)?.Dispose();
				}
			}
			if (num < 83)
			{
				SqliteTransaction val123 = val.BeginTransaction();
				try
				{
					Cn110OrdinaryTime.Migrate(val, val123);
					WriteVersion(val, 83, val123);
					((DbTransaction)(object)val123).Commit();
				}
				finally
				{
					((IDisposable)val123)?.Dispose();
				}
			}
			Cn110GuildR28.EnsureTables(val);
			Cn110PlayClubR26.EnsureTables(val);
			Cn110PlayTasksR28.EnsureTables(val);
			Cn110MaterialMarketR30.EnsureTables(val);
			Cn110ScriptShopStoreR122.EnsureTables(val);
			Cn110FriendGiftStoreR124.EnsureTables(val);
			Cn110SocialReplayStoreR125.EnsureTables(val);
			Cn110MailReplayStoreR126.EnsureTables(val);
			SqliteInventoryStore.EnsureNativeMailReplayTablesR1220(val);
			Cn110CommandProjectionR1240.EnsureTables(val);
			Cn110MarketBagListingR127.EnsureTables(val);
			Cn110EconomicWireReplayR130.EnsureTables(val);
			Cn110EconomicWireReplayR130.ConfigureScoped(factory);
			Cn110PreferenceStore.EnsureReplayTablesR146(val);
			Cn110CharacterLifecycleReplayR143.EnsureTables(val);
			Cn110CharacterLifecycleReplayR143.ConfigureScoped(factory);
			Cn110SkillWireReplayR139.EnsureTables(val);
			Cn110SkillWireReplayR139.ConfigureScoped(factory);
			Cn110SkillAtomicReplayR140.EnsureTables(val);
			Cn110SkillAtomicReplayR140.ConfigureScoped(factory);
			Cn110FriendsR27.EnsureTables(val);
			Cn110ChatShortcutStore.EnsureTables(val);
			Cn110ParadoxStoreR25.EnsureTables(val);
			Cn110ParadoxBattleStoreR26.EnsureTables(val);
			Cn110MercenaryGroupStore.EnsureTables(val);
			Cn110BufferRentalStore.EnsureTables(val);
			Cn110MineWeekStoreR33.EnsureTables(val);
			SqliteEndkeeperProgressStore.EnsureTables(val);
			SqliteTransaction val124 = val.BeginTransaction();
			try
			{
				SqliteActivityEventStore.Migrate(val, val124);
				((DbTransaction)(object)val124).Commit();
			}
			finally
			{
				((IDisposable)val124)?.Dispose();
			}
			SqliteTransaction val125 = val.BeginTransaction();
			try
			{
				SqliteDiregieUnlockStore.Migrate(val, val125);
				((DbTransaction)(object)val125).Commit();
			}
			finally
			{
				((IDisposable)val125)?.Dispose();
			}
			SqliteSeasonStore.EnsureTables(val);
			EnsureCn110ToolCompatSchema(val);
			SqliteProficiencyStore.EnsureSchema(val);
			SqliteOathSelectionStore.EnsurePerformanceSchema(val);
			SqliteInventoryStore.EnsurePlayerDrops(val);
			SqliteDungeonLifeAchievementSchema.Ensure(val);
			SqliteSkinStore.EnsureWeaponSelection(val);
			return 83;
		}
		finally
		{
			((IDisposable)val)?.Dispose();
		}
	}

	private static void EnsureCn110ToolCompatSchema(SqliteConnection connection)
	{
		SqliteTransaction val = connection.BeginTransaction();
		try
		{
			if (HasTable(connection, "character_armory_state", val) && !HasColumn(connection, "character_armory_state", "holy_part_set", val))
			{
				SqliteCommand val2 = connection.CreateCommand();
				try
				{
					val2.Transaction = val;
					((DbCommand)(object)val2).CommandText = "ALTER TABLE character_armory_state ADD COLUMN holy_part_set INTEGER NOT NULL DEFAULT 0 CHECK(holy_part_set>=0);";
					((DbCommand)(object)val2).ExecuteNonQuery();
				}
				finally
				{
					((IDisposable)val2)?.Dispose();
				}
			}
			SqliteCommand val3 = connection.CreateCommand();
			try
			{
				val3.Transaction = val;
				((DbCommand)(object)val3).CommandText = "CREATE TABLE IF NOT EXISTS character_oath_reinforce(\r\n    character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,\r\n    level INTEGER NOT NULL CHECK(level BETWEEN 0 AND 9),\r\n    choices BLOB NOT NULL CHECK(length(choices)=9));\r\nCREATE TABLE IF NOT EXISTS character_emblem_resonance(\r\n    character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,\r\n    revision INTEGER NOT NULL CHECK(revision>0),\r\n    rules_hash TEXT NOT NULL CHECK(length(rules_hash)=64),\r\n    symbols BLOB NOT NULL CHECK(length(symbols)=15),\r\n    board BLOB NOT NULL CHECK(length(board)=136));";
				((DbCommand)(object)val3).ExecuteNonQuery();
			}
			finally
			{
				((IDisposable)val3)?.Dispose();
			}
			((DbTransaction)(object)val).Commit();
		}
		finally
		{
			((IDisposable)val)?.Dispose();
		}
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
		SqliteCommand val = connection.CreateCommand();
		try
		{
			((DbCommand)(object)val).CommandText = "SELECT COALESCE(MAX(version), 0) FROM schema_version;";
			return Convert.ToInt32(((DbCommand)(object)val).ExecuteScalar() ?? ((object)0));
		}
		finally
		{
			((IDisposable)val)?.Dispose();
		}
	}

	private static void WriteVersion(SqliteConnection connection, int version, SqliteTransaction transaction)
	{
		SqliteCommand val = connection.CreateCommand();
		try
		{
			val.Transaction = transaction;
			((DbCommand)(object)val).CommandText = "INSERT OR IGNORE INTO schema_version (version, applied_at) VALUES ($v, $t);";
			val.Parameters.AddWithValue("$v", (object)version);
			val.Parameters.AddWithValue("$t", (object)DateTimeOffset.Now.ToString("O"));
			((DbCommand)(object)val).ExecuteNonQuery();
		}
		finally
		{
			((IDisposable)val)?.Dispose();
		}
	}

	private static bool HasTable(SqliteConnection connection, string table, SqliteTransaction transaction)
	{
		SqliteCommand val = connection.CreateCommand();
		try
		{
			val.Transaction = transaction;
			((DbCommand)(object)val).CommandText = "SELECT EXISTS(SELECT 1 FROM sqlite_master WHERE type='table' AND name=$name)";
			val.Parameters.AddWithValue("$name", (object)table);
			return Convert.ToInt32(((DbCommand)(object)val).ExecuteScalar()) != 0;
		}
		finally
		{
			((IDisposable)val)?.Dispose();
		}
	}

	private static bool HasColumn(SqliteConnection connection, string table, string column, SqliteTransaction transaction)
	{
		SqliteCommand val = connection.CreateCommand();
		try
		{
			val.Transaction = transaction;
			((DbCommand)(object)val).CommandText = "PRAGMA table_info(" + table + ")";
			SqliteDataReader val2 = val.ExecuteReader();
			try
			{
				while (((DbDataReader)(object)val2).Read())
				{
					if (((DbDataReader)(object)val2).GetString(1) == column)
					{
						return true;
					}
				}
				return false;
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
