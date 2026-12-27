using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115ConquestEntrySync
{
	// Shared 115 Conquest weekly reward pool (2/2 across 115 conquest dungeons).
	// Verified against Script.pvf (moonlake.cos -> 100004137, templeofdeath.cos -> 100004134, list/dungeon.lst).
	public static readonly int[] SharedConquestRewardDungeons =
	[
		100004137, // 沉月湖 (2F_100004137)
		100004131, // 蔚蓝号 (AzureMain)
		100004134, // 幽冥之女神殿 (Silent_Sanctuary)
		100004520, // 噩梦循环 (螺旋王座)
		100004521, // 噩梦循环 (沉月湖)
		100005013, // 星座灵龟大书库 (GrandConstellationTurtleLibrary)
		100003630, // 叛教者城堡 (CastleoftheApostate)
		100005214  // 最后的试炼 / 仰星天阶 (4F_Soladium)
	];

	// Verified against DNF(1).exe sub_1408d66a0 (+0x320) & live official N1726 capture (DiregieSundry1726Hex):
	// N1726 List 1 carries remaining weekly REWARD count ("总计奖励次数", 2/2) for 115 Conquest/Advance dungeons,
	// whereas "每周进入次数" (1/1) is carried by Op2 Mode 1 Modifiers (sub_1438ef080 L384-395) & live N537 (sub_144fef310 -> char+0x10478).
	private static readonly HashSet<int> N1726SharedRewardDungeons =
	[
		100003630, // 叛教者城堡
		100004131, // 蔚蓝号
		100004134, // 幽冥之女神殿
		100004137, // 沉月湖
		100004193,
		100004194,
		100004520, // 噩梦循环 (螺旋王座)
		100004521, // 噩梦循环 (沉月湖)
		100005013, // 星座灵龟大书库
		100005214  // 最后的试炼
	];

	public const ushort EntryCountNotification = AsrahanPreCn115.EntryCountsOpcode; // 537 (0x0219)

	public const int DefaultSharedWeeklyRewardLimit = 2;

	private readonly PvfDungeonIncountCatalog catalog;
	private readonly SqliteSpecialDungeonStore store;
	private readonly TimeSpan offset;
	private readonly TimeSpan reset;
	private readonly IProtocolLog log;

	public Cn115GmDropRules? GmDrops { get; set; }

	public TimeProvider Clock { get; set; } = TimeProvider.System;

	public PvfDungeonIncountCatalog Catalog => catalog;

	public Cn115ConquestEntrySync(
		PvfDungeonIncountCatalog catalog,
		SqliteSpecialDungeonStore store,
		Cn115FatigueOptions fatigueClock,
		IProtocolLog log)
	{
		this.catalog = catalog;
		this.store = store;
		this.log = log;
		offset = TimeSpan.FromMinutes(fatigueClock.UtcOffsetMinutes);
		reset = TimeSpan.FromHours(fatigueClock.ResetHour);
	}

	private DungeonAccessSettings Access => GmDrops?.Access ?? new DungeonAccessSettings();

	public string PeriodFor(int dungeon, DateTimeOffset now)
	{
		if (catalog.Find(dungeon) is { } entry)
		{
			return PvfDungeonIncountCatalog.Period(entry, now, offset, reset);
		}
		PvfDungeonIncountCatalog.Entry fallback = new([dungeon], 1, 1, catalog.DefaultWeeklyResetDay);
		return PvfDungeonIncountCatalog.Period(fallback, now, offset, reset);
	}

	public string WeeklyPeriod(DateTimeOffset now)
	{
		PvfDungeonIncountCatalog.Entry week = new([0], 1, 1, catalog.DefaultWeeklyResetDay);
		return PvfDungeonIncountCatalog.Period(week, now, offset, reset);
	}

	public int RemainingEntries(long account, long character, int dungeon, DateTimeOffset now)
	{
		if (catalog.Find(dungeon) is not { } entry)
		{
			return 0;
		}
		int nativeLimit = Math.Clamp(entry.ActiveLimit, 0, byte.MaxValue);
		if (nativeLimit <= 0)
		{
			return 0;
		}
		bool waived = entry.IsWeekly ? Access.IgnoreWeeklyEntryLimits : Access.IgnoreDailyEntryLimits;
		if (waived)
		{
			return nativeLimit;
		}
		string period = PvfDungeonIncountCatalog.Period(entry, now, offset, reset);
		int used = store.UsageByStages(account, character, period, "entry", entry.Dungeons);
		return Math.Max(0, nativeLimit - used);
	}

	public int RemainingSharedRewards(long account, long character, DateTimeOffset now, int limit = DefaultSharedWeeklyRewardLimit)
	{
		if (Access.IgnoreRewardLimits)
		{
			return Math.Max(1, limit);
		}
		string week = WeeklyPeriod(now);
		int used = store.UsageByStages(account, character, week, "reward", SharedConquestRewardDungeons);
		return Math.Max(0, limit - used);
	}

	public (IReadOnlyList<ConquestRewardCn115.Remaining> First, IReadOnlyList<ConquestRewardCn115.Remaining> Second) BuildSnapshot(
		long account,
		long character,
		DateTimeOffset now)
	{
		DungeonAccessSettings access = Access;
		List<ConquestRewardCn115.Remaining> first = new(catalog.ByDungeon.Count);
		List<ConquestRewardCn115.Remaining> second = new();
		HashSet<uint> seenFirst = new();
		HashSet<uint> seenSecond = new();
		Dictionary<(bool Weekly, int ResetDay), string> periodCache = new();
		byte sharedRewardsRemaining = (byte)Math.Clamp(RemainingSharedRewards(account, character, now), 0, byte.MaxValue);

		foreach (PvfDungeonIncountCatalog.Entry entry in catalog.Entries)
		{
			int nativeLimit = Math.Clamp(entry.ActiveLimit, 0, byte.MaxValue);
			if (nativeLimit <= 0)
			{
				continue;
			}
			bool waived = entry.IsWeekly ? access.IgnoreWeeklyEntryLimits : access.IgnoreDailyEntryLimits;
			int used = 0;
			if (!waived)
			{
				var key = (entry.IsWeekly, entry.ResetDay);
				if (!periodCache.TryGetValue(key, out string? period))
				{
					period = PvfDungeonIncountCatalog.Period(entry, now, offset, reset);
					periodCache[key] = period;
				}
				used = store.UsageByStages(account, character, period, "entry", entry.Dungeons);
			}
			byte remaining = waived
				? (byte)nativeLimit
				: (byte)Math.Clamp(nativeLimit - used, 0, byte.MaxValue);

			foreach (int dgn in entry.Dungeons)
			{
				uint id = checked((uint)dgn);
				if (seenFirst.Add(id))
				{
					byte rewardCount = N1726SharedRewardDungeons.Contains(dgn) ? sharedRewardsRemaining : remaining;
					first.Add(new ConquestRewardCn115.Remaining(id, rewardCount));
				}
				// Client FUN_1450edb10 checks FUN_144977500 (List 2) < 1 to determine weekly guide availability.
				if (!waived && entry.IsWeekly && remaining == 0 && seenSecond.Add(id))
				{
					second.Add(new ConquestRewardCn115.Remaining(id, (byte)Math.Clamp(used, 1, byte.MaxValue)));
				}
			}
		}

		return (first, second);
	}

	public byte[][] BuildTownStatsIncountRows(long account, long character, DateTimeOffset? at = null)
	{
		DateTimeOffset now = at ?? Clock.GetUtcNow();
		DungeonAccessSettings access = Access;
		List<byte[]> rows = new(catalog.ByDungeon.Count);
		HashSet<int> seen = new();
		Dictionary<(bool Weekly, int ResetDay), string> periodCache = new();

		foreach (PvfDungeonIncountCatalog.Entry entry in catalog.Entries)
		{
			int nativeLimit = Math.Clamp(entry.ActiveLimit, 0, byte.MaxValue);
			if (nativeLimit <= 0)
			{
				continue;
			}
			bool waived = entry.IsWeekly ? access.IgnoreWeeklyEntryLimits : access.IgnoreDailyEntryLimits;
			int used = 0;
			if (!waived)
			{
				var key = (entry.IsWeekly, entry.ResetDay);
				if (!periodCache.TryGetValue(key, out string? period))
				{
					period = PvfDungeonIncountCatalog.Period(entry, now, offset, reset);
					periodCache[key] = period;
				}
				used = store.UsageByStages(account, character, period, "entry", entry.Dungeons);
			}
			byte usedByte = waived ? (byte)0 : (byte)Math.Clamp(used, 0, byte.MaxValue);
			byte remByte = waived ? (byte)nativeLimit : (byte)Math.Clamp(nativeLimit - used, 0, byte.MaxValue);

			foreach (int dgn in entry.Dungeons)
			{
				if (!seen.Add(dgn) || rows.Count >= byte.MaxValue)
				{
					continue;
				}
				// Verified against DNF(1).exe sub_1438ef080 lines 384-395:
				// [0..3]=u32 dungeonId, [4]=u8 dailyUsed, [5]=u8 dailyRem (sub_14559cb60),
				// [6]=u8 weeklyUsed, [7]=u8 weeklyRem (sub_14559cb90 -> char+0x10478).
				byte[] row = new byte[8];
				BinaryPrimitives.WriteInt32LittleEndian(row, dgn);
				if (entry.IsWeekly)
				{
					row[6] = usedByte;
					row[7] = remByte;
				}
				else
				{
					row[4] = usedByte;
					row[5] = remByte;
				}
				rows.Add(row);
			}
		}

		return rows.ToArray();
	}

	public static byte[] EncodeEntryCount537(int dungeon, byte dailyRemaining, byte weeklyRemaining)
	{
		byte[] raw = new byte[6];
		BinaryPrimitives.WriteInt32LittleEndian(raw, dungeon);
		raw[4] = dailyRemaining;
		raw[5] = weeklyRemaining;
		return SkillLearningCn115.Pad(raw, 8);
	}

	public byte[] EncodePadded(long account, long character, DateTimeOffset now, out int firstCount, out int secondCount)
	{
		var (first, second) = BuildSnapshot(account, character, now);
		firstCount = first.Count;
		secondCount = second.Count;
		byte[] raw = ConquestRewardCn115.Encode(first, second);
		return SkillLearningCn115.Pad(raw, 8);
	}

	public async Task SendAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
	{
		if (connection.Session.AccountId != character.AccountId ||
			connection.Session.SelectedCharacterId != character.Id ||
			connection.Cn115KeyMaterial is not { Length: 334 } keys)
		{
			return;
		}
		DateTimeOffset now = Clock.GetUtcNow();
		byte[] body = EncodePadded(character.AccountId, character.Id, now, out int firstCount, out int secondCount);
		byte[] packet = GamePacketCn115.Seal(0, ConquestRewardCn115.Notification, Cn115PacketCipher.Transform(keys, ConquestRewardCn115.Notification, body, encrypt: true));
		await connection.Sink.SendAsync(packet, "CN115 conquest weekly reward counters (N1726)", ct).ConfigureAwait(false);

		// Also push N537 (0x0219 -> DNF(1).exe sub_144fef310 -> char+0x10478) so "每周进入次数" stays in sync
		// across login, channel handoff, post-clear decrement, and live GM limit toggles.
		byte[][] rows = BuildTownStatsIncountRows(character.AccountId, character.Id, now);
		foreach (byte[] row in rows)
		{
			int dgn = BinaryPrimitives.ReadInt32LittleEndian(row);
			byte[] n537 = EncodeEntryCount537(dgn, row[5], row[7]);
			byte[] n537Frame = GamePacketCn115.Seal(0, EntryCountNotification, Cn115PacketCipher.Transform(keys, EntryCountNotification, n537, encrypt: true));
			await connection.Sink.SendAsync(n537Frame, $"CN115 dungeon entry count (N537 dgn={dgn})", ct).ConfigureAwait(false);
		}
		log.Write(ProtocolLogLevel.Info, "CONQUEST", $"Sent N1726+N537 character={character.Id} entries={firstCount} n537={rows.Length} exhausted={secondCount} sharedRewards={RemainingSharedRewards(character.AccountId, character.Id, now)} waiveWeekly={Access.IgnoreWeeklyEntryLimits}", connection.ConnectionId);
	}

	public async Task RecordClearAndRefreshAsync(
		GameConnectionState connection,
		CharacterRecord character,
		string content,
		int incountDungeon,
		bool incrementEntry,
		CancellationToken ct)
	{
		if (incrementEntry && catalog.Find(incountDungeon) is { } entry)
		{
			DateTimeOffset now = Clock.GetUtcNow();
			string period = PvfDungeonIncountCatalog.Period(entry, now, offset, reset);
			store.IncrementUsage(character.AccountId, character.Id, content, period, "entry", incountDungeon, 1);
		}
		await SendAsync(connection, character, ct).ConfigureAwait(false);
	}
}
