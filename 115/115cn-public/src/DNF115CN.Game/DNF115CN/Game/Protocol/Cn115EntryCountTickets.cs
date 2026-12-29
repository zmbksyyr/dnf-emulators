#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Handles Wave 2C C507 Raid / Dungeon / Legion entry-count tickets:
/// - Action 328 (<c>[legion enter count]</c>): 48 items across legions 0..6 (modes 0..4)
/// - Action 331 (<c>[recover dungeon incount raid reward count]</c>): 10 items (AsrahanPre, TotalWar, Modern Raids 12/14/15)
/// - Action 332 (<c>[recover raid play or reward count]</c>): 14 items (Raids 8, 11, 12, 13, 14, 15 play &amp; reward)
/// - Action 337 (<c>[add weekly dungeonincount]</c>): 18 items (Conquest 115, Borderline, Asrahan Scriptorium, generic incount)
/// </summary>
public sealed class Cn115EntryCountTickets(
	Cn115Inventory inventory,
	Cn115BootstrapOptions options,
	IProtocolLog log,
	Func<Cn115AsrahanRecovery?>? asrahanRecovery = null,
	TimeProvider? clock = null)
{
	public const uint ActionLegionEnterCount = 328;
	public const uint ActionRecoverDungeonIncountRaidReward = 331;
	public const uint ActionRecoverRaidPlayOrReward = 332;
	public const uint ActionAddWeeklyDungeonIncount = 337;

	public Cn115GmDropRules? GmDrops { get; set; }

	private const ushort ErrorRaidCountNotRecoverable = 0x77; // 119 -> s2c_507.c L2008 string 0x5f73c93
	private const ushort ErrorDungeonIncountNotRecoverable = 0x5f; // 95 -> s2c_507.c L1587 string 0x605a2dc
	private const ushort ErrorRaidActionUnavailable = 0x08; // 8 -> s2c_507.c string 0x5f73d11

	private const int AsrahanScriptoriumDungeonId = 100003899;

	private static readonly string[] LegionContents =
	[
		"Ispins",
		"Dimension Cloister",
		"DuskyIsland",
		"ForestOfAwakeningNormal",
		"ForestOfAwakeningHard",
		"Venus Legion",
		"Apocalypse"
	];

	private static readonly HashSet<string> AllowedUnhandledSections = new(StringComparer.Ordinal)
	{
		"[action type]",
		"[action usable place]",
		"[action usable condition]",
		"[use action packet]",
		"[impossible contents]",
		"[icon marks]",
		"[weekly delete item]",
		"[daily delete item]",
		"[usable period]",
		"[add raid weekly count add reward]",
		"[total weekly usable count]",
		"[total weekly usable count reset day]",
		"[item category]",
		"[cooltime maintenance]"
	};

	private readonly Cn115Inventory _inventory = inventory ?? throw new ArgumentNullException(nameof(inventory));
	private readonly Cn115BootstrapOptions _options = options ?? throw new ArgumentNullException(nameof(options));
	private readonly IProtocolLog _log = log ?? throw new ArgumentNullException(nameof(log));
	private readonly Func<Cn115AsrahanRecovery?>? _asrahanRecovery = asrahanRecovery;
	private readonly object _catalogGate = new();
	private PvfGameContent? _cachedLive;
	private PvfDungeonIncountCatalog? _cachedIncount;

	public TimeProvider Clock { get; set; } = clock ?? TimeProvider.System;

	public static bool Handles(uint action) =>
		action is ActionLegionEnterCount
			or ActionRecoverDungeonIncountRaidReward
			or ActionRecoverRaidPlayOrReward
			or ActionAddWeeklyDungeonIncount;

	private sealed record SyncHint(
		bool TouchedAsrahanPre,
		int AsrahanPreDungeon,
		string? AsrahanPreWeek,
		int AsrahanPreWeeklyEntries,
		bool TouchedRaid11Reward,
		bool TouchedTotalWar,
		int TotalWarDungeon,
		string? TotalWarWeek,
		int TotalWarWeeklyEntries,
		bool TouchedBorderline,
		int BorderlineWeek,
		bool TouchedScriptorium,
		string? ScriptoriumWeek,
		bool TouchedConquestIncount);

	private sealed record ExecutionPlan(
		IReadOnlyList<EntryCountMutation> Mutations,
		long ValidUntil,
		EntryCountWeeklyUseLimit? WeeklyUseLimit,
		SyncHint Sync,
		string Summary);

	public async Task UseAsync(
		GameConnectionState connection,
		CharacterRecord character,
		EtcItemCn115.Request request,
		byte[] identity,
		ushort sequence,
		CancellationToken ct)
	{
		LogicalSession.IdentityStamp stamp = connection.Session.ReadIdentity();
		if (connection.Session.State != SessionState.CharacterSelected
			|| stamp.Account != character.AccountId
			|| stamp.Character != character.Id
			|| !connection.Session.Owns(stamp))
		{
			return;
		}

		PvfGameContent? live = PvfGameContent.Current;
		if (live == null)
		{
			if (PvfAsrahanRecoveryItem.Handles(request.Action) && _asrahanRecovery?.Invoke() is { } fallbackAsrahan)
			{
				await fallbackAsrahan.UseAsync(connection, character, request, identity, sequence, ct).ConfigureAwait(false);
				return;
			}
			_log.Write(ProtocolLogLevel.Warn, "ENTRY-TICKET", $"Entry-count ticket rejected (action={request.Action}, slot={request.SourceSlot}): live PVF not loaded", connection.ConnectionId);
			await SendS507AndBagsAsync(connection, character, stamp, EtcItemCn115.Result(request, _options.AvatarChangeFailureCode), ct).ConfigureAwait(false);
			return;
		}

		EntryCountTicketUseResult? useResult = null;
		SyncHint? syncHint = null;
		byte[] response;

		try
		{
			if (!Handles(request.Action)
				|| request.SourceSpace != 0
				|| request.SourceSlot < 0
				|| request.TargetSpace != 0
				|| request.TargetSlot != 0)
			{
				throw new InvalidDataException("Invalid entry-count ticket owner or slot");
			}

			string operationKey = Cn110ConsumableWireReplayR134.Key(
				character.AccountId,
				character.Id,
				"entry-count-ticket",
				sequence,
				identity);

			InventoryUseResult? replay = _inventory.Store.FindUse(character.AccountId, character.Id, operationKey, identity);
			if (replay != null)
			{
				useResult = new EntryCountTicketUseResult(EntryCountTicketStatus.Replayed, replay.Response);
				response = replay.Response;
			}
			else
			{
				if (connection.QuestAdventure != null
					|| connection.QuestDungeonMenu
					|| (connection.SceneEntrySent && !connection.TutorialReturnSent))
				{
					throw new InvalidDataException("Entry-count ticket requires town");
				}

				InventoryItemRecord source = _inventory.Items(character)
					.SingleOrDefault(i => i.Address == new ItemAddress(0, request.SourceSlot))
					?? throw new InvalidDataException("Missing entry-count ticket");

				PvfContentRecord script = live.Items.FindStackable(source.Item)
					?? _inventory.Stackable(source.Item)
					?? throw new InvalidDataException($"Missing PVF rules for item {source.Item}");

				PvfConsumableRules.Rule use = ValidateBaseRules(script, _inventory.ItemsNeverExpire);
				DateTimeOffset utcNow = Clock.GetUtcNow();

				if (!Cn115StackableSlots.CanPlace(PvfStackableInventoryRules.Read(script), request.SourceSlot, _options)
					|| source.State.Length != 212
					|| BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(2)) != source.Item
					|| source.Sockets.Length != 0
					|| source.Auxiliary.Length != 0
					|| source.Fusion is { Length: > 0 }
					|| character.Level < use.MinimumLevel
					|| Cn115ItemExpiration.IsExpired(source.State, use.ExpirationLocal, utcNow, _inventory.ItemsNeverExpire))
				{
					throw new InvalidDataException($"Ticket {source.Item} failed slot, level, state, or expiration validation");
				}

				if (use.Jobs.Length != 0 && !use.Jobs.Contains("[all]"))
				{
					string? jobToken = _inventory.JobToken(character);
					if (jobToken == null || !use.Jobs.Contains(jobToken))
					{
						throw new InvalidDataException($"Ticket {source.Item} failed job restriction");
					}
				}

				uint stackCount = BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(6));
				if (stackCount == 0)
				{
					throw new InvalidDataException($"Ticket {source.Item} stack count is zero");
				}

				ExecutionPlan plan = BuildPlan(live, character, request.Action, source.Item, script, utcNow);
				syncHint = plan.Sync;

				byte[]? remaining = stackCount == 1 ? null : source.State.ToArray();
				if (remaining != null)
				{
					BinaryPrimitives.WriteUInt32LittleEndian(remaining.AsSpan(6), stackCount - 1);
				}

				InventoryUseCooldown? cooldown = null;
				if (use.CooldownMilliseconds > 0)
				{
					long nowMs = utcNow.ToUnixTimeMilliseconds();
					string cdKey = use.CooldownGroup is int group ? $"group:{group}" : $"item:{source.Item}";
					cooldown = new InventoryUseCooldown(cdKey, nowMs, checked(nowMs + use.CooldownMilliseconds));
				}

				byte[] successBody = EtcItemCn115.Result(request, 0, 1u);
				if (!connection.Session.Owns(stamp))
				{
					return;
				}

				EntryCountWeeklyUseLimit? effectiveWeeklyLimit = GmDrops?.Access.IgnoreItemPeriodLimits == true ? null : plan.WeeklyUseLimit;
				useResult = _inventory.Store.UseEntryCountTicket(
					character.AccountId,
					character.Id,
					operationKey,
					identity,
					source,
					remaining,
					successBody,
					plan.Mutations,
					plan.ValidUntil,
					cooldown,
					effectiveWeeklyLimit);

				switch (useResult.Status)
				{
					case EntryCountTicketStatus.Applied:
					case EntryCountTicketStatus.Replayed:
						response = useResult.Response!;
						_log.Write(ProtocolLogLevel.Info, "ENTRY-TICKET", $"Committed action={request.Action} item={source.Item} {plan.Summary} replay={useResult.Status == EntryCountTicketStatus.Replayed}", connection.ConnectionId);
						break;
					case EntryCountTicketStatus.NoSpentCount:
						_log.Write(ProtocolLogLevel.Info, "ENTRY-TICKET", $"No spent count to recover action={request.Action} item={source.Item} {plan.Summary}", connection.ConnectionId);
						response = EtcItemCn115.Result(request, FailureCodeForNoSpentCount(request.Action));
						break;
					case EntryCountTicketStatus.WeeklyLimitReached:
						_log.Write(ProtocolLogLevel.Info, "ENTRY-TICKET", $"Weekly item use limit reached action={request.Action} item={source.Item}", connection.ConnectionId);
						response = EtcItemCn115.Result(request, FailureCodeForNoSpentCount(request.Action));
						break;
					case EntryCountTicketStatus.ActiveRunLocked:
						_log.Write(ProtocolLogLevel.Warn, "ENTRY-TICKET", $"Active special-dungeon run blocks ticket action={request.Action} item={source.Item}", connection.ConnectionId);
						response = EtcItemCn115.Result(request, request.Action == ActionRecoverRaidPlayOrReward ? ErrorRaidActionUnavailable : _options.AvatarChangeFailureCode);
						break;
					default:
						_log.Write(ProtocolLogLevel.Warn, "ENTRY-TICKET", $"Entry-count ticket conflict action={request.Action} item={source.Item}", connection.ConnectionId);
						response = EtcItemCn115.Result(request, _options.AvatarChangeFailureCode);
						break;
				}
			}
		}
		catch (Exception ex) when (ex is InvalidDataException or ArgumentException or InvalidOperationException or OverflowException or SqliteException)
		{
			_log.Write(ProtocolLogLevel.Warn, "ENTRY-TICKET", $"Entry-count ticket retained (action={request.Action}, slot={request.SourceSlot}): {ex.Message}", connection.ConnectionId);
			response = EtcItemCn115.Result(request, _options.AvatarChangeFailureCode);
		}

		await SendS507AndBagsAsync(connection, character, stamp, response, ct).ConfigureAwait(false);

		bool succeeded = useResult != null
			&& (useResult.Status == EntryCountTicketStatus.Applied || useResult.Status == EntryCountTicketStatus.Replayed)
			&& response.Length > 0
			&& response[0] == 1;

		if (succeeded && syncHint != null && connection.Session.Owns(stamp))
		{
			await SyncCountersAsync(connection, character, stamp, live, syncHint, useResult!.BorderlineState, ct).ConfigureAwait(false);
		}
	}

	private ushort FailureCodeForNoSpentCount(uint action) => action switch
	{
		ActionAddWeeklyDungeonIncount => ErrorDungeonIncountNotRecoverable,
		ActionRecoverDungeonIncountRaidReward or ActionRecoverRaidPlayOrReward => ErrorRaidCountNotRecoverable,
		_ => _options.AvatarChangeFailureCode
	};

	private ExecutionPlan BuildPlan(
		PvfGameContent live,
		CharacterRecord character,
		uint requestAction,
		uint itemId,
		PvfContentRecord script,
		DateTimeOffset utcNow)
	{
		JsonElement[] action = Values(script, "[action type]");
		if (action.Length == 0
			|| action[0].ValueKind != JsonValueKind.String
			|| action.Skip(1).Any(v => v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out _)))
		{
			throw new InvalidDataException($"Invalid [action type] on item {itemId}");
		}

		string actionTag = action[0].GetString()!;
		TimeSpan utcOffset = TimeSpan.FromMinutes(_options.Fatigue.UtcOffsetMinutes);
		PvfSpecialChannelCatalog channels = live.GetPvfSpecialChannels();
		PvfLegionCatalog legions = live.GetPvfLegions();
		TimeSpan resetClock = legions.Definitions.TryGetValue("Dimension Cloister", out PvfLegionCatalog.Definition? cloister) && cloister.Rotation != null
			? cloister.Rotation.LocalBaseTime.TimeOfDay
			: TimeSpan.FromHours(_options.Fatigue.ResetHour);

		EntryCountWeeklyUseLimit? weeklyLimit = ReadWeeklyUseLimit(script, itemId, channels, utcNow, utcOffset, resetClock);
		long? weeklyLimitUntil = weeklyLimit != null ? PeriodEndUnix(weeklyLimit.Period, utcOffset, resetClock) : null;

		ExecutionPlan plan = actionTag switch
		{
			"[legion enter count]" when requestAction == ActionLegionEnterCount =>
				BuildLegionPlan(legions, channels, character, itemId, action, utcNow, utcOffset, resetClock),
			"[recover dungeon incount raid reward count]" when requestAction == ActionRecoverDungeonIncountRaidReward =>
				BuildRecoverDungeonRaidPlan(live, channels, itemId, script, action, utcNow, utcOffset, resetClock),
			"[recover raid play or reward count]" when requestAction == ActionRecoverRaidPlayOrReward =>
				BuildRecoverRaidPlan(live, channels, itemId, action, utcNow, utcOffset, resetClock),
			"[add weekly dungeonincount]" when requestAction == ActionAddWeeklyDungeonIncount =>
				BuildWeeklyDungeonIncountPlan(live, itemId, action, utcNow, utcOffset),
			_ => throw new InvalidDataException($"Action tag '{actionTag}' does not match request action {requestAction} on item {itemId}")
		};

		if (weeklyLimit != null)
		{
			long validUntil = Math.Min(plan.ValidUntil, weeklyLimitUntil!.Value);
			plan = plan with { WeeklyUseLimit = weeklyLimit, ValidUntil = validUntil };
		}
		return plan;
	}

	private ExecutionPlan BuildLegionPlan(
		PvfLegionCatalog legions,
		PvfSpecialChannelCatalog channels,
		CharacterRecord character,
		uint itemId,
		JsonElement[] action,
		DateTimeOffset utcNow,
		TimeSpan utcOffset,
		TimeSpan resetClock)
	{
		if (action.Length < 3)
		{
			throw new InvalidDataException($"Truncated [legion enter count] on item {itemId}");
		}
		int legionId = action[1].GetInt32();
		int mode = action[2].GetInt32();
		if (legionId < 0 || legionId >= LegionContents.Length)
		{
			throw new InvalidDataException($"Unknown legionId {legionId} on item {itemId}");
		}
		string legionName = LegionContents[legionId];
		if (!legions.Definitions.TryGetValue(legionName, out PvfLegionCatalog.Definition? rule))
		{
			throw new InvalidDataException($"Missing legion catalog definition '{legionName}'");
		}
		string content = "legion:" + legionName;
		string week = channels.Week(utcNow, utcOffset, resetClock, rule.ResetDay);
		long validUntil = PeriodEndUnix(week, utcOffset, resetClock);
		List<EntryCountMutation> mutations = new();
		int[]? apocalypseClears = null;
		if (legionName == "Apocalypse" && mode is 0 or 2)
		{
			SqliteSpecialDungeonStore counters = _inventory.Store.CreateSpecialDungeonStore();
			apocalypseClears = Cn115LegionPreparation.CountApocalypseClears(
				counters,
				at => channels.Week(at, utcOffset, resetClock, rule.ResetDay),
				character.AccountId,
				character.Id,
				week);
		}

		switch (mode)
		{
			case 0:
				if (action.Length != 3)
				{
					throw new InvalidDataException($"Invalid legion mode 0 args on item {itemId}");
				}
				mutations.Add(new EntryCountMutation(EntryCountMutationKind.ResetExact, content, week, "entry", -1));
				mutations.Add(new EntryCountMutation(EntryCountMutationKind.ResetStages, content, week, "reward", -1, StageCount: rule.Stages.Length, ApocalypseClearCounts: apocalypseClears));
				break;
			case 1:
				if (action.Length != 3)
				{
					throw new InvalidDataException($"Invalid legion mode 1 args on item {itemId}");
				}
				mutations.Add(new EntryCountMutation(EntryCountMutationKind.ResetExact, content, week, "entry", -1));
				break;
			case 2:
				if (action.Length != 3)
				{
					throw new InvalidDataException($"Invalid legion mode 2 args on item {itemId}");
				}
				mutations.Add(new EntryCountMutation(EntryCountMutationKind.ResetStages, content, week, "reward", -1, StageCount: rule.Stages.Length, ApocalypseClearCounts: apocalypseClears));
				break;
			case 3:
			{
				if (action.Length != 4)
				{
					throw new InvalidDataException($"Invalid legion mode 3 args on item {itemId}");
				}
				int amount = action[3].GetInt32();
				if (amount <= 0)
				{
					throw new InvalidDataException($"Invalid legion mode 3 amount {amount} on item {itemId}");
				}
				mutations.Add(new EntryCountMutation(EntryCountMutationKind.DecrementExact, content, week, "entry", -1, Amount: amount));
				break;
			}
			case 4:
			{
				if (action.Length != 5)
				{
					throw new InvalidDataException($"Invalid legion mode 4 args on item {itemId}");
				}
				int phase1Based = action[3].GetInt32();
				int amount = action[4].GetInt32();
				if (phase1Based <= 0 || amount <= 0)
				{
					throw new InvalidDataException($"Invalid legion mode 4 phase/amount on item {itemId}");
				}
				DateTime localTime = utcNow.ToOffset(utcOffset).DateTime;
				int[] order = legionName == "Ispins"
					? Enumerable.Range(0, rule.LastPhase + 1).ToArray()
					: PvfLegionRoute.Create(rule, "normal", localTime, Random.Shared, _options.EnableCloisterMorosAcceptanceRotation).Order;
				int phaseIndex = phase1Based - 1;
				if (phaseIndex >= order.Length)
				{
					throw new InvalidDataException($"Legion phase {phase1Based} out of range for '{legionName}' on item {itemId}");
				}
				int stageIndex = order[phaseIndex];
				mutations.Add(new EntryCountMutation(EntryCountMutationKind.DecrementExact, content, week, "reward", stageIndex, Amount: amount));
				break;
			}
			default:
				throw new InvalidDataException($"Unsupported legion ticket mode {mode} on item {itemId}");
		}

		return new ExecutionPlan(
			mutations,
			validUntil,
			null,
			new SyncHint(false, 0, null, 0, false, false, 0, null, 0, false, 0, false, null, false),
			$"legion={legionName} mode={mode} week={week}");
	}

	private ExecutionPlan BuildRecoverDungeonRaidPlan(
		PvfGameContent live,
		PvfSpecialChannelCatalog channels,
		uint itemId,
		PvfContentRecord script,
		JsonElement[] action,
		DateTimeOffset utcNow,
		TimeSpan utcOffset,
		TimeSpan resetClock)
	{
		if (action.Length != 6)
		{
			throw new InvalidDataException($"Invalid [recover dungeon incount raid reward count] args on item {itemId}");
		}
		int dungeonId = action[1].GetInt32();
		int dungeonDelta = action[2].GetInt32();
		int raidId = action[3].GetInt32();
		int raidParam4 = action[4].GetInt32();
		int raidParam5 = action[5].GetInt32();

		if ((dungeonDelta <= 0 && dungeonDelta != -1) || raidParam5 != -1)
		{
			throw new InvalidDataException($"Unsupported action 331 parameters on item {itemId}");
		}

		bool hasAddRewardTag = script.Sections.TryGetProperty("[add raid weekly count add reward]", out _);
		PvfAsrahanPreCatalog asrahanPre = live.GetAsrahanPre();
		PvfTotalWarCatalog totalWar = live.GetTotalWar();
		PvfModernRaidCatalog modernRaids = live.GetPvfModernRaids();

		List<EntryCountMutation> mutations = new();
		long validUntil = long.MaxValue;

		bool touchedAsrahanPre = false;
		string? asrahanWeek = null;
		bool touchedTotalWar = false;
		string? totalWarWeek = null;

		if (dungeonId == asrahanPre.Dungeon)
		{
			if (raidId != -1 || raidParam4 != -1)
			{
				throw new InvalidDataException($"Unsupported AsrahanPre raid params on item {itemId}");
			}
			asrahanWeek = _options.AsrahanPre.Week(utcNow, _options.Fatigue);
			validUntil = Math.Min(validUntil, PeriodEndUnix(asrahanWeek, utcOffset, TimeSpan.FromHours(_options.Fatigue.ResetHour)));
			mutations.Add(new EntryCountMutation(
				EntryCountMutationKind.CreditCounter,
				"asrahan-pre",
				asrahanWeek,
				"entry",
				asrahanPre.Dungeon,
				Amount: dungeonDelta,
				CreditCounter: "refund"));
			touchedAsrahanPre = true;
		}
		else if (dungeonId == totalWar.Dungeon)
		{
			totalWarWeek = channels.Week(utcNow, utcOffset, resetClock, totalWar.WeeklyResetDay);
			validUntil = Math.Min(validUntil, PeriodEndUnix(totalWarWeek, utcOffset, resetClock));
			if (dungeonDelta < 0)
			{
				mutations.Add(new EntryCountMutation(EntryCountMutationKind.ResetExact, TotalWarRunStore.Content, totalWarWeek, "entry", -1));
			}
			else
			{
				mutations.Add(new EntryCountMutation(EntryCountMutationKind.DecrementExact, TotalWarRunStore.Content, totalWarWeek, "entry", -1, Amount: dungeonDelta));
			}
			touchedTotalWar = true;

			if (raidId == 8 && (raidParam4 == 0 || hasAddRewardTag))
			{
				int rewardAmount = Math.Max(1, dungeonDelta);
				mutations.Add(new EntryCountMutation(EntryCountMutationKind.DecrementExact, TotalWarRunStore.Content, totalWarWeek, "reward", -1, Amount: rewardAmount));
				AddModernRaidMutations(modernRaids, channels, 8, recoverPlay: false, recoverReward: true, rewardAmount, utcNow, utcOffset, resetClock, mutations, ref validUntil);
			}
			else if (raidId != -1)
			{
				throw new InvalidDataException($"Unsupported TotalWar linked raidId {raidId} on item {itemId}");
			}
		}
		else if (dungeonId == 0 && raidId > 0 && raidParam4 == 0)
		{
			if (dungeonDelta <= 0)
			{
				throw new InvalidDataException($"Unsupported modern-raid delta {dungeonDelta} on item {itemId}");
			}
			AddModernRaidMutations(modernRaids, channels, raidId, recoverPlay: true, recoverReward: true, dungeonDelta, utcNow, utcOffset, resetClock, mutations, ref validUntil);
		}
		else
		{
			throw new InvalidDataException($"Unsupported action 331 target dungeon={dungeonId} raid={raidId} on item {itemId}");
		}

		if (mutations.Count == 0 || validUntil == long.MaxValue)
		{
			throw new InvalidDataException($"No valid mutations for action 331 item {itemId}");
		}

		return new ExecutionPlan(
			mutations,
			validUntil,
			null,
			new SyncHint(
				touchedAsrahanPre,
				asrahanPre.Dungeon,
				asrahanWeek,
				asrahanPre.WeeklyEntries,
				false,
				touchedTotalWar,
				totalWar.Dungeon,
				totalWarWeek,
				totalWar.WeeklyEntries,
				false,
				0,
				false,
				null,
				false),
			$"331 dgn={dungeonId} delta={dungeonDelta} raid={raidId}");
	}

	private ExecutionPlan BuildRecoverRaidPlan(
		PvfGameContent live,
		PvfSpecialChannelCatalog channels,
		uint itemId,
		JsonElement[] action,
		DateTimeOffset utcNow,
		TimeSpan utcOffset,
		TimeSpan resetClock)
	{
		if (action.Length is not (3 or 4))
		{
			throw new InvalidDataException($"Invalid [recover raid play or reward count] args on item {itemId}");
		}
		int raidId = action[1].GetInt32();
		int kind = action[2].GetInt32();
		if (kind == 1 && action.Length != 3)
		{
			throw new InvalidDataException($"Invalid raid play recovery args on item {itemId}");
		}
		if (kind == 2 && (action.Length != 4 || action[3].GetInt32() != 0))
		{
			throw new InvalidDataException($"Invalid raid reward recovery args on item {itemId}");
		}
		if (kind is not (1 or 2))
		{
			throw new InvalidDataException($"Unsupported raid recovery kind {kind} on item {itemId}");
		}

		PvfModernRaidCatalog modernRaids = live.GetPvfModernRaids();
		List<EntryCountMutation> mutations = new();
		long validUntil = long.MaxValue;

		bool touchedAsrahanPre = false;
		int asrahanDungeon = 0;
		string? asrahanWeek = null;
		int asrahanWeeklyEntries = 0;
		bool touchedRaid11Reward = false;
		bool touchedTotalWar = false;
		int totalWarDungeon = 0;
		string? totalWarWeek = null;
		int totalWarWeeklyEntries = 0;

		if (kind == 1)
		{
			AddModernRaidMutations(modernRaids, channels, raidId, recoverPlay: true, recoverReward: false, 1, utcNow, utcOffset, resetClock, mutations, ref validUntil);
		}
		else
		{
			if (raidId == 11)
			{
				PvfAsrahanPreCatalog asrahanPre = live.GetAsrahanPre();
				asrahanDungeon = asrahanPre.Dungeon;
				asrahanWeeklyEntries = asrahanPre.WeeklyEntries;
				asrahanWeek = _options.AsrahanPre.Week(utcNow, _options.Fatigue);
				validUntil = Math.Min(validUntil, PeriodEndUnix(asrahanWeek, utcOffset, TimeSpan.FromHours(_options.Fatigue.ResetHour)));
				mutations.Add(new EntryCountMutation(
					EntryCountMutationKind.CreditCounter,
					"asrahan-pre",
					asrahanWeek,
					"reward",
					asrahanPre.Dungeon,
					Amount: 1,
					CreditCounter: "reward-refund"));
				touchedAsrahanPre = true;
				touchedRaid11Reward = true;
			}

			AddModernRaidMutations(modernRaids, channels, raidId, recoverPlay: false, recoverReward: true, 1, utcNow, utcOffset, resetClock, mutations, ref validUntil);

			if (raidId == 8)
			{
				PvfTotalWarCatalog totalWar = live.GetTotalWar();
				totalWarDungeon = totalWar.Dungeon;
				totalWarWeeklyEntries = totalWar.WeeklyEntries;
				totalWarWeek = channels.Week(utcNow, utcOffset, resetClock, totalWar.WeeklyResetDay);
				validUntil = Math.Min(validUntil, PeriodEndUnix(totalWarWeek, utcOffset, resetClock));
				mutations.Add(new EntryCountMutation(EntryCountMutationKind.DecrementExact, TotalWarRunStore.Content, totalWarWeek, "reward", -1, Amount: 1));
				touchedTotalWar = true;
			}
		}

		if (mutations.Count == 0 || validUntil == long.MaxValue)
		{
			throw new InvalidDataException($"No valid mutations for action 332 item {itemId}");
		}

		return new ExecutionPlan(
			mutations,
			validUntil,
			null,
			new SyncHint(
				touchedAsrahanPre,
				asrahanDungeon,
				asrahanWeek,
				asrahanWeeklyEntries,
				touchedRaid11Reward,
				touchedTotalWar,
				totalWarDungeon,
				totalWarWeek,
				totalWarWeeklyEntries,
				false,
				0,
				false,
				null,
				false),
			$"332 raid={raidId} kind={kind}");
	}

	private ExecutionPlan BuildWeeklyDungeonIncountPlan(
		PvfGameContent live,
		uint itemId,
		JsonElement[] action,
		DateTimeOffset utcNow,
		TimeSpan utcOffset)
	{
		if (action.Length != 3)
		{
			throw new InvalidDataException($"Invalid [add weekly dungeonincount] args on item {itemId}");
		}
		int amount = action[1].GetInt32();
		int dungeonId = action[2].GetInt32();
		if (amount <= 0 || dungeonId <= 0)
		{
			throw new InvalidDataException($"Invalid [add weekly dungeonincount] amount/dungeon on item {itemId}");
		}

		TimeSpan fatigueReset = TimeSpan.FromHours(_options.Fatigue.ResetHour);

		if (dungeonId == BorderlineCn115.MainDungeonId)
		{
			int week = Cn110MineBattleR33.Week(utcNow, utcOffset);
			DateOnly weekStart = DateOnly.FromDayNumber(week);
			long validUntil = new DateTimeOffset(
				weekStart.AddDays(7).ToDateTime(new TimeOnly(6, 0)),
				utcOffset).ToUnixTimeSeconds();
			return new ExecutionPlan(
				[new EntryCountMutation(EntryCountMutationKind.BorderlineEntryDecrement, "borderline", week.ToString(CultureInfo.InvariantCulture), "entry", -1, Amount: amount, Week: week)],
				validUntil,
				null,
				new SyncHint(false, 0, null, 0, false, false, 0, null, 0, true, week, false, null, false),
				$"337 borderline week={week} amount={amount}");
		}

		if (dungeonId == AsrahanScriptoriumDungeonId)
		{
			string week = Cn115AsrahanScriptoriumOptions.Week(utcNow);
			long validUntil = PeriodEndUnix(week, TimeSpan.FromHours(8), TimeSpan.FromHours(6));
			return new ExecutionPlan(
				[new EntryCountMutation(EntryCountMutationKind.DecrementExact, AsrahanScriptoriumRunStore.Content, week, "entry", -1, Amount: amount)],
				validUntil,
				null,
				new SyncHint(false, 0, null, 0, false, false, 0, null, 0, false, 0, true, week, false),
				$"337 scriptorium week={week} amount={amount}");
		}

		PvfDungeonIncountCatalog incount = GetIncountCatalog(live)
			?? throw new InvalidDataException("Missing etc/dungeonetc/dungeonincountinfo.etc catalog");
		PvfDungeonIncountCatalog.Entry entry = incount.Find(dungeonId)
			?? throw new InvalidDataException($"Dungeon {dungeonId} is not present in dungeonincountinfo.etc");

		string period = PvfDungeonIncountCatalog.Period(entry, utcNow, utcOffset, fatigueReset);
		long periodEnd = PeriodEndUnix(period, utcOffset, fatigueReset, days: entry.IsWeekly ? 7 : 1);
		return new ExecutionPlan(
			[new EntryCountMutation(EntryCountMutationKind.DecrementAnyStage, "incount", period, "entry", -1, Amount: amount, Stages: entry.Dungeons)],
			periodEnd,
			null,
			new SyncHint(false, 0, null, 0, false, false, 0, null, 0, false, 0, false, null, true),
			$"337 dgn={dungeonId} group=[{string.Join(',', entry.Dungeons)}] period={period} amount={amount}");
	}

	private static void AddModernRaidMutations(
		PvfModernRaidCatalog modernRaids,
		PvfSpecialChannelCatalog channels,
		int raidId,
		bool recoverPlay,
		bool recoverReward,
		int amount,
		DateTimeOffset utcNow,
		TimeSpan utcOffset,
		TimeSpan resetClock,
		List<EntryCountMutation> mutations,
		ref long validUntil)
	{
		if (!modernRaids.Entries.TryGetValue(raidId, out PvfModernRaidCatalog.Entry? raidEntry))
		{
			throw new InvalidDataException($"Unknown modern raid id {raidId}");
		}
		string content = "modern-raid:" + raidId.ToString(CultureInfo.InvariantCulture);
		string raidWeek = channels.Week(utcNow, utcOffset, resetClock, raidEntry.ResetDay);
		validUntil = Math.Min(validUntil, PeriodEndUnix(raidWeek, utcOffset, resetClock));

		if (recoverPlay)
		{
			mutations.Add(new EntryCountMutation(EntryCountMutationKind.DecrementExact, content, raidWeek, "clear", -1, Amount: amount));
		}
		if (recoverReward)
		{
			mutations.Add(new EntryCountMutation(EntryCountMutationKind.DecrementExact, content, raidWeek, "reward", -1, Amount: amount));
		}

		if (raidId == 14)
		{
			string singleWeek = DazzlementStash.Week(utcNow);
			validUntil = Math.Min(validUntil, PeriodEndUnix(singleWeek, TimeSpan.FromHours(8), TimeSpan.FromHours(6)));
			if (recoverPlay)
			{
				mutations.Add(new EntryCountMutation(EntryCountMutationKind.DecrementExact, Cn110DiregieSinglePlayableR1740.Content, singleWeek, "clear", -1, Amount: amount));
			}
			if (recoverReward)
			{
				mutations.Add(new EntryCountMutation(EntryCountMutationKind.DecrementExact, Cn110DiregieSinglePlayableR1740.Content, singleWeek, "reward", -1, Amount: amount));
			}
		}
		else if (raidId == 15)
		{
			string singleWeek = DazzlementStash.Week(utcNow);
			validUntil = Math.Min(validUntil, PeriodEndUnix(singleWeek, TimeSpan.FromHours(8), TimeSpan.FromHours(6)));
			if (recoverPlay)
			{
				mutations.Add(new EntryCountMutation(EntryCountMutationKind.DecrementExact, Cn110MichaelaSingleAwardsR1730.Content, singleWeek, "clear", -1, Amount: amount));
			}
			if (recoverReward)
			{
				mutations.Add(new EntryCountMutation(EntryCountMutationKind.DecrementExact, Cn110MichaelaSingleAwardsR1730.Content, singleWeek, "reward", -1, Amount: amount));
			}
		}
	}

	private async Task SyncCountersAsync(
		GameConnectionState connection,
		CharacterRecord character,
		LogicalSession.IdentityStamp stamp,
		PvfGameContent live,
		SyncHint hint,
		Cn110BorderlineStore.WeeklyState? borderlineState,
		CancellationToken ct)
	{
		if (hint.TouchedAsrahanPre)
		{
			connection.AsrahanRaidCounterView = null;
			if (_asrahanRecovery?.Invoke() is { } recovery)
			{
				await recovery.RefreshAsync(connection, ct).ConfigureAwait(false);
			}
			if (connection.Session.Owns(stamp) && connection.AsrahanRaidCounterView == null && hint.AsrahanPreWeek != null)
			{
				SqliteSpecialDungeonStore counters = _inventory.Store.CreateSpecialDungeonStore();
				int entrySpent = counters.Usage(character.AccountId, character.Id, "asrahan-pre", hint.AsrahanPreWeek, "entry", hint.AsrahanPreDungeon);
				int entryRefund = counters.Usage(character.AccountId, character.Id, "asrahan-pre", hint.AsrahanPreWeek, "refund", hint.AsrahanPreDungeon);
				int entryNet = Math.Max(0, entrySpent - entryRefund);
				byte entryRem = (byte)Math.Clamp(hint.AsrahanPreWeeklyEntries - entryNet, 0, byte.MaxValue);
				await SendNoticeAsync(connection, AsrahanPreCn115.EntryCountsOpcode, AsrahanPreCn115.EntryCounts(hint.AsrahanPreDungeon, entryRem), "CN115 AsrahanPre entry count (N537)", ct).ConfigureAwait(false);

				if (hint.TouchedRaid11Reward && connection.Session.Owns(stamp))
				{
					int rewSpent = counters.Usage(character.AccountId, character.Id, "asrahan-pre", hint.AsrahanPreWeek, "reward", hint.AsrahanPreDungeon);
					int rewRefund = counters.Usage(character.AccountId, character.Id, "asrahan-pre", hint.AsrahanPreWeek, "reward-refund", hint.AsrahanPreDungeon);
					int rewNet = Math.Max(0, rewSpent - rewRefund);
					await SendNoticeAsync(connection, AsrahanPreCn115.RewardCountsOpcode, AsrahanPreCn115.RewardCounts(rewNet), "CN115 AsrahanPre/Raid11 reward count (N1434)", ct).ConfigureAwait(false);
				}
			}
		}

		if (hint.TouchedTotalWar && connection.Session.Owns(stamp))
		{
			connection.TotalWarEntryView = null;
			if (hint.TotalWarWeek != null)
			{
				SqliteSpecialDungeonStore counters = _inventory.Store.CreateSpecialDungeonStore();
				int used = counters.Usage(character.AccountId, character.Id, TotalWarRunStore.Content, hint.TotalWarWeek, "entry", -1);
				byte remaining = (byte)Math.Clamp(hint.TotalWarWeeklyEntries - used, 0, byte.MaxValue);
				await SendNoticeAsync(connection, AsrahanPreCn115.EntryCountsOpcode, AsrahanPreCn115.EntryCounts(hint.TotalWarDungeon, remaining), "CN115 TotalWar entry count (N537)", ct).ConfigureAwait(false);
			}
		}

		if (hint.TouchedBorderline && connection.Session.Owns(stamp))
		{
			Cn110BorderlineStore.WeeklyState weekly = borderlineState
				?? _inventory.Store.CreateBorderlineStore().Read(character.AccountId, character.Id, hint.BorderlineWeek);
			int remEntries = Math.Max(0, BorderlineCn115.WeeklyEntries - weekly.EntriesUsed);
			int remRewards = Math.Max(0, BorderlineCn115.WeeklyRewards - weekly.RewardsUsed);
			byte[] n2491 = BorderlineCn115.EncodeInfo(
				0, 0, 0, 0, 0, 0,
				(short)remEntries,
				(short)remRewards,
				(ushort)weekly.SyncLevel,
				0);
			await SendNoticeAsync(connection, BorderlineCn115.InfoNoti, n2491, "CN115 Borderline info (N2491)", ct).ConfigureAwait(false);
			if (connection.Session.Owns(stamp))
			{
				byte[] n537 = AsrahanPreCn115.EntryCounts(BorderlineCn115.MainDungeonId, (byte)Math.Clamp(remEntries, 0, byte.MaxValue));
				await SendNoticeAsync(connection, AsrahanPreCn115.EntryCountsOpcode, n537, "CN115 Borderline entry count (N537)", ct).ConfigureAwait(false);
			}
		}

		if (hint.TouchedScriptorium && hint.ScriptoriumWeek != null && connection.Session.Owns(stamp))
		{
			SqliteSpecialDungeonStore counters = _inventory.Store.CreateSpecialDungeonStore();
			int used = counters.Usage(character.AccountId, character.Id, AsrahanScriptoriumRunStore.Content, hint.ScriptoriumWeek, "entry", -1);
			byte remaining = (byte)Math.Clamp(_options.AsrahanScriptorium.WeeklyEntries - used, 0, byte.MaxValue);
			await SendNoticeAsync(connection, AsrahanPreCn115.EntryCountsOpcode, AsrahanPreCn115.EntryCounts(AsrahanScriptoriumDungeonId, remaining), "CN115 AsrahanScriptorium entry count (N537)", ct).ConfigureAwait(false);
		}

		if (hint.TouchedConquestIncount && connection.Session.Owns(stamp))
		{
			PvfDungeonIncountCatalog? incount = GetIncountCatalog(live);
			if (incount != null)
			{
				Cn115ConquestEntrySync sync = new(incount, _inventory.Store.CreateSpecialDungeonStore(), _options.Fatigue, _log)
				{
					Clock = Clock
				};
				await sync.SendAsync(connection, character, ct).ConfigureAwait(false);
			}
		}
	}

	private PvfDungeonIncountCatalog? GetIncountCatalog(PvfGameContent live)
	{
		lock (_catalogGate)
		{
			if (ReferenceEquals(_cachedLive, live) && _cachedIncount != null)
			{
				return _cachedIncount;
			}
			if (!live.Source.Contains(PvfDungeonIncountCatalog.Path))
			{
				return null;
			}
			_cachedIncount = new PvfDungeonIncountCatalog(live.Source.Read(PvfDungeonIncountCatalog.Path));
			_cachedLive = live;
			return _cachedIncount;
		}
	}

	private static PvfConsumableRules.Rule ValidateBaseRules(PvfContentRecord script, bool permanent)
	{
		PvfConsumableRules.Rule use = PvfConsumableRules.Read(script, permanent);
		if (use.Type != "[waste]"
			|| use.Package.Length != 0
			|| use.Hp != null
			|| use.Mp != null
			|| use.Cure != null
			|| use.Cures.Length != 0
			|| use.Sanity != null
			|| use.Dungeons.Length != 0
			|| use.ExcludedDungeons.Length != 0
			|| use.ExclusiveDungeons.Length != 0
			|| use.UnhandledSections.Any(section => !AllowedUnhandledSections.Contains(section)))
		{
			throw new InvalidDataException($"Unsupported entry-count ticket restrictions on item {script.Id}");
		}

		JsonElement[] places = Values(script, "[action usable place]");
		if (places.Length == 0 || places.Any(v => v.ValueKind != JsonValueKind.String || v.GetString() is not ("[village]" or "[seria room]")))
		{
			throw new InvalidDataException($"Entry-count ticket {script.Id} requires village/seria room usable place");
		}
		if (Values(script, "[action usable condition]").Any(v => v.ValueKind != JsonValueKind.String || v.GetString() != "[semiraid idle]"))
		{
			throw new InvalidDataException($"Unsupported [action usable condition] on item {script.Id}");
		}
		if (Values(script, "[use action packet]").Any(v => !v.TryGetInt32(out int flag) || flag != 1))
		{
			throw new InvalidDataException($"Unsupported [use action packet] on item {script.Id}");
		}
		if (Values(script, "[impossible contents]").Any(v => v.ValueKind != JsonValueKind.String || v.GetString() != "ban redeemitem"))
		{
			throw new InvalidDataException($"Unsupported [impossible contents] on item {script.Id}");
		}
		if (Values(script, "[weekly delete item]").Any(v => !v.TryGetInt32(out int day) || day is < 0 or > 23))
		{
			throw new InvalidDataException($"Unsupported [weekly delete item] on item {script.Id}");
		}
		if (Values(script, "[usable period]").Any(v => !v.TryGetInt32(out int days) || days <= 0))
		{
			throw new InvalidDataException($"Unsupported [usable period] on item {script.Id}");
		}

		return use;
	}

	private static EntryCountWeeklyUseLimit? ReadWeeklyUseLimit(
		PvfContentRecord script,
		uint itemId,
		PvfSpecialChannelCatalog channels,
		DateTimeOffset utcNow,
		TimeSpan utcOffset,
		TimeSpan resetClock)
	{
		JsonElement[] limitValues = Values(script, "[total weekly usable count]");
		if (limitValues.Length == 0)
		{
			return null;
		}
		if (limitValues.Length != 1 || !limitValues[0].TryGetInt32(out int maximum) || maximum <= 0)
		{
			throw new InvalidDataException($"Invalid [total weekly usable count] on item {itemId}");
		}
		int? resetDay = null;
		JsonElement[] dayValues = Values(script, "[total weekly usable count reset day]");
		if (dayValues.Length != 0)
		{
			if (dayValues.Length != 1 || !dayValues[0].TryGetInt32(out int parsedDay) || parsedDay is < 0 or > 6)
			{
				throw new InvalidDataException($"Invalid [total weekly usable count reset day] on item {itemId}");
			}
			resetDay = parsedDay;
		}
		string period = channels.Week(utcNow, utcOffset, resetClock, resetDay);
		return new EntryCountWeeklyUseLimit(period, itemId, maximum);
	}

	private static JsonElement[] Values(PvfContentRecord script, string tag)
	{
		if (!script.Sections.TryGetProperty(tag, out JsonElement value))
		{
			return Array.Empty<JsonElement>();
		}
		if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() != 1 || value[0].ValueKind != JsonValueKind.Array)
		{
			throw new InvalidDataException($"Ambiguous entry-count ticket section {tag} on item {script.Id}");
		}
		return value[0].EnumerateArray().ToArray();
	}

	private static long PeriodEndUnix(string yyyyMmDd, TimeSpan utcOffset, TimeSpan resetClock, int days = 7)
	{
		DateOnly start = DateOnly.ParseExact(yyyyMmDd, "yyyy-MM-dd", CultureInfo.InvariantCulture);
		return new DateTimeOffset(start.AddDays(days).ToDateTime(TimeOnly.FromTimeSpan(resetClock)), utcOffset).ToUnixTimeSeconds();
	}

	private async Task SendS507AndBagsAsync(
		GameConnectionState connection,
		CharacterRecord character,
		LogicalSession.IdentityStamp stamp,
		byte[] body,
		CancellationToken ct)
	{
		if (!connection.Session.Owns(stamp) || connection.Cn115KeyMaterial is not { Length: 334 } keys)
		{
			return;
		}
		byte[] padded = Pad(507, body);
		await connection.Sink.SendAsync(
			GamePacketCn115.Seal(1, 507, Cn115PacketCipher.Transform(keys, 507, padded, encrypt: true)),
			"CN115 entry-count ticket result (S507)",
			ct).ConfigureAwait(false);
		if (connection.Session.Owns(stamp))
		{
			await _inventory.SendBagsAsync(connection, character, ct).ConfigureAwait(false);
		}
	}

	private static Task SendNoticeAsync(GameConnectionState connection, ushort opcode, byte[] plain, string label, CancellationToken ct)
	{
		if (connection.Cn115KeyMaterial is not { Length: 334 } keys)
		{
			return Task.CompletedTask;
		}
		byte[] padded = Pad(opcode, plain);
		return connection.Sink.SendAsync(
			GamePacketCn115.Seal(0, opcode, Cn115PacketCipher.Transform(keys, opcode, padded, encrypt: true)),
			label,
			ct);
	}

	private static byte[] Pad(ushort opcode, byte[] plain)
	{
		if (plain.Length == 0)
		{
			return Array.Empty<byte>();
		}
		int rem = opcode % 14;
		int block = ((uint)(rem - 2) <= 2u || rem == 9 || rem == 12) ? 16 : (rem == 10 ? 4 : 8);
		if (plain.Length % block == 0)
		{
			return plain;
		}
		byte[] padded = new byte[(plain.Length + block - 1) / block * block];
		plain.CopyTo(padded, 0);
		return padded;
	}
}
