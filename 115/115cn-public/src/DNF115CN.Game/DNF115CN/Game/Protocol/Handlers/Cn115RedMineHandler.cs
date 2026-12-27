#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115RedMineHandler(ushort opcode, Cn115RedMineRuntime runtime) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => opcode;

	public Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		return runtime.HandleAsync(connection, opcode, frame, ct);
	}
}

public sealed class Cn115RedMineRuntime(Cn110MineBattleR33 battle, ICharacterStore characters, Cn115QuestAdventure adventure, IProtocolLog log)
{
	private static readonly uint[] TierAverageFameThresholds = [33249u, 47488u, 69300u];
	private const uint MinimumIndividualFame = 33249u;
	private const int DefaultComposeMax = 2;
	private const int MaxRevivesPerStage = 3;
	private const int MaxWeeklyClaims = 8;

	private sealed class TierSnapshot
	{
		public byte State { get; set; } // 0=idle, 1=in-progress, 2=cleared
		public long[] CharacterIds { get; set; } = Array.Empty<long>();
		public RedMineCn115.MemberRef[] Members { get; set; } = Array.Empty<RedMineCn115.MemberRef>();
		public int[] StageBestTimeMs { get; set; } = new int[4];
		public bool[] StageRewardGranted { get; set; } = new bool[4];
	}

	private sealed class PouchEntry
	{
		public string ClaimId { get; set; } = string.Empty;
		public uint ItemId { get; set; }
		public byte Grade { get; set; } // 1=easy, 2=medium, 3=hard
		public bool Claimed { get; set; }
	}

	private sealed class WeeklyAccountState
	{
		public int Week { get; set; }
		public TierSnapshot[] Tiers { get; set; } = [new(), new(), new()];
		public uint ComposeRemain { get; set; } = DefaultComposeMax;
		public uint ComposeMax { get; set; } = DefaultComposeMax;
		public int WeeklyClaimsUsed { get; set; }
		public uint[] FixedRewards { get; set; } = new uint[8];
		public List<PouchEntry> Pouches { get; set; } = new();
	}

	private sealed class ActiveRelayRun
	{
		public uint Difficulty { get; set; }
		public uint Stage { get; set; }
		public long[] TeamCharacterIds { get; set; } = Array.Empty<long>();
		public RedMineCn115.MemberRef[] TeamMembers { get; set; } = Array.Empty<RedMineCn115.MemberRef>();
		public int ActiveIndex { get; set; }
		public bool[] Alive { get; set; } = [true, true, true, true];
		public int RevivesUsed { get; set; }
		public DateTimeOffset StageStartedAt { get; set; }
	}

	private readonly Dictionary<(long Account, int Week), WeeklyAccountState> cache = new();
	private readonly Dictionary<long, ActiveRelayRun> activeByConnection = new();
	private readonly Dictionary<long, (LogicalSession.IdentityStamp Identity, int Week)> townSynced = new();
	private readonly object gate = new();

	public TimeProvider Clock { get; set; } = TimeProvider.System;

	public Func<CharacterRecord, uint>? FameResolver { get; set; }

	public SqliteInventoryStore? InventoryStore { get; set; }

	public Cn115Skills? Skills { get; set; }

	public Func<bool>? IgnoreAdmissionLimits { get; set; }

	public async Task SyncTownAsync(GameConnectionState c, CharacterRecord player, CancellationToken ct)
	{
		if ((c.QuestTownId ?? player.TownId) != 218)
		{
			townSynced.Remove(c.ConnectionId);
			return;
		}
		if (c.QuestAdventure == null)
		{
			c.QuestDungeonMenu = false;
		}
		LogicalSession.IdentityStamp stamp = c.Session.ReadIdentity();
		int week = battle.CurrentWeek(Clock.GetUtcNow());
		if (townSynced.TryGetValue(c.ConnectionId, out var prev) && prev.Identity == stamp && prev.Week == week)
		{
			return;
		}
		await PushBoardSnapshotAsync(c, player, ct).ConfigureAwait(false);
		if (c.Session.Owns(stamp))
		{
			townSynced[c.ConnectionId] = (stamp, week);
		}
	}

	private WeeklyAccountState LoadOrCreateWeeklyLocked(long account, int week)
	{
		if (cache.TryGetValue((account, week), out WeeklyAccountState? existing))
		{
			return existing;
		}
		byte[]? blob = battle.Store.LoadWeeklySnapshot(account, week);
		WeeklyAccountState state;
		if (blob is { Length: > 0 })
		{
			try
			{
				state = JsonSerializer.Deserialize<WeeklyAccountState>(blob) ?? new WeeklyAccountState { Week = week };
			}
			catch (JsonException)
			{
				state = new WeeklyAccountState { Week = week };
			}
		}
		else
		{
			state = new WeeklyAccountState { Week = week };
		}
		state.Week = week;
		if (state.Tiers == null || state.Tiers.Length != 3)
		{
			state.Tiers = [new(), new(), new()];
		}
		for (int t = 0; t < 3; t++)
		{
			state.Tiers[t] ??= new TierSnapshot();
			if (state.Tiers[t].StageBestTimeMs == null || state.Tiers[t].StageBestTimeMs.Length != 4)
			{
				state.Tiers[t].StageBestTimeMs = new int[4];
			}
			if (state.Tiers[t].StageRewardGranted == null || state.Tiers[t].StageRewardGranted.Length != 4)
			{
				state.Tiers[t].StageRewardGranted = new bool[4];
			}
			state.Tiers[t].CharacterIds ??= Array.Empty<long>();
			state.Tiers[t].Members ??= Array.Empty<RedMineCn115.MemberRef>();
		}
		if (state.FixedRewards == null || state.FixedRewards.Length != 8)
		{
			state.FixedRewards = new uint[8];
		}
		state.Pouches ??= new List<PouchEntry>();
		HashSet<string> claimedIds = battle.Store.ListClaimedRewardIds(account, week);
		for (int i = 0; i < state.Pouches.Count; i++)
		{
			PouchEntry p = state.Pouches[i];
			if (string.IsNullOrWhiteSpace(p.ClaimId))
			{
				p.ClaimId = $"legacy:idx{i}:item{p.ItemId}:g{p.Grade}";
			}
			if (claimedIds.Contains(p.ClaimId))
			{
				p.Claimed = true;
			}
		}
		if (state.ComposeMax == 0)
		{
			state.ComposeMax = DefaultComposeMax;
		}
		cache[(account, week)] = state;
		return state;
	}

	private static WeeklyAccountState CloneState(WeeklyAccountState state)
	{
		byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(state);
		return JsonSerializer.Deserialize<WeeklyAccountState>(bytes)!;
	}

	private void PersistWeeklyLocked(long account, WeeklyAccountState state)
	{
		byte[] blob = JsonSerializer.SerializeToUtf8Bytes(state);
		battle.Store.SaveWeeklySnapshot(account, state.Week, blob);
		cache[(account, state.Week)] = state;
	}

