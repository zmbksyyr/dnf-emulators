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
			string[] array = new string[4] { "account_cash", "account_material", "account_black_diamond", "account_story_book" };
			foreach (string text in array)
			{
				sqliteCommand.CommandText = "SELECT * FROM " + text + " WHERE account_id=$account ORDER BY rowid";
				using SqliteDataReader sqliteDataReader2 = sqliteCommand.ExecuteReader();
				List<object[]> list = new List<object[]>();
				while (sqliteDataReader2.Read())
				{
					object[] array2 = new object[sqliteDataReader2.FieldCount];
					sqliteDataReader2.GetValues(array2);
					list.Add(array2.Select((object v) => (!(v is DBNull)) ? v : null).ToArray());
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
			sqliteCommand.CommandText = "SELECT f.quest_id FROM character_finished_quest f WHERE f.character_id=$id UNION SELECT 23146 AS quest_id WHERE EXISTS(SELECT 1 FROM character_finished_quest f JOIN character c USING(character_id) WHERE c.account_id=$account AND f.quest_id=23146) UNION SELECT b.quest_id FROM account_story_book b WHERE b.account_id=$account AND b.completed_at IS NOT NULL ORDER BY quest_id";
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
			string text3 = JsonSerializer.Serialize(new
			{
				row = characterRecord,
				tables = dictionary
			});
			string revision = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text3)));
			return new GmSnapshot(characterRecord, list4.ToArray(), list5.ToArray(), list6.ToArray(), list7.ToArray(), spBonus, customizationBonus, revision, text3);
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
			if (gmChange.RepairTutorial)
			{
				// 不走正常序章的奖励结算，不改变等级、经验和任务。
				q.CommandText = "UPDATE character SET tutorial_completed=1 WHERE account_id=$account AND character_id=$id AND level>2 AND tutorial_completed=0";
				if (q.ExecuteNonQuery() != 1)
					throw new InvalidOperationException("序章状态已变化，请刷新后重试。");
			}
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
				bool mutatedQuests = false;
				foreach (ushort item in (gmChange.CompleteQuests ?? Array.Empty<ushort>()).Distinct())
				{
					if ((item == 0 || item == ushort.MaxValue) ? true : false)
					{
						throw new InvalidDataException("无效任务ID。");
					}
					q.Parameters["$target"].Value = item;
					Exec("INSERT OR IGNORE INTO character_finished_quest(character_id,quest_id,response) VALUES($id,$target,X'')");
					Exec("DELETE FROM character_quest WHERE character_id=$id AND quest_id=$target");
					SqliteOdysseyStore.ClearGmUncompleted(sqliteConnection, sqliteTransaction, character, item);
					mutatedQuests = true;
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
					mutatedQuests = true;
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
					mutatedQuests = true;
				}
				HashSet<ushort> accountWideUncomplete = (gmChange.AccountScopedUncompleteQuests ?? Array.Empty<ushort>()).ToHashSet();
				array = gmChange.UncompleteQuests ?? Array.Empty<ushort>();
				foreach (ushort num3 in array)
				{
					if (!gmSnapshot.Completed.Contains(num3))
					{
						throw new InvalidDataException("任务尚未完成。");
					}
					q.Parameters["$target"].Value = num3;
					Exec("DELETE FROM character_quest_reward WHERE character_id=$id AND quest_id=$target");
					Exec("DELETE FROM character_finished_quest WHERE character_id=$id AND quest_id=$target");
					Exec("DELETE FROM character_quest_event WHERE character_id=$id AND quest_id=$target");
					Exec("DELETE FROM character_quest_answer WHERE character_id=$id AND quest_id=$target");
					if (num3 == 23146 || accountWideUncomplete.Contains(num3))
					{
						Exec("DELETE FROM character_finished_quest WHERE quest_id=$target AND character_id IN (SELECT character_id FROM character WHERE account_id=$account)");
						Exec("UPDATE account_story_book SET completed_at=NULL WHERE account_id=$account AND quest_id=$target");
					}
					else
					{
						Exec("UPDATE account_story_book SET completed_at=NULL WHERE account_id=$account AND quest_id=$target");
						Exec("DELETE FROM character_finished_quest WHERE quest_id=$target AND character_id IN (SELECT character_id FROM character WHERE account_id=$account) AND EXISTS(SELECT 1 FROM account_story_book WHERE account_id=$account AND quest_id=$target)");
					}
					if (gmSnapshot.Character.CreatedAsOdyssey)
					{
						SqliteOdysseyStore.RecordGmUncompleted(sqliteConnection, sqliteTransaction, character, num3);
					}
					mutatedQuests = true;
				}
				if (gmChange.AcceptQuests is { Length: > 0 })
				{
					int activeCount = gmSnapshot.Active.Length - (gmChange.AbandonQuests?.Distinct().Count() ?? 0);
					HashSet<ushort> existingActive = gmSnapshot.Active.Select((QuestRecord row) => row.Id).Except(gmChange.AbandonQuests ?? Array.Empty<ushort>()).ToHashSet();
					HashSet<uint> effectiveCompleted = gmSnapshot.Completed.Except((gmChange.UncompleteQuests ?? Array.Empty<ushort>()).Select((ushort x) => (uint)x)).ToHashSet();
					q.Parameters.AddWithValue("$remaining", 0L);
					foreach (QuestRecord accept in gmChange.AcceptQuests)
					{
						if (accept.Id is 0 or ushort.MaxValue)
						{
							throw new InvalidDataException("无效任务ID。");
						}
						if (effectiveCompleted.Contains(accept.Id))
						{
							throw new InvalidDataException($"任务 #{accept.Id} 已完成，无法接取。");
						}
						if (existingActive.Contains(accept.Id))
						{
							continue;
						}
						if (activeCount >= 30)
						{
							throw new InvalidDataException("角色进行中任务栏已满（最多 30 个）。");
						}
						q.Parameters["$target"].Value = accept.Id;
						q.Parameters["$remaining"].Value = (long)accept.Remaining;
						Exec("INSERT INTO character_quest(character_id,quest_id,remaining) VALUES($id,$target,$remaining)");
						existingActive.Add(accept.Id);
						activeCount++;
						mutatedQuests = true;
					}
					q.Parameters.RemoveAt("$remaining");
				}
				if (gmChange.QuestAnswers is { Count: > 0 })
				{
					q.Parameters.AddWithValue("$answer", 0);
					foreach (KeyValuePair<ushort, byte> answerEntry in gmChange.QuestAnswers)
					{
						if (answerEntry.Key is 0 or ushort.MaxValue)
						{
							continue;
						}
						q.Parameters["$target"].Value = answerEntry.Key;
						q.Parameters["$answer"].Value = answerEntry.Value;
						Exec("INSERT INTO character_quest_answer(character_id,quest_id,answer) VALUES($id,$target,$answer) ON CONFLICT(character_id,quest_id) DO UPDATE SET answer=excluded.answer");
						mutatedQuests = true;
					}
					q.Parameters.RemoveAt("$answer");
				}
				if (mutatedQuests)
				{
					SqliteCharacterStore.ClearQuestWireReplayR135(sqliteConnection, sqliteTransaction, account, character);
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
}
