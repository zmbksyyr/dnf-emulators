#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class Cn110BorderlineStore(SqliteConnectionFactory factory)
{
	public sealed record WeeklyState(int EntriesUsed, int RewardsUsed, int SyncLevel, int SyncSpent);

	public sealed record ActiveRunRecord(
		long AccountId,
		long CharacterId,
		string RunId,
		long LeaderAccount,
		long LeaderCharacter,
		int Week,
		int Difficulty,
		int Route,
		int Stage,
		long StartedAt,
		long DeadlineAt,
		bool Retreated,
		int[] OfferedPassives,
		uint[] AcquiredPassives);

	public sealed record PartyReserveMember(
		long AccountId,
		long CharacterId,
		CharacterFatigueConsumption? FatigueQuote);

	public sealed record PartyReserveResult(
		bool Accepted,
		bool Reused,
		ushort FailCode,
		IReadOnlyList<ActiveRunRecord> Runs,
		IReadOnlyDictionary<long, WeeklyState> WeeklyStates);

	public sealed record SettlementResult(
		bool AlreadySettled,
		bool RewardGranted,
		uint ItemId,
		uint ItemCount,
		int SyncLevelUsed,
		WeeklyState WeeklyAfter);

	public const string Ddl = """
		CREATE TABLE IF NOT EXISTS cn110_borderline_weekly(
			account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
			character_id INTEGER NOT NULL,
			week INTEGER NOT NULL,
			entries_used INTEGER NOT NULL DEFAULT 0 CHECK(entries_used >= 0),
			rewards_used INTEGER NOT NULL DEFAULT 0 CHECK(rewards_used >= 0),
			sync_level INTEGER NOT NULL DEFAULT 0 CHECK(sync_level BETWEEN 0 AND 4),
			sync_spent INTEGER NOT NULL DEFAULT 0 CHECK(sync_spent >= 0),
			PRIMARY KEY(account_id, character_id, week));
		CREATE TABLE IF NOT EXISTS cn110_borderline_active_run(
			account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
			character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
			run_id TEXT NOT NULL,
			leader_account INTEGER NOT NULL,
			leader_character INTEGER NOT NULL,
			week INTEGER NOT NULL,
			difficulty INTEGER NOT NULL CHECK(difficulty BETWEEN 0 AND 2),
			route INTEGER NOT NULL CHECK(route BETWEEN 0 AND 5),
			stage INTEGER NOT NULL DEFAULT 0 CHECK(stage >= 0),
			started_at INTEGER NOT NULL,
			deadline_at INTEGER NOT NULL,
			retreated INTEGER NOT NULL DEFAULT 0 CHECK(retreated IN (0, 1)),
			offered_passives TEXT NOT NULL DEFAULT '',
			acquired_passives TEXT NOT NULL DEFAULT '',
			PRIMARY KEY(account_id, character_id));
		CREATE TABLE IF NOT EXISTS cn110_borderline_settlement_receipt(
			run_id TEXT NOT NULL,
			account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
			character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
			week INTEGER NOT NULL,
			reward_granted INTEGER NOT NULL CHECK(reward_granted IN (0, 1)),
			item_id INTEGER NOT NULL DEFAULT 0,
			item_count INTEGER NOT NULL DEFAULT 0,
			sync_level INTEGER NOT NULL DEFAULT 0,
			mail_request_id TEXT NOT NULL DEFAULT '',
			committed_at INTEGER NOT NULL,
			PRIMARY KEY(run_id, character_id));
		""";

	private static void EnsureTable(SqliteConnection db, SqliteTransaction? tx = null)
	{
		using var cmd = db.CreateCommand();
		cmd.Transaction = tx;
		cmd.CommandText = Ddl;
		cmd.ExecuteNonQuery();
	}

	private static Guid DeterministicGuid(string scope)
	{
		byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(scope));
		return new Guid(hash.AsSpan(0, 16));
	}

	private static string FormatInts(IReadOnlyList<int> values)
	{
		return values.Count == 0 ? string.Empty : string.Join(',', values.Select(v => v.ToString(CultureInfo.InvariantCulture)));
	}

	private static string FormatUInts(IReadOnlyList<uint> values)
	{
		return values.Count == 0 ? string.Empty : string.Join(',', values.Select(v => v.ToString(CultureInfo.InvariantCulture)));
	}

	private static int[] ParseInts(string text)
	{
		if (string.IsNullOrWhiteSpace(text))
		{
			return Array.Empty<int>();
		}
		string[] parts = text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
		List<int> list = new(parts.Length);
		foreach (string p in parts)
		{
			if (int.TryParse(p, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v))
			{
				list.Add(v);
			}
		}
		return list.ToArray();
	}

	private static uint[] ParseUInts(string text)
	{
		if (string.IsNullOrWhiteSpace(text))
		{
			return Array.Empty<uint>();
		}
		string[] parts = text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
		List<uint> list = new(parts.Length);
		foreach (string p in parts)
		{
			if (uint.TryParse(p, NumberStyles.Integer, CultureInfo.InvariantCulture, out uint v))
			{
				list.Add(v);
			}
		}
		return list.ToArray();
	}

	private static WeeklyState ReadWeeklyCore(SqliteConnection db, SqliteTransaction? tx, long account, long character, int week)
	{
		using var cmd = db.CreateCommand();
		cmd.Transaction = tx;
		cmd.Parameters.AddWithValue("$a", account);
		cmd.Parameters.AddWithValue("$c", character);
		cmd.Parameters.AddWithValue("$w", week);
		cmd.CommandText = "SELECT entries_used, rewards_used, sync_level, sync_spent FROM cn110_borderline_weekly WHERE account_id=$a AND character_id=$c AND week=$w";
		using var r = cmd.ExecuteReader();
		return r.Read()
			? new WeeklyState(r.GetInt32(0), r.GetInt32(1), r.GetInt32(2), r.GetInt32(3))
			: new WeeklyState(0, 0, 0, 0);
	}

	private static ActiveRunRecord? ReadActiveRunCore(SqliteConnection db, SqliteTransaction? tx, long account, long character)
	{
		using var cmd = db.CreateCommand();
		cmd.Transaction = tx;
		cmd.Parameters.AddWithValue("$a", account);
		cmd.Parameters.AddWithValue("$c", character);
		cmd.CommandText = """
			SELECT run_id, leader_account, leader_character, week, difficulty, route, stage, started_at, deadline_at, retreated, offered_passives, acquired_passives
			FROM cn110_borderline_active_run
			WHERE account_id=$a AND character_id=$c
			""";
		using var r = cmd.ExecuteReader();
		if (!r.Read())
		{
			return null;
		}
		return new ActiveRunRecord(
			account,
			character,
			r.GetString(0),
			r.GetInt64(1),
			r.GetInt64(2),
			r.GetInt32(3),
			r.GetInt32(4),
			r.GetInt32(5),
			r.GetInt32(6),
			r.GetInt64(7),
			r.GetInt64(8),
			r.GetInt32(9) != 0,
			ParseInts(r.GetString(10)),
			ParseUInts(r.GetString(11)));
	}

	private static void DeleteActiveRunCore(SqliteConnection db, SqliteTransaction tx, long account, long character, string? runId = null)
	{
		using var cmd = db.CreateCommand();
		cmd.Transaction = tx;
		cmd.Parameters.AddWithValue("$a", account);
		cmd.Parameters.AddWithValue("$c", character);
		if (runId != null)
		{
			cmd.Parameters.AddWithValue("$r", runId);
			cmd.CommandText = "DELETE FROM cn110_borderline_active_run WHERE account_id=$a AND character_id=$c AND run_id=$r";
		}
		else
		{
			cmd.CommandText = "DELETE FROM cn110_borderline_active_run WHERE account_id=$a AND character_id=$c";
		}
		cmd.ExecuteNonQuery();
	}

	public WeeklyState Read(long account, long character, int week)
	{
		using var db = factory.Open();
		EnsureTable(db);
		return ReadWeeklyCore(db, null, account, character, week);
	}

	public ActiveRunRecord? ReadActiveRun(long account, long character)
	{
		using var db = factory.Open();
		EnsureTable(db);
		return ReadActiveRunCore(db, null, account, character);
	}

	/// <summary>
	/// Atomically reserves fresh Borderline entries + fatigue for all party members OR reuses an existing
	/// unexpired same-week active run without double-charging fatigue or entry count.
	/// </summary>
	public PartyReserveResult ReserveOrResumePartyEntries(
		IReadOnlyList<PartyReserveMember> members,
		string newRunId,
		long leaderAccount,
		long leaderCharacter,
		int week,
		int difficulty,
		int route,
		long startedAtSec,
		long deadlineAtSec,
		int[] offeredPassives,
		int maxEntries,
		bool ignoreLimit,
		long nowSec)
	{
		if (members.Count == 0)
		{
			throw new ArgumentException("Borderline start requires at least one member", nameof(members));
		}

		using var db = factory.Open();
		using var tx = db.BeginTransaction(deferred: false);
		EnsureTable(db, tx);

		List<ActiveRunRecord?> existing = new(members.Count);
		foreach (PartyReserveMember m in members)
		{
			ActiveRunRecord? active = ReadActiveRunCore(db, tx, m.AccountId, m.CharacterId);
			if (active != null && (nowSec > active.DeadlineAt || active.Week != week))
			{
				// Expired or cross-week active run is purged without refunding entry or fatigue.
				DeleteActiveRunCore(db, tx, m.AccountId, m.CharacterId, active.RunId);
				active = null;
			}
			existing.Add(active);
		}

		int existingCount = existing.Count(r => r != null);
		if (existingCount > 0)
		{
			string firstRunId = existing.First(r => r != null)!.RunId;
			bool allSameActiveRun = existingCount == members.Count && existing.All(r => r != null && r.RunId == firstRunId);
			if (!allSameActiveRun)
			{
				// Conflicting active run among party members: reject cleanly without charging anyone.
				tx.Commit();
				return new PartyReserveResult(false, false, 0x16, Array.Empty<ActiveRunRecord>(), new Dictionary<long, WeeklyState>());
			}

			Dictionary<long, WeeklyState> reusedWeekly = new(members.Count);
			List<ActiveRunRecord> reusedRuns = new(members.Count);
			foreach (ActiveRunRecord r in existing.Select(x => x!))
			{
				reusedRuns.Add(r);
				reusedWeekly[r.CharacterId] = ReadWeeklyCore(db, tx, r.AccountId, r.CharacterId, r.Week);
			}
			tx.Commit();
			return new PartyReserveResult(true, true, 0, reusedRuns, reusedWeekly);
		}

		// Fresh reservation: charge fatigue + weekly entry + persist active run atomically for every member.
		string offeredText = FormatInts(offeredPassives);
		List<ActiveRunRecord> createdRuns = new(members.Count);
		Dictionary<long, WeeklyState> createdWeekly = new(members.Count);

		foreach (PartyReserveMember m in members)
		{
			if (m.FatigueQuote != null && !SqliteFatigueStore.Apply(db, tx, new SpecialDungeonOwner(m.AccountId, m.CharacterId), m.FatigueQuote))
			{
				return new PartyReserveResult(false, false, 0x43, Array.Empty<ActiveRunRecord>(), new Dictionary<long, WeeklyState>());
			}

			using (var upsert = db.CreateCommand())
			{
				upsert.Transaction = tx;
				upsert.Parameters.AddWithValue("$a", m.AccountId);
				upsert.Parameters.AddWithValue("$c", m.CharacterId);
				upsert.Parameters.AddWithValue("$w", week);
				upsert.CommandText = """
					INSERT OR IGNORE INTO cn110_borderline_weekly(account_id, character_id, week, entries_used, rewards_used, sync_level, sync_spent)
					VALUES($a, $c, $w, 0, 0, 0, 0)
					""";
				upsert.ExecuteNonQuery();
			}

			using (var upd = db.CreateCommand())
			{
				upd.Transaction = tx;
				upd.Parameters.AddWithValue("$a", m.AccountId);
				upd.Parameters.AddWithValue("$c", m.CharacterId);
				upd.Parameters.AddWithValue("$w", week);
				upd.Parameters.AddWithValue("$max", maxEntries);
				upd.CommandText = ignoreLimit
					? "UPDATE cn110_borderline_weekly SET entries_used = entries_used + 1 WHERE account_id=$a AND character_id=$c AND week=$w"
					: "UPDATE cn110_borderline_weekly SET entries_used = entries_used + 1 WHERE account_id=$a AND character_id=$c AND week=$w AND entries_used < $max";
				if (upd.ExecuteNonQuery() != 1)
				{
					return new PartyReserveResult(false, false, 0x155, Array.Empty<ActiveRunRecord>(), new Dictionary<long, WeeklyState>());
				}
			}

			using (var ins = db.CreateCommand())
			{
				ins.Transaction = tx;
				ins.Parameters.AddWithValue("$a", m.AccountId);
				ins.Parameters.AddWithValue("$c", m.CharacterId);
				ins.Parameters.AddWithValue("$r", newRunId);
				ins.Parameters.AddWithValue("$la", leaderAccount);
				ins.Parameters.AddWithValue("$lc", leaderCharacter);
				ins.Parameters.AddWithValue("$w", week);
				ins.Parameters.AddWithValue("$d", difficulty);
				ins.Parameters.AddWithValue("$rt", route);
				ins.Parameters.AddWithValue("$sa", startedAtSec);
				ins.Parameters.AddWithValue("$dl", deadlineAtSec);
				ins.Parameters.AddWithValue("$of", offeredText);
				ins.CommandText = """
					INSERT INTO cn110_borderline_active_run(
						account_id, character_id, run_id, leader_account, leader_character,
						week, difficulty, route, stage, started_at, deadline_at, retreated, offered_passives, acquired_passives)
					VALUES($a, $c, $r, $la, $lc, $w, $d, $rt, 0, $sa, $dl, 0, $of, '')
					""";
				ins.ExecuteNonQuery();
			}

			createdRuns.Add(new ActiveRunRecord(
				m.AccountId, m.CharacterId, newRunId, leaderAccount, leaderCharacter,
				week, difficulty, route, 0, startedAtSec, deadlineAtSec, false,
				offeredPassives.ToArray(), Array.Empty<uint>()));
			createdWeekly[m.CharacterId] = ReadWeeklyCore(db, tx, m.AccountId, m.CharacterId, week);
		}

		tx.Commit();
		return new PartyReserveResult(true, false, 0, createdRuns, createdWeekly);
	}

	public bool UpdateActiveRunProgress(
		long account,
		long character,
		string runId,
		int stage,
		bool retreated,
		IReadOnlyList<int> offeredPassives,
		IReadOnlyList<uint> acquiredPassives)
	{
		using var db = factory.Open();
		using var tx = db.BeginTransaction(deferred: false);
		EnsureTable(db, tx);
		using var cmd = db.CreateCommand();
		cmd.Transaction = tx;
		cmd.Parameters.AddWithValue("$a", account);
		cmd.Parameters.AddWithValue("$c", character);
		cmd.Parameters.AddWithValue("$r", runId);
		cmd.Parameters.AddWithValue("$st", stage);
		cmd.Parameters.AddWithValue("$ret", retreated ? 1 : 0);
		cmd.Parameters.AddWithValue("$of", FormatInts(offeredPassives));
		cmd.Parameters.AddWithValue("$ac", FormatUInts(acquiredPassives));
		cmd.CommandText = """
			UPDATE cn110_borderline_active_run
			SET stage=$st, retreated=$ret, offered_passives=$of, acquired_passives=$ac
			WHERE account_id=$a AND character_id=$c AND run_id=$r
			""";
		bool ok = cmd.ExecuteNonQuery() == 1;
		tx.Commit();
		return ok;
	}

	/// <summary>
	/// Atomically removes an active Borderline run and refunds 1 weekly entry (at most once) when
	/// <paramref name="refundEntry"/> is true and the run was not already settled.
	/// </summary>
	public bool AbandonActiveRun(long account, long character, string? expectedRunId, bool refundEntry, out int runWeek)
	{
		runWeek = 0;
		using var db = factory.Open();
		using var tx = db.BeginTransaction(deferred: false);
		EnsureTable(db, tx);

		ActiveRunRecord? active = ReadActiveRunCore(db, tx, account, character);
		if (active == null || (expectedRunId != null && !string.Equals(active.RunId, expectedRunId, StringComparison.Ordinal)))
		{
			return false;
		}
		runWeek = active.Week;

		using (var del = db.CreateCommand())
		{
			del.Transaction = tx;
			del.Parameters.AddWithValue("$a", account);
			del.Parameters.AddWithValue("$c", character);
			del.Parameters.AddWithValue("$r", active.RunId);
			del.CommandText = "DELETE FROM cn110_borderline_active_run WHERE account_id=$a AND character_id=$c AND run_id=$r";
			if (del.ExecuteNonQuery() != 1)
			{
				return false;
			}
		}

		if (refundEntry)
		{
			using var chk = db.CreateCommand();
			chk.Transaction = tx;
			chk.Parameters.AddWithValue("$r", active.RunId);
			chk.Parameters.AddWithValue("$c", character);
			chk.CommandText = "SELECT COUNT(*) FROM cn110_borderline_settlement_receipt WHERE run_id=$r AND character_id=$c";
			long settledCount = Convert.ToInt64(chk.ExecuteScalar());
			if (settledCount == 0)
			{
				using var refund = db.CreateCommand();
				refund.Transaction = tx;
				refund.Parameters.AddWithValue("$a", account);
				refund.Parameters.AddWithValue("$c", character);
				refund.Parameters.AddWithValue("$w", active.Week);
				refund.CommandText = """
					UPDATE cn110_borderline_weekly
					SET entries_used = CASE WHEN entries_used > 0 THEN entries_used - 1 ELSE 0 END
					WHERE account_id=$a AND character_id=$c AND week=$w
					""";
				refund.ExecuteNonQuery();
			}
		}

		tx.Commit();
		return true;
	}

	/// <summary>
	/// Atomically commits Borderline clear settlement, weekly reward consumption, sync reset,
	/// deterministic reward mail delivery, settlement receipt, and active run cleanup in ONE transaction.
	/// Throws InvalidDataException("Mailbox is full") without mutating rewards_used, sync_level, or active run
	/// if mailbox capacity is exceeded, enabling safe retry after freeing space.
	/// </summary>
	public SettlementResult CommitSettlementWithMail(
		long account,
		long character,
		string runId,
		int week,
		int difficulty,
		int maxRewards,
		bool ignoreRewardCap,
		bool cardReward,
		uint rewardItemId,
		long nowUnixSeconds)
	{
		using var db = factory.Open();
		using var tx = db.BeginTransaction(deferred: false);
		EnsureTable(db, tx);

		// 1. Idempotent replay check via durable settlement receipt.
		using (var chk = db.CreateCommand())
		{
			chk.Transaction = tx;
			chk.Parameters.AddWithValue("$r", runId);
			chk.Parameters.AddWithValue("$c", character);
			chk.CommandText = """
				SELECT reward_granted, item_id, item_count, sync_level
				FROM cn110_borderline_settlement_receipt
				WHERE run_id=$r AND character_id=$c
				""";
			using var reader = chk.ExecuteReader();
			if (reader.Read())
			{
				bool alreadyGranted = reader.GetInt32(0) != 0;
				uint itemId = checked((uint)reader.GetInt64(1));
				uint itemCount = checked((uint)reader.GetInt64(2));
				int syncUsed = reader.GetInt32(3);
				reader.Close();
				DeleteActiveRunCore(db, tx, account, character, runId);
				WeeklyState afterReplay = ReadWeeklyCore(db, tx, account, character, week);
				tx.Commit();
				return new SettlementResult(true, alreadyGranted, itemId, itemCount, syncUsed, afterReplay);
			}
		}

		// 2. Ensure weekly row exists and read authoritative rewards_used + sync_level inside this transaction.
		using (var upsert = db.CreateCommand())
		{
			upsert.Transaction = tx;
			upsert.Parameters.AddWithValue("$a", account);
			upsert.Parameters.AddWithValue("$c", character);
			upsert.Parameters.AddWithValue("$w", week);
			upsert.CommandText = """
				INSERT OR IGNORE INTO cn110_borderline_weekly(account_id, character_id, week, entries_used, rewards_used, sync_level, sync_spent)
				VALUES($a, $c, $w, 0, 0, 0, 0)
				""";
			upsert.ExecuteNonQuery();
		}

		WeeklyState current = ReadWeeklyCore(db, tx, account, character, week);
		bool eligible = cardReward && (ignoreRewardCap || current.RewardsUsed < maxRewards);
		uint grantedItemId = 0u;
		uint grantedCount = 0u;
		int consumedSync = 0;
		string mailReqText = string.Empty;

		if (eligible)
		{
			int clampedDiff = Math.Clamp(difficulty, 0, 2);
			int syncLevel = Math.Clamp(current.SyncLevel, 0, 4);
			uint baseCount = checked((uint)(100 + clampedDiff * 50));
			uint bonusCount = syncLevel > 0 ? checked((uint)(syncLevel * 100)) : 0u;
			grantedItemId = rewardItemId;
			grantedCount = checked(baseCount + bonusCount);
			consumedSync = syncLevel;

			Guid mailRequestId = DeterministicGuid($"borderline:reward:{account}:{character}:{week}:{runId}");
			mailReqText = mailRequestId.ToString("N");

			byte[] st = new byte[212];
			BinaryPrimitives.WriteUInt32LittleEndian(st.AsSpan(2), grantedItemId);
			BinaryPrimitives.WriteUInt32LittleEndian(st.AsSpan(6), grantedCount);
			MailAttachment att = new(grantedItemId, grantedCount, st, Array.Empty<byte>(), Array.Empty<byte>());

			// Queue mail inside the SAME transaction: if mailbox is full, throws InvalidDataException and rolls back everything!
			if (!SqliteInventoryStore.QueueMail(db, tx, account, character, mailRequestId, "异面边界", [att], nowUnixSeconds, checked(nowUnixSeconds + 30L * 86400)))
			{
				throw new InvalidDataException("异面边界奖励邮件投递失败。");
			}

			using var upd = db.CreateCommand();
			upd.Transaction = tx;
			upd.Parameters.AddWithValue("$a", account);
			upd.Parameters.AddWithValue("$c", character);
			upd.Parameters.AddWithValue("$w", week);
			upd.Parameters.AddWithValue("$max", maxRewards);
			upd.CommandText = ignoreRewardCap
				? "UPDATE cn110_borderline_weekly SET rewards_used = rewards_used + 1, sync_level = 0, sync_spent = 0 WHERE account_id=$a AND character_id=$c AND week=$w"
				: "UPDATE cn110_borderline_weekly SET rewards_used = rewards_used + 1, sync_level = 0, sync_spent = 0 WHERE account_id=$a AND character_id=$c AND week=$w AND rewards_used < $max";
			if (upd.ExecuteNonQuery() != 1)
			{
				throw new InvalidDataException("本周异面边界领奖次数已耗尽。");
			}
		}

		// 3. Persist durable settlement receipt & clear active run row atomically.
		using (var ins = db.CreateCommand())
		{
			ins.Transaction = tx;
			ins.Parameters.AddWithValue("$r", runId);
			ins.Parameters.AddWithValue("$a", account);
			ins.Parameters.AddWithValue("$c", character);
			ins.Parameters.AddWithValue("$w", week);
			ins.Parameters.AddWithValue("$g", eligible ? 1 : 0);
			ins.Parameters.AddWithValue("$item", grantedItemId);
			ins.Parameters.AddWithValue("$cnt", grantedCount);
			ins.Parameters.AddWithValue("$sync", consumedSync);
			ins.Parameters.AddWithValue("$mreq", mailReqText);
			ins.Parameters.AddWithValue("$now", nowUnixSeconds);
			ins.CommandText = """
				INSERT INTO cn110_borderline_settlement_receipt(
					run_id, account_id, character_id, week, reward_granted, item_id, item_count, sync_level, mail_request_id, committed_at)
				VALUES($r, $a, $c, $w, $g, $item, $cnt, $sync, $mreq, $now)
				""";
			ins.ExecuteNonQuery();
		}

		DeleteActiveRunCore(db, tx, account, character, runId);
		WeeklyState weeklyAfter = ReadWeeklyCore(db, tx, account, character, week);
		tx.Commit();
		return new SettlementResult(false, eligible, grantedItemId, grantedCount, consumedSync, weeklyAfter);
	}

	public bool ReserveEntry(long account, long character, int week, int maxEntries, CharacterFatigueConsumption? fatigueQuote, bool ignoreLimit)
	{
		using var db = factory.Open();
		using var tx = db.BeginTransaction(deferred: false);
		EnsureTable(db, tx);

		if (fatigueQuote != null && !SqliteFatigueStore.Apply(db, tx, new SpecialDungeonOwner(account, character), fatigueQuote))
		{
			return false;
		}

		using var upsert = db.CreateCommand();
		upsert.Transaction = tx;
		upsert.Parameters.AddWithValue("$a", account);
		upsert.Parameters.AddWithValue("$c", character);
		upsert.Parameters.AddWithValue("$w", week);
		upsert.CommandText = """
			INSERT OR IGNORE INTO cn110_borderline_weekly(account_id, character_id, week, entries_used, rewards_used, sync_level, sync_spent)
			VALUES($a, $c, $w, 0, 0, 0, 0)
			""";
		upsert.ExecuteNonQuery();

		using var upd = db.CreateCommand();
		upd.Transaction = tx;
		upd.Parameters.AddWithValue("$a", account);
		upd.Parameters.AddWithValue("$c", character);
		upd.Parameters.AddWithValue("$w", week);
		upd.Parameters.AddWithValue("$max", maxEntries);
		upd.CommandText = ignoreLimit
			? "UPDATE cn110_borderline_weekly SET entries_used = entries_used + 1 WHERE account_id=$a AND character_id=$c AND week=$w"
			: "UPDATE cn110_borderline_weekly SET entries_used = entries_used + 1 WHERE account_id=$a AND character_id=$c AND week=$w AND entries_used < $max";
		if (upd.ExecuteNonQuery() != 1)
		{
			return false;
		}
		tx.Commit();
		return true;
	}

	public void RefundEntry(long account, long character, int week)
	{
		using var db = factory.Open();
		using var tx = db.BeginTransaction(deferred: false);
		EnsureTable(db, tx);
		using var cmd = db.CreateCommand();
		cmd.Transaction = tx;
		cmd.Parameters.AddWithValue("$a", account);
		cmd.Parameters.AddWithValue("$c", character);
		cmd.Parameters.AddWithValue("$w", week);
		cmd.CommandText = """
			UPDATE cn110_borderline_weekly
			SET entries_used = CASE WHEN entries_used > 0 THEN entries_used - 1 ELSE 0 END
			WHERE account_id=$a AND character_id=$c AND week=$w
			""";
		cmd.ExecuteNonQuery();
		tx.Commit();
	}

	public bool RecordRewardAndConsumeSync(long account, long character, int week, int maxRewards, bool ignoreLimit)
	{
		using var db = factory.Open();
		using var tx = db.BeginTransaction(deferred: false);
		EnsureTable(db, tx);
		using var upsert = db.CreateCommand();
		upsert.Transaction = tx;
		upsert.Parameters.AddWithValue("$a", account);
		upsert.Parameters.AddWithValue("$c", character);
		upsert.Parameters.AddWithValue("$w", week);
		upsert.CommandText = """
			INSERT OR IGNORE INTO cn110_borderline_weekly(account_id, character_id, week, entries_used, rewards_used, sync_level, sync_spent)
			VALUES($a, $c, $w, 0, 0, 0, 0)
			""";
		upsert.ExecuteNonQuery();

		using var upd = db.CreateCommand();
		upd.Transaction = tx;
		upd.Parameters.AddWithValue("$a", account);
		upd.Parameters.AddWithValue("$c", character);
		upd.Parameters.AddWithValue("$w", week);
		upd.Parameters.AddWithValue("$max", maxRewards);
		upd.CommandText = ignoreLimit
			? "UPDATE cn110_borderline_weekly SET rewards_used = rewards_used + 1, sync_level = 0, sync_spent = 0 WHERE account_id=$a AND character_id=$c AND week=$w"
			: "UPDATE cn110_borderline_weekly SET rewards_used = rewards_used + 1, sync_level = 0, sync_spent = 0 WHERE account_id=$a AND character_id=$c AND week=$w AND rewards_used < $max";
		bool awarded = upd.ExecuteNonQuery() == 1;
		tx.Commit();
		return awarded;
	}

	/// <summary>
	/// Atomically upgrades Borderline sync level (1..4), consuming <paramref name="costItem"/> x <paramref name="costCount"/>
	/// from character_item main bag stacks unless <paramref name="freeMaterials"/> is true.
	/// </summary>
	public bool TryUpgradeSync(long account, long character, int week, int targetLevel, uint costItem, uint costCount, bool freeMaterials, out WeeklyState updated)
	{
		updated = new WeeklyState(0, 0, 0, 0);
		if (targetLevel <= 0 || targetLevel > 4)
		{
			return false;
		}
		using var db = factory.Open();
		using var tx = db.BeginTransaction(deferred: false);
		EnsureTable(db, tx);

		WeeklyState cur = ReadWeeklyCore(db, tx, account, character, week);
		updated = cur;
		if (targetLevel <= cur.SyncLevel)
		{
			return false;
		}

		if (!freeMaterials && costCount > 0)
		{
			if (!TryConsumeStackable(db, tx, character, costItem, costCount))
			{
				return false;
			}
			SqliteAccountMaterialStore.Normalize(db, tx, account);
		}

		int nextSpent = checked(cur.SyncSpent + (freeMaterials ? 0 : checked((int)costCount)));
		using var save = db.CreateCommand();
		save.Transaction = tx;
		save.Parameters.AddWithValue("$a", account);
		save.Parameters.AddWithValue("$c", character);
		save.Parameters.AddWithValue("$w", week);
		save.Parameters.AddWithValue("$lv", targetLevel);
		save.Parameters.AddWithValue("$sp", nextSpent);
		save.CommandText = """
			INSERT INTO cn110_borderline_weekly(account_id, character_id, week, entries_used, rewards_used, sync_level, sync_spent)
			VALUES($a, $c, $w, 0, 0, $lv, $sp)
			ON CONFLICT(account_id, character_id, week) DO UPDATE SET sync_level=$lv, sync_spent=$sp
			""";
		save.ExecuteNonQuery();
		tx.Commit();
		updated = updated with { SyncLevel = targetLevel, SyncSpent = nextSpent };
		return true;
	}

	/// <summary>
	/// Atomically resets Borderline sync level to 0 and refunds previously spent <paramref name="costItem"/>
	/// into an existing bag stack (or queues mail when no stack slot is available).
	/// </summary>
	public bool TryResetSync(long account, long character, int week, uint costItem, long nowUnixSeconds, out int refundedAmount, out bool mailed)
	{
		refundedAmount = 0;
		mailed = false;
		using var db = factory.Open();
		using var tx = db.BeginTransaction(deferred: false);
		EnsureTable(db, tx);

		WeeklyState cur = ReadWeeklyCore(db, tx, account, character, week);
		if (cur.SyncLevel == 0 && cur.SyncSpent == 0)
		{
			tx.Commit();
			return true;
		}
		if (cur.SyncSpent > 0)
		{
			if (!TryAddToExistingStackable(db, tx, character, costItem, checked((uint)cur.SyncSpent)))
			{
				byte[] st = new byte[212];
				BinaryPrimitives.WriteUInt32LittleEndian(st.AsSpan(2), costItem);
				BinaryPrimitives.WriteUInt32LittleEndian(st.AsSpan(6), checked((uint)cur.SyncSpent));
				MailAttachment att = new(costItem, checked((uint)cur.SyncSpent), st, Array.Empty<byte>(), Array.Empty<byte>());
				Guid refundReqId = DeterministicGuid($"borderline:sync-refund:{account}:{character}:{week}:{cur.EntriesUsed}:{cur.RewardsUsed}:{cur.SyncLevel}:{cur.SyncSpent}:{nowUnixSeconds}");
				if (!SqliteInventoryStore.QueueMail(db, tx, account, character, refundReqId, "异面边界同调返还", [att], nowUnixSeconds, checked(nowUnixSeconds + 30L * 86400)))
				{
					return false;
				}
				mailed = true;
			}
			else
			{
				SqliteAccountMaterialStore.Normalize(db, tx, account);
			}
			refundedAmount = cur.SyncSpent;
		}
		using (var upd = db.CreateCommand())
		{
			upd.Transaction = tx;
			upd.Parameters.AddWithValue("$a", account);
			upd.Parameters.AddWithValue("$c", character);
			upd.Parameters.AddWithValue("$w", week);
			upd.CommandText = "UPDATE cn110_borderline_weekly SET sync_level=0, sync_spent=0 WHERE account_id=$a AND character_id=$c AND week=$w";
			upd.ExecuteNonQuery();
		}
		tx.Commit();
		return true;
	}

	private static bool TryConsumeStackable(SqliteConnection db, SqliteTransaction tx, long character, uint itemId, uint needed)
	{
		List<(byte Space, short Slot, byte[] State, uint Count)> stacks = new();
		ulong total = 0;
		using (var sel = db.CreateCommand())
		{
			sel.Transaction = tx;
			sel.Parameters.AddWithValue("$c", character);
			sel.Parameters.AddWithValue("$item", itemId);
			sel.CommandText = "SELECT space, slot, state FROM character_item WHERE character_id=$c AND item_id=$item AND space=0 AND slot>=3 ORDER BY slot";
			using var r = sel.ExecuteReader();
			while (r.Read())
			{
				byte space = (byte)r.GetInt32(0);
				short slot = (short)r.GetInt32(1);
				byte[] state = (byte[])r.GetValue(2);
				uint count = state.Length >= 10 ? BinaryPrimitives.ReadUInt32LittleEndian(state.AsSpan(6)) : 0u;
				if (count > 0)
				{
					stacks.Add((space, slot, state, count));
					total += count;
				}
			}
		}
		if (total < needed)
		{
			return false;
		}
		uint rem = needed;
		foreach (var (space, slot, state, count) in stacks)
		{
			if (rem == 0)
			{
				break;
			}
			uint take = Math.Min(rem, count);
			uint left = count - take;
			rem -= take;
			using var cmd = db.CreateCommand();
			cmd.Transaction = tx;
			cmd.Parameters.AddWithValue("$c", character);
			cmd.Parameters.AddWithValue("$sp", space);
			cmd.Parameters.AddWithValue("$sl", slot);
			if (left == 0)
			{
				cmd.CommandText = "DELETE FROM character_item WHERE character_id=$c AND space=$sp AND slot=$sl";
			}
			else
			{
				byte[] next = state.ToArray();
				BinaryPrimitives.WriteUInt32LittleEndian(next.AsSpan(6), left);
				cmd.Parameters.AddWithValue("$st", next);
				cmd.CommandText = "UPDATE character_item SET state=$st WHERE character_id=$c AND space=$sp AND slot=$sl";
			}
			cmd.ExecuteNonQuery();
		}
		return rem == 0;
	}

	private static bool TryAddToExistingStackable(SqliteConnection db, SqliteTransaction tx, long character, uint itemId, uint add)
	{
		using var sel = db.CreateCommand();
		sel.Transaction = tx;
		sel.Parameters.AddWithValue("$c", character);
		sel.Parameters.AddWithValue("$item", itemId);
		sel.CommandText = "SELECT space, slot, state FROM character_item WHERE character_id=$c AND item_id=$item AND space=0 AND slot>=3 ORDER BY slot LIMIT 1";
		using var r = sel.ExecuteReader();
		if (!r.Read())
		{
			return false;
		}
		byte space = (byte)r.GetInt32(0);
		short slot = (short)r.GetInt32(1);
		byte[] state = (byte[])r.GetValue(2);
		if (state.Length < 10)
		{
			return false;
		}
		uint cur = BinaryPrimitives.ReadUInt32LittleEndian(state.AsSpan(6));
		ulong nextCount = (ulong)cur + add;
		if (nextCount > int.MaxValue)
		{
			return false;
		}
		r.Close();
		byte[] next = state.ToArray();
		BinaryPrimitives.WriteUInt32LittleEndian(next.AsSpan(6), (uint)nextCount);
		using var upd = db.CreateCommand();
		upd.Transaction = tx;
		upd.Parameters.AddWithValue("$c", character);
		upd.Parameters.AddWithValue("$sp", space);
		upd.Parameters.AddWithValue("$sl", slot);
		upd.Parameters.AddWithValue("$st", next);
		upd.CommandText = "UPDATE character_item SET state=$st WHERE character_id=$c AND space=$sp AND slot=$sl";
		return upd.ExecuteNonQuery() == 1;
	}
}