	private CharacterRecord[] OrderedAccountRoster(long account)
	{
		return characters.List(account).OrderBy(ch => ch.Slot).ThenBy(ch => ch.Id).ToArray();
	}

	private bool TryValidateAndResolveTeam(
		GameConnectionState c,
		CharacterRecord player,
		WeeklyAccountState state,
		uint diff,
		RedMineCn115.MemberRef[] rawSlots,
		out long[] resolvedIds,
		out RedMineCn115.MemberRef[] normalizedRefs,
		out ushort errorCode,
		out string reason)
	{
		resolvedIds = Array.Empty<long>();
		normalizedRefs = Array.Empty<RedMineCn115.MemberRef>();
		errorCode = 3;
		reason = string.Empty;
		if (diff > 2u)
		{
			reason = "无效的赤红铁矿难度。";
			return false;
		}
		CharacterRecord[] roster = OrderedAccountRoster(player.AccountId);
		List<CharacterRecord> team = new(4);
		List<RedMineCn115.MemberRef> refs = new(4);
		byte serverNo = c.Cn115ServerNo > 0 ? c.Cn115ServerNo : (byte)1;

		if (rawSlots.Length == 0)
		{
			int selfIdx = Array.FindIndex(roster, r => r.Id == player.Id);
			if (selfIdx < 0)
			{
				reason = "当前角色不在账号名册中。";
				return false;
			}
			team.Add(player);
			refs.Add(new RedMineCn115.MemberRef(serverNo, 0u, selfIdx));
		}
		else
		{
			foreach (RedMineCn115.MemberRef slot in rawSlots.Take(4))
			{
				CharacterRecord? member = null;
				int slotIdx = -1;
				if (slot.UsesSlotRef)
				{
					if (slot.CharSlot >= 0 && slot.CharSlot < roster.Length)
					{
						member = roster[slot.CharSlot];
						slotIdx = slot.CharSlot;
					}
					else
					{
						slotIdx = Array.FindIndex(roster, r => r.Slot == slot.CharSlot);
						if (slotIdx >= 0)
						{
							member = roster[slotIdx];
						}
					}
				}
				else if (slot.UsesLegacyCharId)
				{
					slotIdx = Array.FindIndex(roster, r => r.Id == slot.Reserved);
					if (slotIdx >= 0)
					{
						member = roster[slotIdx];
					}
				}
				if (member == null || member.AccountId != player.AccountId)
				{
					errorCode = 0x12;
					reason = "只能编入本账号现有角色。";
					return false;
				}
				if (team.Any(t => t.Id == member.Id))
				{
					errorCode = 0x13;
					reason = "同一矿区编队不可重复选择角色。";
					return false;
				}
				team.Add(member);
				byte effectiveServer = slot.ServerId > 0 ? slot.ServerId : serverNo;
				refs.Add(new RedMineCn115.MemberRef(effectiveServer, 0u, slotIdx));
			}
		}

		for (int other = 0; other < 3; other++)
		{
			if (other == (int)diff)
			{
				continue;
			}
			long[] otherIds = state.Tiers[other].CharacterIds;
			if (otherIds.Length > 0 && team.Any(m => otherIds.Contains(m.Id)))
			{
				errorCode = 0x14;
				reason = "所选角色已被编入其他矿区难度。";
				return false;
			}
		}

		bool bypass = IgnoreAdmissionLimits?.Invoke() == true;
		if (!bypass)
		{
			ulong totalFame = 0;
			bool enforceFull = FameResolver != null;
			foreach (CharacterRecord m in team)
			{
				if (m.Level < 115)
				{
					errorCode = 0x15;
					reason = $"{m.Name} 需要达到115级。";
					return false;
				}
				if (enforceFull && m.Awakening < 3)
				{
					errorCode = 0x15;
					reason = $"{m.Name} 需要完成三次觉醒。";
					return false;
				}
				if (FameResolver != null)
				{
					uint f = FameResolver(m);
					if (f < MinimumIndividualFame)
					{
						errorCode = 0x16;
						reason = $"{m.Name} 名望不足 {MinimumIndividualFame}（当前 {f}）。";
						return false;
					}
					totalFame += f;
				}
			}
			if (FameResolver != null)
			{
				ulong avg = totalFame / (uint)team.Count;
				uint needed = TierAverageFameThresholds[diff];
				if (avg < needed)
				{
					errorCode = 0x16;
					reason = $"铁矿{diff + 1}档需要队伍平均名望 {needed}（当前 {avg}）。";
					return false;
				}
			}
		}

		resolvedIds = team.Select(t => t.Id).ToArray();
		normalizedRefs = refs.ToArray();
		return true;
	}

	private RedMineCn115.TagMemberSync[] BuildTagSkillSync(GameConnectionState c, CharacterRecord player, long[] teamIds, RedMineCn115.MemberRef[] teamRefs)
	{
		List<RedMineCn115.TagMemberSync> list = new(4);
		byte defaultServer = c.Cn115ServerNo > 0 ? c.Cn115ServerNo : (byte)1;
		for (int i = 0; i < teamIds.Length && i < 4; i++)
		{
			CharacterRecord? ch = characters.Find(player.AccountId, teamIds[i]);
			if (ch == null)
			{
				continue;
			}
			RedMineCn115.MemberRef mr = i < teamRefs.Length ? teamRefs[i] : new RedMineCn115.MemberRef(defaultServer, 0u, ch.Slot);
			uint fame = FameResolver?.Invoke(ch) ?? 0u;
			uint[] equipped = Array.Empty<uint>();
			if (InventoryStore != null)
			{
				equipped = InventoryStore.List(ch.AccountId, ch.Id)
					.Where(it => it.Address.Space == 0 && it.Item > 0)
					.OrderBy(it => it.Address.Slot)
					.Select(it => it.Item)
					.Take(16)
					.ToArray();
			}
			byte[] evoPayload = Array.Empty<byte>();
			if (Skills != null)
			{
				SkillPageRecord[] pages = Skills.Read(ch);
				if (pages.Length > 0 && pages[0].Evolution is { Length: > 0 } evo)
				{
					evoPayload = evo.ToArray();
				}
			}
			bool evo70 = ch.Level >= 70 && Cn110RelayR35.SkillEvolutionEnabled(70);
			bool evo80 = ch.Level >= 80 && Cn110RelayR35.SkillEvolutionEnabled(80);
			_ = Cn110RelayR35.Sync(ch.Id, equipped.Length, evoPayload.Length);
			list.Add(new RedMineCn115.TagMemberSync(
				mr.ServerId > 0 ? mr.ServerId : defaultServer,
				checked((uint)ch.Id),
				mr.CharSlot,
				ch.Level,
				ch.Job,
				ch.Growth,
				ch.Awakening,
				fame,
				evo70,
				evo80,
				equipped,
				evoPayload));
		}
		return list.ToArray();
	}

