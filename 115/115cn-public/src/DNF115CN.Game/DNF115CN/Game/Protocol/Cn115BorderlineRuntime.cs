#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using DNF115CN.Pvf;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Full native runtime for Borderline / Otherworld Boundary (异面边界, ch13, [borderline], type 95, Mode 20, dungeon 100003694).
/// Wires Cn110OtherworldBoundaryR35 rules, PVF dungeon 100003694, SQLite atomic active-run/weekly/receipt/mail ledger,
/// party coordination, and offered-only memory passives with real combat stat effects.
/// </summary>
public sealed class Cn115BorderlineRuntime
{
	private static readonly int[] LutonPassives = [109117556, 109117557, 109117558];
	private static readonly int[] BirdiePassives = [109117559, 109117560, 109117561];
	private static readonly int[] YomumuPassives = [109117562, 109117563, 109117564];

	private readonly Cn115PartyDirectory parties;
	private readonly SqliteCharacterStore characters;
	private readonly SqliteInventoryStore inventoryStore;
	private readonly Cn115Inventory inventory;
	private readonly Cn110BorderlineStore store;
	private Cn115QuestAdventure? adventure;
	private readonly TimeSpan utcOffset;
	private readonly IProtocolLog log;

	public Cn115BorderlineRuntime(
		Cn115PartyDirectory parties,
		SqliteCharacterStore characters,
		SqliteInventoryStore inventoryStore,
		Cn115Inventory inventory,
		Cn110BorderlineStore store,
		Cn115QuestAdventure? adventure,
		TimeSpan utcOffset,
		IProtocolLog log)
	{
		this.parties = parties;
		this.characters = characters;
		this.inventoryStore = inventoryStore;
		this.inventory = inventory;
		this.store = store;
		this.adventure = adventure;
		this.utcOffset = utcOffset;
		this.log = log;

		// Compose our Borderline memory passive combat bonus onto inventory's live combat vector pipeline.
		Func<CharacterRecord, Cn110GuildCombatBonus>? previousDungeonBonus = inventory.DungeonCombatBonus;
		inventory.DungeonCombatBonus = ch =>
		{
			Cn110GuildCombatBonus prev = previousDungeonBonus?.Invoke(ch) ?? Cn110GuildCombatBonus.Zero;
			return prev.Combine(GetActiveCombatBonus(ch.Id));
		};
	}

	public void Attach(Cn115QuestAdventure engine)
	{
		adventure = engine ?? throw new ArgumentNullException(nameof(engine));
		engine.Borderline = this;
	}

	public sealed class ActiveBattle
	{
		public required string RunId { get; init; }
		public required long LeaderAccount { get; init; }
		public required long LeaderCharacter { get; init; }
		public required int Difficulty { get; init; } // 0=Normal, 1=Adventure, 2=Hero
		public required int Week { get; init; }
		public required DateTimeOffset StartedAt { get; init; }
		public required Cn110OtherworldBoundaryR35.Run State { get; set; }
		public List<uint> AcquiredPassives { get; } = new();
		public int[] OfferedPassives { get; set; } = new int[3];
		public bool RewardSettled { get; set; }
		public HashSet<long> SettledCharacters { get; } = new();
		public List<(long Account, long Character)> Members { get; } = new();
		internal Dictionary<(int, int), HashSet<ushort>> Deaths { get; } = new();

		public int LutonPoints { get; private set; }
		public int BirdiePoints { get; private set; }
		public int YomumuPoints { get; private set; }
		public List<int> ActiveMemoryBuffIds { get; } = new();

		public void RecomputeMemoryEffects()
		{
			int luton = 0;
			int birdie = 0;
			int yomumu = 0;
			foreach (uint pid in AcquiredPassives)
			{
				// Official contents/2024/theborderline/etc/theborderline.cos [part of memory] [on acquire benefit]
				switch (unchecked((int)pid))
				{
				case 109117556: luton += 5; break;
				case 109117557: luton += 2; break;
				case 109117558: luton += 1; break;
				case 109117559: birdie += 5; break;
				case 109117560: birdie += 2; break;
				case 109117561: birdie += 1; break;
				case 109117562: yomumu += 5; break;
				case 109117563: yomumu += 2; break;
				case 109117564: yomumu += 1; break;
				}
			}
			LutonPoints = luton;
			BirdiePoints = birdie;
			YomumuPoints = yomumu;
			ActiveMemoryBuffIds.Clear();
			// Official [memory buff passive setting]: luton 109117547..549, birdie 109117550..552, yomumu 109117553..555
			if (luton > 0)
			{
				ActiveMemoryBuffIds.Add(luton >= 5 ? 109117549 : luton >= 2 ? 109117548 : 109117547);
			}
			if (birdie > 0)
			{
				ActiveMemoryBuffIds.Add(birdie >= 5 ? 109117552 : birdie >= 2 ? 109117551 : 109117550);
			}
			if (yomumu > 0)
			{
				ActiveMemoryBuffIds.Add(yomumu >= 5 ? 109117555 : yomumu >= 2 ? 109117554 : 109117553);
			}
		}

		public Cn110GuildCombatBonus ComputeCombatBonus()
		{
			if (State.Finished || (LutonPoints == 0 && BirdiePoints == 0 && YomumuPoints == 0))
			{
				return Cn110GuildCombatBonus.Zero;
			}
			int strInt = LutonPoints * 30 + YomumuPoints * 20;
			int vitSpr = BirdiePoints * 30;
			int speed = Math.Min(30, BirdiePoints * 2);
			int bonusAtk = LutonPoints * 25 + YomumuPoints * 15;
			int crit = Math.Min(30, YomumuPoints * 2);
			return new Cn110GuildCombatBonus(
				Strength: strInt,
				Intelligence: strInt,
				Vitality: vitSpr,
				Spirit: vitSpr,
				AttackSpeedPercent: speed,
				CastSpeedPercent: speed,
				MoveSpeedPercent: speed,
				BonusAttack: bonusAtk,
				CriticalPercent: crit,
				SourceSummary: $"异面边界记忆增益(L{LutonPoints}/B{BirdiePoints}/Y{YomumuPoints})");
		}
	}

	private readonly Dictionary<long, ActiveBattle> activeByCharacter = new();
	private readonly Dictionary<int, QuestAdventureProfile> profileCache = new();
	private readonly Dictionary<long, (LogicalSession.IdentityStamp Identity, int Week)> townSynced = new();
	private readonly object gate = new();

	public TimeProvider Clock { get; set; } = TimeProvider.System;

	public PvfGameContent? LivePvf { get; set; }

