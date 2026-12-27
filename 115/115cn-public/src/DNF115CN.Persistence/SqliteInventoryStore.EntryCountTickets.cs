#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public enum EntryCountMutationKind
{
	DecrementExact = 0,
	ResetExact = 1,
	ResetStages = 2,
	DecrementAnyStage = 3,
	CreditCounter = 4,
	BorderlineEntryDecrement = 5
}

public sealed record EntryCountMutation(
	EntryCountMutationKind Kind,
	string Content,
	string Period,
	string Counter,
	int Stage,
	int Amount = 1,
	string? CreditCounter = null,
	int StageCount = 0,
	int[]? Stages = null,
	int Week = 0,
	int[]? ApocalypseClearCounts = null);

public sealed record EntryCountWeeklyUseLimit(string Period, uint ItemId, int Maximum);

public enum EntryCountTicketStatus
{
	Applied = 0,
	Replayed = 1,
	NoSpentCount = 2,
	WeeklyLimitReached = 3,
	ActiveRunLocked = 4,
	Conflict = 5
}

public sealed record EntryCountTicketUseResult(
	EntryCountTicketStatus Status,
	byte[]? Response,
	Cn110BorderlineStore.WeeklyState? BorderlineState = null);

public sealed partial class SqliteInventoryStore
{
	public SqliteSpecialDungeonStore CreateSpecialDungeonStore() => new SqliteSpecialDungeonStore(factory);

	public Cn110BorderlineStore CreateBorderlineStore() => new Cn110BorderlineStore(factory);

	public EntryCountTicketUseResult UseEntryCountTicket(
		long account,
		long character,
		string key,
		byte[] requestIdentity,
		InventoryItemRecord source,
		byte[]? remaining,
		byte[] response,
		IReadOnlyList<EntryCountMutation> mutations,
		long validUntil,
		InventoryUseCooldown? cooldown = null,
		EntryCountWeeklyUseLimit? weeklyUseLimit = null)
	{
		if (string.IsNullOrWhiteSpace(key) || key.Length > 128
			|| requestIdentity.Length == 0 || requestIdentity.Length > 65536
			|| response.Length == 0 || response.Length > 65536
			|| source.State.Length != 212
			|| (source.Fusion != null && source.Fusion.Length > 0)
			|| (remaining != null && remaining.Length != 212)
			|| mutations == null || mutations.Count == 0
			|| validUntil <= 0)
		{
			throw new ArgumentException("Invalid entry-count ticket request");
		}
		if (cooldown != null && (string.IsNullOrWhiteSpace(cooldown.Key) || cooldown.Key.Length > 128
			|| cooldown.NowMilliseconds < 0 || cooldown.UntilMilliseconds < cooldown.NowMilliseconds))
		{
			throw new ArgumentException("Invalid entry-count ticket cooldown");
		}
		if (weeklyUseLimit != null && (string.IsNullOrWhiteSpace(weeklyUseLimit.Period) || weeklyUseLimit.Period.Length > 128
			|| weeklyUseLimit.ItemId == 0 || weeklyUseLimit.Maximum <= 0))
		{
			throw new ArgumentException("Invalid entry-count ticket weekly limit");
		}
		ValidateEntryCountMutations(mutations);

		using SqliteConnection db = factory.Open();
		using SqliteTransaction tx = db.BeginTransaction(deferred: false);

		using (SqliteCommand ownerCmd = db.CreateCommand())
		{
			ownerCmd.Transaction = tx;
			ownerCmd.Parameters.AddWithValue("$account", account);
			ownerCmd.Parameters.AddWithValue("$character", character);
			ownerCmd.CommandText = "SELECT COUNT(*) FROM character WHERE character_id=$character AND account_id=$account";
			if (Convert.ToInt64(ownerCmd.ExecuteScalar()) != 1L)
			{
				return new EntryCountTicketUseResult(EntryCountTicketStatus.Conflict, null);
			}
		}

		byte[] requestHash = SHA256.HashData(requestIdentity);
		using (SqliteCommand replayCmd = db.CreateCommand())
		{
			replayCmd.Transaction = tx;
			replayCmd.Parameters.AddWithValue("$character", character);
			replayCmd.Parameters.AddWithValue("$key", key);
			replayCmd.CommandText = "SELECT request_hash,response FROM character_item_use WHERE character_id=$character AND operation_key=$key";
			using SqliteDataReader reader = replayCmd.ExecuteReader();
			if (reader.Read())
			{
				if (!((ReadOnlySpan<byte>)requestHash.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)(byte[])reader[0]))
				{
					return new EntryCountTicketUseResult(EntryCountTicketStatus.Conflict, null);
				}
				return new EntryCountTicketUseResult(EntryCountTicketStatus.Replayed, (byte[])reader[1]);
			}
		}

