using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

/*
 * ============================================================================
 * 称号簿成就 → 称号发放
 * ============================================================================
 * 定义从哪来（PVF 实读，不是猜）：
 *   · etc/titlebook.etc 的 [title collection info] 每格是
 *       `index slotType questId n itemId…`（slotType 0 = 该格开启，-1 = 未开启）
 *     ⇒ 「哪个收集任务解锁哪个称号」写在 PVF 里。旧解析读出了 questId 又 `_ = questId` 丢掉，
 *       所以「完成发称号」之前根本无从下手（见 PvfTitleCollectionCatalog.Flush）。
 *   · 收集任务本体 n_quest/Title/titlebook_*.qst（list/quest.lst 有 id→路径，
 *     PvfContentStore.FindQuest(questId) 能直接取 Sections）。实测出现的 [type]：
 *       [clear quest]           int data = 前置任务 id（例：6501 → 4303）
 *       [seeking]               int data = (itemId, count)…（例：8918 → 6 件 100331805..810）
 *                               6580 的7463/7464均为真实PVF消耗品，目标各1000；
 *                               所以核对前要先确认 id 真是物品，否则按「不可核对」跳过
 *       [use item] / [pvp quest] / [condition under clear] / [raid phase clear]
 *                               —— 没有可精确关联当前角色的持久计数器，**不据此发放**
 *     [level] 第一格 = 该收集任务的最低角色等级（10000 表示不限）。
 *
 * 条件怎么核对（只认服务端存档）：
 *   · 任务：character_finished_quest（SqliteCharacterStore.CompletedQuests）
 *   · 等级：character.level（CharacterRecord.Level）
 *   · 物品（[seeking]）：优先采用普通背包与共享材料投影的一致数量快照，不汇总任意space。
 *   · 觉醒：只接受 PVF `[int data]` 明确给出的 1..3 阶段；空阶段不作推断。
 *   · `[level up]` 目标等级使用 PVF 单一 `[int data]`，不把 `[level]=10000` 误作目标等级。
 *   · 含 `[hardcore mode only]` / `[hardcore mode disable]` 的条目 fail-closed，因为 CharacterRecord 没有角色模式字段。
 *
 * 幂等：
 *   · 拥有判定走称号簿快照（cn115_character_title_book），已拥有直接跳过；
 *   · 写入只经 Cn115TitleBook.Grant → store.Grant（INSERT … ON CONFLICT DO NOTHING），
 *     所以「同一称号再次上报」既不会发第二份，也不会把 obtained_at 改掉。
 *
 * 触发点（两处，都是既有链路）：
 *   1. 登录：Cn115TitleSync 的后台任务在现有 344/346 列表装载前跑一次幂等全量核对（覆盖离线期间已持久化的事实）；
 *   2. 交任务：Cn115QuestFinishHandler 成交后按「这次完成的任务 id」定向核对一次
 *      （[clear quest] 的收集任务以它为前提，所以能即时发放）。
 *
 * Report/发放本身不新增 S2C；登录同步随后使用现有 344/346 路径投影已提交的 canonical rows。
 * ============================================================================
 */

/// <summary>一次核对的结果统计。用于日志与自测，不是协议结构。</summary>
public sealed record TitleGrantReportCn115(
	int Examined,
	int Granted,
	int AlreadyOwned,
	int LockedLevel,
	int LockedItems,
	int Unverifiable)
{
	public bool Changed => Granted > 0;

	/// <summary>Entries whose canonical grant failed after earlier entries committed.</summary>
	public int Failed { get; init; }
	public bool Partial => Failed != 0 && Granted != 0;
	public IReadOnlyList<(int QuestId, int ItemId, string Error)> FailedEntries { get; init; }
		= Array.Empty<(int QuestId, int ItemId, string Error)>();

	/// <summary>Exact PVF coordinates whose new canonical item transaction committed in this pass.</summary>
	public IReadOnlyList<TitleCollectionEntryCn115> GrantedEntries { get; init; } = Array.Empty<TitleCollectionEntryCn115>();

	/// <summary>Targeted committed/owned entries, retained on replay so a failed transport can recover.</summary>
	public IReadOnlyList<TitleCollectionEntryCn115> AffectedEntries { get; init; } = Array.Empty<TitleCollectionEntryCn115>();
}