	public async Task PushBoardSnapshotAsync(GameConnectionState c, CharacterRecord player, CancellationToken ct)
	{
		int week = battle.CurrentWeek(Clock.GetUtcNow());
		uint presetIndex = checked((uint)battle.PresetIndex(week));
		RedMineCn115.TierUserData[] userData = new RedMineCn115.TierUserData[3];
		RedMineCn115.TierBestTime[] bestTimes = new RedMineCn115.TierBestTime[3];
		uint[] fixedRewards;
		RedMineCn115.RewardPouch[] pouches;
		uint composeRemain;
		uint composeMax;
		byte boxFlag;

		lock (gate)
		{
			WeeklyAccountState state = LoadOrCreateWeeklyLocked(player.AccountId, week);
			for (int t = 0; t < 3; t++)
			{
				int cleared = battle.Store.Cleared(player.AccountId, player.Id, week, t + 1);
				TierSnapshot ts = state.Tiers[t];
				byte tierState = cleared >= 4 ? (byte)2 : (ts.State != 0 || cleared > 0 ? (byte)1 : (byte)0);
				userData[t] = new RedMineCn115.TierUserData(t, cleared, tierState, ts.Members.ToArray());
				uint totalBest = 0u;
				for (int s = 0; s < 4; s++)
				{
					if (ts.StageBestTimeMs[s] > 0)
					{
						totalBest += (uint)ts.StageBestTimeMs[s];
					}
				}
				bestTimes[t] = new RedMineCn115.TierBestTime(
					t,
					ts.StageBestTimeMs.ToArray(),
					checked((uint)Math.Clamp(cleared, 0, 4)),
					totalBest,
					tierState,
					ts.Members.ToArray());
			}
			fixedRewards = state.FixedRewards.ToArray();
			pouches = state.Pouches
				.Select(p => new RedMineCn115.RewardPouch(p.ItemId, p.Claimed ? (byte)0 : p.Grade))
				.Take(100)
				.ToArray();
			composeRemain = state.ComposeRemain;
			composeMax = state.ComposeMax;
			int remainingClaimQuota = Math.Max(0, MaxWeeklyClaims - state.WeeklyClaimsUsed);
			boxFlag = (remainingClaimQuota > 0 && state.Pouches.Any(p => !p.Claimed)) ? (byte)1 : (byte)0;
		}

		await Send(c, 0, RedMineCn115.PresetNoti, RedMineCn115.EncodePreset(presetIndex), ct).ConfigureAwait(false);
		await Send(c, 0, RedMineCn115.UserDataNoti, RedMineCn115.EncodeUserData(userData, composeRemain, composeMax, presetIndex, 0, boxFlag), ct).ConfigureAwait(false);
		await Send(c, 0, RedMineCn115.FixRewardInfoNoti, RedMineCn115.EncodeFixRewardInfo(fixedRewards, pouches), ct).ConfigureAwait(false);
		await Send(c, 0, RedMineCn115.BestClearTimeInfoNoti, RedMineCn115.EncodeBestClearTimeInfo(bestTimes, boxFlag), ct).ConfigureAwait(false);
	}

	public async Task NotifyStageSettledAsync(GameConnectionState c, CharacterRecord player, int tier, int completedStage, uint rewardBag, CancellationToken ct, bool rewardAlreadyMailed = false)
	{
		uint diff = checked((uint)Math.Clamp(tier - 1, 0, 2));
		int stageIdx = Math.Clamp(completedStage - 1, 0, 3);
		bool allClear = completedStage >= 4;
		int week = battle.CurrentWeek(Clock.GetUtcNow());
		DateTimeOffset now = Clock.GetUtcNow();
		int stageElapsedMs;
		uint totalElapsedMs = 0u;
		int remainFlag;

		lock (gate)
		{
			WeeklyAccountState current = LoadOrCreateWeeklyLocked(player.AccountId, week);
			WeeklyAccountState state = CloneState(current);
			if (activeByConnection.TryGetValue(c.ConnectionId, out ActiveRelayRun? active) && active.Difficulty == diff)
			{
				stageElapsedMs = Math.Max(1000, (int)Math.Min(int.MaxValue, (now - active.StageStartedAt).TotalMilliseconds));
				active.Stage = checked((uint)Math.Min(3, completedStage));
			}
			else
			{
				stageElapsedMs = 1000;
			}
			TierSnapshot ts = state.Tiers[diff];
			if (ts.StageBestTimeMs[stageIdx] == 0 || stageElapsedMs < ts.StageBestTimeMs[stageIdx])
			{
				ts.StageBestTimeMs[stageIdx] = stageElapsedMs;
			}
			ts.State = allClear ? (byte)2 : (byte)1;
			for (int s = 0; s < 4; s++)
			{
				if (ts.StageBestTimeMs[s] > 0)
				{
					totalElapsedMs += (uint)ts.StageBestTimeMs[s];
				}
			}
			string stageClaimId = Cn110MineWeekStoreR33.StageClaimId(tier, completedStage);
			HashSet<string> claimedIds = battle.Store.ListClaimedRewardIds(player.AccountId, week);
			bool alreadyDelivered = rewardAlreadyMailed || claimedIds.Contains(stageClaimId);
			if (!ts.StageRewardGranted[stageIdx])
			{
				ts.StageRewardGranted[stageIdx] = true;
				if (alreadyDelivered)
				{
					if (rewardBag > 0)
					{
						state.WeeklyClaimsUsed++;
					}
				}
				else if (rewardBag > 0 && state.Pouches.Count < 100 && !state.Pouches.Any(p => string.Equals(p.ClaimId, stageClaimId, StringComparison.Ordinal)))
				{
					state.Pouches.Add(new PouchEntry
					{
						ClaimId = stageClaimId,
						ItemId = rewardBag,
						Grade = (byte)(diff + 1),
						Claimed = false
					});
					int fixedSlot = Array.IndexOf(state.FixedRewards, 0u);
					if (fixedSlot >= 0)
					{
						state.FixedRewards[fixedSlot] = rewardBag;
					}
				}
			}
			int remainingClaimQuota = Math.Max(0, MaxWeeklyClaims - state.WeeklyClaimsUsed);
			remainFlag = Math.Min(state.Pouches.Count(p => !p.Claimed), remainingClaimQuota);
			PersistWeeklyLocked(player.AccountId, state);
		}

		await Send(c, 0, RedMineCn115.OneDgnClearNoti, RedMineCn115.EncodeOneDgnClear(), ct).ConfigureAwait(false);
		await Send(c, 0, RedMineCn115.PlayInfoNoti, RedMineCn115.EncodePlayInfo(
			cleared: true,
			clearedStages: checked((uint)Math.Clamp(completedStage, 0, 4)),
			stageIdx: checked((uint)stageIdx),
			difficulty: diff,
			allClear: allClear,
			remainFlag: remainFlag,
			stageClearTimeMs: stageElapsedMs,
			totalClearTimeMs: totalElapsedMs), ct).ConfigureAwait(false);
		await Send(c, 0, RedMineCn115.RoomInfoNoti, RedMineCn115.EncodeState(allClear ? 2 : 1, (int)diff, Math.Min(3, completedStage)), ct).ConfigureAwait(false);
		await PushBoardSnapshotAsync(c, player, ct).ConfigureAwait(false);
	}