	public PvfAdventureTemplates? AdventureTemplates { get; set; }

	public Cn115Fatigue? Fatigue { get; set; }

	public Cn115GmDropRules? GmDrops { get; set; }

	public Func<CharacterRecord, uint>? FameResolver { get; set; }

	public bool EnforceQuestGates { get; set; } = true;

	public Random Random { get; set; } = Random.Shared;

	public int CurrentWeek(DateTimeOffset now) => Cn110MineBattleR33.Week(now, utcOffset);

	public Cn110GuildCombatBonus GetActiveCombatBonus(long characterId)
	{
		lock (gate)
		{
			if (activeByCharacter.TryGetValue(characterId, out ActiveBattle? battle) && !battle.State.Finished)
			{
				return battle.ComputeCombatBonus();
			}
		}
		return Cn110GuildCombatBonus.Zero;
	}

	private ActiveBattle? GetOrHydrateActiveLocked(long accountId, long characterId, DateTimeOffset now)
	{
		if (activeByCharacter.TryGetValue(characterId, out ActiveBattle? cached))
		{
			return cached;
		}
		Cn110BorderlineStore.ActiveRunRecord? rec = store.ReadActiveRun(accountId, characterId);
		if (rec == null)
		{
			return null;
		}
		// If another party member already hydrated this exact RunId in memory, share that ActiveBattle instance!
		ActiveBattle? shared = activeByCharacter.Values.FirstOrDefault(b => string.Equals(b.RunId, rec.RunId, StringComparison.Ordinal));
		if (shared != null)
		{
			if (!shared.Members.Contains((accountId, characterId)))
			{
				shared.Members.Add((accountId, characterId));
			}
			activeByCharacter[characterId] = shared;
			return shared;
		}

		Cn110BorderlineStore.WeeklyState weekly = store.Read(accountId, characterId, rec.Week);
		DateTimeOffset startedAt = DateTimeOffset.FromUnixTimeSeconds(rec.StartedAt);
		DateTimeOffset deadlineAt = DateTimeOffset.FromUnixTimeSeconds(rec.DeadlineAt);
		Cn110OtherworldBoundaryR35.Run domainRun = new(
			rec.Route,
			rec.Stage,
			0,
			weekly.SyncLevel,
			weekly.SyncSpent,
			deadlineAt,
			rec.Retreated,
			false);
		ActiveBattle hydrated = new()
		{
			RunId = rec.RunId,
			LeaderAccount = rec.LeaderAccount,
			LeaderCharacter = rec.LeaderCharacter,
			Difficulty = rec.Difficulty,
			Week = rec.Week,
			StartedAt = startedAt,
			State = domainRun,
			OfferedPassives = rec.OfferedPassives.Length == 3 ? rec.OfferedPassives.ToArray() : new int[3]
		};
		hydrated.Members.Add((accountId, characterId));
		foreach (uint pid in rec.AcquiredPassives)
		{
			if (!hydrated.AcquiredPassives.Contains(pid))
			{
				hydrated.AcquiredPassives.Add(pid);
			}
		}
		hydrated.RecomputeMemoryEffects();
		activeByCharacter[characterId] = hydrated;
		return hydrated;
	}

	public void ValidateRecruitment(GameConnectionState c, PartyCn115.CreateRequest request)
	{
		if (request.Mode != BorderlineCn115.PartyMode)
		{
			return;
		}
		if (request.Capacity < 1 || request.Capacity > 4)
		{
			throw new InvalidDataException("异面边界队伍人数需在 1 至 4 人之间。");
		}
		int diff = request.ModeValue;
		if (diff is < 0 or > 2)
		{
			throw new InvalidDataException("异面边界难度无效（0=普通, 1=冒险, 2=勇士）。");
		}
		if (!Cn110OtherworldBoundaryR35.CanEnter((Cn110OtherworldBoundaryR35.Difficulty)diff))
		{
			throw new InvalidDataException("异面边界难度不可用。");
		}
		if (c.QuestTownId != BorderlineCn115.TownId || (c.QuestTownArea != BorderlineCn115.RecruitingArea && c.QuestTownArea != BorderlineCn115.WaitingArea))
		{
			throw new InvalidDataException("请在异面边界频道招募区或等候区创建队伍。");
		}
		if (c.Session.AccountId is not long acc || c.Session.SelectedCharacterId is not long chId)
		{
			throw new InvalidDataException("请先选择角色。");
		}
		CharacterRecord? player = characters.Find(acc, chId);
		if (player == null || !player.TutorialCompleted || player.Level < BorderlineCn115.MinimumLevel)
		{
			throw new InvalidDataException($"异面边界需要角色达到 {BorderlineCn115.MinimumLevel} 级并完成新手引导。");
		}
		bool ignoreLimits = GmDrops?.Snapshot.Access.IgnoreWeeklyEntryLimits == true;
		if (EnforceQuestGates && !ignoreLimits)
		{
			HashSet<uint> completed = characters.CompletedQuests(acc, chId).ToHashSet();
			if (!completed.Contains((uint)BorderlineCn115.PartyJoinQuest))
			{
				throw new InvalidDataException($"异面边界组队需要完成前置任务 {BorderlineCn115.PartyJoinQuest}。");
			}
		}
		if (!ignoreLimits)
		{
			uint fame = FameResolver?.Invoke(player) ?? inventory.Fame(player);
			uint reqFame = BorderlineCn115.DifficultyFame[diff];
			if (fame < reqFame)
			{
				throw new InvalidDataException($"异面边界该难度需要名望 {reqFame}（当前 {fame}）。");
			}
		}
	}

	public async Task SyncTownAsync(GameConnectionState c, CharacterRecord player, CancellationToken ct)
	{
		if ((c.QuestTownId ?? player.TownId) != BorderlineCn115.TownId)
		{
			townSynced.Remove(c.ConnectionId);
			return;
		}
		LogicalSession.IdentityStamp stamp = c.Session.ReadIdentity();
		DateTimeOffset now = Clock.GetUtcNow();
		int week = CurrentWeek(now);
		if (townSynced.TryGetValue(c.ConnectionId, out var prev) && prev.Identity == stamp && prev.Week == week)
		{
			return;
		}
		Cn110BorderlineStore.WeeklyState weekly = store.Read(player.AccountId, player.Id, week);
		ActiveBattle? active;
		lock (gate)
		{
			active = GetOrHydrateActiveLocked(player.AccountId, player.Id, now);
			if (active != null && !active.State.Finished && (now > active.State.Deadline || active.Week != week))
			{
				ExpireRunLocked(player.AccountId, player.Id, active);
				active = null;
			}
		}
		await PushStateAsync(c, weekly, active, ct).ConfigureAwait(false);
		if (c.Session.Owns(stamp))
		{
			townSynced[c.ConnectionId] = (stamp, week);
		}
	}