/// <summary>
/// 一条收集任务的可核对条件。<see cref="Type"/> 为 null = 该任务 PVF 里取不到（不可核对）。
/// </summary>
public sealed record TitleQuestRequirementCn115(
	string? Type,
	int Level,
	int[] Data,
	bool HardcoreOnly = false,
	bool HardcoreDisabled = false)
{
	/// <summary>PVF [int data] parameters. Data remains the compatible positional property.</summary>
	public int[] IntData => Data;

	/// <summary>PVF [check count] values, kept separate from condition parameters.</summary>
	public int[] CheckCounts { get; init; } = Array.Empty<int>();

	/// <summary>The fixed client initializes remaining count from the first value, or 1 when empty.</summary>
	public int CheckCount => CheckCounts.Length == 0 ? 1 : CheckCounts[0];

	public static readonly TitleQuestRequirementCn115 Missing = new(null, 0, Array.Empty<int>());
}

/// <summary>
/// 称号簿成就发放器。线程安全（缓存 + 只读目录），可被登录任务与交任务处理器同时调用。
/// </summary>
public sealed class Cn115TitleAchievements(
	PvfTitleCollectionCatalog catalog,
	PvfContentStore quests,
	ICharacterStore characters,
	Cn115TitleBook book,
	IProtocolLog log,
	Func<long, long, IReadOnlyList<uint>>? completedQuests = null,
	Func<long, long, IReadOnlyList<uint>>? carriedItems = null)
{
	/// <summary>
	/// cn115_character_title_book.source 的发放来源基址：source = 基址 + 收集任务 id。
	/// 与既有 0（背包同步）/13（装备槽补写）区分开，事后能一眼看出这个称号是哪个任务发的。
	/// </summary>
	public const long AchievementSourceBase = 1_000_000L;

	/// <summary>[level] 里 ≥ 该值视为「不限等级」（实测 10000）。</summary>
	private const int UnlimitedLevel = 255;

	private readonly ConcurrentDictionary<int, TitleQuestRequirementCn115> cache = new();

	private readonly ConcurrentDictionary<long, long> lastFullPass = new();

	/// <summary>
	/// Authoritative ordinary-inventory quantities. A null value marks an invalid or
	/// pending-normalization item; absence means zero. Legacy constructor callers remain compatible.
	/// </summary>
	public Func<long, long, IReadOnlyDictionary<uint, ulong?>>? CarriedItemQuantities { get; init; }

	/// <summary>source 字段的编码（供对账/日志复算）。</summary>
	public static long SourceOf(int questId)
	{
		return AchievementSourceBase + questId;
	}

	/// <summary>目录里可发放的条目数（= etc/titlebook.etc 中 questId&gt;0 且 itemId&gt;0 的格）。</summary>
	public int EntryCount => catalog.Entries.Count;

	/// <summary>只记日志的显式旁路；生产登录现走幂等 Report。</summary>
	public TitleGrantReportCn115 AuditOnly(long account, long character, long? connectionId = null)
	{
		log?.Write(ProtocolLogLevel.Info, "TITLE-ACHIEVEMENT", $"character={character} login: skip title grant (first-completion only)", connectionId);
		return new TitleGrantReportCn115(0, 0, 0, 0, 0, 0);
	}

	public TitleGrantReportCn115 Report(long account, long character, long? connectionId = null, int minIntervalSeconds = 0)
	{
		if (account <= 0 || character <= 0 || catalog.Entries.Count == 0)
		{
			return new TitleGrantReportCn115(0, 0, 0, 0, 0, 0);
		}
		if (minIntervalSeconds > 0)
		{
			long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
			if (lastFullPass.TryGetValue(character, out long last) && now - last < minIntervalSeconds)
			{
				return new TitleGrantReportCn115(0, 0, 0, 0, 0, 0);
			}
			lastFullPass[character] = now;
		}
		return Evaluate(account, character, onlyQuest: null, connectionId);
	}

	/// <summary>
	/// 定向核对：只处理「收集任务本身就是 <paramref name="finishedQuest"/>」或
	/// 「收集任务的前置 [clear quest] 列表里含它」的条目，以及该事务可能改变的
	/// 持久等级、觉醒及背包数量条件。交任务已提交后调用，不采用客户端事件字段。
	/// </summary>
	public TitleGrantReportCn115 ReportAfterQuest(long account, long character, int finishedQuest, long? connectionId = null)
	{
		if (account <= 0 || character <= 0 || finishedQuest <= 0 || catalog.Entries.Count == 0)
		{
			return new TitleGrantReportCn115(0, 0, 0, 0, 0, 0);
		}
		return Evaluate(account, character, finishedQuest, connectionId);
	}

	/// <summary>After an inventory transaction commits, reconcile only PVF seeking conditions.</summary>
	public TitleGrantReportCn115 ReportAfterInventoryChange(long account, long character, long? connectionId = null)
	{
		if (account <= 0 || character <= 0 || catalog.Entries.Count == 0)
			return new TitleGrantReportCn115(0, 0, 0, 0, 0, 0);
		return Evaluate(account, character, onlyQuest: null, connectionId, inventoryOnly: true);
	}

	private TitleGrantReportCn115 Evaluate(long account, long character, int? onlyQuest, long? connectionId, bool inventoryOnly = false)
	{
		Cn115TitleCollectWiring.RestoreTitleCatalogMappings(log);
		CharacterRecord? record = characters.Find(account, character);
		if (record is null)
		{
			return new TitleGrantReportCn115(0, 0, 0, 0, 0, 0);
		}
		TitleBookViewCn115 view = book.Book(character);
		HashSet<int> owned = view.Owned.Select(static entry => entry.ItemId).ToHashSet();
		HashSet<uint>? finished = null;
		Dictionary<uint, int>? carried = null;
		IReadOnlyDictionary<uint, ulong?>? quantities = null;
		int examined = 0;
		int granted = 0;
		int already = 0;
		int lockedLevel = 0;
		int lockedItems = 0;
		int unverifiable = 0;
		List<TitleCollectionEntryCn115> grantedEntries = new();
		List<TitleCollectionEntryCn115> affectedEntries = new();
		List<(int QuestId, int ItemId, string Error)> failedEntries = new();
		foreach (TitleCollectionEntryCn115 entry in catalog.Entries)
		{
			if (inventoryOnly && Requirement(entry.QuestId).Type != "[seeking]")
				continue;
			if (onlyQuest is int target)
			{
				// 定向核对：条目自身的收集任务命中，或它的前置任务列表命中（[clear quest]）。
				// 后者必须读一次 PVF 条件；读不到就不参与本次定向（全量核对时还会再判一次）。
				if (entry.QuestId != target)
				{
					TitleQuestRequirementCn115 probe = Requirement(entry.QuestId);
					bool committedStateCondition = probe.Type is "[level up]" or "[awakening]" or "[seeking]";
					bool questDependency = probe.Type == "[clear quest]" && probe.Data.Contains(target);
					if (!committedStateCondition && !questDependency)
					{
						continue;
					}
				}
			}
			examined++;
			if (owned.Contains(entry.ItemId))
			{
				already++;
				affectedEntries.Add(entry);
				continue;
			}
			TitleQuestRequirementCn115 requirement = Requirement(entry.QuestId);
			if (requirement.Type is null || requirement.HardcoreOnly || requirement.HardcoreDisabled)
			{
				unverifiable++;
				continue;
			}
			if (requirement.Level is > 0 and < UnlimitedLevel && record.Level < requirement.Level)
			{
				lockedLevel++;
				continue;
			}
			finished ??= LoadFinished(account, character);
			Verdict verdict = Verify(requirement, finished, ref carried, ref quantities, account, character, record);
			if (verdict == Verdict.LockedItems)
			{
				lockedItems++;
				continue;
			}
			if (verdict == Verdict.LockedLevel)
			{
				lockedLevel++;
				continue;
			}
			if (verdict != Verdict.Satisfied)
			{
				unverifiable++;
				continue;
			}
			try
			{
				using ITitleCollectionSlotReservation? reservation = catalog.TryReserve((uint)entry.ItemId);
				if (reservation is null || reservation.Category != entry.Category || reservation.Index != entry.Index)
				{
					unverifiable++;
					log.Write(ProtocolLogLevel.Warn, "TITLE-ACHIEVEMENT",
						$"character={character} quest={entry.QuestId} item={entry.ItemId} -> PVF title slot unavailable or inconsistent ({entry.Category},{entry.Index})",
						connectionId);
					continue;
				}
				TitleBookOutcome outcome = book.Grant(account, character, entry.ItemId, SourceOf(entry.QuestId), reservation);
			if (outcome.Status == TitleBookStatus.Applied && outcome.Reason is null)
			{
				granted++;
				owned.Add(entry.ItemId);
				grantedEntries.Add(entry);
				affectedEntries.Add(entry);
				log.Write(
					ProtocolLogLevel.Info,
					"TITLE-ACHIEVEMENT",
					$"character={character} quest={entry.QuestId} item={entry.ItemId} category={entry.Category} index={entry.Index} type={requirement.Type} level={requirement.Level} -> granted",
					connectionId);
			}
			else if (outcome.Status == TitleBookStatus.Applied)
			{
				// 竞态：核对到写入之间别处已经发过（或 Grant 命中 ON CONFLICT）。
				already++;
				affectedEntries.Add(entry);
			}
			else
			{
				unverifiable++;
				log.Write(
					ProtocolLogLevel.Warn,
					"TITLE-ACHIEVEMENT",
					$"character={character} quest={entry.QuestId} item={entry.ItemId} -> grant refused {outcome.Status} {outcome.Reason}",
					connectionId);
			}
			}
			catch (Exception ex) when (ex is not OperationCanceledException)
			{
				failedEntries.Add((entry.QuestId, entry.ItemId, ex.GetType().Name + ": " + ex.Message));
				log.Write(ProtocolLogLevel.Warn, "TITLE-ACHIEVEMENT",
					$"character={character} quest={entry.QuestId} item={entry.ItemId} -> grant exception {ex.GetType().Name}: {ex.Message}", connectionId);
			}
		}
		TitleGrantReportCn115 report = new(examined, granted, already, lockedLevel, lockedItems, unverifiable)
		{
			GrantedEntries = grantedEntries.ToArray(),
			AffectedEntries = affectedEntries.ToArray(),
			Failed = failedEntries.Count,
			FailedEntries = failedEntries.ToArray()
		};
		if (examined > 0)
		{
			log.Write(
				ProtocolLogLevel.Info,
				"TITLE-ACHIEVEMENT",
				$"character={character} pass={(inventoryOnly ? "inventory" : onlyQuest is null ? "login" : "quest:" + onlyQuest)} examined={examined} granted={granted} owned={already} failed={failedEntries.Count} lockedLevel={lockedLevel} lockedItems={lockedItems} unverifiable={unverifiable}",
				connectionId);
		}
		return report;
	}

	private enum Verdict
	{
		Satisfied,
		LockedItems,
		LockedLevel,
		Unverifiable
	}

	private Verdict Verify(
		TitleQuestRequirementCn115 requirement,
		HashSet<uint> finished,
		ref Dictionary<uint, int>? carried,
		ref IReadOnlyDictionary<uint, ulong?>? quantities,
		long account,
		long character,
		CharacterRecord record)
	{
		switch (requirement.Type)
		{
			case "[level up]":
				// PVF title entries encode the exact level target in one int-data cell
				// (the pinned title-book set uses 200). CharacterRecord.Level is the
				// persisted result of the server's experience/level transactions.
				if (requirement.Data.Length != 1 || requirement.Data[0] is < 1 or > byte.MaxValue)
				{
					return Verdict.Unverifiable;
				}
				return record.Level >= requirement.Data[0] ? Verdict.Satisfied : Verdict.LockedLevel;
			case "[awakening]":
				// Only explicit PVF stages are verifiable. An empty int-data row has no
				// stage discriminator and must not be guessed as "any awakening".
				if (requirement.Data.Length != 1 || requirement.Data[0] is < 1 or > 3)
				{
					return Verdict.Unverifiable;
				}
				return record.Awakening >= requirement.Data[0] ? Verdict.Satisfied : Verdict.Unverifiable;
			case "[clear quest]":
				if (requirement.Data.Length == 0 || requirement.Data.Any(static id => id <= 0))
				{
					return Verdict.Unverifiable;
				}
				return requirement.Data.All(id => finished.Contains((uint)id)) ? Verdict.Satisfied : Verdict.Unverifiable;
			case "[seeking]":
				if (requirement.Data.Length < 2 || requirement.Data.Length % 2 != 0)
				{
					return Verdict.Unverifiable;
				}
				if (CarriedItemQuantities is not null)
				{
					try
					{
						quantities ??= CarriedItemQuantities(account, character)
							?? throw new InvalidOperationException("Title inventory quantity snapshot missing");
					}
					catch (Exception ex) when (ex is not OperationCanceledException)
					{
						log.Write(ProtocolLogLevel.Warn, "TITLE-ACHIEVEMENT",
							$"character={character} inventory quantity snapshot failed: {ex.GetType().Name}: {ex.Message}", null);
						return Verdict.Unverifiable;
					}
				}
				else
				{
					carried ??= LoadCarried(account, character);
				}
				for (int i = 0; i + 1 < requirement.Data.Length; i += 2)
				{
					int item = requirement.Data[i];
					int count = requirement.Data[i + 1];
					if (item <= 0 || count <= 0)
					{
						return Verdict.Unverifiable;
					}
					if (quantities is not null)
					{
						if (!Cn115TitleItemQuantities.Supports(quests.FindStackable(item)))
							return Verdict.Unverifiable;
						ulong? amount = quantities.TryGetValue((uint)item, out ulong? quantity) ? quantity : 0UL;
						if (!amount.HasValue)
							return Verdict.Unverifiable;
						if (amount.Value < (ulong)count)
							return Verdict.LockedItems;
						continue;
					}
					// Retain the old constructor's instance-count behavior for existing callers.
					// Production wiring uses the quantity snapshot above, including real PVF targets of5000.
					if (!IsItem(item) || count > 1000)
					{
						return Verdict.Unverifiable;
					}
					if (!carried!.TryGetValue((uint)item, out int have) || have < count)
					{
						return Verdict.LockedItems;
					}
				}
				return Verdict.Satisfied;
			default:
				// [use item] / [pvp quest] / [condition under clear] / [raid phase clear] …
				// 存档里没有对应计数器（PvP 战绩、道具使用次数、团本阶段），不据此发放。
				return Verdict.Unverifiable;
		}
	}

	/// <summary>
	/// 这一格真的是物品吗？负selector或未知定义不能当作物品ID，
	/// 只有 PVF 里能解释成装备/消耗品的 id 才允许拿去和背包核对。
	/// </summary>
	private bool IsItem(int itemId)
	{
		try
		{
			return quests.FindEquipment(itemId) is not null || quests.FindStackable(itemId) is not null;
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			return false;
		}
	}

	private HashSet<uint> LoadFinished(long account, long character)
	{
		if (completedQuests is null)
		{
			return new HashSet<uint>();
		}
		try
		{
			return completedQuests(account, character).ToHashSet();
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			log.Write(
				ProtocolLogLevel.Warn,
				"TITLE-ACHIEVEMENT",
				$"character={character} finished-quest lookup failed: {ex.GetType().Name}: {ex.Message}",
				null);
			return new HashSet<uint>();
		}
	}

	private Dictionary<uint, int> LoadCarried(long account, long character)
	{
		Dictionary<uint, int> counts = new();
		if (carriedItems is null)
		{
			return counts;
		}
		try
		{
			foreach (uint item in carriedItems(account, character))
			{
				counts[item] = counts.TryGetValue(item, out int have) ? have + 1 : 1;
			}
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			log.Write(
				ProtocolLogLevel.Warn,
				"TITLE-ACHIEVEMENT",
				$"character={character} carried-item lookup failed: {ex.GetType().Name}: {ex.Message}",
				null);
			counts.Clear();
		}
		return counts;
	}

	/// <summary>
	/// 收集任务条件（PVF 解析 + 进程内缓存）。索引在 <see cref="PvfContentStore.FindQuest"/> 上，
	/// 取不到（list/quest.lst 没有这个 id，或 Sections 形状不认识）就返回 <see cref="TitleQuestRequirementCn115.Missing"/>，
	/// 调用方按「不可核对」处理，绝不按名称相似去猜条件。
	/// </summary>
	private TitleQuestRequirementCn115 Requirement(int questId)
	{
		return cache.GetOrAdd(questId, Build);
	}

	private TitleQuestRequirementCn115 Build(int questId)
	{
		PvfContentRecord? record;
		try
		{
			record = quests.FindQuest(questId);
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			log.Write(ProtocolLogLevel.Warn, "TITLE-ACHIEVEMENT", $"quest={questId} lookup failed: {ex.GetType().Name}: {ex.Message}", null);
			return TitleQuestRequirementCn115.Missing;
		}
		if (record is null)
		{
			return TitleQuestRequirementCn115.Missing;
		}
		string? type = FirstString(record.Sections, "[type]");
		int level = FirstInt(record.Sections, "[level]");
		int[] data = Ints(record.Sections, "[int data]");
		return new TitleQuestRequirementCn115(
			type,
			level,
			data,
			HasSection(record.Sections, "[hardcore mode only]"),
			HasSection(record.Sections, "[hardcore mode disable]"))
		{
			CheckCounts = Ints(record.Sections, "[check count]")
		};
	}

	private static bool HasSection(JsonElement sections, string name)
	{
		return sections.ValueKind == JsonValueKind.Object
			&& sections.TryGetProperty(name, out JsonElement value)
			&& value.ValueKind == JsonValueKind.Array;
	}

	private static string? FirstString(JsonElement sections, string name)
	{
		if (sections.ValueKind != JsonValueKind.Object
			|| !sections.TryGetProperty(name, out JsonElement rows)
			|| rows.ValueKind != JsonValueKind.Array
			|| rows.GetArrayLength() == 0
			|| rows[0].ValueKind != JsonValueKind.Array
			|| rows[0].GetArrayLength() == 0)
		{
			return null;
		}
		JsonElement value = rows[0][0];
		return value.ValueKind == JsonValueKind.String ? value.GetString()?.Trim().ToLowerInvariant() : null;
	}

	private static int FirstInt(JsonElement sections, string name)
	{
		if (sections.ValueKind != JsonValueKind.Object
			|| !sections.TryGetProperty(name, out JsonElement rows)
			|| rows.ValueKind != JsonValueKind.Array
			|| rows.GetArrayLength() == 0
			|| rows[0].ValueKind != JsonValueKind.Array
			|| rows[0].GetArrayLength() == 0)
		{
			return 0;
		}
		JsonElement value = rows[0][0];
		return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int parsed) ? parsed : 0;
	}

	private static int[] Ints(JsonElement sections, string name)
	{
		if (sections.ValueKind != JsonValueKind.Object
			|| !sections.TryGetProperty(name, out JsonElement rows)
			|| rows.ValueKind != JsonValueKind.Array)
		{
			return Array.Empty<int>();
		}
		List<int> values = new();
		foreach (JsonElement row in rows.EnumerateArray())
		{
			if (row.ValueKind != JsonValueKind.Array)
			{
				continue;
			}
			foreach (JsonElement cell in row.EnumerateArray())
			{
				if (cell.ValueKind == JsonValueKind.Number && cell.TryGetInt32(out int parsed))
				{
					values.Add(parsed);
				}
			}
		}
		return values.ToArray();
	}
}