	public async Task<bool> HandleBattleRequestAsync(GameConnectionState c, ushort opcode, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (c.Session.State != SessionState.CharacterSelected
			|| c.Session.AccountId is not long account
			|| c.Session.SelectedCharacterId is not long charId
			|| c.Cn115KeyMaterial is not { Length: 334 } keys
			|| frame.Length < 13)
		{
			return false;
		}
		if (opcode == 2062 && c.QuestAdventure?.MineRun is { } mineRun && c.QuestAdventure.Settled)
		{
			int nextStage = mineRun.Entry.Stage;
			if (nextStage is >= 1 and <= 3)
			{
				CharacterRecord? player = characters.Find(account, charId);
				if (player == null)
				{
					return false;
				}
				int tier = mineRun.Entry.Tier;
				uint diff = (uint)(tier - 1);
				byte[]? plain = frame.Length > 13 ? Cn115PacketCipher.Transform(keys, opcode, frame.Span.Slice(13), encrypt: false) : null;
				if (plain != null && plain.Length >= 9)
				{
					uint requestedStage = BinaryPrimitives.ReadUInt32LittleEndian(plain.AsSpan(5));
					if (requestedStage < 4)
					{
						nextStage = (int)requestedStage;
					}
				}
				c.QuestAdventure = null;
				c.QuestDungeonMenu = false;
				c.QuestTownId = 218u;
				c.QuestTownArea = 2u;
				bool entered = await adventure.OpenMineNativeAsync(c, player, tier, ct).ConfigureAwait(false);
				if (!entered)
				{
					await Send(c, 1, opcode, BuildFail(21), ct).ConfigureAwait(false);
					return true;
				}
				lock (gate)
				{
					if (activeByConnection.TryGetValue(c.ConnectionId, out ActiveRelayRun? active))
					{
						active.Stage = (uint)nextStage;
						active.RevivesUsed = 0;
						active.StageStartedAt = Clock.GetUtcNow();
					}
				}
				await Send(c, 1, opcode, new byte[1] { 1 }, ct).ConfigureAwait(false);
				await Send(c, 0, RedMineCn115.RoomInfoNoti, RedMineCn115.EncodeState(1, (int)diff, nextStage), ct).ConfigureAwait(false);
				return true;
			}
		}

		if ((opcode == 15 || opcode == 16) && c.QuestAdventure == null && (c.QuestTownId ?? 0u) == 218u && frame.Length > 13)
		{
			ActiveRelayRun? active;
			lock (gate)
			{
				activeByConnection.TryGetValue(c.ConnectionId, out active);
			}
			if (active == null)
			{
				return false;
			}
			byte[] plain = Cn115PacketCipher.Transform(keys, opcode, frame.Span.Slice(13), encrypt: false);
			if (plain.Length < 4)
			{
				return false;
			}
			uint requestedDungeon = BinaryPrimitives.ReadUInt32LittleEndian(plain);
			int week = battle.CurrentWeek(Clock.GetUtcNow());
			int tier = (int)active.Difficulty + 1;
			int cleared = battle.Store.Cleared(account, charId, week, tier);
			if (cleared >= 4)
			{
				return false;
			}
			int expectedDungeon = battle.Route(tier, cleared, week).Dungeon;
			if (requestedDungeon != (uint)expectedDungeon)
			{
				return false;
			}
			if (opcode == 15)
			{
				await Send(c, 1, 15, new byte[1] { 1 }, ct).ConfigureAwait(false);
				return true;
			}
			CharacterRecord? player = characters.Find(account, charId);
			if (player == null)
			{
				return false;
			}
			bool opened = await adventure.OpenMineNativeAsync(c, player, tier, ct).ConfigureAwait(false);
			if (!opened)
			{
				await Send(c, 1, 16, BuildFail(21), ct).ConfigureAwait(false);
				return true;
			}
			lock (gate)
			{
				active.Stage = (uint)cleared;
				active.RevivesUsed = 0;
				active.StageStartedAt = Clock.GetUtcNow();
			}
			await Send(c, 1, 16, new byte[1] { 1 }, ct).ConfigureAwait(false);
			return true;
		}

		return false;
	}

