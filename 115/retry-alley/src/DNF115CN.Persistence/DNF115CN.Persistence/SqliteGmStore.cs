using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class SqliteGmStore(SqliteConnectionFactory factory)
{
	public GmSnapshot Snapshot(long account, long character)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction tx = sqliteConnection.BeginTransaction();
		return Read(sqliteConnection, tx, account, character);
	}

	private static GmSnapshot Read(SqliteConnection connection, SqliteTransaction tx, long account, long character)
	{
		checked
		{
			using SqliteCommand sqliteCommand = connection.CreateCommand();
			sqliteCommand.Transaction = tx;
			sqliteCommand.Parameters.AddWithValue("$account", account);
			sqliteCommand.Parameters.AddWithValue("$id", character);
			sqliteCommand.CommandText = "SELECT character_id, account_id, slot, name, name_bytes, job, growth, level, experience, tutorial_completed, awakening, town_id, area_id, town_x, town_y, town_state, equipment_slot_flags, odyssey_created, odyssey_graduated, creation_options, fixed_slot FROM character WHERE account_id=$account AND character_id=$id";
			CharacterRecord characterRecord;
			using (SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader())
			{
				if (!sqliteDataReader.Read())
				{
					throw new InvalidDataException("角色不存在或不属于该账号。");
				}
				characterRecord = SqliteCharacterStore.Read(sqliteDataReader);
			}
			Dictionary<string, object[][]> dictionary = new Dictionary<string, object[][]>();
			string[] array = new string[3] { "account_cash", "account_material", "account_black_diamond" };
			foreach (string text in array)
			{
				sqliteCommand.CommandText = "SELECT * FROM " + text + " WHERE account_id=$account ORDER BY rowid";
				using SqliteDataReader sqliteDataReader2 = sqliteCommand.ExecuteReader();
				List<object[]> list = new List<object[]>();
				while (sqliteDataReader2.Read())
				{
					object[] array2 = new object[sqliteDataReader2.FieldCount];
					sqliteDataReader2.GetValues(array2);
					list.Add(array2);
				}
				dictionary.Add(text, list.ToArray());
			}
			array = new string[13]
			{
				"character", "character_wallet", "character_quest_event", "character_item", "character_skill_state", "character_skill_slot", "character_quest", "character_quest_answer", "character_finished_quest", "character_mail",
				"character_gm_bonus", "character_read_synopsis", "character_story_digest"
			};
			foreach (string text2 in array)
			{
				sqliteCommand.CommandText = "SELECT * FROM " + text2 + " WHERE character_id=$id ORDER BY rowid";
				using SqliteDataReader sqliteDataReader3 = sqliteCommand.ExecuteReader();
				List<object[]> list2 = new List<object[]>();
				while (sqliteDataReader3.Read())
				{
					object[] array3 = new object[sqliteDataReader3.FieldCount];
					sqliteDataReader3.GetValues(array3);
					list2.Add(array3.Select((object v) => (!(v is DBNull)) ? v : null).ToArray());
				}
				dictionary.Add(text2, list2.ToArray());
			}
			sqliteCommand.CommandText = "SELECT base_instance,look_instance FROM character_item_appearance WHERE base_instance IN (SELECT instance_id FROM character_item WHERE character_id=$id) ORDER BY base_instance";
			using (SqliteDataReader sqliteDataReader4 = sqliteCommand.ExecuteReader())
			{
				List<object[]> list3 = new List<object[]>();
				while (sqliteDataReader4.Read())
				{
					list3.Add(new object[2]
					{
						sqliteDataReader4.GetInt64(0),
						sqliteDataReader4.GetInt64(1)
					});
				}
				dictionary.Add("appearance", list3.ToArray());
			}
			sqliteCommand.CommandText = "SELECT instance_id,item_id,space,slot,state FROM character_item WHERE character_id=$id ORDER BY instance_id";
			List<GmStoredItem> list4 = new List<GmStoredItem>();
			using (SqliteDataReader sqliteDataReader5 = sqliteCommand.ExecuteReader())
			{
				while (sqliteDataReader5.Read())
				{
					list4.Add(new GmStoredItem(sqliteDataReader5.GetInt64(0), (uint)sqliteDataReader5.GetInt64(1), (byte)sqliteDataReader5.GetInt32(2), (short)sqliteDataReader5.GetInt32(3), BinaryPrimitives.ReadUInt16LittleEndian(((byte[])sqliteDataReader5[4]).AsSpan(11))));
				}
			}
			sqliteCommand.CommandText = "SELECT quest_id FROM character_finished_quest WHERE character_id=$id ORDER BY quest_id";
			List<uint> list5 = new List<uint>();
			using (SqliteDataReader sqliteDataReader6 = sqliteCommand.ExecuteReader())
			{
				while (sqliteDataReader6.Read())
				{
					list5.Add((uint)sqliteDataReader6.GetInt64(0));
				}
			}
			sqliteCommand.CommandText = "SELECT quest_id,remaining FROM character_quest WHERE character_id=$id ORDER BY quest_id";
			List<QuestRecord> list6 = new List<QuestRecord>();
			using (SqliteDataReader sqliteDataReader7 = sqliteCommand.ExecuteReader())
			{
				while (sqliteDataReader7.Read())
				{
					list6.Add(new QuestRecord((ushort)sqliteDataReader7.GetInt32(0), (uint)sqliteDataReader7.GetInt64(1)));
				}
			}
			sqliteCommand.CommandText = "SELECT mail_id FROM character_mail WHERE character_id=$id AND deleted_at IS NULL ORDER BY mail_id";
			List<long> list7 = new List<long>();
			using (SqliteDataReader sqliteDataReader8 = sqliteCommand.ExecuteReader())
			{
				while (sqliteDataReader8.Read())
				{
					list7.Add(sqliteDataReader8.GetInt64(0));
				}
			}
			sqliteCommand.CommandText = "SELECT sp,customization FROM character_gm_bonus WHERE character_id=$id";
			int spBonus = 0;
			int customizationBonus = 0;
			using (SqliteDataReader sqliteDataReader9 = sqliteCommand.ExecuteReader())
			{
				if (sqliteDataReader9.Read())
				{
					spBonus = sqliteDataReader9.GetInt32(0);
					customizationBonus = sqliteDataReader9.GetInt32(1);
				}
			}
			var profile = ReadProfile(sqliteCommand, list4);
        string text3 = JsonSerializer.Serialize(new
			{
				row = characterRecord, profile,
				tables = dictionary
			});
			string revision = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text3)));
			return new GmSnapshot(characterRecord, list4.ToArray(), list5.ToArray(), list6.ToArray(), list7.ToArray(), spBonus, customizationBonus, revision, text3, profile);
		}
	}

	public GmReceipt Apply(long account, long character, Guid request, string revision, string action, object arguments, Func<GmSnapshot, GmChange> plan)
	{
		if (request == Guid.Empty || string.IsNullOrEmpty(revision) || revision.Length != 64)
		{
			throw new ArgumentException("需要请求ID与当前快照版本。");
		}
		string text = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { account, character, action, revision, arguments })));
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
		SqliteCommand q = sqliteConnection.CreateCommand();
		try
		{
			q.Transaction = sqliteTransaction;
			q.Parameters.AddWithValue("$request", request.ToString("N"));
			q.CommandText = "SELECT fingerprint,response FROM gm_operation WHERE request_id=$request";
			using (SqliteDataReader sqliteDataReader = q.ExecuteReader())
			{
				if (sqliteDataReader.Read())
				{
					if (sqliteDataReader.GetString(0) != text)
					{
						throw new InvalidOperationException("请求ID已用于其他操作。");
					}
					return new GmReceipt(Replayed: true, JsonDocument.Parse(sqliteDataReader.GetString(1)).RootElement.Clone());
				}
			}
			GmSnapshot gmSnapshot = Read(sqliteConnection, sqliteTransaction, account, character);
			if (gmSnapshot.Revision != revision)
			{
				throw new InvalidOperationException("角色存档已变化，请刷新后重试。");
			}
			GmChange gmChange = plan(gmSnapshot);
			q.Parameters.AddWithValue("$id", character);
			byte? level = gmChange.Level;
			long? experience;
			if (level.HasValue)
			{
				byte valueOrDefault = level.GetValueOrDefault();
				if ((valueOrDefault >= 1 && valueOrDefault <= 150) || 1 == 0)
				{
					experience = gmChange.Experience;
					if (experience.HasValue && experience.GetValueOrDefault() >= 0)
					{
						q.Parameters.AddWithValue("$level", valueOrDefault);
						q.Parameters.AddWithValue("$experience", gmChange.Experience.Value);
						Exec("UPDATE character SET level=$level,experience=$experience WHERE character_id=$id");
						goto IL_021b;
					}
				}
				throw new InvalidDataException("无效等级/经验。");
			}
			goto IL_021b;
			IL_021b:
			experience = gmChange.Gold;
			if (experience.HasValue)
			{
				long valueOrDefault2 = experience.GetValueOrDefault();
				if ((valueOrDefault2 < 0 || valueOrDefault2 > uint.MaxValue) ? true : false)
				{
					throw new InvalidDataException("金币越界。");
				}
				q.Parameters.AddWithValue("$gold", valueOrDefault2);
				Exec("INSERT INTO character_wallet(character_id,gold) VALUES($id,$gold) ON CONFLICT(character_id) DO UPDATE SET gold=excluded.gold");
			}
			q.Parameters.AddWithValue("$account", account);
			BlackDiamondExtension blackDiamond = gmChange.BlackDiamond;
			if ((object)blackDiamond != null)
			{
				SqliteBlackDiamondStore.Extend(sqliteConnection, sqliteTransaction, account, blackDiamond);
			}
			experience = gmChange.Cash;
			if (experience.HasValue)
			{
				long valueOrDefault3 = experience.GetValueOrDefault();
				if ((valueOrDefault3 < 0 || valueOrDefault3 > int.MaxValue) ? true : false)
				{
					throw new InvalidDataException("点券越界。");
				}
				q.CommandText = "SELECT COALESCE((SELECT balance FROM account_cash WHERE account_id=$account),0)";
				long num = Convert.ToInt64(q.ExecuteScalar());
				q.Parameters.AddWithValue("$balance", valueOrDefault3);
				q.Parameters.AddWithValue("$delta", valueOrDefault3 - num);
				q.Parameters.AddWithValue("$cashkey", "gmtool:" + request.ToString("N"));
				q.Parameters.AddWithValue("$cashfingerprint", text);
				Exec("INSERT INTO account_cash(account_id,balance) VALUES($account,$balance) ON CONFLICT(account_id) DO UPDATE SET balance=excluded.balance");
				Exec("INSERT INTO account_cash_receipt(account_id,operation_key,fingerprint,delta,balance_after,created_at) VALUES($account,$cashkey,$cashfingerprint,$delta,$balance,strftime('%Y-%m-%dT%H:%M:%fZ','now'))");
			}
			uint? material = gmChange.Material;
			if (material.HasValue)
			{
				uint valueOrDefault4 = material.GetValueOrDefault();
				if (SqliteAccountMaterialStore.Contains(valueOrDefault4))
				{
					material = gmChange.MaterialCount;
					if (material.HasValue)
					{
						uint valueOrDefault5 = material.GetValueOrDefault();
						if (valueOrDefault5 <= int.MaxValue)
						{
							SqliteAccountMaterialStore.Normalize(sqliteConnection, sqliteTransaction, account);
							q.Parameters.AddWithValue("$material", (long)valueOrDefault4);
							q.Parameters.AddWithValue("$count", (long)valueOrDefault5);
							Exec("INSERT INTO account_material(account_id,item_id,count) VALUES($account,$material,$count) ON CONFLICT(account_id,item_id) DO UPDATE SET count=excluded.count");
							goto IL_045a;
						}
					}
				}
				throw new InvalidDataException("共享材料或数量无效。");
			}
			goto IL_045a;
			IL_045a:
			level = gmChange.Growth;
			if (level.HasValue)
			{
				level.GetValueOrDefault();
			}
			else if (!gmChange.Awakening.HasValue)
			{
				goto IL_055b;
			}
			byte b = gmChange.Growth ?? gmSnapshot.Character.Growth;
			byte b2 = gmChange.Awakening ?? gmSnapshot.Character.Awakening;
			if (b != gmSnapshot.Character.Growth || b2 != gmSnapshot.Character.Awakening)
			{
				q.Parameters.AddWithValue("$growth", b);
				q.Parameters.AddWithValue("$awakening", b2);
				Exec("UPDATE character SET growth=$growth,awakening=$awakening WHERE character_id=$id");
				Exec("DELETE FROM character_skill_state WHERE character_id=$id");
				Exec("DELETE FROM character_skill_slot WHERE character_id=$id");
			}
			goto IL_055b;
			IL_055b:
			q.Parameters.AddWithValue("$unlock", gmChange.Unlock);
			Exec("UPDATE character SET equipment_slot_flags=equipment_slot_flags | $unlock WHERE character_id=$id");
			checked
			{
				if (gmChange.AddSp != 0 || gmChange.AddCustomization != 0)
				{
					q.Parameters.AddWithValue("$sp", gmSnapshot.SpBonus + gmChange.AddSp);
					q.Parameters.AddWithValue("$custom", gmSnapshot.CustomizationBonus + gmChange.AddCustomization);
					Exec("INSERT INTO character_gm_bonus(character_id,sp,customization) VALUES($id,$sp,$custom) ON CONFLICT(character_id) DO UPDATE SET sp=$sp,customization=$custom");
				}
				q.Parameters.AddWithValue("$target", 0L);
				foreach (long id in (gmChange.DeleteItems ?? Array.Empty<long>()).Distinct())
				{
					if (!gmSnapshot.Items.Any((GmStoredItem i) => i.Instance == id))
					{
						throw new InvalidDataException("物品已变化或不属于角色。");
					}
					q.Parameters["$target"].Value = id;
					Exec("DELETE FROM character_item WHERE character_id=$id AND instance_id=$target");
				}
				foreach (ushort item in (gmChange.CompleteQuests ?? Array.Empty<ushort>()).Distinct())
				{
					if ((item == 0 || item == ushort.MaxValue) ? true : false)
					{
						throw new InvalidDataException("无效任务ID。");
					}
					q.Parameters["$target"].Value = item;
					Exec("INSERT OR IGNORE INTO character_finished_quest(character_id,quest_id,response) VALUES($id,$target,X'')");
					Exec("DELETE FROM character_quest WHERE character_id=$id AND quest_id=$target");
				}
				q.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
				ushort[] array = gmChange.ReadyQuests ?? Array.Empty<ushort>();
				foreach (ushort id2 in array)
				{
					if (!gmSnapshot.Active.Any((QuestRecord row) => row.Id == id2))
					{
						throw new InvalidDataException("任务不在进行中。");
					}
					q.Parameters["$target"].Value = id2;
					Exec("UPDATE character_quest SET remaining=0 WHERE character_id=$id AND quest_id=$target");
				}
				array = gmChange.AbandonQuests ?? Array.Empty<ushort>();
				foreach (ushort id3 in array)
				{
					if (!gmSnapshot.Active.Any((QuestRecord row) => row.Id == id3))
					{
						throw new InvalidDataException("任务不在进行中。");
					}
					q.Parameters["$target"].Value = id3;
					Exec("DELETE FROM character_quest WHERE character_id=$id AND quest_id=$target");
					Exec("DELETE FROM character_quest_event WHERE character_id=$id AND quest_id=$target");
					Exec("DELETE FROM character_quest_answer WHERE character_id=$id AND quest_id=$target");
				}
				array = gmChange.UncompleteQuests ?? Array.Empty<ushort>();
				foreach (ushort num3 in array)
				{
					if (!gmSnapshot.Completed.Contains(num3))
					{
						throw new InvalidDataException("任务尚未完成。");
					}
					q.Parameters["$target"].Value = num3;
					Exec("DELETE FROM character_finished_quest WHERE character_id=$id AND quest_id=$target");
					Exec("DELETE FROM character_quest_event WHERE character_id=$id AND quest_id=$target");
					Exec("DELETE FROM character_quest_answer WHERE character_id=$id AND quest_id=$target");
				}
				foreach (long item2 in (gmChange.DeleteMail ?? Array.Empty<long>()).Distinct())
				{
					if (!gmSnapshot.Mail.Contains(item2))
					{
						throw new InvalidDataException("邮件已变化或不属于角色。");
					}
					q.Parameters["$target"].Value = item2;
					Exec("UPDATE character_mail SET deleted_at=$now,status=CASE WHEN status=0 THEN 2 ELSE status END WHERE character_id=$id AND mail_id=$target");
				}
				if (gmChange.Profile is { } update) WriteProfile(q, gmSnapshot, update);
            GmSnapshot gmSnapshot2 = Read(sqliteConnection, sqliteTransaction, account, character);
				JsonElement detail = JsonSerializer.SerializeToElement(new
				{
					change = gmChange,
					Revision = gmSnapshot2.Revision
				});
				q.Parameters.AddWithValue("$action", action);
				q.Parameters.AddWithValue("$audit", gmSnapshot.Audit);
				q.Parameters.AddWithValue("$fingerprint", text);
				q.Parameters.AddWithValue("$before", gmSnapshot.Revision);
				q.Parameters.AddWithValue("$after", gmSnapshot2.Revision);
				q.Parameters.AddWithValue("$response", detail.GetRawText());
				Exec("INSERT INTO gm_operation(request_id,account_id,character_id,action,fingerprint,before_revision,after_revision,response,before_state,created_at) VALUES($request,$account,$id,$action,$fingerprint,$before,$after,$response,$audit,$now)");
				sqliteTransaction.Commit();
				return new GmReceipt(Replayed: false, detail);
			}
		}
		finally
		{
			if (q != null)
			{
				((IDisposable)q).Dispose();
			}
		}
		void Exec(string sql)
		{
			q.CommandText = sql;
			q.ExecuteNonQuery();
		}
	}

    private static GmProfile ReadProfile(SqliteCommand q, List<GmStoredItem> items)
    {
        uint item = items.FirstOrDefault(x => x.Space == 3 && x.Slot == 49)?.Item ?? 0;
        q.Parameters.AddWithValue("$oathItem", (long)item);
        // Module tables are optional in the standalone bootstrap and ledger test databases.
        q.CommandText = "SELECT name FROM sqlite_schema WHERE type='table' AND name IN ('character_guild_honor','cn115_expert_shop')";
        var modules = new HashSet<string>();
        using (var reader = q.ExecuteReader()) while (reader.Read()) modules.Add(reader.GetString(0));
        q.CommandText = """
            SELECT (SELECT COALESCE(SUM(experience),0) FROM account_explorer_contribution WHERE account_id=$account AND character_id<>0),
                   (SELECT experience FROM account_explorer_contribution WHERE account_id=$account AND character_id=0),
                   (SELECT level FROM account_gm_honor WHERE account_id=$account),
                   h.points,h.used,e.job,e.level,e.experience,
                   (SELECT choice FROM character_oath_selection WHERE character_id=$id AND item_id=$oathItem),
                   EXISTS(SELECT 1 FROM cn115_expert_shop WHERE character_id=$id AND is_open<>0)
            FROM (SELECT $id AS character_id) t
            LEFT JOIN character_guild_honor h USING(character_id)
            LEFT JOIN character_expert_job e USING(character_id)
            """;
        if (!modules.Contains("character_guild_honor"))
            q.CommandText = q.CommandText.Replace("LEFT JOIN character_guild_honor h", "LEFT JOIN (SELECT NULL AS character_id,0 AS points,0 AS used) h");
        if (!modules.Contains("cn115_expert_shop"))
            q.CommandText = q.CommandText.Replace("EXISTS(SELECT 1 FROM cn115_expert_shop WHERE character_id=$id AND is_open<>0)", "0");
        using var r = q.ExecuteReader();
        if (!r.Read()) throw new InvalidDataException("角色状态无法读取。");
        long V(int i) => r.IsDBNull(i) ? 0 : r.GetInt64(i);
        return new GmProfile(V(0), V(1), (int)V(2), (int)V(3), (int)V(4), (int)V(5), (int)V(6), V(7), item, (uint)V(8), V(9)!=0);
    }

    private static void WriteProfile(SqliteCommand q, GmSnapshot before, GmProfileUpdate p)
    {
        void Run(string sql)
        {
            q.CommandText = sql;
            if (q.ExecuteNonQuery() != 1) throw new InvalidDataException("目标状态已变化，请刷新。");
        }
        q.Parameters.AddWithValue("$amount", p.Number);
        switch (p.Kind)
        {
            case "progress":
                // Slot 0 is not a player. Never replenish spendable explorer currency on a GM edit.
                Run("INSERT INTO account_explorer_contribution(account_id,character_id,experience) VALUES($account,0,$amount) ON CONFLICT(account_id,character_id) DO UPDATE SET experience=excluded.experience");
                break;
            case "honor":
                Run("INSERT INTO account_gm_honor(account_id,level) VALUES($account,$amount) ON CONFLICT(account_id) DO UPDATE SET level=excluded.level");
                break;
            case "guild-honor":
                Run("INSERT INTO character_guild_honor(character_id,used,points) VALUES($id,($amount+9)/10,$amount) ON CONFLICT(character_id) DO UPDATE SET used=MAX(used,excluded.used),points=excluded.points");
                break;
            case "oath":
                q.Parameters.AddWithValue("$oath", (long)p.Item);
                Run("INSERT INTO character_oath_selection(character_id,item_id,choice) VALUES($id,$oath,$amount) ON CONFLICT(character_id,item_id) DO UPDATE SET choice=excluded.choice");
                break;
            case "expertjob":
                q.Parameters.AddWithValue("$expert", p.Job);
                q.Parameters.AddWithValue("$expJob", p.Experience);
                Run("INSERT INTO character_expert_job(character_id,job,level,experience,updated_at) VALUES($id,$expert,$amount,$expJob,$now) ON CONFLICT(character_id) DO UPDATE SET job=excluded.job,level=excluded.level,experience=excluded.experience,updated_at=excluded.updated_at");
                if (p.MaxDurability is int cap)
                {
                    q.Parameters.AddWithValue("$cap", cap);
                    Run("INSERT INTO cn115_expert_machine(character_id,job,level,durability,updated_at) VALUES($id,$expert,$amount,$cap,$now) ON CONFLICT(character_id,job) DO UPDATE SET durability=MIN(durability,excluded.durability),level=excluded.level,updated_at=excluded.updated_at");
                }
                break;
            case "name":
                q.Parameters.AddWithValue("$newName", p.Name!);
                q.Parameters.AddWithValue("$oldName", before.Character.Name);
                q.Parameters.AddWithValue("$nameBytes", p.Bytes!);
                q.Parameters.AddWithValue("$reserve", p.Reservation);
                q.CommandText = "SELECT EXISTS(SELECT 1 FROM character WHERE name=$newName COLLATE NOCASE) OR EXISTS(SELECT 1 FROM released_character_name WHERE name=$newName COLLATE NOCASE AND reusable_at>$now)";
                if (Convert.ToInt32(q.ExecuteScalar()) != 0) throw new InvalidDataException("名称已占用或在保护期内。");
                Run("UPDATE character SET name=$newName,name_bytes=$nameBytes,renamed_at=$now WHERE account_id=$account AND character_id=$id AND name=$oldName");
                Run("INSERT INTO released_character_name(name,reusable_at) VALUES($oldName,$now+$reserve) ON CONFLICT(name) DO UPDATE SET reusable_at=excluded.reusable_at");
                break;
            default: throw new InvalidDataException("无效的管理请求。");
        }
    }
}