	public async Task<bool> HandleCommandAsync(GameConnectionState c, ushort opcode, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (c.Session.State != SessionState.CharacterSelected
			|| c.Session.AccountId is not long acc
			|| c.Session.SelectedCharacterId is not long chId
			|| c.Cn115KeyMaterial is not { Length: 334 } keys
			|| frame.Length < 13)
		{
			return false;
		}
		CharacterRecord? player = characters.Find(acc, chId);
		if (player == null)
		{
			return false;
		}

		// Shared opcodes C13 (leave party) / C1736 (abandon) only claim if this character belongs to a Mode=20 party or active Borderline run.
		if (opcode is BorderlineCn115.AbandonOp or BorderlineCn115.LeavePartyOp)
		{
			Cn115PartyDirectory.Snapshot? snap = parties.Find(c);
			ActiveBattle? existing;
			DateTimeOffset now = Clock.GetUtcNow();
			lock (gate)
			{
				existing = GetOrHydrateActiveLocked(acc, chId, now);
			}
			bool ownsBorderline = (snap != null && snap.Options.Mode == BorderlineCn115.PartyMode) || existing != null;
			if (!ownsBorderline)
			{
				return false;
			}
			if (opcode == BorderlineCn115.AbandonOp)
			{
				await HandleAbandonAsync(c, player, existing, ct).ConfigureAwait(false);
				return true;
			}
			// C13 leave party: abandon this member's active run if unfinished, then fall through to standard party leave handler
			if (existing != null && !existing.State.Finished)
			{
				AbandonMemberInternal(player.AccountId, player.Id, existing, refundEntry: true);
				await inventory.SyncGuildCombatBonusIfChangedAsync(c, player, ct).ConfigureAwait(false);
			}
			return false;
		}

		byte[] body = frame.Length > 13
			? Cn115PacketCipher.Transform(keys, opcode, frame.Span.Slice(13), encrypt: false)
			: Array.Empty<byte>();
		try
		{
			switch (opcode)
			{
			case BorderlineCn115.StartOp: // C2164 BORDERLINE_START (0B)
				await HandleStartAsync(c, player, ct).ConfigureAwait(false);
				return true;
			case BorderlineCn115.AcquireBenefitOp: // C2165 BORDERLINE_ACQUIRE_BENEFIT (4B)
				await HandleAcquireBenefitAsync(c, player, body, ct).ConfigureAwait(false);
				return true;
			case BorderlineCn115.SelectHigherBuffOp: // C2166 SELECT_HIGHER_DUNGEON_BUFF (9B)
				await HandleSelectHigherBuffAsync(c, player, body, ct).ConfigureAwait(false);
				return true;
			default:
				return false;
			}
		}
		catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException or SqliteException)
		{
			log.Write(ProtocolLogLevel.Warn, "BORDERLINE", $"C{opcode} rejected: {ex.Message}", c.ConnectionId);
			await Send(c, 1, opcode, BuildFail(3), ct).ConfigureAwait(false);
			return true;
		}
	}

	public async Task<bool> HandleBattleRequestAsync(GameConnectionState c, ushort opcode, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (c.Session.State != SessionState.CharacterSelected
			|| c.Session.AccountId is not long acc
			|| c.Session.SelectedCharacterId is not long chId
			|| c.Cn115KeyMaterial is not { Length: 334 } keys
			|| frame.Length < 13)
		{
			return false;
		}

		// C46 settle clear
		if (opcode == 46 && c.QuestAdventure?.BorderlineBattle is { } activeBattle)
		{
			CharacterRecord? player = characters.Find(acc, chId);
			if (player == null)
			{
				return true;
			}
			await SettleClearAsync(c, player, c.QuestAdventure, activeBattle, ct).ConfigureAwait(false);
			return true;
		}

		// C42 retreat -> return to Town 199 Area 2 keeping run & 1800s timer alive
		if (opcode == 42 && c.QuestAdventure?.BorderlineBattle is { } retreatBattle)
		{
			CharacterRecord? player = characters.Find(acc, chId);
			if (player == null)
			{
				return true;
			}
			bool persistRetreat = false;
			int stage = 0;
			int[] offered = Array.Empty<int>();
			uint[] acquired = Array.Empty<uint>();
			lock (gate)
			{
				if (!retreatBattle.State.Finished && !retreatBattle.SettledCharacters.Contains(chId))
				{
					retreatBattle.State = Cn110OtherworldBoundaryR35.Retreat(retreatBattle.State);
					persistRetreat = true;
					stage = retreatBattle.State.Stage;
					offered = retreatBattle.OfferedPassives.ToArray();
					acquired = retreatBattle.AcquiredPassives.ToArray();
				}
			}
			if (persistRetreat)
			{
				store.UpdateActiveRunProgress(acc, chId, retreatBattle.RunId, stage, retreated: true, offered, acquired);
			}
			c.QuestAdventure = null;
			c.QuestDungeonMenu = false;
			c.QuestTownId = BorderlineCn115.TownId;
			c.QuestTownArea = BorderlineCn115.WaitingArea;
			await Send(c, 1, 42, new byte[1] { 1 }, ct).ConfigureAwait(false);
			if (c.RestoreTownCompanionSelection != null)
			{
				await c.RestoreTownCompanionSelection(c, acc, chId, ct).ConfigureAwait(false);
			}
			Cn110BorderlineStore.WeeklyState weekly = store.Read(acc, chId, retreatBattle.Week);
			await PushStateAsync(c, weekly, retreatBattle, ct).ConfigureAwait(false);
			return true;
		}

		// C15 / C16 enter or resume dungeon 100003694
		if ((opcode == 15 || opcode == 16) && c.QuestAdventure == null && frame.Length > 13)
		{
			DateTimeOffset now = Clock.GetUtcNow();
			int currentWeek = CurrentWeek(now);
			ActiveBattle? active;
			lock (gate)
			{
				active = GetOrHydrateActiveLocked(acc, chId, now);
			}
			if (active == null || active.State.Finished)
			{
				return false;
			}
			byte[] plain = Cn115PacketCipher.Transform(keys, opcode, frame.Span.Slice(13), encrypt: false);
			if (plain.Length < 4 || BinaryPrimitives.ReadUInt32LittleEndian(plain) != (uint)BorderlineCn115.MainDungeonId)
			{
				return false;
			}
			if (now > active.State.Deadline || active.Week != currentWeek)
			{
				lock (gate)
				{
					ExpireRunLocked(acc, chId, active);
				}
				CharacterRecord? expiredPlayer = characters.Find(acc, chId);
				if (expiredPlayer != null)
				{
					await inventory.SyncGuildCombatBonusIfChangedAsync(c, expiredPlayer, ct).ConfigureAwait(false);
				}
				await Send(c, 1, opcode, BuildFail(0x16), ct).ConfigureAwait(false);
				return true;
			}
			if (opcode == 15)
			{
				await Send(c, 1, 15, new byte[1] { 1 }, ct).ConfigureAwait(false);
				return true;
			}
			CharacterRecord? player = characters.Find(acc, chId);
			if (player == null)
			{
				return false;
			}
			bool resumed = false;
			int stage = 0;
			int[] offered = Array.Empty<int>();
			uint[] acquired = Array.Empty<uint>();
			lock (gate)
			{
				if (active.State.Retreated)
				{
					active.State = Cn110OtherworldBoundaryR35.Resume(active.State, now);
					resumed = true;
					stage = active.State.Stage;
					offered = active.OfferedPassives.ToArray();
					acquired = active.AcquiredPassives.ToArray();
				}
			}
			if (resumed)
			{
				store.UpdateActiveRunProgress(acc, chId, active.RunId, stage, retreated: false, offered, acquired);
			}

			// Launch this player (and any co-located Mode=20 party members sharing this RunId who are waiting in town).
			List<(GameConnectionState Conn, CharacterRecord Rec)> launchTargets = new() { (c, player) };
			Cn115PartyDirectory.Snapshot? party = parties.Find(c);
			if (party != null && party.Options.Mode == BorderlineCn115.PartyMode && party.Leader == player.Id)
			{
				foreach (Cn115PartyDirectory.Member m in party.Members)
				{
					if (m.Character == player.Id || !m.Current || m.Connection == null || m.Connection.QuestAdventure != null)
					{
						continue;
					}
					CharacterRecord? mRec = characters.Find(m.Account, m.Character);
					if (mRec == null)
					{
						continue;
					}
					lock (gate)
					{
						ActiveBattle? mActive = GetOrHydrateActiveLocked(m.Account, m.Character, now);
						if (mActive != null && string.Equals(mActive.RunId, active.RunId, StringComparison.Ordinal))
						{
							launchTargets.Add((m.Connection, mRec));
						}
					}
				}
			}

			QuestAdventureProfile? sharedBorderlineProfile = null;
			if (adventure != null && launchTargets.Count > 1 && GetProfile(active.Difficulty) is { } rawBorderlineProfile)
			{
				sharedBorderlineProfile = adventure.PrepareSharedBorderlineProfile(
					launchTargets.Select(t => t.Conn).ToArray(), rawBorderlineProfile, active);
			}

			bool leaderEntered = false;
			foreach (var (targetConn, targetRec) in launchTargets)
			{
				bool entered = await LaunchDungeonAsync(targetConn, targetRec, active, ct, sharedBorderlineProfile).ConfigureAwait(false);
				if (targetRec.Id == player.Id)
				{
					leaderEntered = entered;
				}
				if (entered)
				{
					await inventory.SyncGuildCombatBonusIfChangedAsync(targetConn, targetRec, ct).ConfigureAwait(false);
					if (targetRec.Id != player.Id)
					{
						Cn110BorderlineStore.WeeklyState memberWeekly = store.Read(targetRec.AccountId, targetRec.Id, active.Week);
						await PushStateAsync(targetConn, memberWeekly, active, ct).ConfigureAwait(false);
					}
				}
			}

			if (!leaderEntered)
			{
				await Send(c, 1, 16, BuildFail(0x16), ct).ConfigureAwait(false);
				return true;
			}
			await Send(c, 1, 16, new byte[1] { 1 }, ct).ConfigureAwait(false);
			Cn110BorderlineStore.WeeklyState weekly = store.Read(acc, chId, active.Week);
			await PushStateAsync(c, weekly, active, ct).ConfigureAwait(false);
			return true;
		}

		return false;
	}

	private async Task HandleStartAsync(GameConnectionState c, CharacterRecord player, CancellationToken ct)
	{
		if (c.QuestAdventure != null)
		{
			await Send(c, 1, BorderlineCn115.StartOp, BuildFail(0x16), ct).ConfigureAwait(false);
			return;
		}

		Cn115PartyDirectory.Snapshot? party = parties.Find(c);
		int difficulty = 0;
		List<(GameConnectionState Conn, CharacterRecord Rec)> participants = new();
		if (party != null)
		{
			if (party.Options.Mode != BorderlineCn115.PartyMode || party.Leader != player.Id)
			{
				await Send(c, 1, BorderlineCn115.StartOp, BuildFail(0x16), ct).ConfigureAwait(false);
				return;
			}
			difficulty = Math.Clamp((int)party.Options.ModeValue, 0, 2);
			foreach (Cn115PartyDirectory.Member m in party.Members)
			{
				if (!m.Current || m.Connection == null || m.Connection.QuestAdventure != null)
				{
					await Send(c, 1, BorderlineCn115.StartOp, BuildFail(0x16), ct).ConfigureAwait(false);
					return;
				}
				CharacterRecord? memberRec = characters.Find(m.Account, m.Character);
				if (memberRec == null)
				{
					await Send(c, 1, BorderlineCn115.StartOp, BuildFail(0x16), ct).ConfigureAwait(false);
					return;
				}
				participants.Add((m.Connection, memberRec));
			}
		}
		else
		{
			if ((c.QuestTownId ?? player.TownId) != BorderlineCn115.TownId)
			{
				await Send(c, 1, BorderlineCn115.StartOp, BuildFail(0x16), ct).ConfigureAwait(false);
				return;
			}
			participants.Add((c, player));
		}

		DateTimeOffset now = Clock.GetUtcNow();
		int week = CurrentWeek(now);
		bool ignoreWeekly = GmDrops?.Snapshot.Access.IgnoreWeeklyEntryLimits == true;
		bool infiniteFatigue = GmDrops?.Snapshot.Access.InfiniteFatigue == true;

		// Validate level, quest gate, and fame for every party member before touching DB state.
		foreach (var (_, memberRec) in participants)
		{
			if (memberRec.Level < BorderlineCn115.MinimumLevel)
			{
				await Send(c, 1, BorderlineCn115.StartOp, BuildFail(0x16), ct).ConfigureAwait(false);
				return;
			}
			if (!ignoreWeekly)
			{
				uint fame = FameResolver?.Invoke(memberRec) ?? inventory.Fame(memberRec);
				if (fame < BorderlineCn115.DifficultyFame[difficulty])
				{
					await Send(c, 1, BorderlineCn115.StartOp, BuildFail(0x154), ct).ConfigureAwait(false);
					return;
				}
			}
		}

		Cn110BorderlineStore.PartyReserveResult reserveResult;
		ActiveBattle battle;
		int[] offeredToNotify;

		// Serialize reservation + in-memory cache update under gate so concurrent Task.WhenAll C2164 calls
		// execute atomically and only the first call charges fatigue/entries while subsequent calls reuse the run.
		lock (gate)
		{
			List<Cn110BorderlineStore.PartyReserveMember> reserveMembers = new(participants.Count);
			foreach (var (_, memberRec) in participants)
			{
				CharacterFatigueConsumption? fatigueQuote = null;
				if (Fatigue != null && !infiniteFatigue)
				{
					fatigueQuote = Fatigue.Quote(memberRec.AccountId, memberRec.Id, BorderlineCn115.FatigueCost, now);
					if (fatigueQuote == null)
					{
						// Check if all participants already own an active unexpired same-week run; if so, still allow resume!
						Cn110BorderlineStore.ActiveRunRecord? existing = store.ReadActiveRun(memberRec.AccountId, memberRec.Id);
						if (existing == null || existing.Week != week || now.ToUnixTimeSeconds() > existing.DeadlineAt)
						{
							reserveResult = new Cn110BorderlineStore.PartyReserveResult(false, false, 0x43, Array.Empty<Cn110BorderlineStore.ActiveRunRecord>(), new Dictionary<long, Cn110BorderlineStore.WeeklyState>());
							goto FinishLock;
						}
					}
				}
				reserveMembers.Add(new Cn110BorderlineStore.PartyReserveMember(memberRec.AccountId, memberRec.Id, fatigueQuote));
			}

			int route = Random.Next(0, Cn110OtherworldBoundaryR35.RouteCount);
			int[] rolledPassives = RollPassives();
			string newRunId = Guid.NewGuid().ToString("N");
			long startedAtSec = now.ToUnixTimeSeconds();
			long deadlineAtSec = now.AddSeconds(BorderlineCn115.TimeLimitSeconds).ToUnixTimeSeconds();

			reserveResult = store.ReserveOrResumePartyEntries(
				reserveMembers,
				newRunId,
				player.AccountId,
				player.Id,
				week,
				difficulty,
				route,
				startedAtSec,
				deadlineAtSec,
				rolledPassives,
				BorderlineCn115.WeeklyEntries,
				ignoreWeekly,
				startedAtSec);

			FinishLock:
			if (!reserveResult.Accepted)
			{
				battle = null!;
				offeredToNotify = Array.Empty<int>();
			}
			else if (reserveResult.Reused)
			{
				// Restore / reuse existing active run without overwriting route, stage, timer, or acquired passives!
				Cn110BorderlineStore.ActiveRunRecord primary = reserveResult.Runs[0];
				if (!activeByCharacter.TryGetValue(player.Id, out ActiveBattle? existingBattle)
					|| !string.Equals(existingBattle.RunId, primary.RunId, StringComparison.Ordinal))
				{
					Cn110BorderlineStore.WeeklyState leaderWeekly = reserveResult.WeeklyStates[player.Id];
					DateTimeOffset existingStart = DateTimeOffset.FromUnixTimeSeconds(primary.StartedAt);
					DateTimeOffset existingDeadline = DateTimeOffset.FromUnixTimeSeconds(primary.DeadlineAt);
					Cn110OtherworldBoundaryR35.Run domainRun = new(
						primary.Route,
						primary.Stage,
						0,
						leaderWeekly.SyncLevel,
						leaderWeekly.SyncSpent,
						existingDeadline,
						primary.Retreated,
						false);
					existingBattle = new ActiveBattle
					{
						RunId = primary.RunId,
						LeaderAccount = primary.LeaderAccount,
						LeaderCharacter = primary.LeaderCharacter,
						Difficulty = primary.Difficulty,
						Week = primary.Week,
						StartedAt = existingStart,
						State = domainRun,
						OfferedPassives = primary.OfferedPassives.Length == 3 ? primary.OfferedPassives.ToArray() : new int[3]
					};
					foreach (uint pid in primary.AcquiredPassives)
					{
						if (!existingBattle.AcquiredPassives.Contains(pid))
						{
							existingBattle.AcquiredPassives.Add(pid);
						}
					}
					existingBattle.RecomputeMemoryEffects();
				}
				battle = existingBattle;
				foreach (var (_, memberRec) in participants)
				{
					if (!battle.Members.Contains((memberRec.AccountId, memberRec.Id)))
					{
						battle.Members.Add((memberRec.AccountId, memberRec.Id));
					}
					activeByCharacter[memberRec.Id] = battle;
				}
				offeredToNotify = battle.OfferedPassives.ToArray();
			}
			else
			{
				Cn110BorderlineStore.ActiveRunRecord primary = reserveResult.Runs[0];
				Cn110BorderlineStore.WeeklyState leaderWeekly = reserveResult.WeeklyStates[player.Id];
				Cn110OtherworldBoundaryR35.Run domainRun = Cn110OtherworldBoundaryR35.Start(primary.Route, DateTimeOffset.FromUnixTimeSeconds(primary.StartedAt));
				for (int s = 0; s < leaderWeekly.SyncLevel; s++)
				{
					domainRun = Cn110OtherworldBoundaryR35.UpgradeHarmony(domainRun, (int)BorderlineCn115.SyncCostPerGrade);
				}
				battle = new ActiveBattle
				{
					RunId = primary.RunId,
					LeaderAccount = player.AccountId,
					LeaderCharacter = player.Id,
					Difficulty = difficulty,
					Week = week,
					StartedAt = DateTimeOffset.FromUnixTimeSeconds(primary.StartedAt),
					State = domainRun,
					OfferedPassives = primary.OfferedPassives.ToArray()
				};
				foreach (var (_, memberRec) in participants)
				{
					battle.Members.Add((memberRec.AccountId, memberRec.Id));
					activeByCharacter[memberRec.Id] = battle;
				}
				offeredToNotify = battle.OfferedPassives.ToArray();
			}
		}

		if (!reserveResult.Accepted)
		{
			await Send(c, 1, BorderlineCn115.StartOp, BuildFail(reserveResult.FailCode), ct).ConfigureAwait(false);
			return;
		}

		byte offerPendingFlag = battle.AcquiredPassives.Count == 0 ? (byte)1 : (byte)0;
		await Send(c, 1, BorderlineCn115.StartOp, new byte[1] { 1 }, ct).ConfigureAwait(false);

		foreach (var (memberConn, memberRec) in participants)
		{
			memberConn.QuestTownId = BorderlineCn115.TownId;
			memberConn.QuestTownArea = BorderlineCn115.WaitingArea;
			Cn110BorderlineStore.WeeklyState memberWeekly = reserveResult.WeeklyStates[memberRec.Id];
			await PushStateAsync(memberConn, memberWeekly, battle, ct).ConfigureAwait(false);
			if (offeredToNotify.Length >= 3)
			{
				await Send(memberConn, 0, BorderlineCn115.DropPassiveInfoNoti,
					BorderlineCn115.EncodeDropPassiveInfo(offeredToNotify[0], offeredToNotify[1], offeredToNotify[2], offerPendingFlag), ct).ConfigureAwait(false);
			}
		}
	}

	private async Task HandleAcquireBenefitAsync(GameConnectionState c, CharacterRecord player, byte[] body, CancellationToken ct)
	{
		uint passiveId = BorderlineCn115.ParseAcquireBenefit(body);
		if (!BorderlineCn115.MemoryPassiveIds.Contains(unchecked((int)passiveId)))
		{
			await Send(c, 1, BorderlineCn115.AcquireBenefitOp, BuildFail(3), ct).ConfigureAwait(false);
			return;
		}
		DateTimeOffset now = Clock.GetUtcNow();
		int[] offered = Array.Empty<int>();
		uint[] acquiredSnapshot = Array.Empty<uint>();
		string runId = string.Empty;
		int stage = 0;
		bool retreated = false;
		int week = CurrentWeek(now);
		ushort failCode = 0;
		ActiveBattle? activeBattle = null;

		lock (gate)
		{
			activeBattle = GetOrHydrateActiveLocked(player.AccountId, player.Id, now);
			if (activeBattle == null || activeBattle.State.Finished)
			{
				failCode = 0x16;
			}
			else if (now > activeBattle.State.Deadline || activeBattle.Week != week)
			{
				ExpireRunLocked(player.AccountId, player.Id, activeBattle);
				failCode = 0x16;
			}
			else if (!activeBattle.OfferedPassives.Contains(unchecked((int)passiveId)))
			{
				// Strictly reject any passive that was NOT offered in this run's N2492 choices!
				failCode = 0x17;
			}
			else if (activeBattle.AcquiredPassives.Contains(passiveId))
			{
				// Reject duplicate acquisition of an already-claimed passive.
				failCode = 0x17;
			}
			else
			{
				activeBattle.AcquiredPassives.Add(passiveId);
				activeBattle.RecomputeMemoryEffects();
				offered = activeBattle.OfferedPassives.ToArray();
				acquiredSnapshot = activeBattle.AcquiredPassives.ToArray();
				runId = activeBattle.RunId;
				stage = activeBattle.State.Stage;
				retreated = activeBattle.State.Retreated;
				week = activeBattle.Week;
			}
		}

		if (failCode != 0)
		{
			await Send(c, 1, BorderlineCn115.AcquireBenefitOp, BuildFail(failCode), ct).ConfigureAwait(false);
			return;
		}

		// Persist acquired passive to SQLite for all members sharing this run.
		List<(long Account, long Character)> membersSnapshot;
		lock (gate)
		{
			membersSnapshot = activeBattle!.Members.Count > 0
				? activeBattle.Members.ToList()
				: new List<(long, long)> { (player.AccountId, player.Id) };
		}
		foreach (var (mAcc, mChar) in membersSnapshot)
		{
			store.UpdateActiveRunProgress(mAcc, mChar, runId, stage, retreated, offered, acquiredSnapshot);
		}

		await Send(c, 1, BorderlineCn115.AcquireBenefitOp, new byte[1] { 1 }, ct).ConfigureAwait(false);
		await Send(c, 0, BorderlineCn115.DropPassiveInfoNoti, BorderlineCn115.EncodeDropPassiveInfo(
			offered.Length > 0 ? offered[0] : 0,
			offered.Length > 1 ? offered[1] : 0,
			offered.Length > 2 ? offered[2] : 0,
			0), ct).ConfigureAwait(false);
		// Push real combat stat update reflecting the newly activated Luton/Birdie/Yomumu memory buff!
		await inventory.SyncGuildCombatBonusIfChangedAsync(c, player, ct).ConfigureAwait(false);
		Cn110BorderlineStore.WeeklyState weekly = store.Read(player.AccountId, player.Id, week);
		await PushStateAsync(c, weekly, activeBattle, ct).ConfigureAwait(false);
	}

	private async Task HandleSelectHigherBuffAsync(GameConnectionState c, CharacterRecord player, byte[] body, CancellationToken ct)
	{
		BorderlineCn115.SelectHigherBuffRequest req = BorderlineCn115.ParseSelectHigherBuff(body);
		if (req.Category != BorderlineCn115.SyncCategory || req.TargetSyncLevel is < 0 or > BorderlineCn115.MaxSyncLevel)
		{
			await Send(c, 1, BorderlineCn115.SelectHigherBuffOp, BuildFail(3), ct).ConfigureAwait(false);
			return;
		}
		DateTimeOffset now = Clock.GetUtcNow();
		int week = CurrentWeek(now);
		Cn110BorderlineStore.WeeklyState current = store.Read(player.AccountId, player.Id, week);
		bool freeMaterials = GmDrops?.Snapshot.Access.FreeEntryMaterials == true;

		if (req.TargetSyncLevel == 0)
		{
			bool resetOk;
			bool mailed = false;
			try
			{
				resetOk = store.TryResetSync(player.AccountId, player.Id, week, BorderlineCn115.SyncCostItem, now.ToUnixTimeSeconds(), out _, out mailed);
			}
			catch (InvalidDataException ex) when (ex.Message == "Mailbox is full")
			{
				await Send(c, 1, BorderlineCn115.SelectHigherBuffOp, BuildFail(0x43), ct).ConfigureAwait(false);
				return;
			}
			if (!resetOk)
			{
				await Send(c, 1, BorderlineCn115.SelectHigherBuffOp, BuildFail(0xdb), ct).ConfigureAwait(false);
				return;
			}
			if (mailed)
			{
				c.MailPollAt = 0;
			}
			lock (gate)
			{
				if (activeByCharacter.TryGetValue(player.Id, out ActiveBattle? active) && !active.State.Finished)
				{
					active.State = Cn110OtherworldBoundaryR35.ResetHarmony(active.State, out _);
				}
			}
			await Send(c, 1, BorderlineCn115.SelectHigherBuffOp, new byte[1] { 1 }, ct).ConfigureAwait(false);
			await Send(c, 0, BorderlineCn115.HigherDungeonBuffNoti, BorderlineCn115.EncodeHigherDungeonBuff(0), ct).ConfigureAwait(false);
			await inventory.SendBagsAsync(c, player, ct).ConfigureAwait(false);
			return;
		}

		if (req.TargetSyncLevel <= current.SyncLevel)
		{
			await Send(c, 1, BorderlineCn115.SelectHigherBuffOp, BuildFail(1), ct).ConfigureAwait(false);
			return;
		}
		int delta = req.TargetSyncLevel - current.SyncLevel;
		uint cost = checked((uint)delta * BorderlineCn115.SyncCostPerGrade);
		if (!store.TryUpgradeSync(player.AccountId, player.Id, week, req.TargetSyncLevel, BorderlineCn115.SyncCostItem, cost, freeMaterials, out Cn110BorderlineStore.WeeklyState updated))
		{
			await Send(c, 1, BorderlineCn115.SelectHigherBuffOp, BuildFail(0x17), ct).ConfigureAwait(false);
			return;
		}
		lock (gate)
		{
			if (activeByCharacter.TryGetValue(player.Id, out ActiveBattle? active) && !active.State.Finished)
			{
				while (active.State.HarmonyLevel < updated.SyncLevel)
				{
					active.State = Cn110OtherworldBoundaryR35.UpgradeHarmony(active.State, freeMaterials ? 0 : (int)BorderlineCn115.SyncCostPerGrade);
				}
			}
		}
		await Send(c, 1, BorderlineCn115.SelectHigherBuffOp, new byte[1] { 1 }, ct).ConfigureAwait(false);
		await Send(c, 0, BorderlineCn115.HigherDungeonBuffNoti, BorderlineCn115.EncodeHigherDungeonBuff(updated.SyncLevel), ct).ConfigureAwait(false);
		await inventory.SendBagsAsync(c, player, ct).ConfigureAwait(false);
	}

	private async Task HandleAbandonAsync(GameConnectionState c, CharacterRecord player, ActiveBattle? existing, CancellationToken ct)
	{
		int week = existing?.Week ?? CurrentWeek(Clock.GetUtcNow());
		if (existing != null)
		{
			// Leader abandoning abandons the entire party run cleanly (each unsettled member gets at most 1 entry refund).
			List<(long Account, long Character)> targets;
			lock (gate)
			{
				targets = existing.LeaderCharacter == player.Id && existing.Members.Count > 0
					? existing.Members.ToList()
					: new List<(long, long)> { (player.AccountId, player.Id) };
			}
			foreach (var (mAcc, mChar) in targets)
			{
				AbandonMemberInternal(mAcc, mChar, existing, refundEntry: true);
			}
		}
		if (c.QuestAdventure?.BorderlineBattle != null)
		{
			c.QuestAdventure = null;
			c.QuestDungeonMenu = false;
			c.QuestTownId = BorderlineCn115.TownId;
			c.QuestTownArea = BorderlineCn115.RecruitingArea;
			if (c.RestoreTownCompanionSelection != null)
			{
				await c.RestoreTownCompanionSelection(c, player.AccountId, player.Id, ct).ConfigureAwait(false);
			}
		}
		await inventory.SyncGuildCombatBonusIfChangedAsync(c, player, ct).ConfigureAwait(false);
		await Send(c, 1, BorderlineCn115.AbandonOp, new byte[1] { 1 }, ct).ConfigureAwait(false);
		Cn110BorderlineStore.WeeklyState weekly = store.Read(player.AccountId, player.Id, week);
		await PushStateAsync(c, weekly, existing, ct).ConfigureAwait(false);
	}

	private void AbandonMemberInternal(long accountId, long characterId, ActiveBattle active, bool refundEntry)
	{
		lock (gate)
		{
			bool alreadySettled = active.SettledCharacters.Contains(characterId);
			store.AbandonActiveRun(accountId, characterId, active.RunId, refundEntry && !alreadySettled, out _);
			activeByCharacter.Remove(characterId);
			active.Members.RemoveAll(m => m.Character == characterId);
			if (active.Members.Count == 0 && !active.State.Finished)
			{
				active.State = Cn110OtherworldBoundaryR35.Abandon(active.State);
			}
		}
	}

	private void ExpireRunLocked(long accountId, long characterId, ActiveBattle active)
	{
		store.AbandonActiveRun(accountId, characterId, active.RunId, refundEntry: false, out _);
		activeByCharacter.Remove(characterId);
		active.Members.RemoveAll(m => m.Character == characterId);
		if (active.Members.Count == 0 && !active.State.Finished)
		{
			active.State = Cn110OtherworldBoundaryR35.Abandon(active.State);
		}
	}

	private async Task<bool> LaunchDungeonAsync(GameConnectionState c, CharacterRecord player, ActiveBattle battle, CancellationToken ct, QuestAdventureProfile? preMappedProfile = null)
	{
		QuestAdventureProfile? profile = GetProfile(battle.Difficulty);
		if (profile == null)
		{
			return false;
		}
		if (adventure == null)
		{
			return false;
		}
		return await adventure.OpenBorderlineAsync(c, player, profile, battle, ct, preMappedProfile).ConfigureAwait(false);
	}

	private QuestAdventureProfile? GetProfile(int difficulty)
	{
		if (LivePvf == null || AdventureTemplates == null)
		{
			return null;
		}
		lock (profileCache)
		{
			if (!profileCache.TryGetValue(difficulty, out QuestAdventureProfile? profile))
			{
				QuestAdventureProfile built = new PvfAdventureBuilder(LivePvf, AdventureTemplates)
					.BuildLegacyRaid(BorderlineCn115.MainDungeonId, 0, 0, AdventureTemplates.Ordinary).Profile;
				profile = built with
				{
					EntryDifficulties = new byte[3] { 0, 1, 2 },
					NoFatigue = true,
					DisableExperience = true,
					DisableDrop = false,
					DisableCardReward = false,
					NoClearGold = true,
					Experience = 0
				};
				profileCache[difficulty] = profile;
			}
			return profile;
		}
	}

	private async Task SettleClearAsync(GameConnectionState c, CharacterRecord player, QuestAdventureState run, ActiveBattle battle, CancellationToken ct)
	{
		if (!run.Loaded || !run.Clear)
		{
			return;
		}
		Cn110BorderlineStore.WeeklyState weeklyAfter;
		if (!run.Settled)
		{
			DateTimeOffset now = Clock.GetUtcNow();
			bool ignoreRewardCap = GmDrops?.Snapshot.Access.IgnoreRewardLimits == true;
			bool cardReward;
			lock (gate)
			{
				// Compute cleared stage view WITHOUT mutating battle.State to Finished before DB commit succeeds!
				Cn110OtherworldBoundaryR35.Run clearedView = battle.State.Stage >= 1
					? battle.State
					: Cn110OtherworldBoundaryR35.ClearStage(battle.State);
				cardReward = Cn110OtherworldBoundaryR35.CardReward(clearedView);
			}

			Cn110BorderlineStore.SettlementResult settled;
			try
			{
				settled = store.CommitSettlementWithMail(
					player.AccountId,
					player.Id,
					battle.RunId,
					battle.Week,
					battle.Difficulty,
					BorderlineCn115.WeeklyRewards,
					ignoreRewardCap,
					cardReward,
					BorderlineCn115.SyncCostItem,
					now.ToUnixTimeSeconds());
			}
			catch (InvalidDataException ex) when (ex.Message == "Mailbox is full")
			{
				// Atomic rollback guaranteed: rewards_used & sync_level untouched, active run intact for retry after freeing mailbox!
				log.Write(ProtocolLogLevel.Warn, "BORDERLINE", $"C46 settlement deferred because mailbox is full char={player.Id} run={battle.RunId}", c.ConnectionId);
				await Send(c, 0, 488, Cn110RaidWave3.Notice("邮箱已满，异面边界奖励暂未发放，请清理邮箱后重试结算。"), ct).ConfigureAwait(false);
				await Send(c, 1, 46, BuildFail(0x43), ct).ConfigureAwait(false);
				return;
			}
			catch (Exception ex) when (ex is InvalidDataException or SqliteException)
			{
				log.Write(ProtocolLogLevel.Warn, "BORDERLINE", $"C46 settlement failed atomically char={player.Id} run={battle.RunId}: {ex.Message}", c.ConnectionId);
				await Send(c, 0, 488, Cn110RaidWave3.Notice("异面边界结算暂未完成，请稍后重试。"), ct).ConfigureAwait(false);
				await Send(c, 1, 46, BuildFail(0x43), ct).ConfigureAwait(false);
				return;
			}

			// DB commit succeeded! Now update in-memory state cleanly.
			lock (gate)
			{
				if (battle.State.Stage < 1)
				{
					battle.State = Cn110OtherworldBoundaryR35.ClearStage(battle.State);
				}
				battle.SettledCharacters.Add(player.Id);
				if (settled.RewardGranted)
				{
					battle.RewardSettled = true;
				}
				activeByCharacter.Remove(player.Id);
				bool allSettled = battle.Members.Count == 0 || battle.Members.All(m => battle.SettledCharacters.Contains(m.Character));
				if (allSettled)
				{
					battle.State = Cn110OtherworldBoundaryR35.Abandon(battle.State);
				}
			}

			if (settled.RewardGranted && !settled.AlreadySettled)
			{
				c.MailPollAt = 0;
			}
			run.Settled = true;
			run.ClearGold = 0;
			weeklyAfter = settled.WeeklyAfter;
			await inventory.SyncGuildCombatBonusIfChangedAsync(c, player, ct).ConfigureAwait(false);
			if (adventure != null)
			{
				await adventure.CompleteBorderlineSettlementAsync(c, player, run, ct).ConfigureAwait(false);
			}
		}
		else
		{
			weeklyAfter = store.Read(player.AccountId, player.Id, battle.Week);
		}
		await PushStateAsync(c, weeklyAfter, battle, ct).ConfigureAwait(false);
	}

	private int[] RollPassives()
	{
		// Official contents/2024/theborderline/etc/theborderline.cos defines 3 memory piece families:
		// Yomumu (109117562..564), Birdie (109117559..561), Luton (109117556..558).
		// Roll one piece from each family so all 3 spirits are represented without duplicate spirit offers.
		int yomumu = YomumuPassives[Random.Next(YomumuPassives.Length)];
		int birdie = BirdiePassives[Random.Next(BirdiePassives.Length)];
		int luton = LutonPassives[Random.Next(LutonPassives.Length)];
		return [luton, birdie, yomumu];
	}

	private async Task PushStateAsync(GameConnectionState c, Cn110BorderlineStore.WeeklyState weekly, ActiveBattle? active, CancellationToken ct)
	{
		int stateCode = 0;
		int reasonCode = 0;
		int elapsed = 0;
		int route = 0;
		int diff = 0;
		int stage = 0;
		ushort buffScore = 0;
		if (active != null)
		{
			route = active.State.Route + 1;
			diff = active.Difficulty;
			stage = active.State.Stage;
			elapsed = Math.Clamp((int)(Clock.GetUtcNow() - active.StartedAt).TotalSeconds, 0, BorderlineCn115.TimeLimitSeconds);
			buffScore = checked((ushort)Math.Clamp(active.LutonPoints + active.BirdiePoints + active.YomumuPoints, 0, ushort.MaxValue));
			bool memberFinished = active.State.Finished || (c.Session.SelectedCharacterId is long chId && active.SettledCharacters.Contains(chId));
			if (memberFinished)
			{
				stateCode = active.RewardSettled ? 3 : 4;
				reasonCode = active.RewardSettled ? 1 : 2;
			}
			else
			{
				stateCode = active.State.Retreated ? 2 : 1;
			}
		}
		byte[] n2491 = BorderlineCn115.EncodeInfo(
			stateCode,
			reasonCode,
			elapsed,
			route,
			diff,
			stage,
			(short)Math.Max(0, BorderlineCn115.WeeklyEntries - weekly.EntriesUsed),
			(short)Math.Max(0, BorderlineCn115.WeeklyRewards - weekly.RewardsUsed),
			(ushort)weekly.SyncLevel,
			buffScore);
		await Send(c, 0, BorderlineCn115.InfoNoti, n2491, ct).ConfigureAwait(false);
		await Send(c, 0, BorderlineCn115.HigherDungeonBuffNoti, BorderlineCn115.EncodeHigherDungeonBuff(weekly.SyncLevel), ct).ConfigureAwait(false);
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
			$"CN115 Borderline {(category == 0 ? 'N' : 'S')}{opcode}",
			ct);
	}
}
