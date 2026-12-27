using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class SqliteBoostUpTrainingStore(SqliteConnectionFactory factory)
{
	internal static void Migrate(SqliteConnection db, SqliteTransaction tx)
	{
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.CommandText = "CREATE TABLE character_boostup_training(\r\n    character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,\r\n    fingerprint TEXT NOT NULL CHECK(length(fingerprint)=64),\r\n    run_id TEXT NOT NULL CHECK(length(run_id)=32),\r\n    branch INTEGER NOT NULL CHECK(branch BETWEEN 0 AND 1),\r\n    step INTEGER NOT NULL CHECK(step BETWEEN 1 AND 12),\r\n    guide INTEGER NOT NULL CHECK(guide BETWEEN 0 AND 2),\r\n    revision INTEGER NOT NULL CHECK(revision>=0),\r\n    frozen_rewards TEXT,\r\n    CHECK(step<>12 OR guide=0));\r\nCREATE TABLE character_boostup_training_claim(\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    run_id TEXT NOT NULL, step INTEGER NOT NULL CHECK(step BETWEEN 1 AND 11),\r\n    response BLOB NOT NULL, PRIMARY KEY(character_id,run_id,step));";
		sqliteCommand.ExecuteNonQuery();
	}

	public BoostUpTrainingState? Read(long account, long character)
	{
		using SqliteConnection db = factory.Open();
		return Read(db, null, account, character);
	}

	internal static BoostUpTrainingState? Read(SqliteConnection db, SqliteTransaction? tx, long account, long character)
	{
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.CommandText = "SELECT t.fingerprint,t.run_id,t.branch,t.step,t.guide,t.revision,t.frozen_rewards FROM character_boostup_training t JOIN character c USING(character_id) WHERE c.account_id=$a AND c.character_id=$c";
		sqliteCommand.Parameters.AddWithValue("$a", account);
		sqliteCommand.Parameters.AddWithValue("$c", character);
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		if (!sqliteDataReader.Read())
		{
			return null;
		}
		BoostUpTrainingState boostUpTrainingState = new BoostUpTrainingState(sqliteDataReader.GetString(0), sqliteDataReader.GetString(1), sqliteDataReader.GetByte(2), sqliteDataReader.GetByte(3), sqliteDataReader.GetByte(4), sqliteDataReader.GetInt64(5), sqliteDataReader.IsDBNull(6) ? null : (JsonSerializer.Deserialize<MailAttachment[]>(sqliteDataReader.GetString(6)) ?? throw new InvalidDataException("Invalid training rewards")));
		Validate(boostUpTrainingState);
		return boostUpTrainingState;
	}

	internal static void Validate(BoostUpTrainingState state)
	{
		bool flag = state.Fingerprint.Length != 64 || state.Fingerprint.Any((char c) => !Uri.IsHexDigit(c)) || state.Run.Length != 32 || !Guid.TryParseExact(state.Run, "N", out var _) || state.Branch > 1;
		if (!flag)
		{
			byte step = state.Step;
			bool flag2 = ((step < 1 || step > 12) ? true : false);
			flag = flag2;
		}
		bool flag3 = flag || state.Guide > 2 || state.Revision < 0 || (state.Step == 12 && state.Guide != 0);
		if (!flag3)
		{
			bool flag2 = state.FrozenRewards != null;
			if (flag2)
			{
				bool flag4 = state.Guide != 1 || state.Completed;
				if (!flag4)
				{
					int num = state.FrozenRewards.Length;
					bool flag5 = ((num > 1024 || num == 0) ? true : false);
					flag4 = flag5;
				}
				flag2 = flag4 || state.FrozenRewards.Any((MailAttachment r) =>
				{
					uint item = r.Item;
					bool flag6 = ((item == 0 || item == uint.MaxValue) ? true : false);
					return flag6 || r.Quantity == 0 || r.State.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(r.State.AsSpan(2)) != r.Item;
				});
			}
			flag3 = flag2;
		}
		if (flag3)
		{
			throw new InvalidDataException("Invalid durable training state");
		}
	}

	internal static bool Start(SqliteConnection db, SqliteTransaction tx, long account, long character, BoostUpTrainingStart start)
	{
		Validate(start.State);
		BoostUpTrainingState state = start.State;
		if ((object)state != null && state.Step == 1 && state.Guide == 1 && state.Revision == 0L && state.FrozenRewards == null && start.ExpectedLevel != 0 && start.Level >= start.ExpectedLevel && start.ExpectedExperience >= 0 && start.Experience >= start.ExpectedExperience)
		{
			byte? expectedGrowth = start.ExpectedGrowth;
			if (!expectedGrowth.HasValue || expectedGrowth.GetValueOrDefault() <= 5)
			{
				expectedGrowth = start.ExpectedAwakening;
				if (!expectedGrowth.HasValue || expectedGrowth.GetValueOrDefault() <= 3)
				{
					expectedGrowth = start.Awakening;
					if (!expectedGrowth.HasValue)
					{
						goto IL_0108;
					}
					byte valueOrDefault = expectedGrowth.GetValueOrDefault();
					if (valueOrDefault <= 3)
					{
						expectedGrowth = start.ExpectedAwakening;
						if (expectedGrowth.HasValue)
						{
							byte valueOrDefault2 = expectedGrowth.GetValueOrDefault();
							if (valueOrDefault >= valueOrDefault2)
							{
								goto IL_0108;
							}
						}
					}
				}
			}
		}
		goto IL_0160;
		IL_0108:
		if ((start.SlotUnlocks & -20) == 0)
		{
			ushort[] clearQuests = start.ClearQuests;
			if (clearQuests == null || (clearQuests.Length <= 4096 && !clearQuests.Any((ushort q) => (q == 0 || q == ushort.MaxValue) ? true : false) && clearQuests.Distinct().Count() == clearQuests.Length))
			{
				IReadOnlyDictionary<ushort, byte> expectedAnswers = start.ExpectedAnswers;
				if (expectedAnswers != null && !SameAnswers(db, tx, character, expectedAnswers))
				{
					return false;
				}
				using SqliteCommand sqliteCommand = db.CreateCommand();
				sqliteCommand.Transaction = tx;
				sqliteCommand.Parameters.AddWithValue("$a", account);
				sqliteCommand.Parameters.AddWithValue("$c", character);
				sqliteCommand.Parameters.AddWithValue("$level", start.Level);
				sqliteCommand.Parameters.AddWithValue("$exp", start.Experience);
				sqliteCommand.Parameters.AddWithValue("$oldlevel", start.ExpectedLevel);
				sqliteCommand.Parameters.AddWithValue("$oldexp", start.ExpectedExperience);
				SqliteParameterCollection parameters = sqliteCommand.Parameters;
				byte? expectedGrowth = start.Awakening;
				object value;
				if (expectedGrowth.HasValue)
				{
					byte valueOrDefault3 = expectedGrowth.GetValueOrDefault();
					value = valueOrDefault3;
				}
				else
				{
					value = DBNull.Value;
				}
				parameters.AddWithValue("$awake", value);
				sqliteCommand.CommandText = "UPDATE character SET level=$level,experience=$exp,awakening=COALESCE($awake,awakening) WHERE account_id=$a AND character_id=$c AND level=$oldlevel AND experience=$oldexp AND NOT EXISTS(SELECT 1 FROM character_boostup_training WHERE character_id=$c)";
				expectedGrowth = start.ExpectedGrowth;
				if (expectedGrowth.HasValue)
				{
					byte valueOrDefault4 = expectedGrowth.GetValueOrDefault();
					sqliteCommand.Parameters.AddWithValue("$oldgrow", valueOrDefault4);
					sqliteCommand.CommandText += " AND growth=$oldgrow";
				}
				expectedGrowth = start.ExpectedAwakening;
				if (expectedGrowth.HasValue)
				{
					byte valueOrDefault5 = expectedGrowth.GetValueOrDefault();
					sqliteCommand.Parameters.AddWithValue("$oldawake", valueOrDefault5);
					sqliteCommand.CommandText += " AND awakening=$oldawake";
				}
				if (sqliteCommand.ExecuteNonQuery() != 1)
				{
					return false;
				}
				sqliteCommand.Parameters.AddWithValue("$f", start.State.Fingerprint);
				sqliteCommand.Parameters.AddWithValue("$run", start.State.Run);
				sqliteCommand.Parameters.AddWithValue("$branch", start.State.Branch);
				sqliteCommand.CommandText = "INSERT INTO character_boostup_training(character_id,fingerprint,run_id,branch,step,guide,revision,frozen_rewards) VALUES($c,$f,$run,$branch,1,1,0,NULL)";
				sqliteCommand.ExecuteNonQuery();
				sqliteCommand.Parameters.AddWithValue("$slots", start.SlotUnlocks);
				sqliteCommand.CommandText = "UPDATE character SET equipment_slot_flags=equipment_slot_flags|$slots WHERE account_id=$a AND character_id=$c";
				sqliteCommand.ExecuteNonQuery();
				sqliteCommand.Parameters.AddWithValue("$digestNow", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
				sqliteCommand.CommandText = "INSERT INTO character_story_digest(character_id,last_level,updated_at) VALUES($c,$level,$digestNow) ON CONFLICT(character_id) DO UPDATE SET updated_at=CASE WHEN excluded.last_level>last_level THEN excluded.updated_at ELSE updated_at END, last_level=MAX(last_level,excluded.last_level)";
				sqliteCommand.ExecuteNonQuery();
				ApplyStory(db, tx, character, start.State.Run, start.StoryIdentity, start.ClearQuests ?? Array.Empty<ushort>(), start.ClearedAnswers);
				return true;
			}
		}
		goto IL_0160;
		IL_0160:
		throw new InvalidDataException("Invalid initial training state");
	}

	internal static bool Same(BoostUpTrainingState actual, BoostUpTrainingState expected)
	{
		if (actual.Fingerprint == expected.Fingerprint && actual.Run == expected.Run && actual.Branch == expected.Branch && actual.Step == expected.Step && actual.Guide == expected.Guide && actual.Revision == expected.Revision)
		{
			return JsonSerializer.Serialize(actual.FrozenRewards) == JsonSerializer.Serialize(expected.FrozenRewards);
		}
		return false;
	}

	internal static bool Write(SqliteConnection db, SqliteTransaction tx, long account, long character, BoostUpTrainingState expected, BoostUpTrainingState next)
	{
		Validate(expected);
		Validate(next);
		if (next.Run != expected.Run || next.Fingerprint != expected.Fingerprint || next.Branch != expected.Branch || next.Revision != checked(expected.Revision + 1))
		{
			throw new InvalidDataException("Training identity changed");
		}
		BoostUpTrainingState boostUpTrainingState = Read(db, tx, account, character);
		if ((object)boostUpTrainingState == null || !Same(boostUpTrainingState, expected))
		{
			return false;
		}
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.Parameters.AddWithValue("$c", character);
		sqliteCommand.Parameters.AddWithValue("$run", expected.Run);
		sqliteCommand.Parameters.AddWithValue("$old", expected.Revision);
		sqliteCommand.Parameters.AddWithValue("$step", next.Step);
		sqliteCommand.Parameters.AddWithValue("$guide", next.Guide);
		sqliteCommand.Parameters.AddWithValue("$rev", next.Revision);
		sqliteCommand.Parameters.AddWithValue("$frozen", (next.FrozenRewards == null) ? ((IConvertible)DBNull.Value) : ((IConvertible)JsonSerializer.Serialize(next.FrozenRewards)));
		sqliteCommand.CommandText = "UPDATE character_boostup_training SET step=$step,guide=$guide,revision=$rev,frozen_rewards=$frozen WHERE character_id=$c AND run_id=$run AND revision=$old";
		return sqliteCommand.ExecuteNonQuery() == 1;
	}

	public BoostUpTrainingState? MarkGuide(long account, long character, BoostUpTrainingState expected)
	{
		if (expected.Completed || expected.Guide != 0)
		{
			return null;
		}
		return Advance(account, character, expected, expected with
		{
			Guide = 1,
			Revision = checked(expected.Revision + 1)
		});
	}

	internal static bool CompleteMission(SqliteConnection db, SqliteTransaction tx, long account, long character, BoostUpTrainingState expected)
	{
		if (expected.Completed || expected.Guide != 2 || expected.FrozenRewards != null)
		{
			return false;
		}
		return Write(db, tx, account, character, expected, checked(expected with
		{
			Step = (byte)(expected.Step + 1),
			Guide = 0,
			Revision = expected.Revision + 1
		}));
	}

	public BoostUpTrainingState? CompleteMission(long account, long character, BoostUpTrainingState expected)
	{
		if (expected.Completed || expected.Guide != 2 || expected.FrozenRewards != null)
		{
			return null;
		}
		return Advance(account, character, expected, checked(expected with
		{
			Step = (byte)(expected.Step + 1),
			Guide = 0,
			Revision = expected.Revision + 1
		}));
	}

	public BoostUpTrainingState? FreezeClaim(long account, long character, BoostUpTrainingState expected, MailAttachment[] rewards)
	{
		if (expected.Completed || expected.Guide != 1 || expected.FrozenRewards != null)
		{
			return null;
		}
		return Advance(account, character, expected, expected with
		{
			FrozenRewards = rewards,
			Revision = checked(expected.Revision + 1)
		});
	}

	private BoostUpTrainingState? Advance(long account, long character, BoostUpTrainingState expected, BoostUpTrainingState next)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
		if (!Write(sqliteConnection, sqliteTransaction, account, character, expected, next))
		{
			return null;
		}
		sqliteTransaction.Commit();
		return next;
	}

	public byte[]? ClaimReceipt(long account, long character, string run, byte step)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT t.response FROM character_boostup_training_claim t JOIN character c USING(character_id) WHERE c.account_id=$a AND c.character_id=$c AND t.run_id=$run AND t.step=$step";
		sqliteCommand.Parameters.AddWithValue("$a", account);
		sqliteCommand.Parameters.AddWithValue("$c", character);
		sqliteCommand.Parameters.AddWithValue("$run", run);
		sqliteCommand.Parameters.AddWithValue("$step", step);
		return sqliteCommand.ExecuteScalar() as byte[];
	}

	public TrainingStoryRepairResult RepairStory(CharacterRecord expected, BoostUpTrainingState state, string identity, IReadOnlyList<QuestRecord> active, IReadOnlyList<uint> completed, IReadOnlyDictionary<ushort, byte> answers, IReadOnlyList<ushort> clear, IReadOnlyDictionary<ushort, byte> newAnswers)
	{
		Validate(state);
		if (!state.Completed || expected.Level == 0 || clear.Count == 0)
		{
			return TrainingStoryRepairResult.Unproven;
		}
		checked
		{
			using SqliteConnection sqliteConnection = factory.Open();
			using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
			BoostUpTrainingState boostUpTrainingState = Read(sqliteConnection, sqliteTransaction, expected.AccountId, expected.Id);
			if ((object)boostUpTrainingState == null || !Same(boostUpTrainingState, state))
			{
				return TrainingStoryRepairResult.Conflict;
			}
			using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
			sqliteCommand.Transaction = sqliteTransaction;
			sqliteCommand.Parameters.AddWithValue("$c", expected.Id);
			sqliteCommand.Parameters.AddWithValue("$key", StoryKey(state.Run));
			sqliteCommand.CommandText = "SELECT request_hash FROM character_item_use WHERE character_id=$c AND operation_key=$key";
			if (sqliteCommand.ExecuteScalar() is byte[] array)
			{
				return ((ReadOnlySpan<byte>)array.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)Convert.FromHexString(identity)) ? TrainingStoryRepairResult.AlreadyApplied : TrainingStoryRepairResult.Conflict;
			}
			sqliteCommand.CommandText = "SELECT response FROM character_item_use WHERE character_id=$c AND operation_key LIKE 'training-item:%' AND length(request_hash)=32";
			bool flag = false;
			using (SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader())
			{
				while (sqliteDataReader.Read())
				{
					byte[] array2 = (byte[])sqliteDataReader[0];
					flag |= array2.Length == 16 && array2[0] == 1 && array2[3] == 0 && BinaryPrimitives.ReadUInt32LittleEndian(array2.AsSpan(4)) == 374 && BinaryPrimitives.ReadUInt32LittleEndian(array2.AsSpan(8)) == 1 && ((ReadOnlySpan<byte>)array2.AsSpan(12)).IndexOfAnyExcept((byte)0) < 0;
				}
			}
			if (!flag)
			{
				return TrainingStoryRepairResult.Unproven;
			}
			sqliteCommand.CommandText = "SELECT level,job,growth,awakening FROM character WHERE character_id=$c";
			using (SqliteDataReader sqliteDataReader2 = sqliteCommand.ExecuteReader())
			{
				if (!sqliteDataReader2.Read() || sqliteDataReader2.GetByte(0) != expected.Level || sqliteDataReader2.GetByte(1) != expected.Job || sqliteDataReader2.GetByte(2) != expected.Growth || sqliteDataReader2.GetByte(3) != expected.Awakening)
				{
					return TrainingStoryRepairResult.Conflict;
				}
			}
			sqliteCommand.CommandText = "SELECT quest_id,remaining FROM character_quest WHERE character_id=$c ORDER BY quest_id";
			List<QuestRecord> list = new List<QuestRecord>();
			using (SqliteDataReader sqliteDataReader3 = sqliteCommand.ExecuteReader())
			{
				while (sqliteDataReader3.Read())
				{
					list.Add(new QuestRecord((ushort)sqliteDataReader3.GetInt32(0), (uint)sqliteDataReader3.GetInt64(1)));
				}
			}
			sqliteCommand.CommandText = "SELECT quest_id FROM character_finished_quest WHERE character_id=$c ORDER BY quest_id";
			List<uint> list2 = new List<uint>();
			using (SqliteDataReader sqliteDataReader4 = sqliteCommand.ExecuteReader())
			{
				while (sqliteDataReader4.Read())
				{
					list2.Add((uint)sqliteDataReader4.GetInt32(0));
				}
			}
			if (!list.SequenceEqual(active.OrderBy((QuestRecord p) => p.Id)) || !list2.SequenceEqual(completed.Order()) || !SameAnswers(sqliteConnection, sqliteTransaction, expected.Id, answers))
			{
				return TrainingStoryRepairResult.Conflict;
			}
			ApplyStory(sqliteConnection, sqliteTransaction, expected.Id, state.Run, identity, clear, newAnswers);
			sqliteTransaction.Commit();
			return TrainingStoryRepairResult.Applied;
		}
	}

	private static string StoryKey(string run)
	{
		return "training-story-clear:v1:" + run;
	}

	internal static bool SameAnswers(SqliteConnection db, SqliteTransaction tx, long character, IReadOnlyDictionary<ushort, byte> expected)
	{
		checked
		{
			using SqliteCommand sqliteCommand = db.CreateCommand();
			sqliteCommand.Transaction = tx;
			sqliteCommand.CommandText = "SELECT quest_id,answer FROM character_quest_answer WHERE character_id=$c";
			sqliteCommand.Parameters.AddWithValue("$c", character);
			using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
			Dictionary<ushort, byte> actual = new Dictionary<ushort, byte>();
			while (sqliteDataReader.Read())
			{
				actual.Add((ushort)sqliteDataReader.GetInt32(0), (byte)sqliteDataReader.GetInt32(1));
			}
			return actual.Count == expected.Count && expected.All((KeyValuePair<ushort, byte> p) => actual.TryGetValue(p.Key, out var value) && value == p.Value);
		}
	}

	internal static void ApplyStory(SqliteConnection db, SqliteTransaction tx, long character, string run, string? identity, IReadOnlyList<ushort> cleared, IReadOnlyDictionary<ushort, byte>? answers)
	{
		if (cleared.Count > 4096 || cleared.Any((ushort id) => (id == 0 || id == ushort.MaxValue) ? true : false) || cleared.Distinct().Count() != cleared.Count || (answers != null && answers.Any((KeyValuePair<ushort, byte> p) => !cleared.Contains(p.Key))) || (identity != null && (identity.Length != 64 || identity.Any((char c) => !Uri.IsHexDigit(c)))))
		{
			throw new InvalidDataException("Invalid training story transaction");
		}
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.Parameters.AddWithValue("$c", character);
		sqliteCommand.Parameters.AddWithValue("$quest", 0);
		foreach (ushort item in cleared)
		{
			sqliteCommand.Parameters["$quest"].Value = item;
			sqliteCommand.CommandText = "DELETE FROM character_quest WHERE character_id=$c AND quest_id=$quest";
			sqliteCommand.ExecuteNonQuery();
			sqliteCommand.CommandText = "INSERT INTO character_finished_quest(character_id,quest_id,response) VALUES($c,$quest,X'') ON CONFLICT(character_id,quest_id) DO NOTHING";
			sqliteCommand.ExecuteNonQuery();
		}
		sqliteCommand.Parameters.AddWithValue("$answer", 0);
		foreach (KeyValuePair<ushort, byte> item2 in answers ?? new Dictionary<ushort, byte>())
		{
			sqliteCommand.Parameters["$quest"].Value = item2.Key;
			sqliteCommand.Parameters["$answer"].Value = item2.Value;
			sqliteCommand.CommandText = "INSERT INTO character_quest_answer(character_id,quest_id,answer) VALUES($c,$quest,$answer) ON CONFLICT(character_id,quest_id) DO NOTHING";
			sqliteCommand.ExecuteNonQuery();
		}
		if (identity != null)
		{
			sqliteCommand.Parameters.AddWithValue("$key", StoryKey(run));
			sqliteCommand.Parameters.AddWithValue("$identity", Convert.FromHexString(identity));
			sqliteCommand.CommandText = "INSERT INTO character_item_use(character_id,operation_key,request_hash,response) VALUES($c,$key,$identity,X'')";
			sqliteCommand.ExecuteNonQuery();
		}
	}

	public bool StoryApplied(long account, long character, string run, string identity)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT u.request_hash FROM character_item_use u JOIN character c USING(character_id) WHERE c.account_id=$a AND c.character_id=$c AND u.operation_key=$key";
		sqliteCommand.Parameters.AddWithValue("$a", account);
		sqliteCommand.Parameters.AddWithValue("$c", character);
		sqliteCommand.Parameters.AddWithValue("$key", StoryKey(run));
		return sqliteCommand.ExecuteScalar() is byte[] array && ((ReadOnlySpan<byte>)array.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)Convert.FromHexString(identity));
	}
}