		if (Clock.GetUtcNow().ToUnixTimeSeconds() >= validUntil)
		{
			return new EntryCountTicketUseResult(EntryCountTicketStatus.Conflict, null);
		}

		using (SqliteCommand activeCmd = db.CreateCommand())
		{
			activeCmd.Transaction = tx;
			activeCmd.Parameters.AddWithValue("$character", character);
			activeCmd.CommandText = "SELECT 1 FROM special_dungeon_member WHERE character_id=$character AND active=1 LIMIT 1";
			if (activeCmd.ExecuteScalar() != null)
			{
				return new EntryCountTicketUseResult(EntryCountTicketStatus.ActiveRunLocked, null);
			}
		}

		if (cooldown != null)
		{
			using SqliteCommand cdCmd = db.CreateCommand();
			cdCmd.Transaction = tx;
			cdCmd.Parameters.AddWithValue("$character", character);
			cdCmd.Parameters.AddWithValue("$cooldown", cooldown.Key);
			cdCmd.Parameters.AddWithValue("$until", cooldown.UntilMilliseconds);
			cdCmd.CommandText = "SELECT until_ms FROM character_item_cooldown WHERE character_id=$character AND cooldown_key=$cooldown";
			if (cdCmd.ExecuteScalar() is long existingUntil && existingUntil > cooldown.NowMilliseconds)
			{
				return new EntryCountTicketUseResult(EntryCountTicketStatus.Conflict, null);
			}
			cdCmd.CommandText = "INSERT INTO character_item_cooldown(character_id,cooldown_key,until_ms) VALUES($character,$cooldown,$until) ON CONFLICT(character_id,cooldown_key) DO UPDATE SET until_ms=$until";
			cdCmd.ExecuteNonQuery();
		}

		if (weeklyUseLimit != null)
		{
			string limitCounter = $"item:{weeklyUseLimit.ItemId}";
			int usedThisWeek = ReadUsage(db, tx, character, "item-weekly-use", weeklyUseLimit.Period, limitCounter, -1);
			if (usedThisWeek >= weeklyUseLimit.Maximum)
			{
				return new EntryCountTicketUseResult(EntryCountTicketStatus.WeeklyLimitReached, null);
			}
			WriteUsage(db, tx, character, "item-weekly-use", weeklyUseLimit.Period, limitCounter, -1, checked(usedThisWeek + 1));
		}