	public async Task HandleAsync(GameConnectionState c, ushort opcode, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (c.Session.State != SessionState.CharacterSelected
			|| c.Session.AccountId is not long account
			|| c.Session.SelectedCharacterId is not long charId
			|| c.Cn115KeyMaterial is not { Length: 334 } keys
			|| frame.Length < 13)
		{
			return;
		}
		CharacterRecord? player = characters.Find(account, charId);
		if (player == null)
		{
			return;
		}
		byte[] body = frame.Length > 13
			? Cn115PacketCipher.Transform(keys, opcode, frame.Span.Slice(13), encrypt: false)
			: Array.Empty<byte>();
		try
		{
			switch (opcode)
			{
			case RedMineCn115.CreateOp: // C2317 BLEEDING_MINE_CREATE (0B)
			{
				await Send(c, 1, opcode, new byte[1] { 1 }, ct).ConfigureAwait(false);
				await PushBoardSnapshotAsync(c, player, ct).ConfigureAwait(false);
				await Send(c, 0, RedMineCn115.RoomInfoNoti, RedMineCn115.EncodeState(0, 0, 0), ct).ConfigureAwait(false);
				break;
			}
			case RedMineCn115.SetTeamOp: // C2318 BLEEDING_MINE_SET_TEAM (53B)
			case RedMineCn115.StartOp: // C2319 BLEEDING_MINE_START (53B)
			{
				RedMineCn115.FormationRequest req = RedMineCn115.ParseFormation(body);
				int week = battle.CurrentWeek(Clock.GetUtcNow());
				long[] resolvedIds = Array.Empty<long>();
				RedMineCn115.MemberRef[] normalizedRefs = Array.Empty<RedMineCn115.MemberRef>();
				ushort? failCode = null;
				string failReason = string.Empty;
				int cleared = 0;

				lock (gate)
				{
					WeeklyAccountState state = LoadOrCreateWeeklyLocked(account, week);
					if (!TryValidateAndResolveTeam(c, player, state, req.Difficulty, req.Slots, out resolvedIds, out normalizedRefs, out ushort errCode, out failReason))
					{
						failCode = errCode;
					}
					else
					{
						cleared = battle.Store.Cleared(account, player.Id, week, (int)req.Difficulty + 1);
						if (opcode == RedMineCn115.StartOp && cleared >= 4)
						{
							failCode = 0x17;
							failReason = "本周本档矿区已全部通关。";
						}
						else
						{
							TierSnapshot ts = state.Tiers[req.Difficulty];
							ts.CharacterIds = resolvedIds;
							ts.Members = normalizedRefs;
							if (opcode == RedMineCn115.StartOp)
							{
								ts.State = 1;
								activeByConnection[c.ConnectionId] = new ActiveRelayRun
								{
									Difficulty = req.Difficulty,
									Stage = checked((uint)Math.Clamp(cleared, 0, 3)),
									TeamCharacterIds = resolvedIds,
									TeamMembers = normalizedRefs,
									ActiveIndex = 0,
									Alive = Enumerable.Range(0, 4).Select(i => i < resolvedIds.Length).ToArray(),
									RevivesUsed = 0,
									StageStartedAt = Clock.GetUtcNow()
								};
							}
							PersistWeeklyLocked(account, state);
						}
					}
				}

				if (failCode.HasValue)
				{
					log.Write(ProtocolLogLevel.Warn, "RED-MINE", $"C{opcode} team rejected: {failReason}", c.ConnectionId);
					await Send(c, 1, opcode, BuildFail(failCode.Value), ct).ConfigureAwait(false);
					if (!string.IsNullOrEmpty(failReason))
					{
						await Send(c, 0, 488, Cn110RaidWave3.Notice(failReason), ct).ConfigureAwait(false);
					}
					return;
				}

				await Send(c, 1, opcode, new byte[1] { 1 }, ct).ConfigureAwait(false);
				await Send(c, 0, RedMineCn115.SetTeamInfoNoti, RedMineCn115.EncodeSetTeamInfo(req.Difficulty, normalizedRefs), ct).ConfigureAwait(false);
				if (opcode == RedMineCn115.StartOp)
				{
					await Send(c, 0, RedMineCn115.RoomInfoNoti, RedMineCn115.EncodeState(1, (int)req.Difficulty, Math.Clamp(cleared, 0, 3)), ct).ConfigureAwait(false);
					RedMineCn115.TagMemberSync[] syncMembers = BuildTagSkillSync(c, player, resolvedIds, normalizedRefs);
					await Send(c, 0, RedMineCn115.TagSkillSyncNoti, RedMineCn115.EncodeTagSkillSync(syncMembers), ct).ConfigureAwait(false);
					await Send(c, 0, RedMineCn115.TagActiveIndexNoti, RedMineCn115.EncodeTagActiveIndex(0u), ct).ConfigureAwait(false);
				}
				await PushBoardSnapshotAsync(c, player, ct).ConfigureAwait(false);
				break;
			}
			case RedMineCn115.GiveUpOp: // C2320 BLEEDING_MINE_GIVE_UP (5B)
			{
				uint diff = Math.Min(2u, RedMineCn115.ParseTierOnly(body));
				int week = battle.CurrentWeek(Clock.GetUtcNow());
				int tier = (int)diff + 1;
				battle.Store.AbandonPendingEntry(account, player.Id, week, tier);
				if (c.QuestAdventure?.MineRun != null)
				{
					c.QuestAdventure = null;
					c.QuestDungeonMenu = false;
					c.QuestTownId = 218u;
					c.QuestTownArea = 1u;
				}
				lock (gate)
				{
					activeByConnection.Remove(c.ConnectionId);
					WeeklyAccountState state = LoadOrCreateWeeklyLocked(account, week);
					int cleared = battle.Store.Cleared(account, player.Id, week, tier);
					state.Tiers[diff].State = cleared >= 4 ? (byte)2 : (byte)0;
					PersistWeeklyLocked(account, state);
				}
				await Send(c, 1, opcode, new byte[1] { 1 }, ct).ConfigureAwait(false);
				await Send(c, 0, RedMineCn115.RoomInfoNoti, RedMineCn115.EncodeState(0, (int)diff, 0), ct).ConfigureAwait(false);
				await PushBoardSnapshotAsync(c, player, ct).ConfigureAwait(false);
				break;
			}
			case RedMineCn115.OneDgnClearOp: // C2321 BLEEDING_MINE_ONE_DGN_CLEAR (9B)
			{
				RedMineCn115.OneDgnClearRequest req = RedMineCn115.ParseOneDgnClear(body);
				uint diff = Math.Min(2u, req.Difficulty);
				int week = battle.CurrentWeek(Clock.GetUtcNow());
				int cleared = battle.Store.Cleared(account, player.Id, week, (int)diff + 1);
				int stageIdx = Math.Clamp(cleared - 1, 0, 3);
				int reportedMs = (int)Math.Min(int.MaxValue, Math.Max(1u, req.ElapsedMs));
				uint totalMs = 0u;
				int remainPouches;
				lock (gate)
				{
					WeeklyAccountState state = LoadOrCreateWeeklyLocked(account, week);
					TierSnapshot ts = state.Tiers[diff];
					if (ts.StageBestTimeMs[stageIdx] == 0 || reportedMs < ts.StageBestTimeMs[stageIdx])
					{
						ts.StageBestTimeMs[stageIdx] = reportedMs;
					}
					for (int s = 0; s < 4; s++)
					{
						if (ts.StageBestTimeMs[s] > 0)
						{
							totalMs += (uint)ts.StageBestTimeMs[s];
						}
					}
					remainPouches = state.Pouches.Count(p => !p.Claimed);
					PersistWeeklyLocked(account, state);
				}
				await Send(c, 1, opcode, new byte[1] { 1 }, ct).ConfigureAwait(false);
				await Send(c, 0, RedMineCn115.PlayInfoNoti, RedMineCn115.EncodePlayInfo(
					cleared: cleared > 0,
					clearedStages: checked((uint)Math.Clamp(cleared, 0, 4)),
					stageIdx: checked((uint)stageIdx),
					difficulty: diff,
					allClear: cleared >= 4,
					remainFlag: remainPouches,
					stageClearTimeMs: reportedMs,
					totalClearTimeMs: totalMs), ct).ConfigureAwait(false);
				await PushBoardSnapshotAsync(c, player, ct).ConfigureAwait(false);
				break;
			}
			case RedMineCn115.TotalEndOp: // C2322 BLEEDING_MINE_TOTAL_END (6B)
			{
				RedMineCn115.TotalEndRequest req = RedMineCn115.ParseTotalEnd(body);
				uint diff = Math.Min(2u, req.Difficulty);
				int week = battle.CurrentWeek(Clock.GetUtcNow());
				int cleared = battle.Store.Cleared(account, player.Id, week, (int)diff + 1);
				if (c.QuestAdventure?.MineRun != null)
				{
					c.QuestAdventure = null;
					c.QuestDungeonMenu = false;
					c.QuestTownId = 218u;
					c.QuestTownArea = 1u;
				}
				lock (gate)
				{
					activeByConnection.Remove(c.ConnectionId);
					WeeklyAccountState state = LoadOrCreateWeeklyLocked(account, week);
					state.Tiers[diff].State = cleared >= 4 ? (byte)2 : (byte)0;
					PersistWeeklyLocked(account, state);
				}
				await Send(c, 1, opcode, new byte[1] { 1 }, ct).ConfigureAwait(false);
				await Send(c, 0, RedMineCn115.RoomInfoNoti, RedMineCn115.EncodeState(0, (int)diff, Math.Clamp(cleared, 0, 3)), ct).ConfigureAwait(false);
				await PushBoardSnapshotAsync(c, player, ct).ConfigureAwait(false);
				break;
			}
			case RedMineCn115.SelectRewardOp: // C2323 BLEEDING_MINE_SELECT_REWARD (37B)
			{
				RedMineCn115.SelectRewardRequest req = RedMineCn115.ParseSelectReward(body);
				int week = battle.CurrentWeek(Clock.GetUtcNow());
				ushort? failCode = null;
				if (req.Count == 0 || req.Count > 8)
				{
					failCode = 3;
				}
				int count = (int)Math.Min(8u, req.Count);
				lock (gate)
				{
					WeeklyAccountState state = LoadOrCreateWeeklyLocked(account, week);
					HashSet<int> chosen = new();
					if (!failCode.HasValue)
					{
						for (int i = 0; i < count; i++)
						{
							int idx = req.PouchIndices[i];
							if (idx < 0 || idx >= state.Pouches.Count || !chosen.Add(idx) || state.Pouches[idx].Claimed || state.Pouches[idx].ItemId == 0)
							{
								failCode = 0x17;
								break;
							}
						}
					}
					if (!failCode.HasValue && chosen.Count == 0)
					{
						failCode = 3;
					}
					if (!failCode.HasValue && state.WeeklyClaimsUsed + chosen.Count > MaxWeeklyClaims)
					{
						failCode = 0x17;
					}
					if (!failCode.HasValue)
					{
						// Prepare next state on a clone and execute snapshot write + claim receipt + deterministic mail in ONE SQLite transaction!
						WeeklyAccountState nextState = CloneState(state);
						List<Cn110MineWeekStoreR33.RewardDelivery> deliveries = new(chosen.Count);
						foreach (int idx in chosen.OrderBy(i => i))
						{
							PouchEntry pouch = nextState.Pouches[idx];
							string claimId = string.IsNullOrWhiteSpace(pouch.ClaimId)
								? $"legacy:idx{idx}:item{pouch.ItemId}:g{pouch.Grade}"
								: pouch.ClaimId;
							pouch.ClaimId = claimId;
							pouch.Claimed = true;
							ClearFirstFixedRewardSlot(nextState.FixedRewards, pouch.ItemId);
							deliveries.Add(new Cn110MineWeekStoreR33.RewardDelivery(claimId, pouch.ItemId, "manual-select"));
						}
						nextState.WeeklyClaimsUsed += chosen.Count;
						byte[] nextBlob = JsonSerializer.SerializeToUtf8Bytes(nextState);
						long nowSec = Clock.GetUtcNow().ToUnixTimeSeconds();
						try
						{
							bool committed = battle.Store.ClaimWeeklyRewardsAtomically(
								account,
								player.Id,
								week,
								nextBlob,
								deliveries,
								nowSec,
								deliverMail: InventoryStore != null);
							if (!committed)
							{
								failCode = 0x43;
							}
							else
							{
								cache[(account, week)] = nextState;
								if (InventoryStore != null)
								{
									c.MailPollAt = 0;
								}
							}
						}
						catch (InvalidDataException ex) when (ex.Message == "Mailbox is full")
						{
							failCode = 0x43;
						}
						catch (InvalidDataException ex)
						{
							// Duplicate claim receipt or invalid claim: evict cache so next read reflects authoritative DB state.
							cache.Remove((account, week));
							log.Write(ProtocolLogLevel.Warn, "RED-MINE", $"C2323 rejected atomically: {ex.Message}", c.ConnectionId);
							failCode = 0x17;
						}
						catch (SqliteException ex)
						{
							// Snapshot or DB failure rolled back the entire transaction (0 mail sent): evict cache and fail honestly!
							cache.Remove((account, week));
							log.Write(ProtocolLogLevel.Warn, "RED-MINE", $"C2323 transaction rolled back: {ex.Message}", c.ConnectionId);
							failCode = 0x43;
						}
					}
				}
				if (failCode.HasValue)
				{
					await Send(c, 1, opcode, BuildFail(failCode.Value), ct).ConfigureAwait(false);
					return;
				}
				await Send(c, 1, opcode, new byte[1] { 1 }, ct).ConfigureAwait(false);
				await PushBoardSnapshotAsync(c, player, ct).ConfigureAwait(false);
				break;
			}
			case RedMineCn115.OpenRewardBoxOp: // C2324 BLEEDING_MINE_OPEN_REWARD_BOX (0B)
			{
				await Send(c, 1, opcode, new byte[1] { 1 }, ct).ConfigureAwait(false);
				await PushBoardSnapshotAsync(c, player, ct).ConfigureAwait(false);
				break;
			}
			case RedMineCn115.ResetTeamOp: // C2325 BLEEDING_MINE_RESET_TEAM (5B)
			{
				uint diff = Math.Min(2u, RedMineCn115.ParseTierOnly(body));
				int week = battle.CurrentWeek(Clock.GetUtcNow());
				int cleared = battle.Store.Cleared(account, player.Id, week, (int)diff + 1);
				if (cleared > 0)
				{
					await Send(c, 1, opcode, BuildFail(0x17), ct).ConfigureAwait(false);
					return;
				}
				lock (gate)
				{
					WeeklyAccountState state = LoadOrCreateWeeklyLocked(account, week);
					state.Tiers[diff].CharacterIds = Array.Empty<long>();
					state.Tiers[diff].Members = Array.Empty<RedMineCn115.MemberRef>();
					state.Tiers[diff].State = 0;
					PersistWeeklyLocked(account, state);
				}
				await Send(c, 1, opcode, new byte[1] { 1 }, ct).ConfigureAwait(false);
				await Send(c, 0, RedMineCn115.SetTeamInfoNoti, RedMineCn115.EncodeSetTeamInfo(diff, Array.Empty<RedMineCn115.MemberRef>()), ct).ConfigureAwait(false);
				await PushBoardSnapshotAsync(c, player, ct).ConfigureAwait(false);
				break;
			}
			case RedMineCn115.ComposeRewardOp: // C2326 BLEEDING_MINE_COMPOSE_REWARD (9B)
			{
				RedMineCn115.ComposeRewardRequest req = RedMineCn115.ParseComposeReward(body);
				int week = battle.CurrentWeek(Clock.GetUtcNow());
				bool ok = false;
				lock (gate)
				{
					WeeklyAccountState current = LoadOrCreateWeeklyLocked(account, week);
					WeeklyAccountState state = CloneState(current);
					if (state.ComposeRemain > 0
						&& state.Pouches.Count < 100
						&& req.FirstIndex >= 0 && req.SecondIndex >= 0
						&& req.FirstIndex != req.SecondIndex
						&& req.FirstIndex < state.Pouches.Count && req.SecondIndex < state.Pouches.Count)
					{
						PouchEntry p1 = state.Pouches[req.FirstIndex];
						PouchEntry p2 = state.Pouches[req.SecondIndex];
						if (!p1.Claimed && !p2.Claimed
							&& p1.ItemId != 0 && p2.ItemId != 0
							&& p1.Grade is >= 1 and < 3
							&& p2.Grade is >= 1 and < 3)
						{
							byte upgradedGrade = (byte)(Math.Max(p1.Grade, p2.Grade) + 1);
							uint upgradedBag = battle.Route(upgradedGrade, 3, week).Bag;
							string[] pairIds = [p1.ClaimId, p2.ClaimId];
							Array.Sort(pairIds, StringComparer.Ordinal);
							string composedClaimId = $"compose:{pairIds[0]}+{pairIds[1]}";
							p1.Claimed = true;
							p2.Claimed = true;
							state.ComposeRemain--;
							ClearFirstFixedRewardSlot(state.FixedRewards, p1.ItemId);
							ClearFirstFixedRewardSlot(state.FixedRewards, p2.ItemId);
							state.Pouches.Add(new PouchEntry
							{
								ClaimId = composedClaimId,
								ItemId = upgradedBag,
								Grade = upgradedGrade,
								Claimed = false
							});
							int fixedSlot = Array.IndexOf(state.FixedRewards, 0u);
							if (fixedSlot >= 0)
							{
								state.FixedRewards[fixedSlot] = upgradedBag;
							}
							try
							{
								PersistWeeklyLocked(account, state);
								ok = true;
							}
							catch (SqliteException ex)
							{
								cache.Remove((account, week));
								log.Write(ProtocolLogLevel.Warn, "RED-MINE", $"C2326 compose snapshot failed: {ex.Message}", c.ConnectionId);
							}
						}
					}
				}
				if (!ok)
				{
					await Send(c, 1, opcode, BuildFail(0x17), ct).ConfigureAwait(false);
					return;
				}
				await Send(c, 1, opcode, new byte[1] { 1 }, ct).ConfigureAwait(false);
				await PushBoardSnapshotAsync(c, player, ct).ConfigureAwait(false);
				break;
			}
			case RedMineCn115.DgnRetryOp: // C2327 BLEEDING_MINE_DGN_RETRY (9B)
			{
				RedMineCn115.EnterStageRequest req = RedMineCn115.ParseEnterStage(body);
				uint diff = Math.Min(2u, req.Difficulty);
				int tier = checked((int)diff) + 1;
				int week = battle.CurrentWeek(Clock.GetUtcNow());
				long[] teamIds = Array.Empty<long>();
				RedMineCn115.MemberRef[] teamRefs = Array.Empty<RedMineCn115.MemberRef>();
				ushort? failCode = null;
				string failReason = string.Empty;
				lock (gate)
				{
					WeeklyAccountState state = LoadOrCreateWeeklyLocked(account, week);
					TierSnapshot ts = state.Tiers[diff];
					if (ts.CharacterIds.Length == 0)
					{
						if (!TryValidateAndResolveTeam(c, player, state, diff, Array.Empty<RedMineCn115.MemberRef>(), out teamIds, out teamRefs, out ushort errCode, out failReason))
						{
							failCode = errCode;
						}
						else
						{
							ts.CharacterIds = teamIds;
							ts.Members = teamRefs;
							PersistWeeklyLocked(account, state);
						}
					}
					else
					{
						teamIds = ts.CharacterIds;
						teamRefs = ts.Members;
					}
				}
				if (failCode.HasValue)
				{
					await Send(c, 1, opcode, BuildFail(failCode.Value), ct).ConfigureAwait(false);
					if (!string.IsNullOrEmpty(failReason))
					{
						await Send(c, 0, 488, Cn110RaidWave3.Notice(failReason), ct).ConfigureAwait(false);
					}
					return;
				}
				if (!await adventure.OpenMineNativeAsync(c, player, tier, ct).ConfigureAwait(false))
				{
					await Send(c, 1, opcode, BuildFail(21), ct).ConfigureAwait(false);
					return;
				}
				lock (gate)
				{
					activeByConnection[c.ConnectionId] = new ActiveRelayRun
					{
						Difficulty = diff,
						Stage = Math.Min(3u, req.Stage),
						TeamCharacterIds = teamIds,
						TeamMembers = teamRefs,
						ActiveIndex = 0,
						Alive = Enumerable.Range(0, 4).Select(i => i < teamIds.Length).ToArray(),
						RevivesUsed = 0,
						StageStartedAt = Clock.GetUtcNow()
					};
				}
				await Send(c, 1, opcode, new byte[1] { 1 }, ct).ConfigureAwait(false);
				await Send(c, 0, RedMineCn115.RoomInfoNoti, RedMineCn115.EncodeState(1, (int)diff, (int)Math.Min(3u, req.Stage)), ct).ConfigureAwait(false);
				RedMineCn115.TagMemberSync[] sync = BuildTagSkillSync(c, player, teamIds, teamRefs);
				await Send(c, 0, RedMineCn115.TagSkillSyncNoti, RedMineCn115.EncodeTagSkillSync(sync), ct).ConfigureAwait(false);
				await Send(c, 0, RedMineCn115.TagActiveIndexNoti, RedMineCn115.EncodeTagActiveIndex(0u), ct).ConfigureAwait(false);
				break;
			}
			case RedMineCn115.RevivalOp: // C2328 BLEEDING_MINE_REVIVAL (0B)
			{
				uint? activeIdx = null;
				lock (gate)
				{
					if (activeByConnection.TryGetValue(c.ConnectionId, out ActiveRelayRun? active)
						&& c.QuestAdventure?.MineRun != null
						&& active.RevivesUsed < MaxRevivesPerStage)
					{
						active.RevivesUsed++;
						active.Alive[active.ActiveIndex] = true;
						activeIdx = (uint)active.ActiveIndex;
					}
				}
				if (!activeIdx.HasValue)
				{
					await Send(c, 1, opcode, BuildFail(0x17), ct).ConfigureAwait(false);
					return;
				}
				await Send(c, 1, opcode, new byte[1] { 1 }, ct).ConfigureAwait(false);
				await Send(c, 0, RedMineCn115.TagActiveIndexNoti, RedMineCn115.EncodeTagActiveIndex(activeIdx.Value), ct).ConfigureAwait(false);
				break;
			}
			case RedMineCn115.FortuneTriggerOp: // C2329 ACHIEVEMENT_CLIENT_CHECK (4B)
			{
				await Send(c, 1, opcode, new byte[1] { 1 }, ct).ConfigureAwait(false);
				break;
			}
			case RedMineCn115.TagUpdateOp: // C1452 UPDATE_TAG_TOURNAMENT_CHARACTER
			{
				RedMineCn115.TagEntry[] entries = RedMineCn115.ParseTagUpdate(body);
				RedMineCn115.MemberRef[] refs = entries.Select(e => new RedMineCn115.MemberRef(e.ServerId, 0u, e.CharSlot)).ToArray();
				int week = battle.CurrentWeek(Clock.GetUtcNow());
				long[] ids = Array.Empty<long>();
				RedMineCn115.MemberRef[] normRefs = Array.Empty<RedMineCn115.MemberRef>();
				lock (gate)
				{
					if (activeByConnection.TryGetValue(c.ConnectionId, out ActiveRelayRun? active))
					{
						WeeklyAccountState state = LoadOrCreateWeeklyLocked(account, week);
						if (refs.Length > 0 && TryValidateAndResolveTeam(c, player, state, active.Difficulty, refs, out ids, out normRefs, out _, out _))
						{
							active.TeamCharacterIds = ids;
							active.TeamMembers = normRefs;
						}
						else
						{
							ids = active.TeamCharacterIds;
							normRefs = active.TeamMembers;
						}
					}
				}
				await Send(c, 1, opcode, new byte[1] { 1 }, ct).ConfigureAwait(false);
				if (ids.Length > 0)
				{
					await Send(c, 0, RedMineCn115.TagSkillSyncNoti, RedMineCn115.EncodeTagSkillSync(BuildTagSkillSync(c, player, ids, normRefs)), ct).ConfigureAwait(false);
				}
				break;
			}
			case RedMineCn115.TagEnterableOp: // C1453 TAG_TOURNAMENT_ENTERABLE
			{
				await Send(c, 1, opcode, new byte[1] { 1 }, ct).ConfigureAwait(false);
				break;
			}
			case RedMineCn115.TagInOp: // C1460 TAG_TOURNAMENT_CHARACTER_TAG_IN (1B: nextIdx 0..3)
			{
				byte nextIdx = RedMineCn115.ParseTagMemberIndex(body);
				long[]? ids = null;
				RedMineCn115.MemberRef[]? refs = null;
				lock (gate)
				{
					if (activeByConnection.TryGetValue(c.ConnectionId, out ActiveRelayRun? active)
						&& nextIdx < active.TeamCharacterIds.Length
						&& active.Alive[nextIdx])
					{
						active.ActiveIndex = nextIdx;
						ids = active.TeamCharacterIds;
						refs = active.TeamMembers;
					}
				}
				if (ids == null || refs == null)
				{
					await Send(c, 1, opcode, BuildFail(0x17), ct).ConfigureAwait(false);
					return;
				}
				await Send(c, 1, opcode, new byte[1] { 1 }, ct).ConfigureAwait(false);
				await Send(c, 0, RedMineCn115.TagActiveIndexNoti, RedMineCn115.EncodeTagActiveIndex(nextIdx), ct).ConfigureAwait(false);
				await Send(c, 0, RedMineCn115.TagSkillSyncNoti, RedMineCn115.EncodeTagSkillSync(BuildTagSkillSync(c, player, ids, refs)), ct).ConfigureAwait(false);
				break;
			}
			case RedMineCn115.TagDieOp: // C1461 DIE_TAG_TOURNAMENT_CHARACTER (1B: activeIdx 0..3)
			{
				byte deadIdx = RedMineCn115.ParseTagMemberIndex(body);
				bool valid = false;
				int nextAlive = -1;
				lock (gate)
				{
					if (activeByConnection.TryGetValue(c.ConnectionId, out ActiveRelayRun? active)
						&& deadIdx < active.TeamCharacterIds.Length)
					{
						valid = true;
						active.Alive[deadIdx] = false;
						for (int i = 0; i < active.TeamCharacterIds.Length; i++)
						{
							if (active.Alive[i])
							{
								nextAlive = i;
								active.ActiveIndex = i;
								break;
							}
						}
					}
				}
				if (!valid)
				{
					await Send(c, 1, opcode, BuildFail(0x17), ct).ConfigureAwait(false);
					return;
				}
				await Send(c, 1, opcode, new byte[1] { 1 }, ct).ConfigureAwait(false);
				if (nextAlive >= 0)
				{
					await Send(c, 0, RedMineCn115.TagActiveIndexNoti, RedMineCn115.EncodeTagActiveIndex((uint)nextAlive), ct).ConfigureAwait(false);
				}
				break;
			}
			}
		}
		catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException)
		{
			log.Write(ProtocolLogLevel.Warn, "RED-MINE", $"C{opcode} rejected: {ex.Message}", c.ConnectionId);
			await Send(c, 1, opcode, BuildFail(3), ct).ConfigureAwait(false);
		}
	}

	private static void ClearFirstFixedRewardSlot(uint[] fixedRewards, uint itemId)
	{
		if (itemId == 0)
		{
			return;
		}
		for (int f = 0; f < fixedRewards.Length; f++)
		{
			if (fixedRewards[f] == itemId)
			{
				fixedRewards[f] = 0;
				break;
			}
		}
	}

	private static byte[] BuildFail(ushort code)
	{
		byte[] buf = new byte[3];
		buf[0] = 0;
		BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(1), code);
		return buf;
	}

	private static Task Send(GameConnectionState c, byte category, ushort opcode, byte[] plain, CancellationToken ct)
	{
		byte[] keys = c.Cn115KeyMaterial ?? throw new InvalidOperationException("Missing CN115 cipher keys");
		byte[] cipher;
		if (plain.Length == 0)
		{
			cipher = Array.Empty<byte>();
		}
		else
		{
			int rem = opcode % 14;
			int block = ((uint)(rem - 2) <= 2u || rem == 9 || rem == 12) ? 16 : (rem == 10 ? 4 : 8);
			byte[] padded = new byte[(plain.Length + block - 1) / block * block];
			plain.CopyTo(padded, 0);
			cipher = Cn115PacketCipher.Transform(keys, opcode, padded, encrypt: true);
		}
		return c.Sink.SendAsync(
			GamePacketCn115.Seal(category, opcode, cipher),
			$"CN115 RedMine {(category == 0 ? 'N' : 'S')}{opcode}",
			ct);
	}
}