		// Verify and consume source item in character_item
		using (SqliteCommand itemCmd = db.CreateCommand())
		{
			itemCmd.Transaction = tx;
			itemCmd.Parameters.AddWithValue("$character", character);
			itemCmd.Parameters.AddWithValue("$instance", source.Instance);
			itemCmd.CommandText = "SELECT " + Columns + " FROM character_item WHERE character_id=$character AND instance_id=$instance";
			InventoryItemRecord current;
			using (SqliteDataReader reader = itemCmd.ExecuteReader())
			{
				if (!reader.Read())
				{
					return new EntryCountTicketUseResult(EntryCountTicketStatus.Conflict, null);
				}
				current = Read(reader);
			}
			if (current.Item != source.Item
				|| current.Address != source.Address
				|| !((ReadOnlySpan<byte>)current.State.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)source.State)
				|| !((ReadOnlySpan<byte>)current.Sockets.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)source.Sockets)
				|| !((ReadOnlySpan<byte>)current.Auxiliary.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)source.Auxiliary)
				|| !((ReadOnlySpan<byte>)(current.Fusion ?? Array.Empty<byte>()).AsSpan()).SequenceEqual((ReadOnlySpan<byte>)(source.Fusion ?? Array.Empty<byte>())))
			{
				return new EntryCountTicketUseResult(EntryCountTicketStatus.Conflict, null);
			}
			if (remaining == null)
			{
				itemCmd.CommandText = "DELETE FROM character_item WHERE character_id=$character AND instance_id=$instance";
			}
			else
			{
				itemCmd.Parameters.AddWithValue("$remaining", remaining);
				itemCmd.CommandText = "UPDATE character_item SET state=$remaining WHERE character_id=$character AND instance_id=$instance";
			}
			itemCmd.ExecuteNonQuery();
		}

		int appliedCount = 0;
		Cn110BorderlineStore.WeeklyState? borderlineState = null;

		foreach (EntryCountMutation mutation in mutations)
		{
			switch (mutation.Kind)
			{
				case EntryCountMutationKind.DecrementExact:
				{
					int before = ReadUsage(db, tx, character, mutation.Content, mutation.Period, mutation.Counter, mutation.Stage);
					if (before > 0)
					{
						int delta = Math.Min(before, mutation.Amount);
						WriteUsage(db, tx, character, mutation.Content, mutation.Period, mutation.Counter, mutation.Stage, before - delta);
						appliedCount++;
					}
					break;
				}
				case EntryCountMutationKind.ResetExact:
				{
					int before = ReadUsage(db, tx, character, mutation.Content, mutation.Period, mutation.Counter, mutation.Stage);
					if (before > 0)
					{
						WriteUsage(db, tx, character, mutation.Content, mutation.Period, mutation.Counter, mutation.Stage, 0);
						appliedCount++;
					}
					break;
				}
				case EntryCountMutationKind.ResetStages:
				{
					for (int stage = 0; stage < mutation.StageCount; stage++)
					{
						int before = ReadUsage(db, tx, character, mutation.Content, mutation.Period, mutation.Counter, stage);
						if (before > 0)
						{
							WriteUsage(db, tx, character, mutation.Content, mutation.Period, mutation.Counter, stage, 0);
							appliedCount++;
						}
						if (mutation.ApocalypseClearCounts != null && stage < mutation.ApocalypseClearCounts.Length)
						{
							int recordedClears = mutation.ApocalypseClearCounts[stage];
							int priorReset = ReadUsage(db, tx, character, mutation.Content, mutation.Period, "reward-reset", stage);
							if (recordedClears > priorReset)
							{
								WriteUsage(db, tx, character, mutation.Content, mutation.Period, "reward-reset", stage, recordedClears);
								appliedCount++;
							}
						}
					}
					break;
				}
				case EntryCountMutationKind.DecrementAnyStage:
				{
					int[] stages = mutation.Stages!;
					List<(string Content, int Stage, int Count)> rows = ReadUsageRowsByStages(db, tx, character, mutation.Period, mutation.Counter, stages);
					int left = mutation.Amount;
					foreach (var row in rows)
					{
						if (left <= 0)
						{
							break;
						}
						int take = Math.Min(row.Count, left);
						if (take > 0)
						{
							WriteUsage(db, tx, character, row.Content, mutation.Period, mutation.Counter, row.Stage, row.Count - take);
							left -= take;
							appliedCount++;
						}
					}
					break;
				}
				case EntryCountMutationKind.CreditCounter:
				{
					int spent = ReadUsage(db, tx, character, mutation.Content, mutation.Period, mutation.Counter, mutation.Stage);
					int credited = ReadUsage(db, tx, character, mutation.Content, mutation.Period, mutation.CreditCounter!, mutation.Stage);
					int recoverable = spent - credited;
					if (recoverable > 0)
					{
						int delta = mutation.Amount < 0 ? recoverable : Math.Min(recoverable, mutation.Amount);
						WriteUsage(db, tx, character, mutation.Content, mutation.Period, mutation.CreditCounter!, mutation.Stage, checked(credited + delta));
						appliedCount++;
					}
					break;
				}
				case EntryCountMutationKind.BorderlineEntryDecrement:
				{
					using (SqliteCommand ddlCmd = db.CreateCommand())
					{
						ddlCmd.Transaction = tx;
						ddlCmd.CommandText = Cn110BorderlineStore.Ddl;
						ddlCmd.ExecuteNonQuery();
					}
					int entriesUsed = 0;
					int rewardsUsed = 0;
					int syncLevel = 0;
					int syncSpent = 0;
					bool hasRow = false;
					using (SqliteCommand rdCmd = db.CreateCommand())
					{
						rdCmd.Transaction = tx;
						rdCmd.Parameters.AddWithValue("$a", account);
						rdCmd.Parameters.AddWithValue("$c", character);
						rdCmd.Parameters.AddWithValue("$w", mutation.Week);
						rdCmd.CommandText = "SELECT entries_used, rewards_used, sync_level, sync_spent FROM cn110_borderline_weekly WHERE account_id=$a AND character_id=$c AND week=$w";
						using SqliteDataReader rd = rdCmd.ExecuteReader();
						if (rd.Read())
						{
							hasRow = true;
							entriesUsed = rd.GetInt32(0);
							rewardsUsed = rd.GetInt32(1);
							syncLevel = rd.GetInt32(2);
							syncSpent = rd.GetInt32(3);
						}
					}
					if (hasRow && entriesUsed > 0)
					{
						int nextEntries = Math.Max(0, entriesUsed - mutation.Amount);
						using SqliteCommand updCmd = db.CreateCommand();
						updCmd.Transaction = tx;
						updCmd.Parameters.AddWithValue("$a", account);
						updCmd.Parameters.AddWithValue("$c", character);
						updCmd.Parameters.AddWithValue("$w", mutation.Week);
						updCmd.Parameters.AddWithValue("$next", nextEntries);
						updCmd.CommandText = "UPDATE cn110_borderline_weekly SET entries_used=$next WHERE account_id=$a AND character_id=$c AND week=$w";
						updCmd.ExecuteNonQuery();
						borderlineState = new Cn110BorderlineStore.WeeklyState(nextEntries, rewardsUsed, syncLevel, syncSpent);
						appliedCount++;
					}
					break;
				}
				default:
					throw new ArgumentOutOfRangeException(nameof(mutations), "Unknown entry-count mutation kind");
			}
		}

		if (appliedCount == 0)
		{
			return new EntryCountTicketUseResult(EntryCountTicketStatus.NoSpentCount, null);
		}

		using (SqliteCommand receiptCmd = db.CreateCommand())
		{
			receiptCmd.Transaction = tx;
			receiptCmd.Parameters.AddWithValue("$character", character);
			receiptCmd.Parameters.AddWithValue("$key", key);
			receiptCmd.Parameters.AddWithValue("$hash", requestHash);
			receiptCmd.Parameters.AddWithValue("$response", response);
			receiptCmd.CommandText = "INSERT INTO character_item_use(character_id,operation_key,request_hash,response) VALUES($character,$key,$hash,$response)";
			receiptCmd.ExecuteNonQuery();
		}

		SqliteAccountMaterialStore.Normalize(db, tx, account);
		if (Clock.GetUtcNow().ToUnixTimeSeconds() >= validUntil)
		{
			return new EntryCountTicketUseResult(EntryCountTicketStatus.Conflict, null);
		}

		tx.Commit();
		return new EntryCountTicketUseResult(EntryCountTicketStatus.Applied, response.ToArray(), borderlineState);
	}

	private static void ValidateEntryCountMutations(IReadOnlyList<EntryCountMutation> mutations)
	{
		foreach (EntryCountMutation m in mutations)
		{
			switch (m.Kind)
			{
				case EntryCountMutationKind.DecrementExact:
					if (string.IsNullOrWhiteSpace(m.Content) || m.Content.Length > 128
						|| string.IsNullOrWhiteSpace(m.Period) || m.Period.Length > 128
						|| string.IsNullOrWhiteSpace(m.Counter) || m.Counter.Length > 128
						|| m.Stage < -1 || m.Amount <= 0)
					{
						throw new ArgumentException("Invalid DecrementExact mutation");
					}
					break;
				case EntryCountMutationKind.ResetExact:
					if (string.IsNullOrWhiteSpace(m.Content) || m.Content.Length > 128
						|| string.IsNullOrWhiteSpace(m.Period) || m.Period.Length > 128
						|| string.IsNullOrWhiteSpace(m.Counter) || m.Counter.Length > 128
						|| m.Stage < -1)
					{
						throw new ArgumentException("Invalid ResetExact mutation");
					}
					break;
				case EntryCountMutationKind.ResetStages:
					if (string.IsNullOrWhiteSpace(m.Content) || m.Content.Length > 128
						|| string.IsNullOrWhiteSpace(m.Period) || m.Period.Length > 128
						|| string.IsNullOrWhiteSpace(m.Counter) || m.Counter.Length > 128
						|| m.StageCount <= 0 || m.StageCount > 32)
					{
						throw new ArgumentException("Invalid ResetStages mutation");
					}
					break;
				case EntryCountMutationKind.DecrementAnyStage:
					if (string.IsNullOrWhiteSpace(m.Period) || m.Period.Length > 128
						|| string.IsNullOrWhiteSpace(m.Counter) || m.Counter.Length > 128
						|| m.Stages == null || m.Stages.Length == 0 || m.Stages.Any(s => s < -1)
						|| m.Amount <= 0)
					{
						throw new ArgumentException("Invalid DecrementAnyStage mutation");
					}
					break;
				case EntryCountMutationKind.CreditCounter:
					if (string.IsNullOrWhiteSpace(m.Content) || m.Content.Length > 128
						|| string.IsNullOrWhiteSpace(m.Period) || m.Period.Length > 128
						|| string.IsNullOrWhiteSpace(m.Counter) || m.Counter.Length > 128
						|| string.IsNullOrWhiteSpace(m.CreditCounter) || m.CreditCounter.Length > 128
						|| m.Counter == m.CreditCounter
						|| m.Stage < -1
						|| (m.Amount <= 0 && m.Amount != -1))
					{
						throw new ArgumentException("Invalid CreditCounter mutation");
					}
					break;
				case EntryCountMutationKind.BorderlineEntryDecrement:
					if (m.Week <= 0 || m.Amount <= 0)
					{
						throw new ArgumentException("Invalid BorderlineEntryDecrement mutation");
					}
					break;
				default:
					throw new ArgumentException("Unknown entry-count mutation kind");
			}
		}
	}

	private static int ReadUsage(SqliteConnection db, SqliteTransaction tx, long character, string content, string period, string counter, int stage)
	{
		using SqliteCommand cmd = db.CreateCommand();
		cmd.Transaction = tx;
		cmd.Parameters.AddWithValue("$character", character);
		cmd.Parameters.AddWithValue("$content", content);
		cmd.Parameters.AddWithValue("$period", period);
		cmd.Parameters.AddWithValue("$counter", counter);
		cmd.Parameters.AddWithValue("$stage", stage);
		cmd.CommandText = "SELECT count FROM special_dungeon_usage WHERE character_id=$character AND content=$content AND period=$period AND counter=$counter AND stage=$stage";
		return Convert.ToInt32(cmd.ExecuteScalar() ?? 0);
	}

	private static void WriteUsage(SqliteConnection db, SqliteTransaction tx, long character, string content, string period, string counter, int stage, int count)
	{
		using SqliteCommand cmd = db.CreateCommand();
		cmd.Transaction = tx;
		cmd.Parameters.AddWithValue("$character", character);
		cmd.Parameters.AddWithValue("$content", content);
		cmd.Parameters.AddWithValue("$period", period);
		cmd.Parameters.AddWithValue("$counter", counter);
		cmd.Parameters.AddWithValue("$stage", stage);
		cmd.Parameters.AddWithValue("$count", count);
		cmd.CommandText = "INSERT INTO special_dungeon_usage(character_id,content,period,counter,stage,count) VALUES($character,$content,$period,$counter,$stage,$count) ON CONFLICT(character_id,content,period,counter,stage) DO UPDATE SET count=excluded.count";
		cmd.ExecuteNonQuery();
	}

	private static List<(string Content, int Stage, int Count)> ReadUsageRowsByStages(SqliteConnection db, SqliteTransaction tx, long character, string period, string counter, int[] stages)
	{
		int[] distinct = stages.Distinct().ToArray();
		using SqliteCommand cmd = db.CreateCommand();
		cmd.Transaction = tx;
		string[] names = new string[distinct.Length];
		for (int i = 0; i < distinct.Length; i++)
		{
			names[i] = "$s" + i;
			cmd.Parameters.AddWithValue(names[i], distinct[i]);
		}
		cmd.Parameters.AddWithValue("$character", character);
		cmd.Parameters.AddWithValue("$period", period);
		cmd.Parameters.AddWithValue("$counter", counter);
		cmd.CommandText = $"""
			SELECT content, stage, count
			FROM special_dungeon_usage
			WHERE character_id=$character
			  AND period=$period
			  AND counter=$counter
			  AND stage IN ({string.Join(",", names)})
			  AND count > 0
			ORDER BY count DESC, stage ASC, content ASC
			""";
		List<(string Content, int Stage, int Count)> rows = new();
		using SqliteDataReader rd = cmd.ExecuteReader();
		while (rd.Read())
		{
			rows.Add((rd.GetString(0), rd.GetInt32(1), rd.GetInt32(2)));
		}
		return rows;
	}
}
