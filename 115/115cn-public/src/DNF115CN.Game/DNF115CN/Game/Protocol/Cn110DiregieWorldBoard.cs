#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115RaidPreparation
{
	private static readonly bool DiregieWorldPublicationEnabled = true;

	private const string DiregieSelectionHex = "00000001000000000000000000000000000000000015000000000001000000000000000000000000000001000000D0CA0D7A3C0000000000";

	private const string DiregieClearHex = "2A4F0000A713773F3F00000000000000";

	private const string DiregieInfoHex = "07F3F50500000000000000000000000015000BFFFFFFFFFFFFFF0001000000010001000100FFFFFFFF3D01AC6AE820200D159E3C3A4300000000000000000000";

	private const string DiregieMapPrefixHex = "000000E70E8B2B0000FFFFFFFF00000000FFFFFFFFFFFFFFFF00000000000001";

	private const string DiregieMapTrailerHex = "C84AF87444";

	private const string DiregieAdventureStatusHex = "0000BC000800E3000000FDD845B73700";

	private const string DiregieSceneUserHex = "010100015741C09B3500000000000000";

	private const string DiregieSundry2399Hex = "03000000B2F2F5050B1601000B1601000B1601000B1601000B1601000B160100B3F2F5050B1601000B1601000B1601000B1601000B1601000B160100C6F4F505BD870000BD870000BD870000BD870000BD870000BD870000";

	private const string DiregieSundry2698Hex = "010000000000000000000000000000000000000000000000";

	private const string DiregieSundry1726Hex = "0B2EEFF505026EEFF5050123F1F5050226F1F5050229F1F5050261F1F5050262F1F50502A8F2F50502A9F2F5050295F4F505025EF5F505020000000000000000";

	private const string DiregieTownReturnFallbackHex = "04009C00040000000000EE8089F63A00";

	private const string DiregieSettlementExitHex = "010102C52024763F0000000000000000";

	private sealed class DiregieMoveState
	{
		public int Target;

		public int Dungeon;

		public byte CurrentRoomX;

		public byte CurrentRoomY;

		public byte BossX;

		public byte BossY;

		public long DepartAt;

		public DateTimeOffset ArriveAt;

		public bool Arrived;

		public bool Cleared;

		public int ActorBase;

		public uint ObjectInstance;

		public readonly HashSet<ushort> RemainingMonsters = new HashSet<ushort>();

		public readonly HashSet<(byte X, byte Y)> VisitedRooms = new HashSet<(byte, byte)>();

		public readonly Dictionary<(byte X, byte Y), (byte[][] Records, HashSet<ushort> CombatEntities)> AllocatedRoomRecords = new Dictionary<(byte, byte), (byte[][], HashSet<ushort>)>();
	}

	private sealed record DiregiePendingBossMove(
		uint Instance,
		uint TargetNode,
		uint LureInstance,
		uint LureIndex,
		int LureFace,
		uint LureNode,
		DateTimeOffset Due);

	private sealed class DiregieRoomLoadBarrier
	{
		public DateTimeOffset StartedAt;

		public bool Released;

		public readonly Dictionary<long, GameConnectionState> Expected = new Dictionary<long, GameConnectionState>();

		public readonly HashSet<long> Loaded = new HashSet<long>();
	}

	private sealed record DiregieDeathRecord(ushort X, ushort Y, long ConnectionId, int Generation);

	private sealed record DiregiePendingFieldTransition(
		string RunKey,
		byte Party,
		DateTimeOffset Due,
		int Node,
		int Dungeon,
		uint Instance,
		bool EnterHardPhase4 = false,
		bool WithdrawReenterHardPhase4 = false);

	private sealed class DiregieObjectState(DiregieWorldState world)
	{
		public uint Instance;

		public uint Index;

		public uint Node;

		public uint OriginNode;

		public byte[] Body = Array.Empty<byte>();

		public bool Removed;

		public DateTimeOffset? SpawnAt;

		public long MaxHp = world.ObjectMaxHp;

		public long CureHp { get; set; }

		public long TotalDamage;

		public readonly long[] PartyDamage = new long[4];

		public long[] PartyCommitted { get; } = new long[4];

		public sbyte HpLockIndex { get; set; } = -1;

		public int[] InfectionTypes { get; } = new int[3] { -1, -1, -1 };

		public long EffectiveMaxHp => MaxHp + Math.Max(0L, CureHp);

		public readonly Dictionary<byte, long> PartyDamageOffset = new Dictionary<byte, long>();

		public bool ApplyCumulativePartyDamage(byte partyNo, long reportedTotal)
		{
			long reported = reportedTotal == long.MinValue ? long.MaxValue : Math.Abs(reportedTotal);
			if (reported <= 0)
			{
				return false;
			}
			int slot = partyNo is >= 1 and <= 3 ? partyNo : 0;
			long prevParty = PartyDamage[slot];
			long otherParties = Math.Max(0L, TotalDamage - prevParty);
			if (!PartyDamageOffset.TryGetValue((byte)slot, out long offset))
			{
				offset = (prevParty > 0 && reported < prevParty) ? prevParty : 0L;
				PartyDamageOffset[(byte)slot] = offset;
			}
			long effectiveTotal = offset + reported;
			long totalCeiling = EffectiveMaxHp;
			long maxForParty = Math.Max(0L, totalCeiling - otherParties);
			long nextParty = Math.Clamp(effectiveTotal, prevParty, Math.Max(prevParty, maxForParty));
			if (nextParty <= prevParty)
			{
				return false;
			}
			PartyDamage[slot] = nextParty;
			TotalDamage = Math.Min(totalCeiling, otherParties + nextParty);
			return true;
		}

		public void SnapshotPartyDamageOffset(byte partyNo)
		{
			int slot = partyNo is >= 1 and <= 3 ? partyNo : 0;
			PartyDamageOffset[(byte)slot] = PartyDamage[slot];
		}

		public void CompleteDamage(byte partyNo)
		{
			long totalCeiling = EffectiveMaxHp;
			if (TotalDamage >= totalCeiling)
			{
				return;
			}
			int slot = partyNo is >= 1 and <= 3 ? partyNo : 0;
			long remaining = totalCeiling - TotalDamage;
			PartyDamage[slot] += remaining;
			TotalDamage = totalCeiling;
		}

		public void SetBodyFlagsAndInfections(byte? flag1 = null, int[]? infections = null)
		{
			if (Body.Length != DiregieWorldCn115.ObjectWidth - 16)
			{
				return;
			}
			if (flag1.HasValue)
			{
				Body[1] = flag1.Value;
			}
			if (infections != null)
			{
				for (int i = 0; i < 3; i++)
				{
					int val = i < infections.Length ? infections[i] : -1;
					InfectionTypes[i] = val;
					BinaryPrimitives.WriteInt32LittleEndian(Body.AsSpan(36 + i * 4, 4), val);
				}
			}
		}

		public void SetAiState(int aiKind, int aiTarget = -1)
		{
			if (Body.Length != DiregieWorldCn115.ObjectWidth - 16)
			{
				return;
			}
			BinaryPrimitives.WriteInt32LittleEndian(Body.AsSpan(8, 4), aiKind);
			BinaryPrimitives.WriteInt32LittleEndian(Body.AsSpan(12, 4), aiTarget);
		}

		public DiregieWorldCn115.ObjectHpRow ToObjectHpRow() =>
			new DiregieWorldCn115.ObjectHpRow(
				checked((int)Instance),
				MaxHp,
				PartyDamage[0],
				PartyDamage[1],
				PartyDamage[2],
				PartyDamage[3],
				HpLockIndex,
				CureHp,
				PartyCommitted[0],
				PartyCommitted[1],
				PartyCommitted[2],
				PartyCommitted[3]);
	}

	private sealed class DiregieOutboxPacket
	{
		public long Seq;

		public DateTimeOffset Due;

		public ushort Opcode;

		public byte[] Body = Array.Empty<byte>();

		public string Note = string.Empty;

		public uint Instance;

		public bool Cancelled;
	}

	private sealed class DiregieFusionState
	{
		public uint Result;

		public readonly List<uint> Materials = new List<uint>();

		public DateTimeOffset Due;
	}

	private sealed class DiregieHardConsumingState
	{
		public uint FeedInstance;

		public DateTimeOffset EatDue;

		public DateTimeOffset RestoreDue;

		public bool EatApplied;
	}

	private sealed class DiregieWorldState(uint nativeFilter)
	{
		// 固定本次攻坚的倍率；新生对象、首发 N2788、重连快照和机制阈值共用。
		public int HpScalePercent { get; } = 100 + ParseRaidExtraHpPercent(nativeFilter);
		public int ObjectMaxHp => 100 * HpScalePercent;
		public long ScaleHp(long baseHp) => checked(baseHp * HpScalePercent / 100L);

		public long BaseDeadline;

		public int Phase = 1;

		public int NextInstance = 8;

		public bool Phase2Scheduled;

		public double EnergyExact;

		public int EnergyValue;

		public int ChargeGauge;

		public const int ChargeMax = 4000000;

		public bool ChargeActivated;

		public Dictionary<ushort, int> MemberParryingGauge { get; } = new();

		public HashSet<byte> HardNode77ParryingChargedParties { get; } = new();

		public Dictionary<ushort, (int Type, bool Purified)> MemberInfections { get; } = new();

		public int SuccessInfectionCount { get; set; }

		public int HardDealConsumingTimePoint { get; set; }

		public DateTimeOffset? HardRecoverHpPenaltyDue { get; set; }

		public bool HardRecoverHpPenaltyRepeating { get; set; }

		public Dictionary<uint, int> CustomSymbols { get; } = new();

		public HashSet<int> UsedNobleSacrifices { get; } = new();

		public bool HardPhase2ParryingPending { get; set; }

		public DateTimeOffset? HardPhase2ParryingDue { get; set; }

		public bool HardPhase2InfectionPending { get; set; }

		public DateTimeOffset? HardPhase2InfectionDue { get; set; }

		public bool HardPhase4AutoPullPending { get; set; }

		public List<DiregieWorldCn115.BuffRow> ActiveHardBuffs { get; } = new();

		public List<DiregieHardConsumingState> HardDealConsumingPending { get; } = new();

		public DateTimeOffset EnergyUpdatedAt;

		public bool EnergyFailure;

		public bool FailureTriggered;

		public DateTimeOffset? FailedAt;

		public long NextOutboxSeq = 1;

		public bool Phase1BossDead;

		public bool Phase2FinalDead;

		public string Difficulty = "normal";

		public int HardPhase = 1;

		public bool HardSharedCleared;

		public bool HardBattle;

		public bool HardPhase2Scheduled;

		public bool HardPhase3Started;

		public bool HardPhase4Cleared;

		public DateTimeOffset? HardPhase4AiTimerRefreshAt;

		public bool NormalPhase2ConsumingTriggered;

		public DateTimeOffset? NormalPhase2ConsumingRestoreAt;

		public uint NormalPhase2ConsumingInstance;

		public DateTimeOffset? HardPhaseDeadline;

		public DateTimeOffset? HardDirtyBloodAt;

		public DateTimeOffset? HardPollutionTickAt;

		public int? PendingEnergyReset;

		public DateTimeOffset? PendingEnergyResetAt;

		public readonly Dictionary<int, int> IslandHp = new Dictionary<int, int>
		{
			[121] = 10000,
			[123] = 10000,
			[125] = 10000,
			[127] = 10000
		};

		public readonly List<(int Node, int SymbolId, DateTimeOffset StartAt)> IslandOccupations = new List<(int, int, DateTimeOffset)>();

		public DateTimeOffset? NextIslandTickAt;

		public bool OccupationStopped;

		public int SynthesizeCount;

		public readonly Dictionary<uint, (uint Index, int Node)> Cradle = new Dictionary<uint, (uint, int)>();

		public readonly List<DiregiePendingBossMove> BossMoves = new List<DiregiePendingBossMove>();

		public readonly List<(uint Instance, DateTimeOffset Due)> CoreMoves = new List<(uint, DateTimeOffset)>();

		public int ForcedSynthesizeCount;

		public DiregieFusionState? Fusion;

		public DateTimeOffset? SynthesisDue;

		public uint SynthesisTimerInstance;

		public readonly List<(uint Instance, uint TargetNode, DateTimeOffset Due, bool IsSlime)> LinkMoves = new List<(uint, uint, DateTimeOffset, bool)>();

		public readonly List<(uint Index, uint Hp, DateTimeOffset Due)> Resurrections = new List<(uint, uint, DateTimeOffset)>();

		public readonly List<DiregieObjectState> Objects = new List<DiregieObjectState>();

		public readonly List<DiregieOutboxPacket> Outbox = new List<DiregieOutboxPacket>();
	}

	private readonly Dictionary<(string RunKey, byte Party), int> diregieNodes = new Dictionary<(string, byte), int>();

	private readonly Dictionary<(string RunKey, byte Party), DiregieMoveState> diregieMoves = new Dictionary<(string, byte), DiregieMoveState>();

	private readonly Dictionary<string, int> diregieActorNext = new Dictionary<string, int>(StringComparer.Ordinal);

	private readonly Dictionary<long, (string RunKey, byte Party)> diregieRooms = new Dictionary<long, (string, byte)>();

	private readonly Dictionary<(string RunKey, byte Party, long Character), DiregieDeathRecord> diregieDeaths = new Dictionary<(string, byte, long), DiregieDeathRecord>();

	private int diregieDeathGen;

	private readonly Dictionary<(string RunKey, byte Party), DiregieRoomLoadBarrier> diregieLoadBarriers = new Dictionary<(string, byte), DiregieRoomLoadBarrier>();

	/// <summary>切图 C37 加载同步屏障的最大等待时长，超时后自动放行避免黑屏死锁。</summary>
	public TimeSpan DiregieLoadBarrierTimeout { get; set; } = TimeSpan.FromSeconds(15);

	private readonly Dictionary<(string RunKey, byte Party, int Phase), int> diregiePhaseCoinsUsed = new Dictionary<(string, byte, int), int>();

	private readonly Dictionary<string, DiregieWorldState> diregieWorlds = new Dictionary<string, DiregieWorldState>(StringComparer.Ordinal);

	private readonly Dictionary<long, (long Account, long Character, DateTimeOffset Due, string? RunKey)> diregieTownPending = new Dictionary<long, (long, long, DateTimeOffset, string?)>();

	private readonly Dictionary<(string RunKey, byte Party), DiregiePendingFieldTransition> diregiePendingField = new Dictionary<(string, byte), DiregiePendingFieldTransition>();

	private readonly Dictionary<string, DateTimeOffset> diregieCardsAt = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);

	/// <summary>节点通关后切回场地副本 Shift_Map 的缓冲时间（生产环境设 1.5s，避免 7ms 硬切撕裂角色技能态/模型；单测默认 0 保持同步）。</summary>
	public TimeSpan DiregieClearFieldDelay { get; set; } = TimeSpan.Zero;

	/// <summary>困难四阶段撤退（C72）后自动重新拉入 100004683 的等待时长，避免客户端因 Phase4_Delezie 阻力锁（0x605b7f7）卡死。</summary>
	public TimeSpan DiregieHardPhase4WithdrawReenterDelay { get; set; } = TimeSpan.FromSeconds(5);

	/// <summary>PVF 内容入口：狄瑞吉节点→副本/地图查表（GetDiregieNodeRooms / GetDiregieFieldRoom）。</summary>
	public PvfGameContent? Content { get; set; }

	/// <summary>回城模板（TutorialReturnHex / TutorialAreaHex / TutorialAreaUsersHex）。</summary>
	public Cn115BootstrapOptions? Bootstrap { get; set; }

	/// <summary>攻坚战通关后通知赛季系统入账每周经验。</summary>
	public Action<CharacterRecord, int, string, string>? SeasonRaidClear { get; set; }

	/// <summary>攻坚战通关入账后，向仍在线成员推送 2798/2852 赛季快照。</summary>
	public Func<GameConnectionState, CharacterRecord, CancellationToken, Task>? SeasonRaidNotify { get; set; }

	internal bool UseDiregieInteractiveBoard =>
		Content != null && runs != null && admission != null && catalog != null && catalog.Entries.ContainsKey(DiregieRaidCn115.RaidId);

	private void InvokeSeasonRaidClear(long account, long character, int raidId, string difficulty, string runId)
	{
		if (SeasonRaidClear == null || projection == null)
		{
			return;
		}
		CharacterRecord? record = projection.FindCharacter(account, character);
		if (record == null)
		{
			return;
		}
		try
		{
			SeasonRaidClear(record, raidId, difficulty, runId);
		}
		catch (Exception ex)
		{
			log.Write(ProtocolLogLevel.Warn, "CN115-SEASON", "Raid season clear callback failed: " + ex.Message);
		}
	}

	private async Task InvokeSeasonRaidNotifyAsync(GameConnectionState c, long account, long character, CancellationToken ct)
	{
		if (SeasonRaidNotify == null || projection == null || c.Disconnected.IsCancellationRequested)
		{
			return;
		}
		CharacterRecord? record = projection.FindCharacter(account, character);
		if (record == null)
		{
			return;
		}
		try
		{
			await SeasonRaidNotify(c, record, ct).ConfigureAwait(false);
		}
		catch (Exception ex)
		{
			log.Write(ProtocolLogLevel.Warn, "CN115-SEASON", "Raid season refresh failed: " + ex.Message, c.ConnectionId);
		}
	}

	private void ReportSeasonRaidClear(ModernRaidRun run)
	{
		if (SeasonRaidClear == null || projection == null)
		{
			return;
		}
		string runId = run.Id.ToString("N");
		foreach (ModernRaidRun.Member member in run.Members)
		{
			if (!member.Expired)
			{
				InvokeSeasonRaidClear(member.Account, member.Character, run.RaidId, run.Difficulty, runId);
			}
		}
	}

	private async Task NotifySeasonRaidAsync(ModernRaidRun run, CancellationToken ct)
	{
		if (SeasonRaidNotify == null || projection == null)
		{
			return;
		}
		Cn115RaidDirectory.Snapshot? snapshot = raids.FindRun(run.Id.ToString("N"));
		if (snapshot == null)
		{
			return;
		}
		foreach (Cn115RaidDirectory.Member member in snapshot.Members.Where(Current))
		{
			await InvokeSeasonRaidNotifyAsync(member.Connection!, member.Account, member.Character, ct).ConfigureAwait(false);
		}
	}

	private static byte ResolveDiregieParty(Cn115RaidDirectory.Snapshot? raid, ModernRaidRun? run, long character)
	{
		byte party = run?.Members.FirstOrDefault(m => m.Character == character)?.Party
			?? raid?.Members.FirstOrDefault(m => m.Character == character)?.Party
			?? 1;
		return party == 0 ? (byte)1 : party;
	}

	private Cn115RaidDirectory.Member[] DiregieRecipients(ModernRaidRun run, byte? party = null)
	{
		Cn115RaidDirectory.Snapshot? raid;
		try
		{
			raid = raids.FindRun(run.Id.ToString("N"));
		}
		catch
		{
			return Array.Empty<Cn115RaidDirectory.Member>();
		}
		if (raid == null)
		{
			return Array.Empty<Cn115RaidDirectory.Member>();
		}
		byte normalizedParty = party.HasValue && party.Value > 0 ? party.Value : (byte)0;
		return raid.Members
			.Where(m => Current(m) && m.Connection != null && run.Owns(m.Account, m.Character, m.Connection.ConnectionId)
				&& (normalizedParty == 0 || ResolveDiregieParty(raid, run, m.Character) == normalizedParty))
			.OrderBy(m => m.Seat)
			.ToArray();
	}

	private int DiregieLocation(ModernRaidRun run, byte party = 1)
	{
		byte normalized = party == 0 ? (byte)1 : party;
		return diregieNodes.TryGetValue((run.Id.ToString("N"), normalized), out int value) ? value : 0;
	}

	public bool IsDiregieRoom(long connectionId) => diregieRooms.ContainsKey(connectionId);

	/// <summary>P0-3: 清理指定攻坚运行的所有内存状态，防止长时运行泄漏。</summary>
	private void CleanupDiregieState(string? runKey, bool clearPendingTown = false)
	{
		if (string.IsNullOrEmpty(runKey))
		{
			return;
		}
		diregieWorlds.Remove(runKey);
		diregieActorNext.Remove(runKey);
		diregieCardsAt.Remove(runKey);
		foreach (var key in diregieNodes.Keys.Where(k => k.RunKey == runKey).ToArray())
		{
			diregieNodes.Remove(key);
		}
		foreach (var key in diregieMoves.Keys.Where(k => k.RunKey == runKey).ToArray())
		{
			diregieMoves.Remove(key);
		}
		foreach (var key in diregiePendingField.Keys.Where(k => k.RunKey == runKey).ToArray())
		{
			diregiePendingField.Remove(key);
		}
		foreach (var key in diregieLoadBarriers.Keys.Where(k => k.RunKey == runKey).ToArray())
		{
			diregieLoadBarriers.Remove(key);
		}
		foreach (var key in diregiePhaseCoinsUsed.Keys.Where(k => k.RunKey == runKey).ToArray())
		{
			diregiePhaseCoinsUsed.Remove(key);
		}
		foreach (long connId in diregieRooms.Where(kv => kv.Value.RunKey == runKey).Select(kv => kv.Key).ToArray())
		{
			diregieRooms.Remove(connId);
		}
		foreach (var key in diregieDeaths.Keys.Where(k => k.RunKey == runKey).ToArray())
		{
			diregieDeaths.Remove(key);
		}
		if (clearPendingTown)
		{
			foreach (long connId in diregieTownPending.Where(kv => kv.Value.RunKey == runKey).Select(kv => kv.Key).ToArray())
			{
				diregieTownPending.Remove(connId);
			}
		}
	}

	private void ClearDiregiePartyDeaths(string runKey, byte party)
	{
		foreach (var key in diregieDeaths.Keys.Where(k => k.RunKey == runKey && k.Party == party).ToArray())
		{
			diregieDeaths.Remove(key);
		}
	}

	private void ClearDiregieConnectionDeath(long connectionId)
	{
		foreach (var kv in diregieDeaths.Where(kv => kv.Value.ConnectionId == connectionId).ToArray())
		{
			diregieDeaths.Remove(kv.Key);
		}
	}

	public GameConnectionState[] GetDiregieRoomPartyConnections(GameConnectionState c)
	{
		if (!diregieRooms.TryGetValue(c.ConnectionId, out var roomCtx))
		{
			return new[] { c };
		}
		List<GameConnectionState> list = new List<GameConnectionState>();
		Cn115RaidDirectory.Snapshot? raid = raids.FindRun(roomCtx.RunKey) ?? raids.Find(c);
		if (raid != null)
		{
			foreach (Cn115RaidDirectory.Member m in raid.Members.OrderBy(m => m.Seat))
			{
				if (Current(m) && m.Connection != null
					&& diregieRooms.TryGetValue(m.Connection.ConnectionId, out var peerCtx)
					&& peerCtx.RunKey == roomCtx.RunKey && peerCtx.Party == roomCtx.Party)
				{
					list.Add(m.Connection);
				}
			}
		}
		if (!list.Contains(c))
		{
			list.Add(c);
		}
		return list.ToArray();
	}

	public bool BeginDiregieDeath(GameConnectionState c, long character, ushort x, ushort y)
	{
		if (!diregieRooms.TryGetValue(c.ConnectionId, out var roomCtx))
		{
			return false;
		}
		var key = (roomCtx.RunKey, roomCtx.Party, character);
		int gen = Interlocked.Increment(ref diregieDeathGen);
		diregieDeaths[key] = new DiregieDeathRecord(x, y, c.ConnectionId, gen);
		return true;
	}

	/// <summary>
	/// 1.1.0 Ch.8 #7: 一阶段塞加普 (100004609) 全队阵亡且复活币耗尽或超时时，将整支小队驱逐回城镇并释放房间，
	/// 防止全员倒地卡死在塞加普副本内。
	/// </summary>
	public async Task<bool> TryBanishDiregieSalgeiferWipeAsync(GameConnectionState c, CancellationToken ct, bool forceTimeout = false)
	{
		if (!diregieRooms.TryGetValue(c.ConnectionId, out var roomCtx) || runs == null)
		{
			return false;
		}
		string runKey = roomCtx.RunKey;
		byte party = roomCtx.Party;
		if (!diregieMoves.TryGetValue((runKey, party), out DiregieMoveState? move) || move.Cleared || move.Dungeon != 100004609)
		{
			return false;
		}
		if (!diregieWorlds.TryGetValue(runKey, out DiregieWorldState? world) || world.Phase != 1 || world.Difficulty == "hard")
		{
			return false;
		}
		if (c.Session.AccountId is not long acc || c.Session.SelectedCharacterId is not long ch)
		{
			return false;
		}
		ModernRaidRun? run = runs.Find(new SpecialDungeonOwner(acc, ch), runKey, Clock.GetUtcNow());
		if (run == null || run.Closed)
		{
			return false;
		}
		Cn115RaidDirectory.Member[] partyMembers = DiregieRecipients(run, party);
		if (partyMembers.Length == 0)
		{
			return false;
		}
		if (!forceTimeout)
		{
			bool allDead = partyMembers.All(m => diregieDeaths.ContainsKey((runKey, party, m.Character)));
			int coinLimit = run.Phase.CoinLimit ?? 0;
			int coinsUsed = diregiePhaseCoinsUsed.GetValueOrDefault((runKey, party, world.Phase));
			if (!allDead || (coinLimit > 0 && coinsUsed < coinLimit))
			{
				return false;
			}
		}
		foreach (Cn115RaidDirectory.Member m in partyMembers)
		{
			if (m.Connection != null)
			{
				await SendDiregieTownReturnPacketAsync(m.Connection, m.Character, ct).ConfigureAwait(false);
				diregieRooms.Remove(m.Connection.ConnectionId);
				ClearDiregieConnectionDeath(m.Connection.ConnectionId);
			}
		}
		SnapshotDiregiePartyDamageOffsets(runKey, party);
		ClearDiregiePartyDeaths(runKey, party);
		diregieLoadBarriers.Remove((runKey, party));
		diregiePendingField.Remove((runKey, party));
		diregieMoves.Remove((runKey, party));
		diregieNodes[(runKey, party)] = 0;
		await Publish(run, ct).ConfigureAwait(false);
		log.Write(ProtocolLogLevel.Info, "RAID", $"Diregie salgeifer banish run={runKey} party={party} forceTimeout={forceTimeout}", c.ConnectionId);
		return true;
	}

	public bool CanDiregieRevive(GameConnectionState reviver, long targetCharacter, out ushort x, out ushort y, out string runKey, out int generation)
	{
		x = 0;
		y = 0;
		runKey = string.Empty;
		generation = 0;
		if (!diregieRooms.TryGetValue(reviver.ConnectionId, out var roomCtx))
		{
			return false;
		}
		var deathKey = (roomCtx.RunKey, roomCtx.Party, targetCharacter);
		if (!diregieDeaths.TryGetValue(deathKey, out DiregieDeathRecord? death))
		{
			return false;
		}
		long reviverChar = reviver.Session.SelectedCharacterId ?? 0;
		// 允许自救或同队存活队友代为复活；死亡状态不可代救他人
		if (reviverChar != targetCharacter && diregieDeaths.ContainsKey((roomCtx.RunKey, roomCtx.Party, reviverChar)))
		{
			return false;
		}
		if (runs != null && reviver.Session.AccountId is long account && reviverChar > 0)
		{
			ModernRaidRun? run = runs.Find(new SpecialDungeonOwner(account, reviverChar), roomCtx.RunKey, Clock.GetUtcNow());
			if (run != null && run.Phase.CoinLimit is int coinLimit && coinLimit >= 0)
			{
				int phaseIndex = diregieWorlds.TryGetValue(roomCtx.RunKey, out DiregieWorldState? world)
					? world.Phase
					: run.PhaseIndex;
				var coinKey = (roomCtx.RunKey, roomCtx.Party, phaseIndex);
				int used = diregiePhaseCoinsUsed.GetValueOrDefault(coinKey);
				if (used >= coinLimit)
				{
					log.Write(ProtocolLogLevel.Warn, "REVIVE", $"Diregie revive rejected coin limit={coinLimit} used={used} party={roomCtx.Party} phase={phaseIndex}", reviver.ConnectionId);
					return false;
				}
			}
		}
		x = death.X;
		y = death.Y;
		runKey = roomCtx.RunKey;
		generation = death.Generation;
		return true;
	}

	public bool CommitDiregieRevive(GameConnectionState reviver, long targetCharacter)
	{
		if (!diregieRooms.TryGetValue(reviver.ConnectionId, out var roomCtx))
		{
			return false;
		}
		var deathKey = (roomCtx.RunKey, roomCtx.Party, targetCharacter);
		if (!diregieDeaths.Remove(deathKey))
		{
			return false;
		}
		long reviverChar = reviver.Session.SelectedCharacterId ?? 0;
		if (runs != null && reviver.Session.AccountId is long account && reviverChar > 0)
		{
			ModernRaidRun? run = runs.Find(new SpecialDungeonOwner(account, reviverChar), roomCtx.RunKey, Clock.GetUtcNow());
			if (run != null && run.Phase.CoinLimit is int coinLimit && coinLimit >= 0)
			{
				int phaseIndex = diregieWorlds.TryGetValue(roomCtx.RunKey, out DiregieWorldState? world)
					? world.Phase
					: run.PhaseIndex;
				var coinKey = (roomCtx.RunKey, roomCtx.Party, phaseIndex);
				diregiePhaseCoinsUsed[coinKey] = diregiePhaseCoinsUsed.GetValueOrDefault(coinKey) + 1;
			}
		}
		return true;
	}

	public bool TryDiregieRevive(GameConnectionState c, long character, out ushort x, out ushort y)
	{
		if (!CanDiregieRevive(c, character, out x, out y, out _, out _))
		{
			return false;
		}
		return CommitDiregieRevive(c, character);
	}

	private byte[][] AllocateDiregieRecords(string runKey, PvfGameContent.DiregieNodeRoom room, out int actorBase, out ushort[] combatEntities)
	{
		return AllocateDiregieSubRoomRecords(runKey, room.Records, room.NonBlockingEntities, out actorBase, out combatEntities);
	}

	private byte[][] AllocateDiregieSubRoomRecords(string runKey, byte[][] records, ushort[]? nonBlockingEntities, out int actorBase, out ushort[] combatEntities)
	{
		actorBase = diregieActorNext.TryGetValue(runKey, out int next) ? next : 10000;
		if (records.Length == 0)
		{
			combatEntities = Array.Empty<ushort>();
			return Array.Empty<byte[]>();
		}
		byte[][] copy = new byte[records.Length][];
		List<ushort> combat = new List<ushort>(records.Length);
		for (int i = 0; i < records.Length; i++)
		{
			copy[i] = (byte[])records[i].Clone();
			ushort originalEntity = copy[i].Length >= 8 ? BinaryPrimitives.ReadUInt16LittleEndian(copy[i].AsSpan(6)) : (ushort)0;
			ushort assignedEntity = checked((ushort)(actorBase + i));
			BinaryPrimitives.WriteUInt16LittleEndian(copy[i].AsSpan(6), assignedEntity);
			bool isNonBlocking = nonBlockingEntities != null && nonBlockingEntities.Contains(originalEntity);
			byte actorKind = copy[i].Length > 13 ? copy[i][13] : (byte)0;
			bool isPassiveKind = actorKind == 5 || (actorKind >= 7 && actorKind <= 8);
			if (!isNonBlocking && !isPassiveKind)
			{
				combat.Add(assignedEntity);
			}
		}
		if (combat.Count == 0)
		{
			for (int i = 0; i < copy.Length; i++)
			{
				combat.Add(checked((ushort)(actorBase + i)));
			}
		}
		diregieActorNext[runKey] = actorBase + records.Length;
		combatEntities = combat.ToArray();
		return copy;
	}

	private static byte[][] CloneDiregieRecords(byte[][] records)
	{
		if (records.Length == 0)
		{
			return Array.Empty<byte[]>();
		}
		byte[][] copy = new byte[records.Length][];
		for (int i = 0; i < records.Length; i++)
		{
			copy[i] = (byte[])records[i].Clone();
		}
		return copy;
	}

	private PvfGameContent.DiregieNodeRoom? ResolveDiregieDungeonOrNodeRoom(string difficulty, int dungeon, int node)
	{
		if (dungeon <= 0 || Content == null)
		{
			return null;
		}
		IReadOnlyDictionary<int, PvfGameContent.DiregieNodeRoom>? variantRooms = Content.GetDiregieNodeRooms(difficulty);
		if (variantRooms != null && variantRooms.TryGetValue(node, out PvfGameContent.DiregieNodeRoom? nodeMatch) && nodeMatch.Dungeon == dungeon)
		{
			return nodeMatch;
		}
		return Content.GetDiregieDungeonRoom(dungeon, node);
	}

	private PvfGameContent.DiregieNodeRoom? ResolveDiregieEnteredRoom(string runKey, int dungeon, int node)
	{
		if (dungeon > 0 && Content != null)
		{
			string difficulty = diregieWorlds.TryGetValue(runKey, out DiregieWorldState? world)
				? (world.Difficulty ?? "normal")
				: "normal";
			PvfGameContent.DiregieNodeRoom? byDungeon = ResolveDiregieDungeonOrNodeRoom(difficulty, dungeon, node);
			if (byDungeon != null)
			{
				return byDungeon;
			}
		}
		return ResolveDiregieRoom(runKey, node);
	}

	private PvfGameContent.DiregieNodeRoom? ResolveDiregieRoom(string runKey, int node)
	{
		DateTimeOffset now = Clock.GetUtcNow();
		if (diregieWorlds.TryGetValue(runKey, out DiregieWorldState? world))
		{
			string difficulty = world.Difficulty ?? "normal";
			// 困难模式四阶段点击 77 号中心位或 5/6/7 号终局位时，均进入四阶段最终战 100004683（即使 100 号对象仍保活在 77 号，也绝不回退到已通关的 100004600）
			if (difficulty == "hard" && world.HardPhase >= 4 && (node == 77 || node is 5 or 6 or 7))
			{
				int finalDungeon = Content?.GetDiregieObjectDungeon(200, difficulty) ?? 100004683;
				if (finalDungeon <= 0)
				{
					finalDungeon = 100004683;
				}
				PvfGameContent.DiregieNodeRoom? hardFinalRoom = Content?.GetDiregieDungeonRoom(finalDungeon, node);
				if (hardFinalRoom != null)
				{
					log.Write(ProtocolLogLevel.Info, "RAID", $"Diregie node {node} difficulty=hard phase4 redirect -> dungeon={hardFinalRoom.Dungeon}/{hardFinalRoom.MapId}");
					return hardFinalRoom;
				}
			}
			DiregieObjectState? live = world.Objects.FirstOrDefault(o => !o.Removed && o.Node == (uint)node && (!o.SpawnAt.HasValue || o.SpawnAt.GetValueOrDefault() <= now));
			if (live != null)
			{
				int dungeon = Content?.GetDiregieObjectDungeon(checked((int)live.Index), difficulty) ?? 0;
				PvfGameContent.DiregieNodeRoom? byObject = dungeon > 0 ? ResolveDiregieDungeonOrNodeRoom(difficulty, dungeon, node) : null;
				if (byObject != null)
				{
					log.Write(ProtocolLogLevel.Info, "RAID", $"Diregie node {node} difficulty={difficulty} object instance={live.Instance} index={live.Index} -> dungeon={byObject.Dungeon}/{byObject.MapId}");
					return byObject;
				}
				IReadOnlyDictionary<int, PvfGameContent.DiregieNodeRoom>? rooms2 = Content?.GetDiregieNodeRooms(difficulty);
				if (rooms2 != null && rooms2.TryGetValue((int)(live.OriginNode != 0 ? live.OriginNode : live.Node), out PvfGameContent.DiregieNodeRoom? originRoom))
				{
					log.Write(ProtocolLogLevel.Info, "RAID", $"Diregie node {node} difficulty={difficulty} object instance={live.Instance} origin={live.OriginNode} -> dungeon={originRoom.Dungeon}/{originRoom.MapId}");
					return originRoom;
				}
			}
			IReadOnlyDictionary<int, PvfGameContent.DiregieNodeRoom>? variantRooms = Content?.GetDiregieNodeRooms(difficulty);
			if (variantRooms != null && variantRooms.TryGetValue(node, out PvfGameContent.DiregieNodeRoom? variantRoom))
			{
				return variantRoom;
			}
			// 困难/单人模式下点到空节点时绝不回退普通难度表（防止如困难模式点 109 误入普通 100004638）
			if (difficulty != "normal")
			{
				return null;
			}
		}
		IReadOnlyDictionary<int, PvfGameContent.DiregieNodeRoom>? rooms = Content?.GetDiregieNodeRooms();
		if (rooms != null && rooms.TryGetValue(node, out PvfGameContent.DiregieNodeRoom? room))
		{
			return room;
		}
		return null;
	}

	internal async Task<bool> TryHandleDiregieBoardCommandAsync(GameConnectionState c, ushort op, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (!UseDiregieInteractiveBoard)
		{
			return false;
		}
		Cn115RaidDirectory.Snapshot? raid = raids.Find(c);
		if (raid?.RunId == null || raid.Options.Raid != DiregieRaidCn115.RaidId || diregieSingleRunsR1740.ContainsKey(raid.Key))
		{
			return false;
		}
		if (op == 2366)
		{
			await HandleDiregieMoveAsync(c, frame, ct, requestOp: 2366, allowSafeFieldTransit: true).ConfigureAwait(false);
			return true;
		}
		if (op == 2370)
		{
			string runKey = raid.RunId;
			ushort memberKey = c.Session.SelectedCharacterId is long selChar && selChar > 0
				? checked((ushort)selChar)
				: (ushort)0;
			bool activated = false;
			int afterCharge = 0;
			bool isHardWorld = false;
			if (diregieWorlds.TryGetValue(runKey, out DiregieWorldState? world))
			{
				lock (world)
				{
					isHardWorld = world.Difficulty == "hard";
					bool memberFull = memberKey != 0
						&& world.MemberParryingGauge.TryGetValue(memberKey, out int curGauge)
						&& curGauge >= DiregieWorldState.ChargeMax;
					bool legacyFull = !isHardWorld && world.ChargeGauge >= DiregieWorldState.ChargeMax;
					if (memberFull || legacyFull)
					{
						if (memberKey != 0)
						{
							world.MemberParryingGauge[memberKey] = 0;
						}
						world.ChargeGauge = 0;
						world.ChargeActivated = true;
						activated = true;
						afterCharge = 0;
					}
					else
					{
						afterCharge = memberKey != 0 && world.MemberParryingGauge.TryGetValue(memberKey, out int g)
							? g
							: world.ChargeGauge;
					}
				}
			}
			await TrySend(c, 1, 2370, new byte[8] { (byte)(activated ? 1 : 0), 0, 0, 0, 0, 0, 0, 0 }, ct).ConfigureAwait(false);
			if (activated && runs != null && c.Session.AccountId is long acc && c.Session.SelectedCharacterId is long ch &&
				runs.Find(new SpecialDungeonOwner(acc, ch), runKey, Clock.GetUtcNow()) is { } activeRun)
			{
				byte[] limitBody = memberKey != 0
					? DiregieWorldCn115.EncodeParrying(memberKey, 0)
					: DiregieWorldCn115.EncodeLimit(afterCharge, DiregieWorldState.ChargeMax);
				foreach (Cn115RaidDirectory.Member m in DiregieRecipients(activeRun))
				{
					await TrySend(m.Connection!, 0, DiregieWorldCn115.Limit, limitBody, ct).ConfigureAwait(false);
				}
			}
			log.Write(ProtocolLogLevel.Info, "RAID", $"Diregie C2370 parrying charge member={memberKey} hard={isHardWorld} activated={activated} charge={afterCharge} len={frame.Length}", c.ConnectionId);
			return true;
		}
		log.Write(ProtocolLogLevel.Info, "RAID", $"Diregie board command C{op} acknowledged len={frame.Length}", c.ConnectionId);
		await TrySend(c, 1, op, new byte[8] { 1, 0, 0, 0, 0, 0, 0, 0 }, ct).ConfigureAwait(false);
		return true;
	}

	internal async Task<bool> TryHandleBoardMoveC2367Async(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (frame.Length != 21 || !UseDiregieInteractiveBoard)
		{
			return false;
		}
		Cn115RaidDirectory.Snapshot? raid = raids.Find(c);
		if (raid?.RunId == null || raid.Options.Raid != DiregieRaidCn115.RaidId || diregieSingleRunsR1740.ContainsKey(raid.Key))
		{
			return false;
		}
		await HandleDiregieMoveAsync(c, frame, ct).ConfigureAwait(false);
		return true;
	}

	// Client 14369CCA0 writes five bytes. Callers copy the portal location at +1.
	// Neither the prefix nor any transport tail is a fallback destination.
	private static int ResolveDiregieC2366Target(byte[] body, int currentNode, PvfModernRaidCatalog.Location[] locations)
	{
		if (body.Length is not (8 or 16)) return -1;
		int node = BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(1, 4));
		if (node <= 0 || node >= 120 || node == currentNode || !Array.Exists(locations, l => l.Index == node)) return -1;
		if (currentNode == 0) return node;
		var source = Array.Find(locations, l => l.Index == currentNode);
		return source?.MovableLocations?.Contains(node) == true ? node : -1;
	}

	public Task HandleDiregieMoveAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct) =>
		HandleDiregieMoveAsync(c, frame, ct, requestOp: 2367, allowSafeFieldTransit: false);

	private async Task HandleDiregieMoveAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct, ushort requestOp, bool allowSafeFieldTransit)
	{
		Cn115RaidDirectory.Snapshot? raid = raids.Find(c);
		string? runId = raid?.RunId;
		if (runId == null || runs == null)
		{
			return;
		}
		byte[]? cn115KeyMaterial = c.Cn115KeyMaterial;
		bool validLength = requestOp == 2367
			? frame.Length == 21
			: frame.Length is 21 or 29;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334) return;
		if (!validLength)
		{
			if (requestOp == 2366) await TrySend(c, 1, requestOp, new byte[8], ct).ConfigureAwait(false);
			return;
		}
		if (raid!.Options.Raid == PvfMichaelaCatalog.RaidId)
		{
			await HandleMichaelaField(c, requestOp, frame, ct).ConfigureAwait(false);
			return;
		}
		if (!c.Session.AccountId.HasValue || !c.Session.SelectedCharacterId.HasValue)
		{
			return;
		}
		long account = c.Session.AccountId.Value;
		long character = c.Session.SelectedCharacterId.Value;
		DateTimeOffset now = Clock.GetUtcNow();
		try
		{
			ModernRaidRun? run = runs.Find(new SpecialDungeonOwner(account, character), runId, now);
			if (run == null || run.RaidId != DiregieRaidCn115.RaidId || run.Closed || !run.Owns(account, character, c.ConnectionId))
			{
				return;
			}
			bool fighting = run.State == ModernRaidRun.RunState.Fighting || (run.State == ModernRaidRun.RunState.Waiting && run.Capture().PhaseStartedAt.HasValue);
			if (!fighting)
			{
				return;
			}
			string runKey = run.Id.ToString("N");
			byte party = ResolveDiregieParty(raid, run, character);
			int from = DiregieLocation(run, party);
			byte[] body = Cn115PacketCipher.Transform(cn115KeyMaterial, requestOp, frame.Span.Slice(13), encrypt: false);
			int target;
			if (requestOp == 2366)
			{
				target = ResolveDiregieC2366Target(body, from, run.Phase.Locations);
				log.Write(ProtocolLogLevel.Info, "RAID", $"Diregie C2366 portal move len={frame.Length} raw={Convert.ToHexString(body)} from={from} target={target}", c.ConnectionId);
			}
			else
			{
				target = BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(1));
			}
			if (target <= 0 || target >= 120)
			{
				if (requestOp == 2366)
				{
					await TrySend(c, 1, requestOp, new byte[8], ct).ConfigureAwait(false);
				}
				return;
			}
			// P2-1: 仅小队长有权驱动小队进图/切点
			long partyLeader = ResolveDiregiePartyLeader(raid, run, party);
			if ((requestOp == 2366 || partyLeader > 0) && partyLeader != character)
			{
				log.Write(ProtocolLogLevel.Info, "RAID", $"Diregie C{requestOp} rejected: non-leader char={character} leader={partyLeader} party={party}", c.ConnectionId);
				await TrySend(c, 1, requestOp, new byte[8], ct).ConfigureAwait(false);
				return;
			}
			// P2-2: 战斗进行中（未清完且仍在战斗房间内）禁止直接 C2366/C2367 强跳其他点位，防止切图撕裂或刷图
			if (diregieMoves.TryGetValue((runKey, party), out DiregieMoveState? existingMove)
				&& !existingMove.Cleared && existingMove.RemainingMonsters.Count > 0
				&& diregieRooms.TryGetValue(c.ConnectionId, out var activeRoom)
				&& activeRoom.RunKey == runKey && activeRoom.Party == party)
			{
				log.Write(ProtocolLogLevel.Info, "RAID", $"Diregie C{requestOp} rejected: party={party} still in combat node={existingMove.Target} remaining={existingMove.RemainingMonsters.Count}", c.ConnectionId);
				await TrySend(c, 1, requestOp, new byte[8], ct).ConfigureAwait(false);
				return;
			}
			// P2-2: 跨小队节点互斥锁——另一支在线小队正在攻打同一节点时拒绝重复进图
			bool occupiedByOtherParty = diregieMoves.Any(kv =>
				kv.Key.RunKey == runKey && kv.Key.Party != party && kv.Value.Target == target && !kv.Value.Cleared
				&& DiregieRecipients(run, kv.Key.Party).Any(m => m.Connection != null && diregieRooms.ContainsKey(m.Connection.ConnectionId)));
			if (occupiedByOtherParty)
			{
				log.Write(ProtocolLogLevel.Info, "RAID", $"Diregie C{requestOp} rejected: node={target} already occupied by another party", c.ConnectionId);
				await TrySend(c, 1, requestOp, new byte[8], ct).ConfigureAwait(false);
				return;
			}
			// 困难模式一阶段锁定 100 号核心节点（77 号位），二阶段才解锁
			if (diregieWorlds.TryGetValue(runKey, out DiregieWorldState? moveWorld) && moveWorld.Difficulty == "hard" && moveWorld.HardPhase < 2)
			{
				DiregieObjectState? targetObj = moveWorld.Objects.FirstOrDefault(o => !o.Removed && o.Node == (uint)target && (!o.SpawnAt.HasValue || o.SpawnAt.GetValueOrDefault() <= now));
				if (targetObj != null && targetObj.Index == 100u)
				{
					log.Write(ProtocolLogLevel.Info, "RAID", $"Diregie hard phase1 locked node={target} index=100 rejected", c.ConnectionId);
					await TrySend(c, 1, requestOp, new byte[8], ct).ConfigureAwait(false);
					return;
				}
			}
			// Creatable locations are not live bosses. An unresolved live object is not safe transit.
			PvfGameContent.DiregieNodeRoom? room;
			bool safeTransit = false;
			if (allowSafeFieldTransit)
			{
				if (moveWorld == null || Content == null)
				{
					await TrySend(c, 1, requestOp, new byte[8], ct).ConfigureAwait(false);
					return;
				}
				var live = moveWorld.Objects.FirstOrDefault(o => !o.Removed && o.Node == (uint)target && (!o.SpawnAt.HasValue || o.SpawnAt.Value <= now));
				bool hard = moveWorld.Difficulty == "hard";
				if (hard && moveWorld.HardPhase >= 4 && target is 77 or 5 or 6 or 7)
					room = ResolveDiregieRoom(runKey, target);
				else if (live != null)
				{
					int dungeon = Content.GetDiregieObjectDungeon(checked((int)live.Index), moveWorld.Difficulty ?? "normal");
					room = dungeon > 0 ? ResolveDiregieDungeonOrNodeRoom(moveWorld.Difficulty ?? "normal", dungeon, target) : null;
				}
				else
				{
					room = null;
					safeTransit = !(hard && target == 77 && moveWorld.HardPhase < 2);
				}
			}
			else room = ResolveDiregieRoom(runKey, target);
			if (room == null)
			{
				if (safeTransit)
				{
					PvfGameContent.DiregieNodeRoom? field = Content?.GetDiregieFieldRoom();
					if (field != null)
					{
						diregiePendingField.Remove((runKey, party));
						diregieMoves.Remove((runKey, party));
						diregieNodes[(runKey, party)] = target;
						log.Write(ProtocolLogLevel.Info, "RAID", $"Diregie safe portal move C{requestOp} party={party} {from} -> {target} field={field.Dungeon}/{field.MapId}", c.ConnectionId);
						await Publish(run, ct).ConfigureAwait(false);

						Cn115RaidDirectory.Member[] fieldRecipients = DiregieRecipients(run, party);
						if (fieldRecipients.Length == 0)
						{
							return;
						}
						byte[] transitRoute = DiregieWorldCn115.EncodeRoute(from, target);
						byte[] arrivedRoute = DiregieWorldCn115.EncodeRoute(target, target);
						long transitAt = now.ToUnixTimeSeconds();
						byte[] transitClock = DiregieWorldCn115.EncodeRouteClock(transitAt);
						byte[] transitSymbol = DiregieWorldCn115.EncodeSymbols(new[] { new KeyValuePair<uint, int>(152u, 1) });
						foreach (Cn115RaidDirectory.Member m in fieldRecipients)
						{
							GameConnectionState mc = m.Connection!;
							await TrySend(mc, 0, DiregieWorldCn115.Route, transitRoute, ct).ConfigureAwait(false);
							await TrySend(mc, 0, DiregieWorldCn115.RouteClock, transitClock, ct).ConfigureAwait(false);
							await TrySend(mc, 0, DiregieWorldCn115.Symbols, transitSymbol, ct).ConfigureAwait(false);
							await TrySend(mc, 0, DiregieWorldCn115.Route, arrivedRoute, ct).ConfigureAwait(false);
							await TrySend(mc, 0, DiregieWorldCn115.RouteClock, transitClock, ct).ConfigureAwait(false);
						}
						if (!await SendDiregieRoomToPartyAsync(runKey, party, fieldRecipients, field.Dungeon, field.MapId, field.BossX, field.BossY, Array.Empty<byte[]>(), ct, field.StartX, field.StartY, combat: false).ConfigureAwait(false))
						{
							return;
						}
						await TrySend(c, 1, requestOp, new byte[8] { 1, 0, 0, 0, 0, 0, 0, 0 }, ct).ConfigureAwait(false);
						await SendDiregieRoomSundryToPartyAsync(fieldRecipients, ct).ConfigureAwait(false);
						return;
					}
				}
				log.Write(ProtocolLogLevel.Warn, "RAID", $"Diregie node {target} has no dungeon mapping", c.ConnectionId);
				await TrySend(c, 1, requestOp, new byte[8], ct).ConfigureAwait(false);
				return;
			}
			diregiePendingField.Remove((runKey, party));
			SnapshotDiregiePartyDamageOffsets(runKey, party);
			diregieNodes[(runKey, party)] = target;
			log.Write(ProtocolLogLevel.Info, "RAID", $"Diregie move C{requestOp} party={party} {from} -> {target}", c.ConnectionId);
			await Publish(run, ct).ConfigureAwait(false);

			Cn115RaidDirectory.Member[] partyRecipients = DiregieRecipients(run, party);
			if (partyRecipients.Length == 0)
			{
				return;
			}
			byte[] routeBody = DiregieWorldCn115.EncodeRoute(from, target);
			long departedAt = now.ToUnixTimeSeconds();
			byte[] routeClockBody = DiregieWorldCn115.EncodeRouteClock(departedAt);
			byte[] symbolBody = DiregieWorldCn115.EncodeSymbols(new[] { new KeyValuePair<uint, int>(152u, 1) });
			foreach (Cn115RaidDirectory.Member m in partyRecipients)
			{
				GameConnectionState mc = m.Connection!;
				await TrySend(mc, 0, DiregieWorldCn115.Route, routeBody, ct).ConfigureAwait(false);
				await TrySend(mc, 0, DiregieWorldCn115.RouteClock, routeClockBody, ct).ConfigureAwait(false);
				await TrySend(mc, 0, DiregieWorldCn115.Symbols, symbolBody, ct).ConfigureAwait(false);
			}

			log.Write(ProtocolLogLevel.Info, "RAID", $"Diregie room party={party} node={target} dungeon={room.Dungeon} map={room.MapId} start=({room.StartX},{room.StartY}) boss=({room.BossX},{room.BossY}) subrooms={room.SubRooms.Count} records={room.Records.Length} members={partyRecipients.Length}", c.ConnectionId);
			byte[][] allocated = AllocateDiregieRecords(runKey, room, out int actorBase, out ushort[] combatEntities);
			if (!await SendDiregieRoomToPartyAsync(runKey, party, partyRecipients, room.Dungeon, room.MapId, room.BossX, room.BossY, allocated, ct, room.StartX, room.StartY, combat: true).ConfigureAwait(false))
			{
				return;
			}
			await TrySend(c, 1, requestOp, new byte[8] { 1, 0, 0, 0, 0, 0, 0, 0 }, ct).ConfigureAwait(false);
			await SendDiregieRoomSundryToPartyAsync(partyRecipients, ct).ConfigureAwait(false);

			diregieWorlds.TryGetValue(runKey, out DiregieWorldState? enterWorld);
			bool enteringHardPhase4Final = enterWorld != null && enterWorld.Difficulty == "hard" && enterWorld.HardPhase >= 4 && room.Dungeon == 100004683;
			DiregieObjectState? enteredObj = enterWorld?.Objects.FirstOrDefault(o => !o.Removed && o.Node == (uint)target && (!o.SpawnAt.HasValue || o.SpawnAt.GetValueOrDefault() <= now));
			if (enteringHardPhase4Final && enterWorld != null)
			{
				enteredObj = enterWorld.Objects.FirstOrDefault(o => !o.Removed && o.Index == 100u && (!o.SpawnAt.HasValue || o.SpawnAt.GetValueOrDefault() <= now))
					?? enteredObj
					?? enterWorld.Objects.FirstOrDefault(o => !o.Removed && o.Index == 200u && (!o.SpawnAt.HasValue || o.SpawnAt.GetValueOrDefault() <= now));
				byte[] arrivedRoute = DiregieWorldCn115.EncodeRoute(target, target);
				foreach (Cn115RaidDirectory.Member m in partyRecipients)
				{
					await TrySend(m.Connection!, 0, DiregieWorldCn115.Route, arrivedRoute, ct).ConfigureAwait(false);
				}
				await SendDiregieHardPhase4ObjectSyncAsync(runKey, enterWorld, partyRecipients, now, ct).ConfigureAwait(false);
			}
			else if (enteredObj == null && enterWorld != null && enterWorld.Difficulty == "hard" && enterWorld.HardPhase >= 4 && target is 77 or 5 or 6 or 7)
			{
				enteredObj = enterWorld.Objects.FirstOrDefault(o => !o.Removed && o.Index == 100u && (!o.SpawnAt.HasValue || o.SpawnAt.GetValueOrDefault() <= now))
					?? enterWorld.Objects.FirstOrDefault(o => !o.Removed && o.Index == 200u && (!o.SpawnAt.HasValue || o.SpawnAt.GetValueOrDefault() <= now));
			}
			DiregieMoveState moveState = new DiregieMoveState
			{
				Target = target,
				Dungeon = room.Dungeon,
				CurrentRoomX = room.StartX,
				CurrentRoomY = room.StartY,
				BossX = room.BossX,
				BossY = room.BossY,
				DepartAt = departedAt,
				ArriveAt = enteringHardPhase4Final ? now : now.AddSeconds(20.0),
				Arrived = enteringHardPhase4Final,
				ActorBase = actorBase,
				ObjectInstance = enteredObj?.Instance ?? 0u
			};
			moveState.VisitedRooms.Add((room.StartX, room.StartY));
			moveState.AllocatedRoomRecords[(room.StartX, room.StartY)] = (CloneDiregieRecords(allocated), new HashSet<ushort>(combatEntities));
			foreach (ushort entityId in combatEntities)
			{
				moveState.RemainingMonsters.Add(entityId);
			}
			if (enterWorld != null && enterWorld.Difficulty == "hard" && room.Dungeon == 100004600)
			{
				byte[]? enterSymbolsBody = null;
				byte[]? clearedInfBody = null;
				List<byte[]> parryingPackets = new List<byte[]>();
				lock (enterWorld)
				{
					enterWorld.HardBattle = true;
					enterWorld.HardRecoverHpPenaltyDue = null;
					enterWorld.HardRecoverHpPenaltyRepeating = false;
					if (enterWorld.HardPhase == 2)
					{
						enterWorld.HardPhase = 3;
						enterWorld.HardPhase3Started = true;
						enterWorld.HardDirtyBloodAt = null;
						enterWorld.HardPhase2InfectionPending = false;
						enterWorld.HardPollutionTickAt = now;
						enterWorld.EnergyExact = 0.0;
						enterWorld.EnergyValue = 0;
						enterWorld.HardDealConsumingTimePoint = 0;
						enterWorld.Outbox.Add(new DiregieOutboxPacket
						{
							Due = now,
							Opcode = DiregieWorldCn115.PhaseTimer,
							Body = DiregieWorldCn115.EncodeTimer(5002, 0, 0, 0),
							Note = "hard phase2 dirty blood cancel on entering 100004600"
						});
						List<KeyValuePair<uint, int>> p3Symbols = DiregieNamedSymbolRows(
							("[PHASE]", 3),
							("[IS DELEZIE BATTLE]", 1),
							("[IS SKIP HARD 2PHASE]", 1),
							("[POLLUTION GAUGE]", 0),
							("[DELEZIE DEAL CONSUMING TIME POINT]", 0),
							("[IS DELEZIE LAST DEAL CONSUMING]", 0));
						if (p3Symbols.Count > 0)
						{
							enterSymbolsBody = DiregieWorldCn115.EncodeSymbols(p3Symbols);
						}
						List<DiregieWorldCn115.ObjectRow> clearedInfections = ClearDiregieHardObjectInfectionsLocked(enterWorld);
						if (clearedInfections.Count > 0)
						{
							clearedInfBody = DiregieWorldCn115.EncodeObjects(clearedInfections);
						}
					}
					else
					{
						List<KeyValuePair<uint, int>> battleOn = DiregieNamedSymbolRows(("[IS DELEZIE BATTLE]", 1));
						if (battleOn.Count > 0)
						{
							enterSymbolsBody = DiregieWorldCn115.EncodeSymbols(battleOn);
						}
					}
					// 官方 [CHARGE DELEZIE PARRYING BY ONCE] 77 4000000：每支小队首次进入 77 号节点时为该队全员补满协战充能
					if (enterWorld.HardNode77ParryingChargedParties.Add(party))
					{
						foreach (Cn115RaidDirectory.Member pm in partyRecipients)
						{
							ushort mKey = checked((ushort)pm.Character);
							if (mKey == 0)
							{
								continue;
							}
							enterWorld.MemberParryingGauge[mKey] = DiregieWorldState.ChargeMax;
							parryingPackets.Add(DiregieWorldCn115.EncodeParrying(mKey, DiregieWorldState.ChargeMax));
						}
					}
				}
				Cn115RaidDirectory.Member[] raidRecipients = DiregieRecipients(run);
				foreach (Cn115RaidDirectory.Member m in raidRecipients)
				{
					GameConnectionState mc = m.Connection!;
					if (enterSymbolsBody != null)
					{
						await TrySend(mc, 0, DiregieWorldCn115.Symbols, enterSymbolsBody, ct).ConfigureAwait(false);
					}
					if (clearedInfBody != null)
					{
						await TrySend(mc, 0, DiregieWorldCn115.Objects, clearedInfBody, ct).ConfigureAwait(false);
					}
					foreach (byte[] parryPkt in parryingPackets)
					{
						await TrySend(mc, 0, DiregieWorldCn115.Limit, parryPkt, ct).ConfigureAwait(false);
					}
				}
			}
			diregieMoves[(runKey, party)] = moveState;
		}
		catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException)
		{
			log.Write(ProtocolLogLevel.Warn, "RAID", "Diregie move rejected: " + ex.Message, c.ConnectionId);
		}
	}

	private byte[] BuildDiregieSceneUserWire(long characterId, int partyCount)
	{
		string hex = partyCount > 1 && Bootstrap != null && !string.IsNullOrEmpty(Bootstrap.SceneUserStateHex)
			? Bootstrap.SceneUserStateHex
			: DiregieSceneUserHex;
		byte[] wire = Convert.FromHexString(hex);
		if (partyCount > 1 || wire.Length >= 3)
		{
			BinaryPrimitives.WriteUInt16LittleEndian(wire.AsSpan(1), checked((ushort)characterId));
		}
		return wire;
	}

	private async Task<bool> SendDiregieRoomToPartyAsync(
		string runKey,
		byte party,
		Cn115RaidDirectory.Member[] partyMembers,
		int dungeon,
		uint mapId,
		byte bossX,
		byte bossY,
		byte[][] records,
		CancellationToken ct,
		byte startX = 0,
		byte startY = 0, bool combat = false)
	{
		byte[] selection = Convert.FromHexString(DiregieSelectionHex);
		byte[] info = Convert.FromHexString(DiregieInfoHex);
		BinaryPrimitives.WriteUInt32LittleEndian(info.AsSpan(0), (uint)dungeon);
		info[7] = 0;
		info[8] = bossX;
		info[9] = bossY;
		byte[] mapPrefix = Convert.FromHexString(DiregieMapPrefixHex);
		mapPrefix[0] = startX;
		mapPrefix[1] = startY;
		byte[] mapTrailer = Convert.FromHexString(DiregieMapTrailerHex);
		byte[] adventureStatus = Convert.FromHexString(DiregieAdventureStatusHex);

		bool anySent = false;
		DiregieRoomLoadBarrier barrier = new DiregieRoomLoadBarrier
		{
			StartedAt = Clock.GetUtcNow()
		};
		(long AccountId, long CharacterId)[] sharedAiParty = partyMembers
			.Select(m => (m.Account, m.Character))
			.ToArray();
		for (int i = 0; i < partyMembers.Length; i++)
		{
			Cn115RaidDirectory.Member member = partyMembers[i];
			GameConnectionState mc = member.Connection!;
			if (!await TrySend(mc, 0, 27, selection, ct).ConfigureAwait(false))
			{
				continue;
			}
			byte[] userWire = BuildDiregieSceneUserWire(member.Character, partyMembers.Length);
			if (!await TrySend(mc, 0, 3, userWire, ct).ConfigureAwait(false))
			{
				continue;
			}
			if (adventure != null)
			{
				await adventure.SuspendCompanionTownPartyBeforeDungeonAsync(mc, ct).ConfigureAwait(false);
				if ((!combat || partyMembers.Length >= 4) && adventure.AiCompanions is { } preAi)
				{
					await preAi.ClearBoardSceneBeforeN28Async(mc, ct, advanceAttempt: !combat).ConfigureAwait(false);
				}
			}
			if (!await TrySend(mc, 0, 28, info, ct).ConfigureAwait(false))
			{
				continue;
			}
			byte partySlot = checked((byte)i);
			byte[] map = StartMapCn115.Build(new StartMapCn115.Body(mapPrefix, mapId, records, partySlot, mapTrailer), compressed: true);
			if (!await TrySendCompressed(mc, 0, 29, map, ct).ConfigureAwait(false))
			{
				continue;
			}
			if (!await TrySend(mc, 0, 36, adventureStatus, ct).ConfigureAwait(false))
			{
				continue;
			}
			if (!await TrySend(mc, 0, 3, userWire, ct).ConfigureAwait(false))
			{
				continue;
			}
			// 场景内补齐小队成员的 N3 场景状态
			for (int j = 0; j < partyMembers.Length; j++)
			{
				if (j == i) continue;
				byte[] peerUserWire = BuildDiregieSceneUserWire(partyMembers[j].Character, partyMembers.Length);
				await TrySend(mc, 0, 3, peerUserWire, ct).ConfigureAwait(false);
			}
			if (adventure?.AiCompanions is { } ai)
				await ai.SyncBoardSceneAsync(mc, member.Account, member.Character, runKey, party,
					dungeon, partyMembers.Length, combat, ct, sharedAiParty).ConfigureAwait(false);
			diregieRooms[mc.ConnectionId] = (runKey, party);
			barrier.Expected[mc.ConnectionId] = mc;
			anySent = true;
		}
		if (anySent)
		{
			ClearDiregiePartyDeaths(runKey, party);
			diregieLoadBarriers[(runKey, party)] = barrier;
		}
		return anySent;
	}

	public async Task<bool> HandleDiregieMoveMapAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (!diregieRooms.TryGetValue(c.ConnectionId, out var roomCtx))
		{
			return false;
		}
		byte[]? keys = c.Cn115KeyMaterial;
		if (runs == null || keys == null || keys.Length != 334 || frame.Length != 141)
		{
			return false;
		}
		if (c.Session.AccountId is not long account || c.Session.SelectedCharacterId is not long character)
		{
			return false;
		}
		DateTimeOffset now = Clock.GetUtcNow();
		ModernRaidRun? run = runs.Find(new SpecialDungeonOwner(account, character), roomCtx.RunKey, now);
		if (run == null || run.RaidId != DiregieRaidCn115.RaidId || run.Closed || !run.Owns(account, character, c.ConnectionId))
		{
			return false;
		}
		string runKey = run.Id.ToString("N");
		if (!diregieMoves.TryGetValue((runKey, roomCtx.Party), out DiregieMoveState? move) || move.Cleared)
		{
			return true;
		}
		if (move.RemainingMonsters.Count > 0)
		{
			log.Write(ProtocolLogLevel.Info, "RAID", $"Diregie C45 blocked: {move.RemainingMonsters.Count} monsters remaining node={move.Target} room=({move.CurrentRoomX},{move.CurrentRoomY})", c.ConnectionId);
			return true;
		}
		PvfGameContent.DiregieNodeRoom? room = move.Dungeon > 0
			? Content?.GetDiregieDungeonRoom(move.Dungeon, move.Target) ?? ResolveDiregieRoom(runKey, move.Target)
			: ResolveDiregieRoom(runKey, move.Target);
		if (room == null || room.SubRooms.Count <= 1)
		{
			return true;
		}
		try
		{
			byte[] plain = Cn115PacketCipher.Transform(keys, 45, frame.Span.Slice(13), encrypt: false);
			byte nextX = plain[0];
			byte nextY = plain[1];
			if (!room.SubRooms.TryGetValue((nextX, nextY), out PvfGameContent.DiregieSubRoom? nextRoom))
			{
				log.Write(ProtocolLogLevel.Warn, "RAID", $"Diregie C45 unknown room ({nextX},{nextY}) dungeon={room.Dungeon}", c.ConnectionId);
				return true;
			}
			byte[] placement = MoveMapCn115.Placement(plain);
			Cn115RaidDirectory.Member[] partyRecipients = DiregieRecipients(run, roomCtx.Party);
			if (partyRecipients.Length == 0)
			{
				return true;
			}
			bool firstVisit = move.VisitedRooms.Add((nextX, nextY));
			move.CurrentRoomX = nextX;
			move.CurrentRoomY = nextY;
			byte[][] allocated = Array.Empty<byte[]>();
			if (firstVisit)
			{
				allocated = AllocateDiregieSubRoomRecords(runKey, nextRoom.Records, nextRoom.NonBlockingEntities, out _, out ushort[] combatEntities);
				move.AllocatedRoomRecords[(nextX, nextY)] = (CloneDiregieRecords(allocated), new HashSet<ushort>(combatEntities));
				move.RemainingMonsters.Clear();
				foreach (ushort entityId in combatEntities)
				{
					move.RemainingMonsters.Add(entityId);
				}
			}
			byte[] mapPrefix = Convert.FromHexString(DiregieMapPrefixHex);
			mapPrefix[0] = nextX;
			mapPrefix[1] = nextY;
			MoveMapCn115.WritePlacement(mapPrefix, placement);
			byte[] mapTrailer = Convert.FromHexString(DiregieMapTrailerHex);
			byte[] adventureStatus = Convert.FromHexString(DiregieAdventureStatusHex);
			for (int i = 0; i < partyRecipients.Length; i++)
			{
				GameConnectionState mc = partyRecipients[i].Connection!;
				byte partySlot = checked((byte)i);
				if (firstVisit)
				{
					byte[] map = StartMapCn115.Build(new StartMapCn115.Body(mapPrefix, nextRoom.MapId, allocated, partySlot, mapTrailer), compressed: true);
					await TrySendCompressed(mc, 0, 29, map, ct).ConfigureAwait(false);
				}
				else
				{
					byte[] revisitMap = StartMapCn115.BuildRevisit(mapPrefix, partySlot);
					await TrySend(mc, 0, 29, revisitMap, ct).ConfigureAwait(false);
				}
				await TrySend(mc, 0, 36, adventureStatus, ct).ConfigureAwait(false);
			}
			log.Write(ProtocolLogLevel.Info, "RAID", $"Diregie C45 moved party={roomCtx.Party} dungeon={room.Dungeon} -> ({nextX},{nextY}) map={nextRoom.MapId} firstVisit={firstVisit} mobs={move.RemainingMonsters.Count}", c.ConnectionId);
			return true;
		}
		catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException)
		{
			log.Write(ProtocolLogLevel.Warn, "RAID", "Diregie C45 rejected: " + ex.Message, c.ConnectionId);
			return true;
		}
	}

	private async Task<bool> SendDiregieRoomSundryToPartyAsync(Cn115RaidDirectory.Member[] partyMembers, CancellationToken ct)
	{
		byte[] b2399 = Convert.FromHexString(DiregieSundry2399Hex);
		byte[] b2694 = new byte[8];
		byte[] b2698 = Convert.FromHexString(DiregieSundry2698Hex);
		byte[] b2701 = new byte[8];
		byte[] b1726 = Convert.FromHexString(DiregieSundry1726Hex);
		bool anySent = false;
		foreach (Cn115RaidDirectory.Member member in partyMembers)
		{
			GameConnectionState mc = member.Connection!;
			bool ok = await TrySend(mc, 0, 2399, b2399, ct).ConfigureAwait(false)
				&& await TrySend(mc, 0, 2694, b2694, ct).ConfigureAwait(false)
				&& await TrySend(mc, 0, 2698, b2698, ct).ConfigureAwait(false)
				&& await TrySend(mc, 0, 2701, b2701, ct).ConfigureAwait(false)
				&& await TrySend(mc, 0, 1726, b1726, ct).ConfigureAwait(false);
			if (ok)
			{
				anySent = true;
			}
		}
		return anySent;
	}

	private async Task<bool> TrySendCompressed(GameConnectionState c, byte category, ushort opcode, byte[] plain, CancellationToken ct)
	{
		if (c.StreamBroken || c.Disconnected.IsCancellationRequested || c.Cn115KeyMaterial is not { Length: 334 } keys)
		{
			return false;
		}
		try
		{
			using MemoryStream memoryStream = new MemoryStream();
			using (ZLibStream zLibStream = new ZLibStream(memoryStream, CompressionLevel.Optimal, leaveOpen: true))
			{
				zLibStream.Write(plain);
			}
			byte[] array = memoryStream.ToArray();
			byte[] body = new byte[(array.Length + 7) & -8];
			array.CopyTo(body, 0);
			await c.Sink.SendAsync(GamePacketCn115.Seal(category, opcode, Cn115PacketCipher.Transform(keys, opcode, body, encrypt: true), compressed: true), $"CN115 raid {((category == 0) ? 78 : 83)}{opcode}", ct).ConfigureAwait(false);
			return true;
		}
		catch (Exception ex) when (ex is IOException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
		{
			log.Write(ProtocolLogLevel.Warn, "RAID", $"Committed N/S{opcode} retained for retry: {ex.Message}", c.ConnectionId);
			return false;
		}
	}

	private byte[] DiregieTownReturnBody() =>
		Bootstrap != null && Bootstrap.TutorialReturnHex.Length != 0
			? Convert.FromHexString(Bootstrap.TutorialReturnHex)
			: Convert.FromHexString(DiregieTownReturnFallbackHex);

	private async Task<bool> SendDiregieTownReturnPacketAsync(GameConnectionState c, long? characterId, CancellationToken ct)
	{
		c.BoardAiRunId = null;
		bool townOk = await TrySend(c, 1, 72, Convert.FromHexString(DiregieSettlementExitHex), ct).ConfigureAwait(false);
		if (!townOk)
		{
			return false;
		}
		townOk = await TrySend(c, 0, 36, DiregieTownReturnBody(), ct).ConfigureAwait(false);
		if (!townOk)
		{
			return false;
		}
		if (characterId.HasValue && c.QuestTownId.HasValue && Bootstrap != null)
		{
			await Cn115TownQuestRefresh.SendAsync(c, characterId.Value, 0, Bootstrap, ct).ConfigureAwait(false);
		}
		if (characterId.HasValue)
		{
			await Cn115TownQuestRefresh.RestoreUserStateAsync(c, characterId.Value, ct).ConfigureAwait(false);
		}
		return true;
	}

	public async Task<bool> HandleDiregieWithdrawAsync(GameConnectionState c, ushort opcode, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (!diregieRooms.TryGetValue(c.ConnectionId, out var roomCtx))
		{
			return false;
		}
		byte[]? keys = c.Cn115KeyMaterial;
		if (keys == null || keys.Length != 334)
		{
			return false;
		}
		string runKey = roomCtx.RunKey;
		byte party = roomCtx.Party;
		Cn115RaidDirectory.Snapshot? raid = raids.Find(c);
		ModernRaidRun? run = runs != null && c.Session.AccountId is long acc && c.Session.SelectedCharacterId is long ch
			? runs.Find(new SpecialDungeonOwner(acc, ch), runKey, Clock.GetUtcNow())
			: null;
		Cn115RaidDirectory.Member[] partyMembers = run != null
			? DiregieRecipients(run, party)
			: (raid?.Members.Where(m => Current(m) && ResolveDiregieParty(raid, null, m.Character) == party).ToArray() ?? Array.Empty<Cn115RaidDirectory.Member>());

		// 官方 56.2.17 协议中 C2368 (DELEZIE_RAID_USE_NOBLE_SACRIFICE) 由 DNF.exe 发送 13 字节空载荷帧，
		// 始终触发「崇高牺牲」，绝不踢回城镇；撤退由 C72 / C42 负责。
		if (opcode == 2368)
		{
			int sacrificeNpcIndex = -1;
			int sacrificeCount = 0;
			if (diregieWorlds.TryGetValue(runKey, out DiregieWorldState? sacWorld))
			{
				lock (sacWorld)
				{
					for (int k = 1; k <= 10; k++)
					{
						if (sacWorld.UsedNobleSacrifices.Add(k))
						{
							sacrificeNpcIndex = k;
							sacrificeCount = sacWorld.UsedNobleSacrifices.Count;
							break;
						}
					}
				}
			}
			else
			{
				sacrificeNpcIndex = 1;
				sacrificeCount = 1;
			}
			byte[] sacNotice = DiregieWorldCn115.EncodeNobleSacrificeResult(sacrificeNpcIndex);
			await TrySend(c, 1, 2368, new byte[8] { (byte)(sacrificeNpcIndex > 0 ? 1 : 0), 0, 0, 0, 0, 0, 0, 0 }, ct).ConfigureAwait(false);
			Cn115RaidDirectory.Member[] sacBroadcastTargets = run != null ? DiregieRecipients(run) : partyMembers;
			if (sacrificeNpcIndex > 0)
			{
				List<KeyValuePair<uint, int>> sacSymbols = DiregieNamedSymbolRows(
					($"[NOBLE SACRIFICE {sacrificeNpcIndex}]", 1),
					("[NOBLE SACRIFICE COUNT]", sacrificeCount));
				if (sacSymbols.Count > 0)
				{
					byte[] sacSymBody = DiregieWorldCn115.EncodeSymbols(sacSymbols);
					foreach (Cn115RaidDirectory.Member m in sacBroadcastTargets)
					{
						if (m.Connection != null)
						{
							await TrySend(m.Connection, 0, DiregieWorldCn115.Symbols, sacSymBody, ct).ConfigureAwait(false);
						}
					}
				}
			}
			bool requestorNotified = false;
			foreach (Cn115RaidDirectory.Member m in partyMembers)
			{
				if (m.Connection != null)
				{
					await TrySend(m.Connection, 0, DiregieWorldCn115.NobleSacrificeInDungeon, sacNotice, ct).ConfigureAwait(false);
					if (m.Connection == c)
					{
						requestorNotified = true;
					}
				}
			}
			if (!requestorNotified)
			{
				await TrySend(c, 0, DiregieWorldCn115.NobleSacrificeInDungeon, sacNotice, ct).ConfigureAwait(false);
			}
			log.Write(ProtocolLogLevel.Info, "RAID", $"Diregie C2368 noble sacrifice npc={sacrificeNpcIndex} count={sacrificeCount} party={party} len={frame.Length}", c.ConnectionId);
			return true;
		}

		// P2-1: 仅小队长有权触发小队撤退
		long withdrawChar = c.Session.SelectedCharacterId ?? 0;
		long withdrawLeader = ResolveDiregiePartyLeader(raid, run, party);
		if (partyMembers.Length > 1 && withdrawLeader > 0 && withdrawChar > 0 && withdrawLeader != withdrawChar)
		{
			log.Write(ProtocolLogLevel.Info, "RAID", $"Diregie withdraw C{opcode} rejected: non-leader char={withdrawChar} leader={withdrawLeader} party={party}", c.ConnectionId);
			return true;
		}

		log.Write(ProtocolLogLevel.Info, "RAID", $"Diregie withdraw C{opcode} len={frame.Length} run={runKey} party={party} members={partyMembers.Length}", c.ConnectionId);

		List<GameConnectionState> targets = new List<GameConnectionState> { c };
		foreach (Cn115RaidDirectory.Member m in partyMembers)
		{
			if (m.Connection != null && m.Connection != c && diregieRooms.ContainsKey(m.Connection.ConnectionId))
			{
				targets.Add(m.Connection);
			}
		}
		bool requestorSent = false;
		foreach (GameConnectionState tc in targets)
		{
			long? tcChar = tc.Session.SelectedCharacterId;
			if (opcode == 42 && Bootstrap != null && !string.IsNullOrEmpty(Bootstrap.LoadingAckHex))
			{
				await TrySend(tc, 1, 42, Convert.FromHexString(Bootstrap.LoadingAckHex), ct).ConfigureAwait(false);
			}
			bool ok = await SendDiregieTownReturnPacketAsync(tc, tcChar, ct).ConfigureAwait(false);
			if (tc == c)
			{
				requestorSent = ok;
			}
			diregieRooms.Remove(tc.ConnectionId);
			ClearDiregieConnectionDeath(tc.ConnectionId);
		}
		if (!requestorSent)
		{
			return true;
		}
		if (diregieWorlds.TryGetValue(runKey, out DiregieWorldState? withdrawWorld) && withdrawWorld.Difficulty == "hard"
			&& diregieMoves.TryGetValue((runKey, party), out DiregieMoveState? withdrawMove) && withdrawMove.Dungeon == 100004600)
		{
			DateTimeOffset battleOffNow = Clock.GetUtcNow();
			lock (withdrawWorld)
			{
				withdrawWorld.HardBattle = false;
				if (withdrawWorld.HardPhase == 3)
				{
					withdrawWorld.HardRecoverHpPenaltyDue = battleOffNow.AddSeconds(20);
					withdrawWorld.HardRecoverHpPenaltyRepeating = false;
				}
			}
			List<KeyValuePair<uint, int>> battleOff = DiregieNamedSymbolRows(("[IS DELEZIE BATTLE]", 0));
			if (battleOff.Count > 0 && run != null)
			{
				byte[] battleOffBody = DiregieWorldCn115.EncodeSymbols(battleOff);
				foreach (Cn115RaidDirectory.Member m in DiregieRecipients(run))
				{
					await TrySend(m.Connection!, 0, DiregieWorldCn115.Symbols, battleOffBody, ct).ConfigureAwait(false);
				}
			}
		}
		int withdrawFromNode = diregieMoves.TryGetValue((runKey, party), out DiregieMoveState? withdrawFromMove)
			? withdrawFromMove.Target
			: (diregieNodes.TryGetValue((runKey, party), out int knownNode) ? knownNode : 0);
		SnapshotDiregiePartyDamageOffsets(runKey, party);
		ClearDiregiePartyDeaths(runKey, party);
		diregieLoadBarriers.Remove((runKey, party));
		diregiePendingField.Remove((runKey, party));
		diregieMoves.Remove((runKey, party));
		diregieNodes[(runKey, party)] = 0;
		DateTimeOffset withdrawNow = Clock.GetUtcNow();
		if (opcode is 72 or 42
			&& run != null && !run.Closed && run.State == ModernRaidRun.RunState.Fighting
			&& withdrawWorld != null && withdrawWorld.Difficulty == "hard" && withdrawWorld.HardPhase >= 4 && !withdrawWorld.HardPhase4Cleared
			&& DiregieHardPhase4WithdrawReenterDelay >= TimeSpan.Zero)
		{
			diregiePendingField[(runKey, party)] = new DiregiePendingFieldTransition(
				runKey,
				party,
				withdrawNow + DiregieHardPhase4WithdrawReenterDelay,
				withdrawFromNode,
				100004683,
				0u,
				EnterHardPhase4: true,
				WithdrawReenterHardPhase4: true);
			log.Write(ProtocolLogLevel.Info, "RAID", $"Diregie hard phase4 withdraw party={party} -> scheduled auto-reenter 100004683 in {DiregieHardPhase4WithdrawReenterDelay.TotalSeconds:F1}s", c.ConnectionId);
		}
		if (run != null)
		{
			if (withdrawFromNode > 0)
			{
				byte[] returnRoute = DiregieWorldCn115.EncodeRoute(withdrawFromNode, 0);
				byte[] returnClock = DiregieWorldCn115.EncodeRouteClock(withdrawNow.ToUnixTimeSeconds());
				foreach (Cn115RaidDirectory.Member m in partyMembers)
				{
					if (m.Connection != null)
					{
						await TrySend(m.Connection, 0, DiregieWorldCn115.Route, returnRoute, ct).ConfigureAwait(false);
						await TrySend(m.Connection, 0, DiregieWorldCn115.RouteClock, returnClock, ct).ConfigureAwait(false);
					}
				}
			}
			await Publish(run, ct).ConfigureAwait(false);
		}
		log.Write(ProtocolLogLevel.Info, "RAID", $"Diregie withdraw done C{opcode} party={party} -> town={c.QuestTownId} area={c.QuestTownArea}", c.ConnectionId);
		return true;
	}

	private void SnapshotDiregiePartyDamageOffsets(string runKey, byte party)
	{
		if (!diregieWorlds.TryGetValue(runKey, out DiregieWorldState? world))
		{
			return;
		}
		lock (world)
		{
			foreach (DiregieObjectState obj in world.Objects)
			{
				if (!obj.Removed)
				{
					obj.SnapshotPartyDamageOffset(party);
				}
			}
		}
	}

	private async Task<bool> SendDiregieArrivalAsync(ModernRaidRun run, byte party, DiregieMoveState move, CancellationToken ct)
	{
		Cn115RaidDirectory.Member[] partyRecipients = DiregieRecipients(run, party);
		if (partyRecipients.Length == 0)
		{
			return false;
		}
		byte[] route = DiregieWorldCn115.EncodeRoute(move.Target, move.Target);
		byte[] clock = DiregieWorldCn115.EncodeRouteClock(move.DepartAt);
		bool anySent = false;
		foreach (Cn115RaidDirectory.Member member in partyRecipients)
		{
			GameConnectionState mc = member.Connection!;
			if (await TrySend(mc, 0, DiregieWorldCn115.Route, route, ct).ConfigureAwait(false)
				&& await TrySend(mc, 0, DiregieWorldCn115.RouteClock, clock, ct).ConfigureAwait(false))
			{
				anySent = true;
			}
		}
		return anySent;
	}

	public async Task<bool> HandleDiregieMonsterDeathAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (!diregieRooms.TryGetValue(c.ConnectionId, out var roomCtx))
		{
			return false;
		}
		log.Write(ProtocolLogLevel.Info, "RAID", $"Diregie C39 received len={frame.Length}", c.ConnectionId);
		byte[]? keys = c.Cn115KeyMaterial;
		if (runs == null || keys == null || keys.Length != 334 || frame.Length < 21 || (frame.Length - 13) % 8 != 0)
		{
			return false;
		}
		long? accountId = c.Session.AccountId;
		long? selectedCharacterId = c.Session.SelectedCharacterId;
		if (!accountId.HasValue || !selectedCharacterId.HasValue)
		{
			return false;
		}
		long account = accountId.Value;
		long character = selectedCharacterId.Value;
		DateTimeOffset now = Clock.GetUtcNow();
		ModernRaidRun? run = runs.Find(new SpecialDungeonOwner(account, character), roomCtx.RunKey, now);
		if (run == null || run.RaidId != DiregieRaidCn115.RaidId || run.Closed || !run.Owns(account, character, c.ConnectionId))
		{
			return false;
		}
		string runKey = run.Id.ToString("N");
		if (!diregieMoves.TryGetValue((runKey, roomCtx.Party), out DiregieMoveState? move))
		{
			return false;
		}
		if (move.Cleared)
		{
			return true;
		}
		int target = move.Target;
		try
		{
			byte[] plain = Cn115PacketCipher.Transform(keys, 39, frame.Span.Slice(13), encrypt: false);
			ushort monster = BinaryPrimitives.ReadUInt16LittleEndian(plain);
			ushort source = BinaryPrimitives.ReadUInt16LittleEndian(plain.AsSpan(4));
			ushort sourceFlags = BinaryPrimitives.ReadUInt16LittleEndian(plain.AsSpan(6));
			PvfGameContent.DiregieNodeRoom? room = ResolveDiregieEnteredRoom(runKey, move.Dungeon, target);
			if (room == null || (room.SubRooms.Count == 0 && (room.Records.Length == 0 || room.Records[0].Length < 8)))
			{
				log.Write(ProtocolLogLevel.Warn, "RAID", $"Diregie boss death without room node={target} dungeon={move.Dungeon} monster={monster}", c.ConnectionId);
				return true;
			}
			// P0-2: 追踪房间全部战斗怪物实体，必须全部击杀才算通图（单怪保持兼容）。
			if (!move.RemainingMonsters.Remove(monster))
			{
				log.Write(ProtocolLogLevel.Info, "RAID", $"Diregie C39 ignored node={target} monster={monster} remaining=[{string.Join(",", move.RemainingMonsters)}] source={source} flags={sourceFlags}", c.ConnectionId);
				return true;
			}
			byte[] deathBody = MonsterDeathCn115.Build(monster, new byte[5]);
			Cn115RaidDirectory.Member[] partyRecipients = DiregieRecipients(run, roomCtx.Party);
			bool deathDelivered = false;
			foreach (Cn115RaidDirectory.Member member in partyRecipients)
			{
				if (await TrySend(member.Connection!, 0, 38, deathBody, ct).ConfigureAwait(false))
				{
					deathDelivered = true;
				}
			}
			if (!deathDelivered)
			{
				move.RemainingMonsters.Add(monster);
				return true;
			}
			log.Write(ProtocolLogLevel.Info, "RAID", $"Diregie monster death node={target} party={roomCtx.Party} monster={monster} remaining={move.RemainingMonsters.Count} room=({move.CurrentRoomX},{move.CurrentRoomY}) boss=({move.BossX},{move.BossY})", c.ConnectionId);
			if (move.RemainingMonsters.Count > 0)
			{
				return true;
			}
			// 多房间副本只有清完 Boss 房间才算通图，普通子房清完后保持在图内等待玩家 C45 过门
			if (room.SubRooms.Count > 1 && (move.CurrentRoomX != move.BossX || move.CurrentRoomY != move.BossY))
			{
				log.Write(ProtocolLogLevel.Info, "RAID", $"Diregie sub-room cleared node={target} party={roomCtx.Party} room=({move.CurrentRoomX},{move.CurrentRoomY}); awaiting C45 gate move", c.ConnectionId);
				return true;
			}
			move.Cleared = true;
			if (!await SendDiregieClearAsync(c, run, roomCtx.Party, move, room, ct).ConfigureAwait(false))
			{
				move.Cleared = false;
			}
			return true;
		}
		catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException)
		{
			log.Write(ProtocolLogLevel.Warn, "RAID", "Diregie boss death rejected: " + ex.Message, c.ConnectionId);
			return true;
		}
	}

	/// <summary>
	/// 狄瑞吉(14) 团本符号设置请求（C654，如 [EXECUTE ASSEMBLE]=164）：校验归属、回执 S654 并向全团广播合法的 N570 符号更新。
	/// </summary>
	private async Task<bool> HandleDiregieSetSymbolAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		Cn115RaidDirectory.Snapshot? raid = raids.Find(c);
		if (raid == null || string.IsNullOrEmpty(raid.RunId) || raid.Options.Raid != DiregieRaidCn115.RaidId)
		{
			return false;
		}
		byte[]? keys = c.Cn115KeyMaterial;
		if (runs == null || keys == null || keys.Length != 334 || frame.Length < 13 + 9)
		{
			return true;
		}
		if (c.Session.AccountId is not long account || c.Session.SelectedCharacterId is not long character)
		{
			return true;
		}
		DateTimeOffset now = Clock.GetUtcNow();
		ModernRaidRun? run = runs.Find(new SpecialDungeonOwner(account, character), raid.RunId, now);
		if (run == null || run.RaidId != DiregieRaidCn115.RaidId || run.Closed || !run.Owns(account, character, c.ConnectionId))
		{
			return true;
		}
		BakalBattleCn115.SymbolChange change;
		try
		{
			byte[] plain = Cn115PacketCipher.Transform(keys, BakalBattleCn115.ChangeSymbol, frame.Span.Slice(13), encrypt: false);
			change = plain.Length == 12
				? BakalBattleCn115.ParseSymbolChange(plain)
				: plain.Length >= 9
					? new BakalBattleCn115.SymbolChange(
						BinaryPrimitives.ReadInt32LittleEndian(plain.AsSpan(0, 4)),
						BinaryPrimitives.ReadInt32LittleEndian(plain.AsSpan(4, 4)),
						plain[8])
					: throw new InvalidDataException("Truncated Diregie C654 symbol body");
		}
		catch (Exception ex) when (ex is InvalidDataException or ArgumentException)
		{
			log.Write(ProtocolLogLevel.Warn, "RAID", "Diregie C654 parse failed: " + ex.Message, c.ConnectionId);
			return true;
		}

		await TrySend(c, 1, BakalBattleCn115.ChangeSymbol, MistRaidCn115.SymbolAccepted(change), ct).ConfigureAwait(false);

		bool validSymbol = change.Id is 164 or 166 or 106 or 452;
		if (!validSymbol && change.Id > 0)
		{
			try
			{
				IReadOnlyDictionary<string, int>? symbols = Content?.GetPvfDiregieRaid().Symbols;
				if (symbols != null && symbols.Values.Contains(change.Id))
				{
					validSymbol = true;
				}
			}
			catch (Exception ex) when (ex is InvalidDataException or ArgumentException or InvalidOperationException)
			{
			}
		}

		int newValue = change.Value;
		byte[]? parryingPacket = null;
		if (validSymbol)
		{
			string runKey = run.Id.ToString("N");
			if (diregieWorlds.TryGetValue(runKey, out DiregieWorldState? world))
			{
				uint symKey = checked((uint)change.Id);
				lock (world)
				{
					int prev = world.CustomSymbols.TryGetValue(symKey, out int existing) ? existing : 0;
					newValue = change.Operation switch
					{
						1 => unchecked(prev + change.Value),
						2 => unchecked(prev - change.Value),
						_ => change.Value
					};
					world.CustomSymbols[symKey] = newValue;
					if (change.Id == 452)
					{
						ushort memberKey = checked((ushort)character);
						if (memberKey != 0)
						{
							int curGauge = world.MemberParryingGauge.TryGetValue(memberKey, out int g) ? g : 0;
							int delta = change.Operation == 2 ? -change.Value : change.Value;
							int nextGauge = (int)Math.Clamp((long)curGauge + delta, 0L, DiregieWorldState.ChargeMax);
							world.MemberParryingGauge[memberKey] = nextGauge;
							parryingPacket = DiregieWorldCn115.EncodeParrying(memberKey, nextGauge);
						}
					}
				}
			}
			byte[] symBody = DiregieWorldCn115.EncodeSymbols(new[] { new KeyValuePair<uint, int>(checked((uint)change.Id), newValue) });
			foreach (Cn115RaidDirectory.Member m in DiregieRecipients(run))
			{
				await TrySend(m.Connection!, 0, DiregieWorldCn115.Symbols, symBody, ct).ConfigureAwait(false);
				if (parryingPacket != null)
				{
					await TrySend(m.Connection!, 0, DiregieWorldCn115.Limit, parryingPacket, ct).ConfigureAwait(false);
				}
			}
		}
		log.Write(ProtocolLogLevel.Info, "RAID", $"Diregie C654 symbol id={change.Id} value={change.Value} newValue={newValue} op={change.Operation} valid={validSymbol}", c.ConnectionId);
		return true;
	}

	/// <summary>
	/// 狄瑞吉(14) 团本共享血量伤害同步（C2305）：更新对象伤害、广播 N2788 对象血量表，血量归零时强制结算房间防止 Boss 锁 0% 卡死。
	/// </summary>
	private async Task<bool> HandleDiregieObjectDamageAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (!diregieRooms.TryGetValue(c.ConnectionId, out var roomCtx))
		{
			return false;
		}
		byte[]? keys = c.Cn115KeyMaterial;
		if (runs == null || keys == null || keys.Length != 334 || frame.Length < 13 + 32)
		{
			return true;
		}
		if (c.Session.AccountId is not long account || c.Session.SelectedCharacterId is not long character)
		{
			return true;
		}
		DateTimeOffset now = Clock.GetUtcNow();
		ModernRaidRun? run = runs.Find(new SpecialDungeonOwner(account, character), roomCtx.RunKey, now);
		if (run == null || run.RaidId != DiregieRaidCn115.RaidId || run.Closed || !run.Owns(account, character, c.ConnectionId))
		{
			return true;
		}
		string runKey = run.Id.ToString("N");
		if (!diregieWorlds.TryGetValue(runKey, out DiregieWorldState? world)
			|| !diregieMoves.TryGetValue((runKey, roomCtx.Party), out DiregieMoveState? move)
			|| move.Cleared)
		{
			return true;
		}
		RaidObjectDamageCn115.Damage report;
		try
		{
			byte[] plain = Cn115PacketCipher.Transform(keys, RaidObjectDamageCn115.ObjectDamage, frame.Span.Slice(13), encrypt: false);
			report = RaidObjectDamageCn115.ParseDamage(plain);
		}
		catch (Exception ex) when (ex is InvalidDataException or ArgumentException)
		{
			log.Write(ProtocolLogLevel.Warn, "RAID", "Diregie C2305 parse failed: " + ex.Message, c.ConnectionId);
			return true;
		}

		DiregieObjectState? primary = null;
		List<DiregieObjectState> syncedObjects = new List<DiregieObjectState>();
		bool isHardFinalBody = false;
		bool hardShortcutReached = false;
		long hardFinalRemainingHp = 0;
		byte[]? normalConsumingObjBody = null;
		byte[]? normalConsumingTimerBody = null;
		byte[]? normalConsumingSymBody = null;
		int normalConsumingInst = 0;
		lock (world)
		{
			DiregieObjectState? roomObj = (move.ObjectInstance != 0u
				? world.Objects.FirstOrDefault(o =>
					!o.Removed && o.Instance == move.ObjectInstance && (!o.SpawnAt.HasValue || o.SpawnAt.GetValueOrDefault() <= now))
				: null)
				?? world.Objects.FirstOrDefault(o =>
					!o.Removed && o.Node == (uint)move.Target && (!o.SpawnAt.HasValue || o.SpawnAt.GetValueOrDefault() <= now));
			// DNF(1).exe sub_1445d4440 将真实 objectInstance 写入 C2305 偏移 +9（report.Monster），优先按 Instance 解析
			DiregieObjectState? byMonster = report.Monster > 0
				? world.Objects.FirstOrDefault(o =>
					!o.Removed && o.Instance == (uint)report.Monster
					&& (!o.SpawnAt.HasValue || o.SpawnAt.GetValueOrDefault() <= now))
				: null;
			DiregieObjectState? byReport = byMonster ?? (report.Object > 0
				? world.Objects.FirstOrDefault(o =>
					!o.Removed && (o.Index == (uint)report.Object || o.Instance == (uint)report.Object)
					&& (!o.SpawnAt.HasValue || o.SpawnAt.GetValueOrDefault() <= now))
				: null);
			// 困难一阶段 102/103/104 共享 300 号对象血量（[REFERENCE HP OBJECT INDEX]=300）
			DiregieObjectState? hardShared300 = world.Difficulty == "hard" && world.HardPhase == 1
				? world.Objects.FirstOrDefault(o => !o.Removed && o.Index == 300u && (!o.SpawnAt.HasValue || o.SpawnAt.GetValueOrDefault() <= now))
				: null;
			// 困难四阶段（100004683）：实机 sub_1445d4440 通过 [DELEZIE HP SHARE DUMMY MONSTER] 将 109018995 绑定到 100 号对象，优先匹配存活 100 号并兜底 200 号
			DiregieObjectState? hardFinalObj = world.Difficulty == "hard" && world.HardPhase >= 4 && move.Dungeon == 100004683
				? (world.Objects.FirstOrDefault(o => !o.Removed && o.Index == 100u && (!o.SpawnAt.HasValue || o.SpawnAt.GetValueOrDefault() <= now))
					?? world.Objects.FirstOrDefault(o => !o.Removed && o.Index == 200u && (!o.SpawnAt.HasValue || o.SpawnAt.GetValueOrDefault() <= now)))
				: null;
			if (hardShared300 != null && (report.Object == 300 || byReport?.Index is 102u or 103u or 104u or 300u || roomObj?.Index is 102u or 103u or 104u))
			{
				primary = hardShared300;
			}
			else if (hardFinalObj != null)
			{
				if (byMonster != null)
				{
					primary = byMonster;
				}
				else if (byReport != null && (byReport.Index == 100u || byReport.Index == 200u))
				{
					primary = byReport;
				}
				else
				{
					primary = hardFinalObj;
				}
			}
			else
			{
				primary = byReport ?? roomObj;
			}
			if (primary != null)
			{
				bool applied = primary.ApplyCumulativePartyDamage(roomCtx.Party, report.Total);
				bool isHardShortcutBody = world.Difficulty == "hard" && world.HardPhase is >= 2 and < 4 && primary.Index == 100u;
				// 困难二/三阶段 100 号本体（流淌邪恶之血者 100004600）：客户端按官方 [DELEZIE SHORTCUT HP]=100（1%）锁血在 ~0.90%，
				// 压血至 <=1% 时触发转四阶段，但绝不把 100 号补满至 EffectiveMaxHp（保留正剩余血量避免客户端当成死亡销毁）。
				if (isHardShortcutBody)
				{
					isHardFinalBody = true;
					hardFinalRemainingHp = Math.Max(0L, primary.EffectiveMaxHp - primary.TotalDamage);
					long HardShortcutHpThreshold = world.ScaleHp(100L);
					if (hardFinalRemainingHp <= HardShortcutHpThreshold)
					{
						hardShortcutReached = true;
					}
				}
				else
				{
					// DNF(1).exe sub_145e1dda0 万分比截断容差：任何非 shortcut 共享血量对象剩余 <= 1（如 9999/10000 或 39999/40000）补齐满伤防 0% 锁血
					if (primary.TotalDamage < primary.EffectiveMaxHp && primary.EffectiveMaxHp - primary.TotalDamage <= 1L)
					{
						primary.CompleteDamage(roomCtx.Party);
						applied = true;
					}
					if ((world.Difficulty == "hard" && world.HardPhase >= 4 && (primary.Index == 100u || primary.Index == 200u))
						|| (world.Difficulty == "normal" && world.Phase == 2 && primary.Index == 100u))
					{
						isHardFinalBody = true;
						hardFinalRemainingHp = Math.Max(0L, primary.EffectiveMaxHp - primary.TotalDamage);
					}
					// 普通二阶段 100004600（obj 100）50% 血量触发 [DELEZIE CONSUMING] 解锁（防止 31% 锁血）
					if (world.Difficulty == "normal" && world.Phase == 2 && primary.Index == 100u
						&& !world.NormalPhase2ConsumingTriggered && hardFinalRemainingHp <= world.ScaleHp(5000L) && primary.TotalDamage < primary.EffectiveMaxHp)
					{
						world.NormalPhase2ConsumingTriggered = true;
						DateTimeOffset restoreAt = now.AddSeconds(6);
						world.NormalPhase2ConsumingRestoreAt = restoreAt;
						world.NormalPhase2ConsumingInstance = primary.Instance;
						if (primary.Body.Length == DiregieWorldCn115.ObjectWidth - 16)
						{
							BinaryPrimitives.WriteInt32LittleEndian(primary.Body.AsSpan(8, 4), DiregieWorldCn115.AiConsuming);
						}
						normalConsumingInst = checked((int)primary.Instance);
						normalConsumingObjBody = DiregieWorldCn115.EncodeObjects(new[]
						{
							new DiregieWorldCn115.ObjectRow(primary.Instance, 0u, primary.Index, primary.Node, (byte[])primary.Body.Clone())
						});
						normalConsumingTimerBody = DiregieWorldCn115.EncodePhaseMarker(normalConsumingInst, 6, restoreAt.ToUnixTimeSeconds());
						List<KeyValuePair<uint, int>> consumingOn = DiregieNamedSymbolRows(("[IS DELEZIE CONSUMING]", 1));
						if (consumingOn.Count > 0)
						{
							normalConsumingSymBody = DiregieWorldCn115.EncodeSymbols(consumingOn);
						}
						byte[] idleBody = (byte[])primary.Body.Clone();
						if (idleBody.Length == DiregieWorldCn115.ObjectWidth - 16)
						{
							BinaryPrimitives.WriteInt32LittleEndian(idleBody.AsSpan(8, 4), DiregieWorldCn115.AiIdle);
						}
						world.Outbox.Add(new DiregieOutboxPacket
						{
							Due = restoreAt,
							Opcode = DiregieWorldCn115.PhaseMarker,
							Instance = primary.Instance,
							Body = DiregieWorldCn115.EncodePhaseMarkerStop(normalConsumingInst),
							Note = $"normal phase2 consuming timer stop instance={primary.Instance}"
						});
						world.Outbox.Add(new DiregieOutboxPacket
						{
							Due = restoreAt,
							Opcode = DiregieWorldCn115.Objects,
							Instance = primary.Instance,
							Body = DiregieWorldCn115.EncodeObjects(new[]
							{
								new DiregieWorldCn115.ObjectRow(primary.Instance, 0u, primary.Index, primary.Node, idleBody)
							}),
							Note = $"normal phase2 consuming restore idle instance={primary.Instance}"
						});
						List<KeyValuePair<uint, int>> consumingOff = DiregieNamedSymbolRows(("[IS DELEZIE CONSUMING]", 0));
						if (consumingOff.Count > 0)
						{
							world.Outbox.Add(new DiregieOutboxPacket
							{
								Due = restoreAt,
								Opcode = DiregieWorldCn115.Symbols,
								Instance = primary.Instance,
								Body = DiregieWorldCn115.EncodeSymbols(consumingOff),
								Note = "normal phase2 consuming symbol off"
							});
						}
					}
				}
				syncedObjects.Add(primary);
				if (applied && ReferenceEquals(primary, hardShared300))
				{
					foreach (DiregieObjectState linked in world.Objects.Where(o =>
						!o.Removed && o.Index is 102u or 103u or 104u && (!o.SpawnAt.HasValue || o.SpawnAt.GetValueOrDefault() <= now)))
					{
						linked.TotalDamage = primary.TotalDamage;
						Array.Copy(primary.PartyDamage, linked.PartyDamage, 4);
						syncedObjects.Add(linked);
					}
				}
			}
		}

		await TrySend(c, 1, RaidObjectDamageCn115.ObjectDamage, new byte[1] { 1 }, ct).ConfigureAwait(false);
		if (primary == null)
		{
			log.Write(ProtocolLogLevel.Info, "RAID", $"Diregie C2305 unmatched object={report.Object} monster={report.Monster} node={move.Target} total={report.Total}", c.ConnectionId);
			return true;
		}
		if (syncedObjects.Count == 0)
		{
			return true;
		}

		byte[] hpBody = DiregieWorldCn115.EncodeObjectHp(syncedObjects.Select(o => o.ToObjectHpRow()).ToArray());
		byte[]? finalHpSymbolBody = null;
		if (isHardFinalBody)
		{
			List<KeyValuePair<uint, int>> finalHpRows = DiregieNamedSymbolRows(("[FINAL DELEZIE HP]", checked((int)hardFinalRemainingHp)));
			if (finalHpRows.Count > 0)
			{
				finalHpSymbolBody = DiregieWorldCn115.EncodeSymbols(finalHpRows);
			}
		}
		Cn115RaidDirectory.Member[] raidRecipients = DiregieRecipients(run);
		foreach (Cn115RaidDirectory.Member m in raidRecipients)
		{
			GameConnectionState mc = m.Connection!;
			await TrySend(mc, 0, DiregieWorldCn115.Gates, hpBody, ct).ConfigureAwait(false);
			if (finalHpSymbolBody != null)
			{
				await TrySend(mc, 0, DiregieWorldCn115.Symbols, finalHpSymbolBody, ct).ConfigureAwait(false);
			}
			if (normalConsumingObjBody != null)
			{
				await TrySend(mc, 0, DiregieWorldCn115.Objects, normalConsumingObjBody, ct).ConfigureAwait(false);
			}
			if (normalConsumingTimerBody != null)
			{
				if (await TrySend(mc, 0, DiregieWorldCn115.PhaseMarker, normalConsumingTimerBody, ct).ConfigureAwait(false)
					&& delivery.TryGetValue((runKey, mc.ConnectionId), out Delivery? sentState))
				{
					sentState.ActiveMarkers.Add(normalConsumingInst);
				}
			}
			if (normalConsumingSymBody != null)
			{
				await TrySend(mc, 0, DiregieWorldCn115.Symbols, normalConsumingSymBody, ct).ConfigureAwait(false);
			}
		}
		log.Write(ProtocolLogLevel.Info, "RAID", $"Diregie C2305 party={roomCtx.Party} obj={primary.Index}(inst={primary.Instance}) dmg={primary.TotalDamage}/{primary.EffectiveMaxHp} reported={report.Total} monster={report.Monster}{(hardShortcutReached ? " hardShortcut=true" : "")}", c.ConnectionId);

		if (primary.TotalDamage < primary.EffectiveMaxHp && !hardShortcutReached)
		{
			return true;
		}

		// 共享血量归零：清理当前队伍（及困难一阶段正在打共享 Boss 的其他小队）房间残留怪并触发正常通图流程
		List<(byte Party, DiregieMoveState Move)> affected = new List<(byte, DiregieMoveState)>();
		if (world.Difficulty == "hard" && world.HardPhase == 1 && primary.Index == 300u)
		{
			foreach (var kv in diregieMoves.ToArray())
			{
				if (kv.Key.RunKey == runKey && !kv.Value.Cleared && (kv.Value.Dungeon is 100004601 or 100004602 or 100004603 || kv.Key.Party == roomCtx.Party))
				{
					affected.Add((kv.Key.Party, kv.Value));
				}
			}
		}
		else
		{
			affected.Add((roomCtx.Party, move));
		}

		foreach (var (affParty, affMove) in affected)
		{
			if (affMove.Cleared)
			{
				continue;
			}
			Cn115RaidDirectory.Member[] affRecipients = DiregieRecipients(run, affParty);
			foreach (ushort remMob in affMove.RemainingMonsters.ToArray())
			{
				byte[] deathBody = MonsterDeathCn115.Build(remMob, new byte[5]);
				foreach (Cn115RaidDirectory.Member m in affRecipients)
				{
					await TrySend(m.Connection!, 0, 38, deathBody, ct).ConfigureAwait(false);
				}
			}
			affMove.RemainingMonsters.Clear();
			affMove.Cleared = true;
			PvfGameContent.DiregieNodeRoom? affRoom = affMove.Dungeon > 0
				? Content?.GetDiregieDungeonRoom(affMove.Dungeon, affMove.Target) ?? ResolveDiregieRoom(runKey, affMove.Target)
				: ResolveDiregieRoom(runKey, affMove.Target);
			if (affRoom != null)
			{
				GameConnectionState trigger = affRecipients.FirstOrDefault()?.Connection ?? c;
				if (!await SendDiregieClearAsync(trigger, run, affParty, affMove, affRoom, ct).ConfigureAwait(false))
				{
					affMove.Cleared = false;
				}
			}
		}
		return true;
	}

	private async Task<bool> SendDiregieClearAsync(GameConnectionState c, ModernRaidRun run, byte party, DiregieMoveState move, PvfGameContent.DiregieNodeRoom room, CancellationToken ct)
	{
		string runKey = run.Id.ToString("N");
		int target = move.Target;
		DiregieWorldState? world = diregieWorlds.TryGetValue(runKey, out DiregieWorldState? value) ? value : null;
		bool hard = (world != null && world.Difficulty == "hard") || string.Equals(run.Difficulty, "hard", StringComparison.OrdinalIgnoreCase);
		bool single = (world != null && world.Difficulty == "single") || string.Equals(run.Difficulty, "single", StringComparison.OrdinalIgnoreCase);
		bool heroes = string.Equals(world?.Difficulty ?? run.Difficulty, "heroes", StringComparison.OrdinalIgnoreCase);
		bool match = string.Equals(world?.Difficulty ?? run.Difficulty, "match", StringComparison.OrdinalIgnoreCase);
		bool salgeiferClear = !hard && !single && !heroes && !match && room.Dungeon == 100004609;
		bool enterHardPhase4 = hard && room.Dungeon == 100004600 && world != null && world.HardPhase is >= 2 and < 4;
		bool finalClear = (single && room.Dungeon == 100004609)
			|| (match && room.Dungeon == 100004609)
			|| (heroes && room.Dungeon == 400002235)
			|| (hard && room.Dungeon == 100004683 && world != null && world.HardPhase >= 4)
			|| (!hard && !single && !heroes && !match && room.Dungeon == 100004600 && world != null && world.Phase == 2);
		DateTimeOffset nowAtClear = Clock.GetUtcNow();

		// 终局通关先原子提交结算再变更盘面，防止结算被拒后留下残缺/已销毁的世界状态
		SpecialDungeonOwner? finalOwner = null;
		if (finalClear)
		{
			if (!TryCommitDiregieFinal(run, c, nowAtClear, out finalOwner) || finalOwner == null)
			{
				log.Write(ProtocolLogLevel.Warn, "RAID", $"Diregie terminal settlement rejected state={run.State} node={target}", c.ConnectionId);
				return false;
			}
		}

		DiregieObjectState? live = (move.ObjectInstance != 0u
			? world?.Objects.FirstOrDefault(o => !o.Removed && o.Instance == move.ObjectInstance && (!o.SpawnAt.HasValue || o.SpawnAt.GetValueOrDefault() <= nowAtClear))
			: null)
			?? world?.Objects.FirstOrDefault(o => !o.Removed && o.Node == (uint)target && (!o.SpawnAt.HasValue || o.SpawnAt.GetValueOrDefault() <= nowAtClear));
		if (live == null && finalClear && hard && world != null)
		{
			live = world.Objects.FirstOrDefault(o => !o.Removed && o.Index == 100u && (!o.SpawnAt.HasValue || o.SpawnAt.GetValueOrDefault() <= nowAtClear))
				?? world.Objects.FirstOrDefault(o => !o.Removed && o.Index == 200u && (!o.SpawnAt.HasValue || o.SpawnAt.GetValueOrDefault() <= nowAtClear));
		}
		DiregieWorldCn115.ObjectRow? row = live != null
			? new DiregieWorldCn115.ObjectRow(live.Instance, 0u, live.Index, live.Node, (byte[])live.Body.Clone())
			: ((world == null || (world.Difficulty == "normal" && world.Phase == 1))
				? DiregieWorldCn115.OpeningObjects().FirstOrDefault(o => o.Node == (uint)target)
				: null);
		uint clearedIndex = live?.Index ?? row?.Index ?? 0u;
		int clearedNode = live != null ? checked((int)live.Node) : target;

		if (salgeiferClear)
		{
			foreach (byte p in run.ActiveMembers.Select(m => m.Party == 0 ? (byte)1 : m.Party).Distinct())
			{
				diregieNodes[(runKey, p)] = 0;
			}
			diregieNodes[(runKey, party)] = 0;
			await Publish(run, ct).ConfigureAwait(false);
		}

		Cn115RaidDirectory.Member[] partyRecipients = DiregieRecipients(run, party);
		Cn115RaidDirectory.Member[] raidRecipients = DiregieRecipients(run);

		int routeTo = salgeiferClear ? 0 : target;
		byte[] routeBody = DiregieWorldCn115.EncodeRoute(target, routeTo);
		byte[] routeClockBody = DiregieWorldCn115.EncodeRouteClock(move.DepartAt);
		byte[] clearBody = Convert.FromHexString(DiregieClearHex);
		bool partyRouteSent = false;
		foreach (Cn115RaidDirectory.Member m in partyRecipients)
		{
			GameConnectionState mc = m.Connection!;
			// 先下发 N31（DUNGEON_CLEAR）让客户端完整收尾当前副本战斗态/技能动画，避免直接切 shift_map 造成角色模型层撕裂
			await TrySend(mc, 0, 31, clearBody, ct).ConfigureAwait(false);
			if (await TrySend(mc, 0, DiregieWorldCn115.Route, routeBody, ct).ConfigureAwait(false)
				&& await TrySend(mc, 0, DiregieWorldCn115.RouteClock, routeClockBody, ct).ConfigureAwait(false))
			{
				partyRouteSent = true;
			}
		}
		if (!partyRouteSent && !finalClear)
		{
			return false;
		}

		// 终局清场在移除对象前收集全部需归零血量的终局对象（困难四阶段含 100 + 全部 200；普通二阶段含 100）
		List<DiregieWorldCn115.ObjectHpRow> finalZeroHpRows = new List<DiregieWorldCn115.ObjectHpRow>();
		if (finalClear && world != null)
		{
			lock (world)
			{
				if (hard)
				{
					foreach (DiregieObjectState obj in world.Objects)
					{
						if (!obj.Removed && (obj.Index == 100u || obj.Index == 200u))
						{
							obj.CompleteDamage(party);
							finalZeroHpRows.Add(obj.ToObjectHpRow());
						}
					}
				}
				else if (!single && !heroes && !match && room.Dungeon == 100004600 && live != null)
				{
					live.CompleteDamage(party);
					finalZeroHpRows.Add(live.ToObjectHpRow());
				}
			}
		}
		byte[]? finalZeroHpBody = finalZeroHpRows.Count > 0 ? DiregieWorldCn115.EncodeObjectHp(finalZeroHpRows) : null;

		if (!enterHardPhase4)
		{
			StopDiregieOccupation(runKey, clearedNode, room.Dungeon, live?.Instance ?? 0u);
		}

		int clearMemberKey = c.Session.SelectedCharacterId is long clrChar && clrChar > 0
			? checked((int)(ushort)clrChar)
			: 1;
		byte[] buffBody = DiregieWorldCn115.EncodeClearDungeon(checked((int)(row?.Instance ?? 0u)), room.Dungeon, clearMemberKey);
		byte[] symbolBody = DiregieWorldCn115.EncodeSymbols(new[] { new KeyValuePair<uint, int>(151u, 1000) });

		List<DiregieObjectState> disappear = new List<DiregieObjectState>();
		if (!enterHardPhase4 && world != null)
		{
			if (finalClear && hard)
			{
				foreach (DiregieObjectState obj in world.Objects)
				{
					if (obj.Index is 100u or 200u && (!obj.Removed || obj == live))
					{
						if (!disappear.Contains(obj))
						{
							disappear.Add(obj);
						}
					}
				}
			}
			else if (live != null && live.Index >= 100u)
			{
				bool seed = live.Index >= 112u && live.Index <= 114u;
				uint subIndex = live.Index == 106u ? 107u : (live.Index == 108u ? 109u : (live.Index == 110u ? 111u : (live.Index == 100u ? 115u : 0u)));
				disappear.Add(live);
				foreach (DiregieObjectState child in world.Objects)
				{
					if (child.Removed || child.Instance == live.Instance)
					{
						continue;
					}
					bool matchChild = seed ? (child.Index == 107u || child.Index == 109u || child.Index == 111u || child.Index == 115u) : (subIndex != 0u && child.Index == subIndex);
					if (matchChild)
					{
						disappear.Add(child);
					}
				}
			}
		}
		List<DiregieWorldCn115.ObjectRow> removeRows = new List<DiregieWorldCn115.ObjectRow>();
		if (!enterHardPhase4)
		{
			if (disappear.Count > 0)
			{
				foreach (DiregieObjectState obj in disappear)
				{
					obj.Removed = true;
					removeRows.Add(DiregieWorldCn115.RemoveObject(new DiregieWorldCn115.ObjectRow(obj.Instance, 0u, obj.Index, obj.Node, (byte[])obj.Body.Clone())));
					if (world != null)
					{
						foreach (DiregieOutboxPacket pkt in world.Outbox)
						{
							if (!pkt.Cancelled && pkt.Instance == obj.Instance)
							{
								pkt.Cancelled = true;
							}
						}
					}
				}
			}
			else if (row != null)
			{
				removeRows.Add(DiregieWorldCn115.RemoveObject(row));
			}
		}
		byte[]? removeObjectsBody = removeRows.Count > 0 ? DiregieWorldCn115.EncodeObjects(removeRows) : null;

		List<DiregieWorldCn115.LocationRow> owners = new List<DiregieWorldCn115.LocationRow>();
		if (!enterHardPhase4)
		{
			HashSet<uint> clearedNodes = new HashSet<uint>();
			foreach (DiregieObjectState obj in disappear)
			{
				if (clearedNodes.Add(obj.Node))
				{
					owners.Add(new DiregieWorldCn115.LocationRow(obj.Node, 0, DiregieWorldCn115.DefaultState, DiregieWorldCn115.NoOwner));
				}
			}
			if (live != null && clearedNodes.Add(live.Node))
			{
				owners.Add(new DiregieWorldCn115.LocationRow(live.Node, 0, DiregieWorldCn115.DefaultState, DiregieWorldCn115.NoOwner));
			}
			bool targetStillOccupied = world != null && world.Objects.Any(o => !o.Removed && o.Node == (uint)target && (!o.SpawnAt.HasValue || o.SpawnAt.GetValueOrDefault() <= nowAtClear));
			if (!targetStillOccupied && clearedNodes.Add((uint)target))
			{
				owners.Add(new DiregieWorldCn115.LocationRow((uint)target, 0, DiregieWorldCn115.DefaultState, DiregieWorldCn115.NoOwner));
			}
			owners.Sort((a, b) => a.Node.CompareTo(b.Node));
		}
		byte[]? ownerUpdateBody = owners.Count > 0 ? DiregieWorldCn115.EncodeLocationUpdate(owners) : null;

		List<byte[]> chargeUpdateBodies = new List<byte[]>();
		List<byte[]> infectionUpdateBodies = new List<byte[]>();
		byte[]? hardSuccessInfectionSymBody = null;
		if (world != null)
		{
			lock (world)
			{
				if (hard)
				{
					// 困难模式 MODE WEIGHT = 0：通关节点不加 +1,000,000 协战充能；二阶段节点清场结算感染净化与「怒放的希望」(Symbol 221)
					if (world.HardPhase == 2 && live != null && !finalClear && !enterHardPhase4)
					{
						int[] slots = live.InfectionTypes.Where(t => t >= 0 && t <= 5).ToArray();
						if (slots.Length > 0)
						{
							int purifiedNow = 0;
							foreach (Cn115RaidDirectory.Member pm in partyRecipients)
							{
								ushort mKey = checked((ushort)pm.Character);
								if (mKey != 0 && world.MemberInfections.TryGetValue(mKey, out var inf) && !inf.Purified && Array.IndexOf(slots, inf.Type) >= 0)
								{
									world.MemberInfections[mKey] = (inf.Type, true);
									purifiedNow++;
									infectionUpdateBodies.Add(DiregieWorldCn115.EncodeInfectionMember(mKey, inf.Type, flag: 1));
								}
							}
							int humanCount = Math.Max(1, raidRecipients.Length);
							int gain = humanCount < 12 ? Math.Max(purifiedNow, slots.Length) : purifiedNow;
							if (gain > 0)
							{
								world.SuccessInfectionCount = Math.Min(12, world.SuccessInfectionCount + gain);
								List<KeyValuePair<uint, int>> hopeRows = DiregieNamedSymbolRows(("[SUCCESS INFECTION COUNT]", world.SuccessInfectionCount));
								if (hopeRows.Count == 0)
								{
									hopeRows.Add(new KeyValuePair<uint, int>(221u, world.SuccessInfectionCount));
								}
								hardSuccessInfectionSymBody = DiregieWorldCn115.EncodeSymbols(hopeRows);
							}
						}
					}
				}
				else
				{
					if (!finalClear)
					{
						world.ChargeGauge = Math.Min(DiregieWorldState.ChargeMax, world.ChargeGauge + 1000000);
						bool syncedMember = false;
						foreach (Cn115RaidDirectory.Member pm in partyRecipients)
						{
							ushort mKey = checked((ushort)pm.Character);
							if (mKey == 0)
							{
								continue;
							}
							int prevGauge = world.MemberParryingGauge.TryGetValue(mKey, out int g) ? g : 0;
							int nextGauge = Math.Min(DiregieWorldState.ChargeMax, prevGauge + 1000000);
							world.MemberParryingGauge[mKey] = nextGauge;
							chargeUpdateBodies.Add(DiregieWorldCn115.EncodeParrying(mKey, nextGauge));
							syncedMember = true;
						}
						if (!syncedMember)
						{
							chargeUpdateBodies.Add(DiregieWorldCn115.EncodeLimit(world.ChargeGauge, DiregieWorldState.ChargeMax));
						}
					}
					infectionUpdateBodies.Add(DiregieWorldCn115.EncodeInfection(world.EnergyValue, checked((byte)Math.Clamp(world.Phase, 0, 255))));
				}
			}
		}

		foreach (Cn115RaidDirectory.Member m in raidRecipients)
		{
			GameConnectionState mc = m.Connection!;
			if (finalZeroHpBody != null)
			{
				await TrySend(mc, 0, DiregieWorldCn115.Gates, finalZeroHpBody, ct).ConfigureAwait(false);
			}
			await TrySend(mc, 0, DiregieWorldCn115.Buff, buffBody, ct).ConfigureAwait(false);
			await TrySend(mc, 0, DiregieWorldCn115.Symbols, symbolBody, ct).ConfigureAwait(false);
			if (hardSuccessInfectionSymBody != null)
			{
				await TrySend(mc, 0, DiregieWorldCn115.Symbols, hardSuccessInfectionSymBody, ct).ConfigureAwait(false);
			}
			foreach (byte[] chargeUpdateBody in chargeUpdateBodies)
			{
				await TrySend(mc, 0, DiregieWorldCn115.Limit, chargeUpdateBody, ct).ConfigureAwait(false);
			}
			foreach (byte[] infectionUpdateBody in infectionUpdateBodies)
			{
				await TrySend(mc, 0, DiregieWorldCn115.Infection, infectionUpdateBody, ct).ConfigureAwait(false);
			}
			if (removeObjectsBody != null)
			{
				await TrySend(mc, 0, DiregieWorldCn115.Objects, removeObjectsBody, ct).ConfigureAwait(false);
			}
			if (ownerUpdateBody != null)
			{
				await TrySend(mc, 0, DiregieWorldCn115.Locations, ownerUpdateBody, ct).ConfigureAwait(false);
			}
		}

		if (finalClear)
		{
			log.Write(ProtocolLogLevel.Info, "RAID", $"Diregie terminal clear node={target} dungeon={room.Dungeon}", c.ConnectionId);
			if (world != null)
			{
				foreach (DiregieOutboxPacket pkt in world.Outbox)
				{
					pkt.Cancelled = true;
				}
			}
			OnDiregieNodeCleared(runKey, target, room.Dungeon, row?.Instance ?? 0u);
			await PublishDiregieFinalAsync(runKey, finalOwner!, c, nowAtClear, ct).ConfigureAwait(false);
			return true;
		}

		if (salgeiferClear)
		{
			List<GameConnectionState> toTown = new List<GameConnectionState>();
			foreach (Cn115RaidDirectory.Member m in raidRecipients)
			{
				GameConnectionState mc = m.Connection!;
				if (diregieRooms.TryGetValue(mc.ConnectionId, out var rCtx) && rCtx.RunKey == runKey)
				{
					toTown.Add(mc);
				}
			}
			if (!toTown.Contains(c))
			{
				toTown.Add(c);
			}
			foreach (GameConnectionState mc in toTown)
			{
				await SendDiregieTownReturnPacketAsync(mc, mc.Session.SelectedCharacterId, ct).ConfigureAwait(false);
				diregieRooms.Remove(mc.ConnectionId);
				ClearDiregieConnectionDeath(mc.ConnectionId);
			}
			foreach (var pfKey in diregiePendingField.Keys.Where(k => k.RunKey == runKey).ToArray())
			{
				diregiePendingField.Remove(pfKey);
			}
			foreach (var moveKey in diregieMoves.Keys.Where(k => k.RunKey == runKey).ToArray())
			{
				diregieMoves.Remove(moveKey);
			}
			foreach (var bKey in diregieLoadBarriers.Keys.Where(k => k.RunKey == runKey).ToArray())
			{
				diregieLoadBarriers.Remove(bKey);
			}
			foreach (var dKey in diregieDeaths.Keys.Where(k => k.RunKey == runKey).ToArray())
			{
				diregieDeaths.Remove(dKey);
			}
			log.Write(ProtocolLogLevel.Info, "RAID", $"Diregie phase1 salgeifer clear node={target} returned={toTown.Count}", c.ConnectionId);
			OnDiregieNodeCleared(runKey, target, room.Dungeon, row?.Instance ?? 0u);
			await Publish(run, ct).ConfigureAwait(false);
			return true;
		}

		// 困难三阶段 100004600 压血通关：保留 100 号本体，推进至四阶段并按官方 [SKIP RETURN TO VILLAGE] 拉全团所有活跃小队切入终局 100004683
		if (enterHardPhase4)
		{
			OnDiregieNodeCleared(runKey, target, room.Dungeon, row?.Instance ?? 0u);
			await Publish(run, ct).ConfigureAwait(false);
			byte[] activeParties = run.ActiveMembers
				.Select(m => m.Party == 0 ? (byte)1 : m.Party)
				.Distinct()
				.OrderBy(p => p)
				.ToArray();
			if (!activeParties.Contains(party))
			{
				activeParties = activeParties.Append(party).Distinct().OrderBy(p => p).ToArray();
			}
			if (DiregieClearFieldDelay > TimeSpan.Zero)
			{
				foreach (byte activeParty in activeParties)
				{
					diregieMoves.TryGetValue((runKey, activeParty), out DiregieMoveState? pMove);
					int pNode = pMove != null ? pMove.Target : DiregieLocation(run, activeParty);
					int pDungeon = pMove?.Dungeon ?? (activeParty == party ? room.Dungeon : 0);
					uint pInst = activeParty == party ? (live?.Instance ?? row?.Instance ?? 0u) : (pMove?.ObjectInstance ?? 0u);
					diregiePendingField[(runKey, activeParty)] = new DiregiePendingFieldTransition(
						runKey, activeParty, nowAtClear + DiregieClearFieldDelay, pNode, pDungeon, pInst, EnterHardPhase4: true);
				}
				log.Write(ProtocolLogLevel.Info, "RAID", $"Diregie hard phase3 clear node={target} party={party} -> scheduled auto-enter phase4 100004683 parties=[{string.Join(",", activeParties)}] in {DiregieClearFieldDelay.TotalMilliseconds:F0}ms", c.ConnectionId);
				return true;
			}
			bool clearingPartyEntered = false;
			foreach (byte activeParty in activeParties)
			{
				bool entered = await TryEnterDiregieHardPhase4Async(run, activeParty, nowAtClear, ct).ConfigureAwait(false);
				if (activeParty == party)
				{
					clearingPartyEntered = entered;
				}
			}
			if (clearingPartyEntered)
			{
				return true;
			}
		}

		PvfGameContent.DiregieNodeRoom? field = Content?.GetDiregieFieldRoom();
		if (field == null)
		{
			log.Write(ProtocolLogLevel.Warn, "RAID", "Diregie field dungeon mapping missing", c.ConnectionId);
		}
		else if (DiregieClearFieldDelay > TimeSpan.Zero)
		{
			diregiePendingField[(runKey, party)] = new DiregiePendingFieldTransition(
				runKey, party, nowAtClear + DiregieClearFieldDelay, target, room.Dungeon, live?.Instance ?? row?.Instance ?? 0u);
			log.Write(ProtocolLogLevel.Info, "RAID", $"Diregie clear node={target} party={party} dungeon={room.Dungeon} -> scheduled field={field.Dungeon}/{field.MapId} in {DiregieClearFieldDelay.TotalMilliseconds:F0}ms", c.ConnectionId);
			OnDiregieNodeCleared(runKey, target, room.Dungeon, row?.Instance ?? 0u);
			if (world != null && world.Difficulty == "normal" && world.Phase == 2 && live != null && clearedIndex >= 100u)
			{
				HandleDiregiePhase2ObjectClearedV2(world, clearedIndex, live.Instance, target, nowAtClear);
			}
			await Publish(run, ct).ConfigureAwait(false);
			return true;
		}
		else if (!await SendDiregieRoomToPartyAsync(runKey, party, partyRecipients, field.Dungeon, field.MapId, field.BossX, field.BossY, Array.Empty<byte[]>(), ct, field.StartX, field.StartY).ConfigureAwait(false))
		{
			return false;
		}
		log.Write(ProtocolLogLevel.Info, "RAID", $"Diregie clear node={target} party={party} dungeon={room.Dungeon} -> field={field?.Dungeon}/{field?.MapId}", c.ConnectionId);
		OnDiregieNodeCleared(runKey, target, room.Dungeon, row?.Instance ?? 0u);
		if (world != null && world.Difficulty != "normal")
		{
			await Publish(run, ct).ConfigureAwait(false);
			return await SendDiregieRoomSundryToPartyAsync(partyRecipients, ct).ConfigureAwait(false);
		}
		if (world != null && world.Phase == 2 && live != null && clearedIndex >= 100u)
		{
			HandleDiregiePhase2ObjectClearedV2(world, clearedIndex, live.Instance, target, nowAtClear);
		}
		return await SendDiregieRoomSundryToPartyAsync(partyRecipients, ct).ConfigureAwait(false);
	}

	private async Task SendDiregieHardPhase4ObjectSyncAsync(
		string runKey,
		DiregieWorldState world,
		Cn115RaidDirectory.Member[] partyRecipients,
		DateTimeOffset now,
		CancellationToken ct)
	{
		DiregieWorldCn115.ObjectRow? obj100Row = null;
		DiregieWorldCn115.ObjectHpRow? obj100HpRow = null;
		int obj100Inst = 0;
		lock (world)
		{
			DiregieObjectState? obj100 = world.Objects.FirstOrDefault(o => !o.Removed && o.Index == 100u);
			if (obj100 != null)
			{
				if (obj100.Body.Length == DiregieWorldCn115.ObjectWidth - 16)
				{
					BinaryPrimitives.WriteInt32LittleEndian(obj100.Body.AsSpan(8, 4), DiregieWorldCn115.AiAfterDealConsuming);
					BinaryPrimitives.WriteInt32LittleEndian(obj100.Body.AsSpan(12, 4), -1);
				}
				obj100Inst = checked((int)obj100.Instance);
				obj100Row = new DiregieWorldCn115.ObjectRow(obj100.Instance, 0u, obj100.Index, obj100.Node, (byte[])obj100.Body.Clone());
				obj100HpRow = obj100.ToObjectHpRow();
			}
		}
		if (obj100Row == null || obj100HpRow == null)
		{
			return;
		}
		const int phase4AiSeconds = 65;
		byte[] obj100Body = DiregieWorldCn115.EncodeObjects(new[] { obj100Row });
		byte[] aiTimerBody = DiregieWorldCn115.EncodePhaseMarker(obj100Inst, phase4AiSeconds, now.AddSeconds(phase4AiSeconds).ToUnixTimeSeconds());
		byte[] obj100HpBody = DiregieWorldCn115.EncodeObjectHp(new[] { obj100HpRow });
		foreach (Cn115RaidDirectory.Member m in partyRecipients)
		{
			GameConnectionState mc = m.Connection!;
			await TrySend(mc, 0, DiregieWorldCn115.Objects, obj100Body, ct).ConfigureAwait(false);
			if (await TrySend(mc, 0, DiregieWorldCn115.PhaseMarker, aiTimerBody, ct).ConfigureAwait(false)
				&& delivery.TryGetValue((runKey, mc.ConnectionId), out Delivery? sentState))
			{
				sentState.ActiveMarkers.Add(obj100Inst);
			}
			await TrySend(mc, 0, DiregieWorldCn115.Gates, obj100HpBody, ct).ConfigureAwait(false);
		}
	}

	private async Task<bool> TryEnterDiregieHardPhase4Async(ModernRaidRun run, byte party, DateTimeOffset now, CancellationToken ct)
	{
		string runKey = run.Id.ToString("N");
		if (!diregieWorlds.TryGetValue(runKey, out DiregieWorldState? world) || world.Difficulty != "hard" || world.HardPhase < 4)
		{
			return false;
		}
		// 官方 [DEAL CONSUMING LOCATION BY PARTY NUMBER]: 1->5, 2->6, 3->7
		int officialNode = party switch
		{
			1 => 5,
			2 => 6,
			3 => 7,
			_ => 5
		};
		DiregieObjectState? obj100;
		DiregieObjectState? finalObj;
		lock (world)
		{
			obj100 = world.Objects.FirstOrDefault(o => !o.Removed && o.Index == 100u);
			finalObj = world.Objects.FirstOrDefault(o => !o.Removed && o.Index == 200u && o.Node == (uint)officialNode)
				?? world.Objects.FirstOrDefault(o => !o.Removed && o.Index == 200u);
		}
		int phase4Node = finalObj != null ? checked((int)finalObj.Node) : officialNode;
		int finalDungeon = Content?.GetDiregieObjectDungeon(200, "hard") ?? 100004683;
		if (finalDungeon <= 0)
		{
			finalDungeon = 100004683;
		}
		PvfGameContent.DiregieNodeRoom? phase4Room = Content?.GetDiregieDungeonRoom(finalDungeon, phase4Node);
		if (phase4Room == null)
		{
			log.Write(ProtocolLogLevel.Warn, "RAID", $"Diregie hard phase4 dungeon {finalDungeon} room missing; falling back to field");
			return false;
		}
		Cn115RaidDirectory.Member[] partyRecipients = DiregieRecipients(run, party);
		if (partyRecipients.Length == 0)
		{
			return false;
		}
		diregiePendingField.Remove((runKey, party));
		SnapshotDiregiePartyDamageOffsets(runKey, party);
		diregieNodes[(runKey, party)] = phase4Node;
		await Publish(run, ct).ConfigureAwait(false);

		byte[] routeBody = DiregieWorldCn115.EncodeRoute(phase4Node, phase4Node);
		long departedAt = now.ToUnixTimeSeconds();
		byte[] routeClockBody = DiregieWorldCn115.EncodeRouteClock(departedAt);
		foreach (Cn115RaidDirectory.Member m in partyRecipients)
		{
			GameConnectionState mc = m.Connection!;
			await TrySend(mc, 0, DiregieWorldCn115.Route, routeBody, ct).ConfigureAwait(false);
			await TrySend(mc, 0, DiregieWorldCn115.RouteClock, routeClockBody, ct).ConfigureAwait(false);
		}
		byte[][] allocated = AllocateDiregieRecords(runKey, phase4Room, out int actorBase, out ushort[] combatEntities);
		if (!await SendDiregieRoomToPartyAsync(runKey, party, partyRecipients, phase4Room.Dungeon, phase4Room.MapId, phase4Room.BossX, phase4Room.BossY, allocated, ct, phase4Room.StartX, phase4Room.StartY, combat: true).ConfigureAwait(false))
		{
			return false;
		}
		await SendDiregieRoomSundryToPartyAsync(partyRecipients, ct).ConfigureAwait(false);
		// 进图 100004683 时即时重推 obj100(aiKind=6) + N2783(65s) + N2788，确保 Proc_Puppet.act 立即读到有效的 AFTER DEAL CONSUMING 计时器
		await SendDiregieHardPhase4ObjectSyncAsync(runKey, world, partyRecipients, now, ct).ConfigureAwait(false);
		DiregieMoveState moveState = new DiregieMoveState
		{
			Target = phase4Node,
			Dungeon = phase4Room.Dungeon,
			CurrentRoomX = phase4Room.StartX,
			CurrentRoomY = phase4Room.StartY,
			BossX = phase4Room.BossX,
			BossY = phase4Room.BossY,
			DepartAt = departedAt,
			ArriveAt = now,
			Arrived = true,
			ActorBase = actorBase,
			ObjectInstance = obj100?.Instance ?? finalObj?.Instance ?? 0u
		};
		moveState.VisitedRooms.Add((phase4Room.StartX, phase4Room.StartY));
		moveState.AllocatedRoomRecords[(phase4Room.StartX, phase4Room.StartY)] = (CloneDiregieRecords(allocated), new HashSet<ushort>(combatEntities));
		foreach (ushort entityId in combatEntities)
		{
			moveState.RemainingMonsters.Add(entityId);
		}
		diregieMoves[(runKey, party)] = moveState;
		log.Write(ProtocolLogLevel.Info, "RAID", $"Diregie hard phase4 auto-entered party={party} node={phase4Node} dungeon={phase4Room.Dungeon}/{phase4Room.MapId} objInst={moveState.ObjectInstance} records={phase4Room.Records.Length} members={partyRecipients.Length}");
		return true;
	}

	private async Task FlushDiregiePendingFieldTransitionsAsync(CancellationToken ct)
	{
		if (diregiePendingField.Count == 0 || runs == null)
		{
			return;
		}
		DateTimeOffset now = Clock.GetUtcNow();
		PvfGameContent.DiregieNodeRoom? field = Content?.GetDiregieFieldRoom();
		foreach (var kv in diregiePendingField.ToArray())
		{
			DiregiePendingFieldTransition pending = kv.Value;
			if (now < pending.Due)
			{
				continue;
			}
			diregiePendingField.Remove(kv.Key);
			bool isHardPhase4Pull = pending.EnterHardPhase4 || pending.WithdrawReenterHardPhase4;
			if (!isHardPhase4Pull && field == null)
			{
				continue;
			}
			Cn115RaidDirectory.Snapshot? raid = raids.FindRun(pending.RunKey);
			Cn115RaidDirectory.Member? anchor = raid?.Members.FirstOrDefault(Current);
			if (anchor == null)
			{
				continue;
			}
			ModernRaidRun? run = runs.Find(new SpecialDungeonOwner(anchor.Account, anchor.Character), pending.RunKey, now);
			if (run == null || run.Closed || run.State != ModernRaidRun.RunState.Fighting)
			{
				continue;
			}
			if (!isHardPhase4Pull)
			{
				if (!diregieMoves.TryGetValue((pending.RunKey, pending.Party), out DiregieMoveState? curMove)
					|| curMove.Target != pending.Node || !curMove.Cleared)
				{
					continue;
				}
			}
			else
			{
				if (diregieMoves.TryGetValue((pending.RunKey, pending.Party), out DiregieMoveState? activeMove)
					&& !activeMove.Cleared
					&& (pending.WithdrawReenterHardPhase4 || activeMove.Dungeon == 100004683))
				{
					continue;
				}
			}
			if (isHardPhase4Pull)
			{
				if (await TryEnterDiregieHardPhase4Async(run, pending.Party, now, ct).ConfigureAwait(false))
				{
					continue;
				}
				if (pending.WithdrawReenterHardPhase4 || field == null)
				{
					continue;
				}
			}
			Cn115RaidDirectory.Member[] partyRecipients = DiregieRecipients(run, pending.Party);
			if (partyRecipients.Length == 0)
			{
				continue;
			}
			if (await SendDiregieRoomToPartyAsync(pending.RunKey, pending.Party, partyRecipients, field!.Dungeon, field.MapId, field.BossX, field.BossY, Array.Empty<byte[]>(), ct, field.StartX, field.StartY).ConfigureAwait(false))
			{
				await SendDiregieRoomSundryToPartyAsync(partyRecipients, ct).ConfigureAwait(false);
				log.Write(ProtocolLogLevel.Info, "RAID", $"Diregie delayed field transition delivered node={pending.Node} party={pending.Party} -> field={field.Dungeon}/{field.MapId}");
			}
		}
	}

	private async Task SendDiregieBattleStartAsync(GameConnectionState c, CancellationToken ct)
	{
		if (!await TrySend(c, 0, 30, Convert.FromHexString("0000000002683639C336000000000000"), ct).ConfigureAwait(false))
		{
			return;
		}
		await TrySend(c, 0, 766, new byte[4], ct).ConfigureAwait(false);
		bool alreadyWarmed = c.AiCompanionHooksWarmed;
		if (c.AiCompanionDungeonSelectionArmed)
		{
			c.AiCompanionHooksWarmed = true;
		}
		if (alreadyWarmed)
		{
			return;
		}
		Cn115AiCompanionService? ai = adventure?.AiCompanions;
		if (ai != null && c.AiCompanionDungeonSelectionArmed && !string.IsNullOrEmpty(c.BoardAiRunId))
		{
			TimeSpan delay = adventure!.AiCompanionColdStartTagDoneDelay;
			if (delay <= TimeSpan.Zero)
			{
				await ai.SendColdStartTagDonePulseAsync(c, "diregie=" + c.BoardAiRunId, ct).ConfigureAwait(false);
				return;
			}
			LogicalSession.IdentityStamp owner = c.Session.ReadIdentity();
			string boardAiRunId = c.BoardAiRunId;
			_ = RunDiregieColdStartTagDonePulseAsync(c, owner, boardAiRunId, ai, delay);
		}
	}

	private async Task RunDiregieColdStartTagDonePulseAsync(GameConnectionState c, LogicalSession.IdentityStamp owner, string expectedBoardRunId, Cn115AiCompanionService ai, TimeSpan delay)
	{
		try
		{
			await Task.Delay(delay, c.Disconnected).ConfigureAwait(false);
			bool locked = false;
			if (OperationGate != null)
			{
				await OperationGate.WaitAsync(c.Disconnected).ConfigureAwait(false);
				locked = true;
			}
			try
			{
				if (!c.Disconnected.IsCancellationRequested && !c.StreamBroken && c.Session.Owns(owner) &&
					string.Equals(c.BoardAiRunId, expectedBoardRunId, StringComparison.Ordinal) &&
					c.AiCompanionDungeonSelectionArmed)
				{
					await ai.SendColdStartTagDonePulseAsync(c, "diregie=" + expectedBoardRunId, c.Disconnected).ConfigureAwait(false);
				}
			}
			finally
			{
				if (locked)
				{
					OperationGate!.Release();
				}
			}
		}
		catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException)
		{
		}
		catch (Exception ex)
		{
			log.Write(ProtocolLogLevel.Warn, "AI-PARTY", "Diregie cold-start post-N30 N1879 pulse failed: " + ex.Message, c.ConnectionId);
		}
	}

	private bool IsDiregieBarrierReady(DiregieRoomLoadBarrier barrier, string runKey, byte party, DateTimeOffset now)
	{
		if (barrier.Released || barrier.Loaded.Count == 0)
		{
			return false;
		}
		if (DiregieLoadBarrierTimeout > TimeSpan.Zero && now >= barrier.StartedAt + DiregieLoadBarrierTimeout)
		{
			return true;
		}
		int aliveExpected = 0;
		foreach (var kv in barrier.Expected)
		{
			GameConnectionState mc = kv.Value;
			if (mc.StreamBroken || mc.Disconnected.IsCancellationRequested)
			{
				continue;
			}
			if (!diregieRooms.TryGetValue(kv.Key, out var ctx) || ctx.RunKey != runKey || ctx.Party != party)
			{
				continue;
			}
			aliveExpected++;
			if (!barrier.Loaded.Contains(kv.Key))
			{
				return false;
			}
		}
		return aliveExpected > 0;
	}

	private async Task ReleaseDiregieBarrierAsync(DiregieRoomLoadBarrier barrier, string runKey, byte party, string reason, CancellationToken ct)
	{
		if (barrier.Released)
		{
			return;
		}
		barrier.Released = true;
		int sentCount = 0;
		foreach (long connId in barrier.Loaded.ToArray())
		{
			if (!barrier.Expected.TryGetValue(connId, out GameConnectionState? mc))
			{
				continue;
			}
			if (mc.StreamBroken || mc.Disconnected.IsCancellationRequested)
			{
				continue;
			}
			if (!diregieRooms.TryGetValue(connId, out var ctx) || ctx.RunKey != runKey || ctx.Party != party)
			{
				continue;
			}
			await SendDiregieBattleStartAsync(mc, ct).ConfigureAwait(false);
			sentCount++;
		}
		log.Write(ProtocolLogLevel.Info, "RAID", $"Diregie C37 barrier released run={runKey} party={party} reason={reason} released={sentCount}/{barrier.Expected.Count}");
	}

	private async Task FlushDiregieLoadingBarriersAsync(CancellationToken ct)
	{
		if (diregieLoadBarriers.Count == 0)
		{
			return;
		}
		DateTimeOffset now = Clock.GetUtcNow();
		foreach (var kv in diregieLoadBarriers.ToArray())
		{
			DiregieRoomLoadBarrier barrier = kv.Value;
			if (barrier.Released)
			{
				if (now >= barrier.StartedAt.AddMinutes(2))
				{
					diregieLoadBarriers.Remove(kv.Key);
				}
				continue;
			}
			if (barrier.Loaded.Count == 0)
			{
				if (DiregieLoadBarrierTimeout > TimeSpan.Zero && now >= barrier.StartedAt + DiregieLoadBarrierTimeout + TimeSpan.FromSeconds(15))
				{
					diregieLoadBarriers.Remove(kv.Key);
				}
				continue;
			}
			if (IsDiregieBarrierReady(barrier, kv.Key.RunKey, kv.Key.Party, now))
			{
				bool timedOut = DiregieLoadBarrierTimeout > TimeSpan.Zero && now >= barrier.StartedAt + DiregieLoadBarrierTimeout;
				await ReleaseDiregieBarrierAsync(barrier, kv.Key.RunKey, kv.Key.Party, timedOut ? "timeout" : "peer-disconnected", ct).ConfigureAwait(false);
			}
		}
	}

	private async Task PublishDiregieWorld(ModernRaidRun run, GameConnectionState c, Delivery sent, CancellationToken ct, bool fighting)
	{
		if (!DiregieWorldPublicationEnabled)
		{
			return;
		}
		DateTimeOffset now = Clock.GetUtcNow();
		long deadline = now.ToUnixTimeSeconds();
		string worldKey = run.Id.ToString("N");
		DiregieWorldState? world = null;
		if (fighting)
		{
			world = EnsureDiregieWorld(worldKey, deadline, run.Difficulty);
			deadline = world.BaseDeadline;
		}
		if (!sent.DiregiePartyPrompt)
		{
			if (!await TrySend(c, 0, 766, new byte[4], ct).ConfigureAwait(false))
			{
				return;
			}
			sent.DiregiePartyPrompt = true;
		}
		if (!fighting)
		{
			byte[] gateOrBuffs = string.Equals(run.Difficulty, "hard", StringComparison.OrdinalIgnoreCase)
				? DiregieWorldCn115.EncodeBuffs(Array.Empty<DiregieWorldCn115.BuffRow>())
				: DiregieWorldCn115.EncodeGateStatus();
			await TrySend(c, 0, DiregieWorldCn115.ObjectHp, gateOrBuffs, ct).ConfigureAwait(false);
			return;
		}
		if (!sent.DiregieObjects)
		{
			byte[] empty = DiregieWorldCn115.EncodeObjects(Array.Empty<DiregieWorldCn115.ObjectRow>());
			if (!await TrySend(c, 0, DiregieWorldCn115.Objects, empty, ct).ConfigureAwait(false))
			{
				return;
			}
			sent.DiregieObjects = true;
		}
		byte[] locations;
		try
		{
			int[] nodeIndexes = run.Phase.Locations.Select(l => l.Index).ToArray();
			locations = DiregieWorldCn115.EncodeLocations(DiregieWorldCn115.InitialRows(nodeIndexes));
		}
		catch (Exception ex) when (ex is InvalidDataException or ArgumentException)
		{
			log.Write(ProtocolLogLevel.Warn, "RAID", "Diregie world rows skipped: " + ex.Message, c.ConnectionId);
			return;
		}
		if (sent.DiregieLocations == null || !sent.DiregieLocations.AsSpan().SequenceEqual(locations))
		{
			if (!await TrySend(c, 0, DiregieWorldCn115.Locations, locations, ct).ConfigureAwait(false))
			{
				return;
			}
			sent.DiregieLocations = locations;
			log.Write(ProtocolLogLevel.Info, "RAID", $"Diregie world published nodes={run.Phase.Locations.Length} bytes={locations.Length}", c.ConnectionId);
		}
		if (!sent.DiregieMarker)
		{
			if (!await TrySend(c, 0, DiregieWorldCn115.Marker, DiregieWorldCn115.EncodeMarker(), ct).ConfigureAwait(false))
			{
				return;
			}
			sent.DiregieMarker = true;
		}
		if (!sent.DiregieSymbolClear)
		{
			if (!await TrySend(c, 0, DiregieWorldCn115.Symbols, DiregieWorldCn115.EncodeSymbolClear(), ct).ConfigureAwait(false))
			{
				return;
			}
			sent.DiregieSymbolClear = true;
		}
		if (!sent.DiregieSymbolTable)
		{
			byte[] symbols = world != null && world.Difficulty != "normal"
				? EncodeDiregieVariantOpeningSymbols(world.Difficulty)
				: DiregieWorldCn115.EncodeOpeningSymbols();
			if (!await TrySend(c, 0, DiregieWorldCn115.Symbols, symbols, ct).ConfigureAwait(false))
			{
				return;
			}
			sent.DiregieSymbolTable = true;
			log.Write(ProtocolLogLevel.Info, "RAID", $"Diregie symbols published difficulty={world?.Difficulty ?? "normal"} bytes={symbols.Length}", c.ConnectionId);
		}
		if (!sent.DiregiePhaseFlag)
		{
			if (!await TrySend(c, 0, DiregieWorldCn115.PhaseFlag, DiregieWorldCn115.EncodePhaseFlag(), ct).ConfigureAwait(false))
			{
				return;
			}
			sent.DiregiePhaseFlag = true;
		}
		if (!sent.DiregieTimer)
		{
			if (world == null || world.Difficulty == "normal")
			{
				byte[] phaseTimer = DiregieWorldCn115.EncodeTimer(2, 2, deadline);
				byte[] tickTimer = DiregieWorldCn115.EncodeTimer(3, 10, deadline + 8);
				if (!await TrySend(c, 0, DiregieWorldCn115.PhaseTimer, phaseTimer, ct).ConfigureAwait(false)
					|| !await TrySend(c, 0, DiregieWorldCn115.PhaseTimer, tickTimer, ct).ConfigureAwait(false))
				{
					return;
				}
			}
			sent.DiregieTimer = true;
			sent.DiregieEnergyBase = now;
			sent.DiregieHeartbeatAt = now;
		}
		if (!sent.DiregieLimit)
		{
			byte[] limitInitBody;
			if (world != null && world.Difficulty == "hard")
			{
				ushort memberKey = c.Session.SelectedCharacterId is long selChar && selChar > 0
					? checked((ushort)selChar)
					: (ushort)0;
				int currentGauge;
				lock (world)
				{
					currentGauge = memberKey != 0 && world.MemberParryingGauge.TryGetValue(memberKey, out int g) ? g : 0;
				}
				limitInitBody = DiregieWorldCn115.EncodeParrying(memberKey, currentGauge);
			}
			else
			{
				limitInitBody = DiregieWorldCn115.EncodeLimit();
			}
			if (!await TrySend(c, 0, DiregieWorldCn115.Limit, limitInitBody, ct).ConfigureAwait(false))
			{
				return;
			}
			sent.DiregieLimit = true;
		}
		if (!sent.DiregiePhaseMarker)
		{
			if (world != null && world.Difficulty != "normal")
			{
				sent.DiregiePhaseMarker = true;
			}
			else
			{
				byte[] phase2 = DiregieWorldCn115.EncodePhaseMarker(2, 30, deadline + 30);
				byte[] phase3 = DiregieWorldCn115.EncodePhaseMarker(3, 60, deadline + 60);
				byte[] phase4 = DiregieWorldCn115.EncodePhaseMarker(4, 90, deadline + 90);
				if (!await TrySend(c, 0, DiregieWorldCn115.PhaseMarker, phase2, ct).ConfigureAwait(false)
					|| !await TrySend(c, 0, DiregieWorldCn115.PhaseMarker, phase3, ct).ConfigureAwait(false)
					|| !await TrySend(c, 0, DiregieWorldCn115.PhaseMarker, phase4, ct).ConfigureAwait(false))
				{
					return;
				}
				sent.DiregiePhaseMarker = true;
			}
		}
		if (world != null)
		{
			AdvanceDiregieWorld(world, run);
		}
		bool isReconnectCatchup = world != null && !sent.DiregieObjectRows && now.ToUnixTimeSeconds() > world.BaseDeadline && sent.DiregieOutboxDelivered.Count == 0;
		DiregieObjectState[] liveObjects = world != null
			? world.Objects.Where(o => !o.Removed && (!o.SpawnAt.HasValue || o.SpawnAt.GetValueOrDefault() <= now)).ToArray()
			: Array.Empty<DiregieObjectState>();
		if (!sent.DiregieObjectRows)
		{
			if (world != null && world.Difficulty == "hard" && liveObjects.Length == 0)
			{
				sent.DiregieObjectRows = true;
			}
			else if (world != null && liveObjects.Length > 0)
			{
				DiregieWorldCn115.ObjectRow[] rows = liveObjects
					.Select(o => new DiregieWorldCn115.ObjectRow(o.Instance, 0u, o.Index, o.Node, (byte[])o.Body.Clone()))
					.ToArray();
				byte[] liveObjBytes = DiregieWorldCn115.EncodeObjects(rows);
				if (!await TrySend(c, 0, DiregieWorldCn115.Objects, liveObjBytes, ct).ConfigureAwait(false))
				{
					return;
				}
				sent.DiregieObjectRows = true;
			}
			else if (world == null || world.Difficulty == "normal")
			{
				byte[] objects = DiregieWorldCn115.EncodeObjects(DiregieWorldCn115.OpeningObjects());
				if (!await TrySend(c, 0, DiregieWorldCn115.Objects, objects, ct).ConfigureAwait(false))
				{
					return;
				}
				sent.DiregieObjectRows = true;
			}
			else
			{
				sent.DiregieObjectRows = true;
			}
		}
		if (!sent.DiregieGates)
		{
			if (world != null && world.Difficulty != "normal" && liveObjects.Length == 0)
			{
				sent.DiregieGates = true;
			}
			else if (world != null && (world.Difficulty != "normal" || world.Phase > 1 || liveObjects.Any(o => o.TotalDamage > 0)))
			{
				byte[] hpBody = DiregieWorldCn115.EncodeObjectHp(liveObjects.Select(o => o.ToObjectHpRow()).ToArray());
				if (!await TrySend(c, 0, DiregieWorldCn115.Gates, hpBody, ct).ConfigureAwait(false))
				{
					return;
				}
				sent.DiregieGates = true;
			}
			else
			{
				if (!await TrySend(c, 0, DiregieWorldCn115.Gates, DiregieWorldCn115.EncodeGates(), ct).ConfigureAwait(false))
				{
					return;
				}
				sent.DiregieGates = true;
			}
		}
		if (!sent.DiregieOwners)
		{
			if (world != null && world.Difficulty == "hard" && liveObjects.Length == 0)
			{
				sent.DiregieOwners = true;
			}
			else if (world != null && liveObjects.Length > 0)
			{
				DiregieWorldCn115.LocationRow[] liveOwners = liveObjects
					.Select(o => new DiregieWorldCn115.LocationRow(o.Node, 0, DiregieWorldCn115.DefaultState, (int)o.Instance))
					.ToArray();
				if (!await TrySend(c, 0, DiregieWorldCn115.Locations, DiregieWorldCn115.EncodeLocationUpdate(liveOwners), ct).ConfigureAwait(false))
				{
					return;
				}
				sent.DiregieOwners = true;
			}
			else if (world == null || world.Difficulty == "normal")
			{
				if (!await TrySend(c, 0, DiregieWorldCn115.Locations, DiregieWorldCn115.EncodeLocationUpdate(DiregieWorldCn115.OpeningOwners()), ct).ConfigureAwait(false))
				{
					return;
				}
				sent.DiregieOwners = true;
			}
			else
			{
				sent.DiregieOwners = true;
			}
		}
		if (isReconnectCatchup && world != null)
		{
			List<KeyValuePair<uint, int>> catchupSymbols = new List<KeyValuePair<uint, int>>
			{
				new KeyValuePair<uint, int>(DiregieEnergySymbolId(world.Difficulty), world.EnergyValue)
			};
			List<byte[]> catchupParrying = new List<byte[]>();
			List<byte[]> catchupInfections = new List<byte[]>();
			int currentPhase;
			lock (world)
			{
				currentPhase = world.Difficulty == "hard" ? world.HardPhase : world.Phase;
				if (world.Difficulty == "normal")
				{
					foreach (var island in world.IslandHp)
					{
						catchupSymbols.Add(new KeyValuePair<uint, int>((uint)island.Key, island.Value));
					}
				}
				else if (world.Difficulty == "hard")
				{
					catchupSymbols.AddRange(DiregieNamedSymbolRows(
						("[SUCCESS INFECTION COUNT]", world.SuccessInfectionCount),
						("[DELEZIE DEAL CONSUMING TIME POINT]", world.HardDealConsumingTimePoint)));
					foreach (var kv in world.MemberParryingGauge)
					{
						catchupParrying.Add(DiregieWorldCn115.EncodeParrying(kv.Key, kv.Value));
					}
					foreach (var kv in world.MemberInfections)
					{
						catchupInfections.Add(DiregieWorldCn115.EncodeInfectionMember(kv.Key, kv.Value.Type, kv.Value.Purified ? (byte)1 : (byte)0));
					}
				}
				foreach (var kv in world.CustomSymbols)
				{
					catchupSymbols.Add(new KeyValuePair<uint, int>(kv.Key, kv.Value));
				}
				foreach (DiregieOutboxPacket pkt in world.Outbox)
				{
					if (pkt.Seq == 0)
					{
						pkt.Seq = world.NextOutboxSeq++;
					}
					if (pkt.Due <= now)
					{
						sent.DiregieOutboxDelivered.Add(pkt.Seq);
					}
				}
			}
			catchupSymbols.AddRange(DiregieNamedSymbolRows(("[PHASE]", currentPhase)));
			await TrySend(c, 0, DiregieWorldCn115.Symbols, DiregieWorldCn115.EncodeSymbols(catchupSymbols), ct).ConfigureAwait(false);
			foreach (byte[] p in catchupParrying)
			{
				await TrySend(c, 0, DiregieWorldCn115.Limit, p, ct).ConfigureAwait(false);
			}
			foreach (byte[] inf in catchupInfections)
			{
				await TrySend(c, 0, DiregieWorldCn115.Infection, inf, ct).ConfigureAwait(false);
			}
			sent.DiregieEnergy = world.EnergyValue;
			sent.DiregieHeartbeatAt = now;
			log.Write(ProtocolLogLevel.Info, "RAID", $"Diregie reconnect board synced phase={currentPhase} energy={world.EnergyValue} liveObjects={liveObjects.Length}", c.ConnectionId);
		}
		sent.DiregieSquad = true;
		sent.DiregieSquadOwners = true;
		sent.DiregieRoute = true;
		sent.DiregieRouteClock = true;
		if (world != null && world.Difficulty == "hard")
		{
			if (!sent.DiregieStatus)
			{
				DiregieWorldCn115.BuffRow[] hardBuffsSnapshot;
				lock (world)
				{
					hardBuffsSnapshot = world.ActiveHardBuffs.ToArray();
				}
				if (!await TrySend(c, 0, DiregieWorldCn115.ObjectHp, DiregieWorldCn115.EncodeBuffs(hardBuffsSnapshot), ct).ConfigureAwait(false))
				{
					return;
				}
				sent.DiregieStatus = true;
			}
		}
		else if (!sent.DiregieStatus)
		{
			if (!await TrySend(c, 0, DiregieWorldCn115.ObjectHp, DiregieWorldCn115.EncodeGateStatus(), ct).ConfigureAwait(false))
			{
				return;
			}
			sent.DiregieStatus = true;
		}
		else
		{
			await TrySend(c, 0, DiregieWorldCn115.ObjectHp, DiregieWorldCn115.EncodeGateStatus(), ct).ConfigureAwait(false);
		}
		if (!sent.DiregieTimerTail)
		{
			if (world == null || world.Difficulty == "normal")
			{
				byte[] clearPhase = DiregieWorldCn115.EncodeTimer(2, 0, 0);
				byte[] total = DiregieWorldCn115.EncodeTimer(1002, 90, deadline + 90);
				if (!await TrySend(c, 0, DiregieWorldCn115.PhaseTimer, clearPhase, ct).ConfigureAwait(false)
					|| !await TrySend(c, 0, DiregieWorldCn115.PhaseTimer, total, ct).ConfigureAwait(false))
				{
					return;
				}
			}
			sent.DiregieTimerTail = true;
		}
		if (world != null)
		{
			AdvanceDiregieEnergy(world, now);
		}
		TimeSpan energyPeriod = world != null && world.Difficulty != "normal" ? TimeSpan.FromSeconds(1) : TimeSpan.FromSeconds(10);
		if (now - sent.DiregieHeartbeatAt >= energyPeriod && (world == null || world.Difficulty == "normal" || world.EnergyValue != sent.DiregieEnergy))
		{
			int energy = world?.EnergyValue ?? 0;
			byte[] delta = DiregieWorldCn115.EncodeSymbols(new[] { new KeyValuePair<uint, int>(DiregieEnergySymbolId(world?.Difficulty ?? "normal"), energy) });
			byte[] tickTimer = DiregieWorldCn115.EncodeTimer(3, 10, now.ToUnixTimeSeconds() + 8);
			if (!await TrySend(c, 0, DiregieWorldCn115.Symbols, delta, ct).ConfigureAwait(false)
				|| !await TrySend(c, 0, DiregieWorldCn115.PhaseTimer, tickTimer, ct).ConfigureAwait(false))
			{
				return;
			}
			sent.DiregieHeartbeatAt = now;
			sent.DiregieEnergy = energy;
		}
		foreach (var movePair in diregieMoves.Where(kv => kv.Key.RunKey == worldKey).ToArray())
		{
			DiregieMoveState move = movePair.Value;
			if (!move.Arrived && now >= move.ArriveAt)
			{
				move.Arrived = true;
				if (await SendDiregieArrivalAsync(run, movePair.Key.Party, move, ct).ConfigureAwait(false))
				{
					log.Write(ProtocolLogLevel.Info, "RAID", $"Diregie arrive party={movePair.Key.Party} target={move.Target}", c.ConnectionId);
				}
				else
				{
					move.Arrived = false;
				}
			}
		}
		if (world != null)
		{
			await FlushDiregieOutbox(run, c, sent, world, ct).ConfigureAwait(false);
			AdvanceDiregieEnergy(world, now);
			bool autoPullPhase4 = false;
			lock (world)
			{
				if (world.HardPhase4AutoPullPending && world.HardPhase >= 4 && !world.HardPhase4Cleared)
				{
					world.HardPhase4AutoPullPending = false;
					autoPullPhase4 = true;
				}
			}
			if (autoPullPhase4)
			{
				byte[] activeParties = run.ActiveMembers
					.Select(m => m.Party == 0 ? (byte)1 : m.Party)
					.Distinct()
					.OrderBy(p => p)
					.ToArray();
				foreach (byte activeParty in activeParties)
				{
					await TryEnterDiregieHardPhase4Async(run, activeParty, now, ct).ConfigureAwait(false);
				}
			}
			if (world.EnergyFailure && !world.FailureTriggered)
			{
				int failureEnergy = world.Difficulty == "normal" ? 100000 : Math.Max(100000, world.EnergyValue);
				byte[] failEnergyBody = DiregieWorldCn115.EncodeSymbols(new[] { new KeyValuePair<uint, int>(DiregieEnergySymbolId(world.Difficulty), failureEnergy) });
				foreach (Cn115RaidDirectory.Member m in DiregieRecipients(run))
				{
					await TrySend(m.Connection!, 0, DiregieWorldCn115.Symbols, failEnergyBody, ct).ConfigureAwait(false);
				}
				await FailDiregieByEnergyAsync(run, c, world, ct).ConfigureAwait(false);
			}
		}
	}

	private DiregieWorldState EnsureDiregieWorld(string runKey, long deadline, string difficulty)
	{
		if (diregieWorlds.TryGetValue(runKey, out DiregieWorldState? existing))
		{
			return existing;
		}
		string normalized = difficulty == "hard" || difficulty == "single" ? difficulty : "normal";
		DateTimeOffset baseAt = DateTimeOffset.FromUnixTimeSeconds(deadline);
		DiregieWorldState state = new DiregieWorldState(raids.FindRun(runKey)?.Options.NativeFilter ?? 0u)
		{
			BaseDeadline = deadline,
			NextInstance = 11,
			Difficulty = normalized,
			EnergyUpdatedAt = baseAt
		};
		if (normalized == "hard")
		{
			state.HardPhase = 1;
			DateTimeOffset spawnAt = baseAt.AddSeconds(2);
			int hardP1Seconds = SquadFriendly.EffectiveWipeTimerSeconds(120);
			state.HardPhaseDeadline = spawnAt.AddSeconds(hardP1Seconds);
			List<DiregieWorldCn115.ObjectRow> rows = new List<DiregieWorldCn115.ObjectRow>();
			List<DiregieWorldCn115.LocationRow> owners = new List<DiregieWorldCn115.LocationRow>();
			AppendHardObject(state, rows, owners, 100u, -1, 77u, spawnAt, aiKind: DiregieWorldCn115.AiIdle, flag1: 1);
			AppendHardObject(state, rows, owners, 102u, -1, 17u, spawnAt);
			AppendHardObject(state, rows, owners, 103u, -1, 93u, spawnAt);
			AppendHardObject(state, rows, owners, 104u, -1, 97u, spawnAt);
			AppendHardObject(state, rows, owners, 300u, -1, 8u, spawnAt);
			state.Outbox.Add(new DiregieOutboxPacket
			{
				Due = spawnAt,
				Opcode = DiregieWorldCn115.Objects,
				Body = DiregieWorldCn115.EncodeObjects(rows),
				Note = $"hard phase1 summon rows={rows.Count}"
			});
			state.Outbox.Add(new DiregieOutboxPacket
			{
				Due = spawnAt,
				Opcode = DiregieWorldCn115.Locations,
				Body = DiregieWorldCn115.EncodeLocationUpdate(owners),
				Note = $"hard phase1 owners rows={owners.Count}"
			});
			int[] hardHp = state.Objects.Where(o => !o.Removed && o.SpawnAt == spawnAt).Select(o => (int)o.Instance).ToArray();
			state.Outbox.Add(new DiregieOutboxPacket
			{
				Due = spawnAt,
				Opcode = DiregieWorldCn115.Gates,
				Body = DiregieWorldCn115.EncodeObjectHp(hardHp, state.ObjectMaxHp),
				Note = $"hard phase1 object hp rows={hardHp.Length}"
			});
			state.Outbox.Add(new DiregieOutboxPacket
			{
				Due = spawnAt,
				Opcode = DiregieWorldCn115.PhaseTimer,
				Body = DiregieWorldCn115.EncodeTimer(5001, 0, hardP1Seconds, spawnAt.AddSeconds(hardP1Seconds).ToUnixTimeSeconds()),
				Note = $"hard phase1 {hardP1Seconds}s deadline timer"
			});
		}
		else if (normalized == "single")
		{
			state.HardPollutionTickAt = baseAt;
			uint[] idx = { 1u, 2u, 3u, 5u, 6u, 8u, 9u };
			uint[] nodes = { 77u, 58u, 93u, 15u, 30u, 61u, 97u };
			int[] faces = { 0, 109, 12, 111, 13, 113, 14 };
			for (int i = 0; i < 7; i++)
			{
				uint inst = (uint)(i + 1);
				DiregieWorldCn115.ObjectRow row = DiregieWorldCn115.BuildObject(inst, 0u, idx[i], nodes[i], faces[i], i == 0 ? 0 : 8, -1);
				state.Objects.Add(new DiregieObjectState(state)
				{
					Instance = inst,
					Index = idx[i],
					Node = nodes[i],
					OriginNode = nodes[i],
					Body = (byte[])row.Body.Clone(),
					SpawnAt = baseAt
				});
			}
		}
		else
		{
			foreach (DiregieWorldCn115.ObjectRow row in DiregieWorldCn115.OpeningObjects())
			{
				state.Objects.Add(new DiregieObjectState(state)
				{
					Instance = row.Instance,
					Index = row.Index,
					Node = row.Node,
					OriginNode = row.Node,
					Body = (byte[])row.Body.Clone()
				});
			}
			ScheduleDiregieBossMove(state, instance: 2, target: 32, lureInstance: 8, lureIndex: 51, lureFace: 50, lureNode: 45, offsetSeconds: 30);
			ScheduleDiregieBossMove(state, instance: 3, target: 37, lureInstance: 9, lureIndex: 53, lureFace: 64, lureNode: 48, offsetSeconds: 60);
			ScheduleDiregieBossMove(state, instance: 4, target: 99, lureInstance: 10, lureIndex: 52, lureFace: 36, lureNode: 2, offsetSeconds: 90);
			state.IslandOccupations.Add((32, 121, baseAt.AddSeconds(30)));
			state.IslandOccupations.Add((37, 123, baseAt.AddSeconds(60)));
			state.IslandOccupations.Add((99, 125, baseAt.AddSeconds(90)));
			state.NextIslandTickAt = baseAt.AddSeconds(30);
		}
		diregieWorlds[runKey] = state;
		log.Write(ProtocolLogLevel.Info, "RAID", $"Diregie world state init difficulty={normalized} hpScalePercent={state.HpScalePercent} base={deadline} objects={state.Objects.Count} outbox={state.Outbox.Count}");
		return state;
	}

	private byte[] EncodeDiregieVariantOpeningSymbols(string difficulty)
	{
		List<KeyValuePair<uint, int>> rows = new List<KeyValuePair<uint, int>>();
		Dictionary<string, int> defaults = difficulty == "hard"
			? new Dictionary<string, int>(StringComparer.Ordinal)
			{
				["[RAID INIT]"] = 1, ["[PHASE]"] = 1, ["[IS DELEZIE CONSUMING]"] = 0, ["[IS DELEZIE BATTLE]"] = 0,
				["[ADD STACKABLE COUNT]"] = 0, ["[IS CLEAR SHARED DELEZIE]"] = 0, ["[DELEZIE TOTAL HP]"] = 0,
				["[MAX POLLUTION GAUGE]"] = 100000, ["[POLLUTION GAUGE]"] = 0,
				["[POLLUTION GAUGE BY 1 TICK]"] = SquadFriendly.ScaleGaugePenaltyInt(208),
				["[POLLUTION GAUGE BY 10 TICK]"] = SquadFriendly.ScaleGaugePenaltyInt(2080),
				["[DELEZIE SHORTCUT HP]"] = 100, ["[CLEAR WITHOUT ISLAND DESTRUCTION]"] = 0,
				["[CLEAR WITHOUT SACRIFICE]"] = 0, ["[PERFECT CLEAR]"] = 0, ["[FINAL DELEZIE HP]"] = 0
			}
			: new Dictionary<string, int>(StringComparer.Ordinal)
			{
				["[PHASE]"] = 1, ["[SALGEIFER PHASE]"] = 1, ["[MAX POLLUTION GAUGE]"] = 100000, ["[POLLUTION GAUGE]"] = 0,
				["[GRADE S LOCK 1]"] = 1, ["[GRADE S LOCK 2]"] = 1, ["[GRADE S LOCK 3]"] = 1, ["[UNLOCK ALL LOCATION]"] = 0
			};
		try
		{
			IReadOnlyDictionary<string, int>? ids = Content?.GetPvfDiregieRaid().Symbols;
			if (ids != null)
			{
				foreach (KeyValuePair<string, int> pair in ids.OrderBy(p => p.Value))
				{
					if (pair.Value > 0)
					{
						defaults.TryGetValue(pair.Key, out int value);
						rows.Add(new KeyValuePair<uint, int>((uint)pair.Value, value));
					}
				}
			}
		}
		catch (Exception ex) when (ex is InvalidDataException or ArgumentException or InvalidOperationException)
		{
			log.Write(ProtocolLogLevel.Warn, "RAID", "Diregie variant symbols unavailable: " + ex.Message);
		}
		if (rows.Count == 0 && difficulty == "hard")
		{
			rows.Add(new KeyValuePair<uint, int>(111u, 0));
		}
		return DiregieWorldCn115.EncodeSymbols(rows);
	}

	private ushort DiregieEnergySymbolId(string difficulty)
	{
		if (difficulty == "hard" || difficulty == "single")
		{
			try
			{
				IReadOnlyDictionary<string, int>? ids = Content?.GetPvfDiregieRaid().Symbols;
				if (ids != null && ids.TryGetValue("[POLLUTION GAUGE]", out int id) && id > 0)
				{
					return checked((ushort)id);
				}
			}
			catch (Exception ex) when (ex is InvalidDataException or ArgumentException or InvalidOperationException)
			{
			}
		}
		return 111;
	}

	private static DiregieObjectState AppendHardObject(
		DiregieWorldState state,
		List<DiregieWorldCn115.ObjectRow> rows,
		List<DiregieWorldCn115.LocationRow> owners,
		uint index,
		int face,
		uint node,
		DateTimeOffset due,
		int aiKind = DiregieWorldCn115.AiIdle,
		byte flag1 = 0,
		int[]? infections = null)
	{
		int inf0 = infections != null && infections.Length > 0 ? infections[0] : -1;
		int inf1 = infections != null && infections.Length > 1 ? infections[1] : -1;
		int inf2 = infections != null && infections.Length > 2 ? infections[2] : -1;
		uint inst = (uint)state.NextInstance++;
		DiregieWorldCn115.ObjectRow row = DiregieWorldCn115.BuildObject(inst, 0u, index, node, face, aiKind, -1, flag1, inf0, inf1, inf2);
		rows.Add(row);
		owners.Add(new DiregieWorldCn115.LocationRow(node, 0, DiregieWorldCn115.DefaultState, (int)inst));
		DiregieObjectState obj = new DiregieObjectState(state)
		{
			Instance = inst,
			Index = index,
			Node = node,
			OriginNode = node,
			Body = (byte[])row.Body.Clone(),
			SpawnAt = due
		};
		obj.InfectionTypes[0] = inf0;
		obj.InfectionTypes[1] = inf1;
		obj.InfectionTypes[2] = inf2;
		state.Objects.Add(obj);
		return obj;
	}

	private static void ChargeDiregieParryingForMembersLocked(
		DiregieWorldState world,
		IEnumerable<ushort> memberKeys,
		int amount,
		bool setAbsolute,
		DateTimeOffset due,
		string note)
	{
		foreach (ushort memberKey in memberKeys)
		{
			if (memberKey == 0)
			{
				continue;
			}
			int prev = world.MemberParryingGauge.TryGetValue(memberKey, out int existing) ? existing : 0;
			long target = setAbsolute ? amount : (long)prev + amount;
			int next = (int)Math.Clamp(target, 0L, DiregieWorldState.ChargeMax);
			world.MemberParryingGauge[memberKey] = next;
			world.Outbox.Add(new DiregieOutboxPacket
			{
				Due = due,
				Opcode = DiregieWorldCn115.Limit,
				Body = DiregieWorldCn115.EncodeParrying(memberKey, next),
				Note = $"{note} member={memberKey} gauge={next}"
			});
		}
	}

	private static List<DiregieWorldCn115.ObjectRow> ClearDiregieHardObjectInfectionsLocked(DiregieWorldState world)
	{
		List<DiregieWorldCn115.ObjectRow> updated = new List<DiregieWorldCn115.ObjectRow>();
		int[] empty = { -1, -1, -1 };
		foreach (DiregieObjectState obj in world.Objects)
		{
			if (obj.Removed)
			{
				continue;
			}
			if (obj.InfectionTypes[0] != -1 || obj.InfectionTypes[1] != -1 || obj.InfectionTypes[2] != -1)
			{
				obj.SetBodyFlagsAndInfections(infections: empty);
				updated.Add(new DiregieWorldCn115.ObjectRow(obj.Instance, 0u, obj.Index, obj.Node, (byte[])obj.Body.Clone()));
			}
		}
		return updated;
	}

	private static void ScheduleDiregieBossMove(DiregieWorldState state, int instance, int target, int lureInstance, int lureIndex, int lureFace, int lureNode, int offsetSeconds)
	{
		DiregieObjectState? boss = state.Objects.FirstOrDefault(o => o.Instance == instance);
		if (boss == null)
		{
			return;
		}
		DateTimeOffset due = DateTimeOffset.FromUnixTimeSeconds(state.BaseDeadline + offsetSeconds);
		state.BossMoves.Add(new DiregiePendingBossMove(
			boss.Instance,
			checked((uint)target),
			checked((uint)lureInstance),
			checked((uint)lureIndex),
			lureFace,
			checked((uint)lureNode),
			due));
	}

	private void StopDiregieOccupation(string runKey, int node, int dungeon, uint instance)
	{
		if (!diregieWorlds.TryGetValue(runKey, out DiregieWorldState? world))
		{
			return;
		}
		DateTimeOffset now = Clock.GetUtcNow();
		lock (world)
		{
			AdvanceDiregieEnergy(world, now);
			DiregieObjectState? obj = world.Objects.FirstOrDefault(o => !o.Removed && ((instance != 0u && o.Instance == instance) || (instance == 0u && o.Node == (uint)node)))
				?? world.Objects.FirstOrDefault(o => !o.Removed && o.Node == (uint)node);
			if (obj != null)
			{
				obj.Removed = true;
				if (world.BossMoves.RemoveAll(m => m.Instance == obj.Instance) > 0)
				{
					world.Outbox.Add(new DiregieOutboxPacket
					{
						Due = now,
						Opcode = DiregieWorldCn115.PhaseMarker,
						Body = DiregieWorldCn115.EncodePhaseMarkerStop(checked((int)obj.Instance)),
						Note = $"boss killed before move stop timer instance={obj.Instance}"
					});
				}
				foreach (DiregieOutboxPacket pkt in world.Outbox)
				{
					if (!pkt.Cancelled && pkt.Instance == obj.Instance)
					{
						pkt.Cancelled = true;
					}
				}
			}
			bool stopAll = dungeon == 100004609;
			if (stopAll)
			{
				world.OccupationStopped = true;
			}
			string prefix = $"island hp node={node} ";
			foreach (DiregieOutboxPacket pkt2 in world.Outbox)
			{
				if (!pkt2.Cancelled && pkt2.Note != null && (stopAll ? pkt2.Note.StartsWith("island hp node=", StringComparison.Ordinal) : pkt2.Note.StartsWith(prefix, StringComparison.Ordinal)))
				{
					pkt2.Cancelled = true;
				}
			}
		}
	}

	private void AdvanceDiregieWorld(DiregieWorldState world, ModernRaidRun? run = null)
	{
		DateTimeOffset now = Clock.GetUtcNow();
		ushort[]? liveRaidMembers = null;
		if (run != null && world.Difficulty == "hard" && (world.HardPhase2ParryingPending || world.HardPhase2InfectionPending))
		{
			liveRaidMembers = DiregieRecipients(run)
				.Select(m => checked((ushort)m.Character))
				.Distinct()
				.ToArray();
			if (liveRaidMembers.Length == 0)
			{
				liveRaidMembers = run.ActiveMembers
					.OrderBy(m => m.Seat)
					.Select(m => checked((ushort)m.Character))
					.Distinct()
					.ToArray();
			}
		}
		lock (world)
		{
			if (world.Difficulty == "hard" && liveRaidMembers != null && liveRaidMembers.Length > 0)
			{
				if (world.HardPhase2ParryingPending && world.HardPhase >= 2
					&& (!world.HardPhase2ParryingDue.HasValue || now >= world.HardPhase2ParryingDue.Value))
				{
					world.HardPhase2ParryingPending = false;
					DateTimeOffset due = world.HardPhase2ParryingDue ?? now;
					ChargeDiregieParryingForMembersLocked(world, liveRaidMembers, DiregieWorldState.ChargeMax, setAbsolute: true, due, "hard phase2 random charge parrying");
				}
				if (world.HardPhase2InfectionPending)
				{
					if (world.HardPhase >= 3)
					{
						world.HardPhase2InfectionPending = false;
					}
					else if (world.HardPhase == 2 && (!world.HardPhase2InfectionDue.HasValue || now >= world.HardPhase2InfectionDue.Value))
					{
						world.HardPhase2InfectionPending = false;
						DateTimeOffset due = world.HardPhase2InfectionDue ?? now;
						for (int i = 0; i < liveRaidMembers.Length; i++)
						{
							ushort memberKey = liveRaidMembers[i];
							if (memberKey == 0)
							{
								continue;
							}
							int infType = i % 6;
							world.MemberInfections[memberKey] = (infType, false);
							world.Outbox.Add(new DiregieOutboxPacket
							{
								Due = due,
								Opcode = DiregieWorldCn115.Infection,
								Body = DiregieWorldCn115.EncodeInfectionMember(memberKey, infType, flag: 0),
								Note = $"hard phase2 member infection member={memberKey} type={infType}"
							});
						}
					}
				}
			}
			AdvanceDiregieEnergy(world, now);
			if (world.Difficulty == "hard" && world.HardDealConsumingPending.Count > 0)
			{
				for (int i = world.HardDealConsumingPending.Count - 1; i >= 0; i--)
				{
					DiregieHardConsumingState pendingConsume = world.HardDealConsumingPending[i];
					if (world.HardPhase != 3)
					{
						world.HardDealConsumingPending.RemoveAt(i);
						continue;
					}
					if (!pendingConsume.EatApplied && now >= pendingConsume.EatDue)
					{
						pendingConsume.EatApplied = true;
						DiregieObjectState? feed = world.Objects.FirstOrDefault(o => !o.Removed && o.Instance == pendingConsume.FeedInstance);
						DiregieObjectState? obj100 = world.Objects.FirstOrDefault(o => !o.Removed && o.Index == 100u);
						if (feed != null)
						{
							feed.Removed = true;
							world.Outbox.Add(new DiregieOutboxPacket
							{
								Due = pendingConsume.EatDue,
								Opcode = DiregieWorldCn115.Objects,
								Instance = feed.Instance,
								Body = DiregieWorldCn115.EncodeObjects(new[]
								{
									DiregieWorldCn115.RemoveObject(new DiregieWorldCn115.ObjectRow(feed.Instance, 0u, feed.Index, feed.Node, (byte[])feed.Body.Clone()))
								}),
								Note = $"hard phase3 deal consuming remove feed instance={feed.Instance}"
							});
							world.Outbox.Add(new DiregieOutboxPacket
							{
								Due = pendingConsume.EatDue,
								Opcode = DiregieWorldCn115.Locations,
								Body = DiregieWorldCn115.EncodeLocationUpdate(new[]
								{
									new DiregieWorldCn115.LocationRow(feed.Node, 0, DiregieWorldCn115.DefaultState, DiregieWorldCn115.NoOwner)
								}),
								Note = $"hard phase3 deal consuming clear feed owner node={feed.Node}"
							});
							if (obj100 != null)
							{
								obj100.CureHp = Math.Min(world.ScaleHp(30000L), obj100.CureHp + world.ObjectMaxHp);
								world.Outbox.Add(new DiregieOutboxPacket
								{
									Due = pendingConsume.EatDue,
									Opcode = DiregieWorldCn115.Gates,
									Instance = obj100.Instance,
									Body = DiregieWorldCn115.EncodeObjectHp(new[] { obj100.ToObjectHpRow() }),
									Note = $"hard phase3 deal consuming cureHp={obj100.CureHp}"
								});
							}
						}
						if (obj100 != null)
						{
							obj100.SetAiState(DiregieWorldCn115.AiBetweenDealConsuming, -1);
							world.Outbox.Add(new DiregieOutboxPacket
							{
								Due = pendingConsume.EatDue,
								Opcode = DiregieWorldCn115.Objects,
								Instance = obj100.Instance,
								Body = DiregieWorldCn115.EncodeObjects(new[]
								{
									new DiregieWorldCn115.ObjectRow(obj100.Instance, 0u, obj100.Index, obj100.Node, (byte[])obj100.Body.Clone())
								}),
								Note = $"hard phase3 deal consuming between aiKind={DiregieWorldCn115.AiBetweenDealConsuming}"
							});
							world.Outbox.Add(new DiregieOutboxPacket
							{
								Due = pendingConsume.EatDue,
								Opcode = DiregieWorldCn115.PhaseMarker,
								Instance = obj100.Instance,
								Body = DiregieWorldCn115.EncodePhaseMarker(checked((int)obj100.Instance), 4, pendingConsume.RestoreDue.ToUnixTimeSeconds()),
								Note = "hard phase3 deal consuming between timer 4s"
							});
						}
					}
					if (pendingConsume.EatApplied && now >= pendingConsume.RestoreDue)
					{
						world.HardDealConsumingPending.RemoveAt(i);
						DiregieObjectState? obj100 = world.Objects.FirstOrDefault(o => !o.Removed && o.Index == 100u);
						if (obj100 != null)
						{
							obj100.SetAiState(DiregieWorldCn115.AiIdle, -1);
							world.Outbox.Add(new DiregieOutboxPacket
							{
								Due = pendingConsume.RestoreDue,
								Opcode = DiregieWorldCn115.Objects,
								Instance = obj100.Instance,
								Body = DiregieWorldCn115.EncodeObjects(new[]
								{
									new DiregieWorldCn115.ObjectRow(obj100.Instance, 0u, obj100.Index, obj100.Node, (byte[])obj100.Body.Clone())
								}),
								Note = $"hard phase3 deal consuming restore idle aiKind={DiregieWorldCn115.AiIdle}"
							});
							world.Outbox.Add(new DiregieOutboxPacket
							{
								Due = pendingConsume.RestoreDue,
								Opcode = DiregieWorldCn115.PhaseMarker,
								Instance = obj100.Instance,
								Body = DiregieWorldCn115.EncodePhaseMarkerStop(checked((int)obj100.Instance)),
								Note = "hard phase3 deal consuming timer stop"
							});
						}
						List<KeyValuePair<uint, int>> consumingOff = DiregieNamedSymbolRows(("[IS DELEZIE CONSUMING]", 0));
						if (consumingOff.Count > 0)
						{
							world.Outbox.Add(new DiregieOutboxPacket
							{
								Due = pendingConsume.RestoreDue,
								Opcode = DiregieWorldCn115.Symbols,
								Body = DiregieWorldCn115.EncodeSymbols(consumingOff),
								Note = "hard phase3 deal consuming symbol off"
							});
						}
					}
				}
			}
			// 小队友好模式下自动续期困难四阶段 100 号对象的 AFTER DEAL CONSUMING AI 计时器（N2783），防止战斗中途过期
			if (world.Difficulty == "hard" && world.HardPhase >= 4 && !world.HardPhase4Cleared && !world.FailureTriggered
				&& SquadFriendly.BlocksWipeFailure
				&& world.HardPhase4AiTimerRefreshAt.HasValue && now >= world.HardPhase4AiTimerRefreshAt.Value)
			{
				DiregieObjectState? obj100 = world.Objects.FirstOrDefault(o => !o.Removed && o.Index == 100u);
				if (obj100 != null)
				{
					const int phase4AiSeconds = 65;
					world.HardPhase4AiTimerRefreshAt = now.AddSeconds(45);
					world.Outbox.Add(new DiregieOutboxPacket
					{
						Due = now,
						Opcode = DiregieWorldCn115.PhaseMarker,
						Instance = obj100.Instance,
						Body = DiregieWorldCn115.EncodePhaseMarker(checked((int)obj100.Instance), phase4AiSeconds, now.AddSeconds(phase4AiSeconds).ToUnixTimeSeconds()),
						Note = $"hard phase4 ai timer refresh instance={obj100.Instance} {phase4AiSeconds}s"
					});
				}
			}
			if (world.NormalPhase2ConsumingRestoreAt.HasValue && now >= world.NormalPhase2ConsumingRestoreAt.Value)
			{
				world.NormalPhase2ConsumingRestoreAt = null;
				DiregieObjectState? normal100 = world.Objects.FirstOrDefault(o => !o.Removed && o.Instance == world.NormalPhase2ConsumingInstance);
				if (normal100 != null && normal100.Body.Length == DiregieWorldCn115.ObjectWidth - 16)
				{
					BinaryPrimitives.WriteInt32LittleEndian(normal100.Body.AsSpan(8, 4), DiregieWorldCn115.AiIdle);
				}
			}
			if (world.BossMoves.Count > 0)
			{
				List<DiregiePendingBossMove> remainingBossMoves = new List<DiregiePendingBossMove>(world.BossMoves.Count);
				foreach (DiregiePendingBossMove bm in world.BossMoves)
				{
					if (bm.Due > now)
					{
						remainingBossMoves.Add(bm);
						continue;
					}
					if (world.Phase != 1 || world.Phase1BossDead || world.OccupationStopped)
					{
						continue;
					}
					DiregieObjectState? boss = world.Objects.FirstOrDefault(o => o.Instance == bm.Instance && !o.Removed);
					if (boss == null)
					{
						continue;
					}
					uint oldNode = boss.Node;
					DiregieWorldCn115.ObjectRow bossRow = new DiregieWorldCn115.ObjectRow(boss.Instance, 0u, boss.Index, oldNode, (byte[])boss.Body.Clone());
					DiregieWorldCn115.ObjectRow moved = DiregieWorldCn115.MoveObject(bossRow, bm.TargetNode);
					DiregieWorldCn115.ObjectRow lure = DiregieWorldCn115.BuildObject(bm.LureInstance, 0u, bm.LureIndex, bm.LureNode, bm.LureFace, 8, -1);
					boss.Node = bm.TargetNode;
					boss.Body = (byte[])moved.Body.Clone();
					world.Objects.Add(new DiregieObjectState(world)
					{
						Instance = bm.LureInstance,
						Index = bm.LureIndex,
						Node = bm.LureNode,
						OriginNode = bm.LureNode,
						Body = (byte[])lure.Body.Clone(),
						SpawnAt = bm.Due
					});
					world.Outbox.Add(new DiregieOutboxPacket
					{
						Due = bm.Due,
						Opcode = DiregieWorldCn115.PhaseMarker,
						Body = DiregieWorldCn115.EncodePhaseMarkerStop(checked((int)bm.Instance)),
						Note = $"boss move stop timer instance={bm.Instance}",
						Instance = boss.Instance
					});
					world.Outbox.Add(new DiregieOutboxPacket
					{
						Due = bm.Due,
						Opcode = DiregieWorldCn115.Objects,
						Body = DiregieWorldCn115.EncodeObjects(new[] { moved, lure }),
						Note = $"boss move objects {oldNode}->{bm.TargetNode} instance={bm.Instance} lure={bm.LureInstance}@{bm.LureNode}",
						Instance = boss.Instance
					});
					world.Outbox.Add(new DiregieOutboxPacket
					{
						Due = bm.Due,
						Opcode = DiregieWorldCn115.Locations,
						Body = DiregieWorldCn115.EncodeLocationUpdate(new[]
						{
							new DiregieWorldCn115.LocationRow(bm.TargetNode, 0, DiregieWorldCn115.DefaultState, checked((int)bm.Instance)),
							new DiregieWorldCn115.LocationRow(bm.LureNode, 0, DiregieWorldCn115.DefaultState, checked((int)bm.LureInstance)),
							new DiregieWorldCn115.LocationRow(oldNode, 0, DiregieWorldCn115.DefaultState, DiregieWorldCn115.NoOwner)
						}),
						Note = $"boss move owners target={bm.TargetNode} lure={bm.LureNode} old={oldNode}",
						Instance = boss.Instance
					});
				}
				world.BossMoves.Clear();
				world.BossMoves.AddRange(remainingBossMoves);
			}
			for (int i = world.CoreMoves.Count - 1; i >= 0; i--)
			{
				(uint Instance, DateTimeOffset Due) cm = world.CoreMoves[i];
				if (cm.Due > now)
				{
					continue;
				}
				world.CoreMoves.RemoveAt(i);
				DiregieObjectState? co = world.Objects.FirstOrDefault(o => o.Instance == cm.Instance && !o.Removed);
				if (co == null)
				{
					continue;
				}
				int[] movable = { 64, 65, 66, 76, 78, 88, 89, 90 };
				uint chosen = 0u;
				foreach (int cand in movable)
				{
					if (!world.Objects.Any(o => !o.Removed && o.Instance != co.Instance && o.Node == (uint)cand && (!o.SpawnAt.HasValue || o.SpawnAt.GetValueOrDefault() <= cm.Due)))
					{
						chosen = (uint)cand;
						break;
					}
				}
				if (chosen == 0u)
				{
					world.CoreMoves.Add((co.Instance, now.AddSeconds(1)));
					continue;
				}
				uint oldNode = co.Node;
				DiregieWorldCn115.ObjectRow moved = DiregieWorldCn115.MoveObject(new DiregieWorldCn115.ObjectRow(co.Instance, 0u, co.Index, oldNode, (byte[])co.Body.Clone()), chosen);
				co.Node = chosen;
				co.Body = (byte[])moved.Body.Clone();
				world.Outbox.Add(new DiregieOutboxPacket
				{
					Due = now,
					Opcode = DiregieWorldCn115.PhaseMarker,
					Instance = co.Instance,
					Body = DiregieWorldCn115.EncodePhaseMarkerStop(checked((int)co.Instance)),
					Note = $"core move stop timer instance={co.Instance}"
				});
				world.Outbox.Add(new DiregieOutboxPacket
				{
					Due = now,
					Opcode = DiregieWorldCn115.Objects,
					Body = DiregieWorldCn115.EncodeObjects(new[] { moved }),
					Note = $"core move objects {oldNode}->{chosen} instance={co.Instance} index={co.Index}"
				});
				world.Outbox.Add(new DiregieOutboxPacket
				{
					Due = now,
					Opcode = DiregieWorldCn115.Locations,
					Body = DiregieWorldCn115.EncodeLocationUpdate(new[]
					{
						new DiregieWorldCn115.LocationRow(chosen, 0, DiregieWorldCn115.DefaultState, (int)co.Instance),
						new DiregieWorldCn115.LocationRow(oldNode, 0, DiregieWorldCn115.DefaultState, DiregieWorldCn115.NoOwner)
					}),
					Note = $"core move owners instance={co.Instance} {oldNode}->{chosen}"
				});
			}
			if (world.Fusion != null && world.Fusion.Due <= now)
			{
				FinishDiregieFusion(world, now);
			}
			if (world.SynthesisDue.HasValue && world.SynthesisDue.GetValueOrDefault() <= now)
			{
				FailDiregieSynthesis(world, now);
			}
			for (int i = world.LinkMoves.Count - 1; i >= 0; i--)
			{
				(uint Instance, uint TargetNode, DateTimeOffset Due, bool IsSlime) lm = world.LinkMoves[i];
				if (lm.Due > now)
				{
					continue;
				}
				world.LinkMoves.RemoveAt(i);
				DiregieObjectState? lo = world.Objects.FirstOrDefault(o => o.Instance == lm.Instance && !o.Removed);
				if (lo == null || (lo.SpawnAt.HasValue && lo.SpawnAt.GetValueOrDefault() > now))
				{
					continue;
				}
				DiregieObjectState? occupant = world.Objects.FirstOrDefault(o => !o.Removed && o.Instance != lo.Instance && o.Node == lm.TargetNode && (!o.SpawnAt.HasValue || o.SpawnAt.GetValueOrDefault() <= now));
				if (occupant != null)
				{
					if (!lm.IsSlime)
					{
						log.Write(ProtocolLogLevel.Info, "RAID", $"Diregie link object blocked instance={lo.Instance} index={lo.Index} target={lm.TargetNode} by={occupant.Instance}");
						continue;
					}
					DiregieWorldCn115.ObjectRow oldRow = new DiregieWorldCn115.ObjectRow(lo.Instance, 0u, lo.Index, lo.Node, (byte[])lo.Body.Clone());
					lo.Removed = true;
					world.Outbox.Add(new DiregieOutboxPacket
					{
						Due = now,
						Opcode = DiregieWorldCn115.Objects,
						Body = DiregieWorldCn115.EncodeObjects(new[] { DiregieWorldCn115.RemoveObject(oldRow) }),
						Note = $"slime clash remove instance={lo.Instance} node={lo.Node}"
					});
					QueueDiregieResurrection(world, 105u, 0u, now.AddSeconds(315));
					log.Write(ProtocolLogLevel.Info, "RAID", $"Diregie slime clash with instance={occupant.Instance} index={occupant.Index} node={lm.TargetNode} 300s");
					continue;
				}
				uint oldNode = lo.Node;
				DiregieWorldCn115.ObjectRow moved = DiregieWorldCn115.MoveObject(new DiregieWorldCn115.ObjectRow(lo.Instance, 0u, lo.Index, oldNode, (byte[])lo.Body.Clone()), lm.TargetNode);
				lo.Node = lm.TargetNode;
				lo.Body = (byte[])moved.Body.Clone();
				world.Outbox.Add(new DiregieOutboxPacket
				{
					Due = now,
					Opcode = DiregieWorldCn115.Objects,
					Body = DiregieWorldCn115.EncodeObjects(new[] { moved }),
					Note = $"link move objects {oldNode}->{lm.TargetNode} instance={lo.Instance} index={lo.Index}"
				});
				world.Outbox.Add(new DiregieOutboxPacket
				{
					Due = now,
					Opcode = DiregieWorldCn115.Locations,
					Body = DiregieWorldCn115.EncodeLocationUpdate(new[]
					{
						new DiregieWorldCn115.LocationRow(lm.TargetNode, 0, DiregieWorldCn115.DefaultState, (int)lo.Instance),
						new DiregieWorldCn115.LocationRow(oldNode, 0, DiregieWorldCn115.DefaultState, DiregieWorldCn115.NoOwner)
					}),
					Note = $"link move owners instance={lo.Instance} {oldNode}->{lm.TargetNode}"
				});
			}
			for (int i = world.Resurrections.Count - 1; i >= 0; i--)
			{
				(uint Index, uint Hp, DateTimeOffset Due) rs = world.Resurrections[i];
				if (rs.Due > now)
				{
					continue;
				}
				world.Resurrections.RemoveAt(i);
				uint rInst = SpawnDiregiePhase2Object(world, rs.Index, null, now, "resurrect");
				if (rInst == 0u)
				{
					world.Resurrections.Add((rs.Index, rs.Hp, now.AddSeconds(1)));
				}
			}
			if (!world.NextIslandTickAt.HasValue || world.NextIslandTickAt.GetValueOrDefault() > now)
			{
				return;
			}
			int guard = 0;
			while (world.NextIslandTickAt.HasValue && world.NextIslandTickAt.GetValueOrDefault() <= now && guard++ < 600)
			{
				DateTimeOffset tickAt = world.NextIslandTickAt.GetValueOrDefault();
				foreach ((int Node, int SymbolId, DateTimeOffset StartAt) occ in world.IslandOccupations)
				{
					if (occ.StartAt > tickAt)
					{
						continue;
					}
					bool occupied = !world.OccupationStopped && world.Objects.Any(o => !o.Removed && o.Node == (uint)occ.Node && (!o.SpawnAt.HasValue || o.SpawnAt.GetValueOrDefault() <= tickAt));
					if (!occupied)
					{
						continue;
					}
					int hp = world.IslandHp.TryGetValue(occ.SymbolId, out int cur) ? cur : 0;
					if (hp <= 0)
					{
						continue;
					}
					int islandDrain = SquadFriendly.ScaleGaugePenaltyInt(55);
					int islandFloor = SquadFriendly.BlocksWipeFailure ? 1 : 0;
					hp = islandDrain <= 0 ? hp : Math.Max(islandFloor, hp - islandDrain);
					world.IslandHp[occ.SymbolId] = hp;
					world.Outbox.Add(new DiregieOutboxPacket
					{
						Due = tickAt,
						Opcode = DiregieWorldCn115.Symbols,
						Body = DiregieWorldCn115.EncodeSymbols(new[] { new KeyValuePair<uint, int>((uint)occ.SymbolId, hp) }),
						Note = $"island hp node={occ.Node} symbol={occ.SymbolId} hp={hp}"
					});
				}
				world.NextIslandTickAt = tickAt.AddSeconds(1);
			}
		}
	}

	private async Task FlushDiregieOutbox(ModernRaidRun? run, GameConnectionState c, Delivery sent, DiregieWorldState world, CancellationToken ct)
	{
		AdvanceDiregieWorld(world, run);
		DateTimeOffset now = Clock.GetUtcNow();
		List<DiregieOutboxPacket> duePackets = new List<DiregieOutboxPacket>();
		lock (world)
		{
			foreach (DiregieOutboxPacket p in world.Outbox)
			{
				if (p.Seq == 0)
				{
					p.Seq = world.NextOutboxSeq++;
				}
				if (p.Cancelled || sent.DiregieOutboxDelivered.Contains(p.Seq))
				{
					continue;
				}
				if (p.Due <= now)
				{
					duePackets.Add(p);
				}
			}
		}
		if (duePackets.Count == 0)
		{
			return;
		}
		duePackets.Sort((a, b) =>
		{
			int cmp = a.Due.CompareTo(b.Due);
			return cmp != 0 ? cmp : a.Seq.CompareTo(b.Seq);
		});
		foreach (DiregieOutboxPacket pkt in duePackets)
		{
			if (pkt.Cancelled || sent.DiregieOutboxDelivered.Contains(pkt.Seq))
			{
				continue;
			}
			if (!await TrySend(c, 0, pkt.Opcode, pkt.Body, ct).ConfigureAwait(false))
			{
				break;
			}
			// Retain actual wire IDs per connection even after the last member closes the world.
			if (pkt.Opcode == DiregieWorldCn115.PhaseMarker && pkt.Body.Length >= 8)
			{
				int id = BinaryPrimitives.ReadInt32LittleEndian(pkt.Body);
				if (BinaryPrimitives.ReadInt32LittleEndian(pkt.Body.AsSpan(4)) > 0) sent.ActiveMarkers.Add(id);
				else sent.ActiveMarkers.Remove(id);
			}
			else if (pkt.Opcode == DiregieWorldCn115.PhaseTimer && pkt.Body.Length >= 16)
			{
				var id = (BinaryPrimitives.ReadInt32LittleEndian(pkt.Body), BinaryPrimitives.ReadInt32LittleEndian(pkt.Body.AsSpan(4)));
				if (BinaryPrimitives.ReadInt32LittleEndian(pkt.Body.AsSpan(12)) > 0) sent.ActiveBoardTimers.Add(id);
				else sent.ActiveBoardTimers.Remove(id);
			}
			else if (pkt.Opcode == 2784 && pkt.Body.Length >= 20)
			{
				sent.FusionResult = BinaryPrimitives.ReadInt32LittleEndian(pkt.Body.AsSpan(4)) > 0
					? BinaryPrimitives.ReadInt32LittleEndian(pkt.Body.AsSpan(16)) : null;
			}
			sent.DiregieOutboxDelivered.Add(pkt.Seq);
			sent.DiregieOutboxSent = sent.DiregieOutboxDelivered.Count;
			log.Write(ProtocolLogLevel.Info, "RAID", $"Diregie outbox op={pkt.Opcode} seq={pkt.Seq} bytes={pkt.Body.Length} {pkt.Note}", c.ConnectionId);
		}
	}

	private static bool TryDiregieObjectCombo(uint core, uint malice, out uint result)
	{
		result = 0u;
		if (core == 101u && malice == 106u) { result = 103u; return true; }
		if (core == 102u && malice == 106u) { result = 103u; return true; }
		if (core == 104u && malice == 106u) { result = 103u; return true; }
		if (core == 101u && malice == 108u) { result = 102u; return true; }
		if (core == 103u && malice == 108u) { result = 102u; return true; }
		if (core == 104u && malice == 108u) { result = 102u; return true; }
		if (core == 101u && malice == 110u) { result = 104u; return true; }
		if (core == 102u && malice == 110u) { result = 104u; return true; }
		if (core == 103u && malice == 110u) { result = 104u; return true; }
		return false;
	}

	private static bool IsDiregieCoreIndex(uint index) => index >= 101u && index <= 104u;

	private static bool IsDiregieMaliceIndex(uint index) => index == 106u || index == 108u || index == 110u;

	private static int[] DiregiePhase2Candidates(uint index) => index switch
	{
		106u => new[] { 57, 58, 59, 69, 70, 71 },
		108u => new[] { 84, 85, 86, 96, 97, 98 },
		110u => new[] { 3, 4, 15, 16, 27, 28 },
		105u => new[] { 53, 64, 65, 66, 75, 76, 78, 79, 88, 89, 90, 101 },
		101u or 102u or 103u or 104u or 100u => new[] { 77 },
		112u => new[] { 80, 81, 82, 92, 93, 94 },
		113u => new[] { 60, 61, 62, 72, 73, 74 },
		114u => new[] { 17, 18, 29, 30, 41, 42 },
		_ => Array.Empty<int>()
	};

	private static int DiregiePhase2Face(uint index) => index switch
	{
		106u => 103,
		108u => 101,
		110u => 105,
		105u => 99,
		112u or 113u or 114u => 78,
		_ => -1
	};

	private void AddDiregieSymbolOutbox(DiregieWorldState world, string symbolName, int value, DateTimeOffset due, string note)
	{
		try
		{
			IReadOnlyDictionary<string, int>? ids = Content?.GetPvfDiregieRaid().Symbols;
			if (ids != null && ids.TryGetValue(symbolName, out int id) && id > 0)
			{
				world.Outbox.Add(new DiregieOutboxPacket
				{
					Due = due,
					Opcode = DiregieWorldCn115.Symbols,
					Body = DiregieWorldCn115.EncodeSymbols(new[] { new KeyValuePair<uint, int>((uint)id, value) }),
					Note = note
				});
			}
		}
		catch (Exception ex) when (ex is InvalidDataException or ArgumentException or InvalidOperationException)
		{
			log.Write(ProtocolLogLevel.Warn, "RAID", "Diregie symbol unavailable: " + symbolName + " " + ex.Message);
		}
	}

	private uint SpawnDiregiePhase2Object(DiregieWorldState world, uint index, int? preferNode, DateTimeOffset due, string note)
	{
		int[] candidates = DiregiePhase2Candidates(index);
		if (candidates.Length == 0)
		{
			return 0u;
		}
		int chosen = -1;
		if (preferNode.HasValue && Array.IndexOf(candidates, preferNode.Value) >= 0)
		{
			bool prefBusy = world.Objects.Any(o => !o.Removed && o.Node == (uint)preferNode.Value && (!o.SpawnAt.HasValue || o.SpawnAt.GetValueOrDefault() <= due));
			if (!prefBusy)
			{
				chosen = preferNode.Value;
			}
		}
		if (chosen < 0)
		{
			foreach (int cand in candidates)
			{
				if (!world.Objects.Any(o => !o.Removed && o.Node == (uint)cand && (!o.SpawnAt.HasValue || o.SpawnAt.GetValueOrDefault() <= due)))
				{
					chosen = cand;
					break;
				}
			}
		}
		if (chosen < 0)
		{
			return 0u;
		}
		uint inst = (uint)world.NextInstance++;
		bool isCore = IsDiregieCoreIndex(index);
		DiregieWorldCn115.ObjectRow row = DiregieWorldCn115.BuildObject(inst, 0u, index, (uint)chosen, DiregiePhase2Face(index), isCore ? 2 : 8, isCore ? 64 : -1);
		world.Objects.Add(new DiregieObjectState(world)
		{
			Instance = inst,
			Index = index,
			Node = (uint)chosen,
			OriginNode = (uint)chosen,
			Body = (byte[])row.Body.Clone(),
			SpawnAt = due
		});
		List<DiregieWorldCn115.ObjectRow> rows = new List<DiregieWorldCn115.ObjectRow> { row };
		List<DiregieWorldCn115.LocationRow> ownerRows = new List<DiregieWorldCn115.LocationRow>
		{
			new DiregieWorldCn115.LocationRow((uint)chosen, 0, DiregieWorldCn115.DefaultState, (int)inst)
		};
		if (index == 100u)
		{
			foreach (int sn in new[] { 69, 70, 14 })
			{
				if (world.Objects.Any(o => !o.Removed && o.Node == (uint)sn && (!o.SpawnAt.HasValue || o.SpawnAt.GetValueOrDefault() <= due)))
				{
					continue;
				}
				uint subInst = (uint)world.NextInstance++;
				DiregieWorldCn115.ObjectRow subRow = DiregieWorldCn115.BuildObject(subInst, 0u, 115u, (uint)sn, 72, 8, -1);
				rows.Add(subRow);
				ownerRows.Add(new DiregieWorldCn115.LocationRow((uint)sn, 0, DiregieWorldCn115.DefaultState, (int)subInst));
				world.Objects.Add(new DiregieObjectState(world)
				{
					Instance = subInst,
					Index = 115u,
					Node = (uint)sn,
					OriginNode = (uint)sn,
					Body = (byte[])subRow.Body.Clone(),
					SpawnAt = due
				});
			}
		}
		if (isCore)
		{
			world.Outbox.Add(new DiregieOutboxPacket
			{
				Due = due,
				Opcode = DiregieWorldCn115.PhaseMarker,
				Instance = inst,
				Body = DiregieWorldCn115.EncodePhaseMarker(checked((int)inst), 15, due.AddSeconds(15).ToUnixTimeSeconds()),
				Note = note + $" cocoon countdown instance={inst} 15s"
			});
		}
		world.Outbox.Add(new DiregieOutboxPacket
		{
			Due = due,
			Opcode = DiregieWorldCn115.Objects,
			Instance = inst,
			Body = DiregieWorldCn115.EncodeObjects(rows),
			Note = note + $" object={index} instance={inst} node={chosen}"
		});
		world.Outbox.Add(new DiregieOutboxPacket
		{
			Due = due,
			Opcode = DiregieWorldCn115.Gates,
			Instance = inst,
			Body = DiregieWorldCn115.EncodeObjectHp(new[] { checked((int)inst) }, world.ObjectMaxHp),
			Note = note + $" object hp instance={inst} index={index}"
		});
		world.Outbox.Add(new DiregieOutboxPacket
		{
			Due = due,
			Opcode = DiregieWorldCn115.Locations,
			Body = DiregieWorldCn115.EncodeLocationUpdate(ownerRows),
			Note = note + $" owner instance={inst} node={chosen} rows={ownerRows.Count}"
		});
		if (isCore)
		{
			world.CoreMoves.Add((inst, due.AddSeconds(15)));
		}
		log.Write(ProtocolLogLevel.Info, "RAID", $"Diregie phase2 spawn {note} object={index} instance={inst} node={chosen} due={due:HH:mm:ss} rows={rows.Count}");
		return inst;
	}

	private void ScheduleDiregieSeedLink(DiregieWorldState world, uint seedIndex, uint seedNode, DateTimeOffset now)
	{
		uint elite = seedIndex == 112u ? 106u : (seedIndex == 113u ? 108u : 110u);
		foreach (uint target in new[] { elite, 105u })
		{
			int seconds = target == 105u ? 30 : 15;
			foreach (DiregieObjectState o in world.Objects)
			{
				if (o.Removed || o.Index != target || (o.SpawnAt.HasValue && o.SpawnAt.GetValueOrDefault() > now))
				{
					continue;
				}
				world.LinkMoves.RemoveAll(v => v.Instance == o.Instance);
				world.LinkMoves.Add((o.Instance, seedNode, now.AddSeconds(seconds), target == 105u));
				log.Write(ProtocolLogLevel.Info, "RAID", $"Diregie seed link seed={seedIndex}@{seedNode} -> object={target} instance={o.Instance} in {seconds}s");
			}
		}
	}

	private static void QueueDiregieResurrection(DiregieWorldState world, uint index, uint hp, DateTimeOffset due)
	{
		if (world.Resurrections.Count < 128)
		{
			world.Resurrections.Add((index, hp, due));
		}
	}

	private bool TryStartDiregieFusionFromCradle(DiregieWorldState world, DateTimeOffset now)
	{
		if (world.Fusion != null)
		{
			return false;
		}
		if (world.Objects.Any(o => !o.Removed && (IsDiregieCoreIndex(o.Index) || o.Index == 100u) && (!o.SpawnAt.HasValue || o.SpawnAt.GetValueOrDefault() <= now)))
		{
			return false;
		}
		uint coreInst = 0u;
		uint coreIdx = 0u;
		int coreCount = 0;
		List<(uint Inst, uint Index)> elites = new List<(uint, uint)>();
		foreach (var kv in world.Cradle)
		{
			if (IsDiregieCoreIndex(kv.Value.Index))
			{
				coreCount++;
				coreInst = kv.Key;
				coreIdx = kv.Value.Index;
			}
			else if (IsDiregieMaliceIndex(kv.Value.Index))
			{
				elites.Add((kv.Key, kv.Value.Index));
			}
		}
		if (coreCount == 0 || elites.Count == 0)
		{
			return false;
		}
		int take = Math.Min(2, elites.Count);
		(uint Inst, uint Index) first = elites[0];
		uint baseResult;
		if (take == 1)
		{
			if (!TryDiregieObjectCombo(coreIdx, first.Index, out baseResult))
			{
				log.Write(ProtocolLogLevel.Warn, "RAID", $"Diregie synthesis combo absent core={coreIdx} malice={first.Index}");
				return false;
			}
		}
		else
		{
			(uint Inst, uint Index) second = elites[1];
			if (!TryDiregieObjectCombo(coreIdx, second.Index, out baseResult))
			{
				baseResult = DiregieEliteCore(second.Index);
			}
			if (baseResult == 0u)
			{
				return false;
			}
		}
		world.SynthesizeCount = Math.Min(3, world.SynthesizeCount + take);
		if (take >= 2)
		{
			world.ForcedSynthesizeCount++;
		}
		uint result = world.SynthesizeCount >= 3 ? 100u : baseResult;
		world.Cradle.Remove(coreInst);
		for (int i = 0; i < take; i++)
		{
			world.Cradle.Remove(elites[i].Inst);
		}
		world.SynthesisDue = null;
		world.Fusion = new DiregieFusionState { Result = result, Due = now.AddSeconds(15) };
		for (int i = 0; i < take; i++)
		{
			world.Fusion.Materials.Add(elites[i].Index);
		}
		AddDiregieSymbolOutbox(world, "[SYNTHESIZE COUNT]", world.SynthesizeCount, now, $"synthesize count {world.SynthesizeCount}");
		if (take >= 2)
		{
			AddDiregieSymbolOutbox(world, "[FORCED SYNTHESIZE COUNT]", world.ForcedSynthesizeCount, now, $"forced synthesize count {world.ForcedSynthesizeCount}");
		}
		uint secondIdx = take >= 2 ? elites[1].Index : 0u;
		world.Outbox.Add(new DiregieOutboxPacket
		{
			Due = now,
			Opcode = DiregieWorldCn115.Marker,
			Body = DiregieWorldCn115.EncodeMarker(1, (int)result, (int)first.Index, (int)secondIdx, -1),
			Note = $"synthesis marker result={result} elites={first.Index}+{secondIdx}"
		});
		world.Outbox.Add(new DiregieOutboxPacket
		{
			Due = now,
			Opcode = 2784,
			Body = DiregieWorldCn115.EncodeSynthesisTimer(77, 15, world.Fusion.Due.ToUnixTimeSeconds(), (int)result),
			Note = $"synthesis timer result={result} 15s"
		});
		return true;
	}

	private void HandleDiregiePhase2ObjectClearedV2(DiregieWorldState world, uint index, uint instance, int node, DateTimeOffset now)
	{
		if (index == 112u || index == 113u || index == 114u)
		{
			ScheduleDiregieSeedLink(world, index, (uint)node, now);
			return;
		}
		if (!IsDiregieCoreIndex(index) && !IsDiregieMaliceIndex(index))
		{
			return;
		}
		if (world.Cradle.ContainsKey(instance))
		{
			return;
		}
		bool isMalice = IsDiregieMaliceIndex(index);
		if (world.Fusion != null)
		{
			if (!isMalice)
			{
				world.Cradle[instance] = (index, node);
				return;
			}
			DiregieFusionState fusion = world.Fusion;
			if (fusion.Materials.Contains(index))
			{
				return;
			}
			uint doubled = DiregieEliteCore(index);
			if (doubled == 0u)
			{
				log.Write(ProtocolLogLevel.Warn, "RAID", $"Diregie double fusion invalid malice={index}");
				return;
			}
			world.SynthesizeCount = Math.Min(3, world.SynthesizeCount + 1);
			world.ForcedSynthesizeCount++;
			uint firstMalice = fusion.Materials.FirstOrDefault(mat => IsDiregieMaliceIndex(mat) && mat != index);
			if (firstMalice == 0u)
			{
				firstMalice = doubled == 102u ? 108u : (doubled == 103u ? 106u : 110u);
			}
			uint finalResult = world.SynthesizeCount >= 3 ? 100u : doubled;
			fusion.Result = finalResult;
			fusion.Materials.Add(index);
			AddDiregieSymbolOutbox(world, "[SYNTHESIZE COUNT]", world.SynthesizeCount, now, $"forced synthesize count {world.SynthesizeCount}");
			AddDiregieSymbolOutbox(world, "[FORCED SYNTHESIZE COUNT]", world.ForcedSynthesizeCount, now, $"forced synthesize forced {world.ForcedSynthesizeCount}");
			world.Outbox.Add(new DiregieOutboxPacket
			{
				Due = now,
				Opcode = DiregieWorldCn115.Marker,
				Body = DiregieWorldCn115.EncodeMarker(1, (int)finalResult, (int)firstMalice, (int)index, -1),
				Note = $"double fusion marker result={finalResult} elites={firstMalice}+{index}"
			});
			world.Outbox.Add(new DiregieOutboxPacket
			{
				Due = now,
				Opcode = 2784,
				Body = DiregieWorldCn115.EncodeSynthesisTimer(77, 15, fusion.Due.ToUnixTimeSeconds(), (int)finalResult),
				Note = $"double fusion timer result={finalResult} due={fusion.Due:HH:mm:ss}"
			});
			return;
		}
		world.Cradle[instance] = (index, node);
		if (TryStartDiregieFusionFromCradle(world, now))
		{
			return;
		}
		world.Outbox.Add(new DiregieOutboxPacket
		{
			Due = now,
			Opcode = DiregieWorldCn115.Marker,
			Body = DiregieWorldCn115.EncodeMarker(0, (int)index, -1, -1, -1),
			Note = $"single clear marker index={index}"
		});
		if (isMalice)
		{
			world.SynthesisDue = now.AddSeconds(SquadFriendly.EffectiveWipeTimerSeconds(180));
			world.SynthesisTimerInstance = instance;
		}
		else
		{
			world.SynthesisDue = null;
		}
	}

	private static uint DiregieEliteCore(uint malice) =>
		malice == 106u ? 103u : (malice == 108u ? 102u : (malice == 110u ? 104u : 0u));

	private void FinishDiregieFusion(DiregieWorldState world, DateTimeOffset now)
	{
		DiregieFusionState? fusion = world.Fusion;
		if (fusion == null)
		{
			return;
		}
		uint spawnIndex = world.SynthesizeCount >= 3 ? 100u : fusion.Result;
		uint inst = SpawnDiregiePhase2Object(world, spawnIndex, 77, now, "synthesize result");
		if (inst == 0u)
		{
			fusion.Due = now.AddSeconds(1);
			return;
		}
		world.Fusion = null;
		world.SynthesisDue = null;
		world.Outbox.Add(new DiregieOutboxPacket
		{
			Due = now,
			Opcode = DiregieWorldCn115.Marker,
			Body = DiregieWorldCn115.EncodeMarker(-1, -1, -1, -1, -1),
			Note = "synthesis result marker reset"
		});
		world.Outbox.Add(new DiregieOutboxPacket
		{
			Due = now,
			Opcode = 2784,
			Body = DiregieWorldCn115.EncodeSynthesisTimerCancel(77, (int)spawnIndex),
			Note = $"synthesis timer cancel result={spawnIndex}"
		});
		log.Write(ProtocolLogLevel.Info, "RAID", $"Diregie fusion finished count={world.SynthesizeCount} spawn={spawnIndex} instance={inst} final={spawnIndex == 100u}");
	}

	private void FailDiregieSynthesis(DiregieWorldState world, DateTimeOffset now)
	{
		if (world.Fusion != null)
		{
			return;
		}
		List<KeyValuePair<uint, (uint Index, int Node)>> list = world.Cradle.ToList();
		foreach (var kv in list)
		{
			world.Cradle.Remove(kv.Key);
			QueueDiregieResurrection(world, kv.Value.Index, 5000u, now.AddSeconds(15));
		}
		world.SynthesisDue = null;
		log.Write(ProtocolLogLevel.Info, "RAID", $"Diregie synthesis timeout: resurrect {list.Count} objects in 15s hp=5000");
	}

	private static bool IsDiregiePhase1EliteIndex(uint index) =>
		index is 3u or 4u or 6u or 7u or 9u or 10u;

	private void AdvanceDiregieEnergy(DiregieWorldState world, DateTimeOffset now)
	{
		lock (world)
		{
			if (world.Difficulty == "hard" || world.Difficulty == "single")
			{
				AdvanceDiregieVariantEnergyLocked(world, now);
				return;
			}
			if (world.PendingEnergyReset.HasValue && world.PendingEnergyResetAt.HasValue && now >= world.PendingEnergyResetAt.Value)
			{
				int reset = world.PendingEnergyReset.Value;
				if (SquadFriendly.BlocksWipeFailure && reset >= 100000)
				{
					reset = 99900;
				}
				DateTimeOffset resetAt = world.PendingEnergyResetAt.Value;
				world.EnergyExact = reset;
				world.EnergyValue = reset;
				world.EnergyUpdatedAt = resetAt;
				world.PendingEnergyReset = null;
				world.PendingEnergyResetAt = null;
				if (reset >= 100000 && !SquadFriendly.BlocksWipeFailure)
				{
					world.EnergyFailure = true;
				}
				log.Write(ProtocolLogLevel.Info, "RAID", $"Diregie energy phase2 reset value={reset}");
			}
			if (!world.EnergyFailure && now > world.EnergyUpdatedAt)
			{
				int alive = 0;
				if (world.Phase == 2)
				{
					if (!world.Phase2FinalDead)
					{
						alive = world.Objects.Count(o => !o.Removed && IsDiregieMaliceIndex(o.Index) && (!o.SpawnAt.HasValue || o.SpawnAt.GetValueOrDefault() <= now));
					}
				}
				else if (!world.Phase1BossDead)
				{
					alive = world.Objects.Count(o => !o.Removed && IsDiregiePhase1EliteIndex(o.Index) && (!o.SpawnAt.HasValue || o.SpawnAt.GetValueOrDefault() <= now));
				}
				double elapsed = Math.Max(0.0, (now - world.EnergyUpdatedAt).TotalSeconds);
				double rawDelta = world.Phase2FinalDead ? 0.0 : (elapsed * 66.6 + alive * 5000.0 * elapsed / 60.0);
				double delta = SquadFriendly.ScaleGaugeDelta(rawDelta);
				if (delta > 0.0)
				{
					double next = world.EnergyExact + delta;
					if (next >= 100000.0)
					{
						if (SquadFriendly.BlocksWipeFailure)
						{
							next = 99900.0;
						}
						else
						{
							next = 100000.0;
							world.EnergyFailure = true;
							log.Write(ProtocolLogLevel.Info, "RAID", $"Diregie energy reached 100% aliveElites={alive} phase={world.Phase}");
						}
					}
					world.EnergyExact = next;
					world.EnergyValue = (int)Math.Floor(next);
				}
				world.EnergyUpdatedAt = now;
			}
			if (!world.EnergyFailure && !SquadFriendly.BlocksWipeFailure && world.IslandHp.Values.Count(hp => hp <= 0) >= 4)
			{
				world.EnergyExact = 100000.0;
				world.EnergyValue = 100000;
				world.EnergyFailure = true;
				world.EnergyUpdatedAt = now;
				log.Write(ProtocolLogLevel.Info, "RAID", "Diregie all 4 islands destroyed -> raid failure");
			}
		}
	}

	private void AdvanceDiregieVariantEnergyLocked(DiregieWorldState world, DateTimeOffset now)
	{
		if (world.EnergyFailure)
		{
			return;
		}
		if (world.Difficulty == "single")
		{
			if (!world.HardPollutionTickAt.HasValue)
			{
				world.HardPollutionTickAt = now;
			}
			int guard = 0;
			while (now >= world.HardPollutionTickAt.GetValueOrDefault() && guard++ < 1200)
			{
				world.HardPollutionTickAt = world.HardPollutionTickAt.GetValueOrDefault().AddSeconds(10);
				world.EnergyExact += SquadFriendly.ScaleGaugeDelta(556.0);
			}
			world.EnergyUpdatedAt = now;
			if (world.EnergyExact >= 100000.0)
			{
				if (SquadFriendly.BlocksWipeFailure)
				{
					world.EnergyExact = 99900.0;
				}
				else
				{
					world.EnergyExact = 100000.0;
					world.EnergyFailure = true;
					log.Write(ProtocolLogLevel.Info, "RAID", "Diregie single pollution reached 100%");
				}
			}
			world.EnergyValue = (int)Math.Floor(world.EnergyExact);
			return;
		}
		if (world.HardPhase == 1 && world.HardPhaseDeadline.HasValue && now >= world.HardPhaseDeadline.Value && !world.HardSharedCleared && !SquadFriendly.BlocksWipeFailure)
		{
			world.EnergyExact = 100000.0;
			world.EnergyValue = 100000;
			world.EnergyFailure = true;
			world.EnergyUpdatedAt = now;
			log.Write(ProtocolLogLevel.Info, "RAID", "Diregie hard phase1 timeout -> pollution max");
			return;
		}
		if (world.HardPhase == 2 && world.HardDirtyBloodAt.HasValue && now >= world.HardDirtyBloodAt.Value && !world.HardPhase3Started)
		{
			world.HardPhase = 3;
			world.HardPhase3Started = true;
			world.HardDirtyBloodAt = null;
			world.HardPhase2InfectionPending = false;
			world.EnergyExact = 0.0;
			world.EnergyValue = 0;
			world.HardPollutionTickAt = now;
			world.HardDealConsumingTimePoint = 0;
			List<KeyValuePair<uint, int>> p3Symbols = DiregieNamedSymbolRows(
				("[PHASE]", 3),
				("[POLLUTION GAUGE]", 0),
				("[DELEZIE DEAL CONSUMING TIME POINT]", 0),
				("[IS DELEZIE LAST DEAL CONSUMING]", 0));
			if (p3Symbols.Count > 0)
			{
				world.Outbox.Add(new DiregieOutboxPacket
				{
					Due = now,
					Opcode = DiregieWorldCn115.Symbols,
					Body = DiregieWorldCn115.EncodeSymbols(p3Symbols),
					Note = "hard dirty blood expired -> PHASE=3"
				});
			}
			List<DiregieWorldCn115.ObjectRow> clearedInfections = ClearDiregieHardObjectInfectionsLocked(world);
			if (clearedInfections.Count > 0)
			{
				world.Outbox.Add(new DiregieOutboxPacket
				{
					Due = now,
					Opcode = DiregieWorldCn115.Objects,
					Body = DiregieWorldCn115.EncodeObjects(clearedInfections),
					Note = $"hard dirty blood expired clear infections rows={clearedInfections.Count}"
				});
			}
			if (!world.HardBattle)
			{
				world.HardRecoverHpPenaltyDue = now.AddSeconds(20);
				world.HardRecoverHpPenaltyRepeating = false;
			}
			log.Write(ProtocolLogLevel.Info, "RAID", "Diregie hard dirty blood expired -> PHASE=3 pollution start");
		}
		if (world.HardPhase >= 3 && !world.HardPhase4Cleared)
		{
			if (!world.HardPollutionTickAt.HasValue)
			{
				world.HardPollutionTickAt = now;
			}
			long ticks = (long)Math.Floor((now - world.HardPollutionTickAt.GetValueOrDefault()).TotalSeconds);
			if (ticks > 0)
			{
				ticks = Math.Min(ticks, 3600);
				world.HardPollutionTickAt = world.HardPollutionTickAt.GetValueOrDefault().AddSeconds(ticks);
				world.EnergyExact += SquadFriendly.ScaleGaugeDelta(ticks * 208.0);
			}
			// 官方 [TIMER : RECOVER HP PENALTY]：三阶段无人交战 100004600 时 20s 首次触发 +208，此后每秒 +2080（上限收敛至 86480）
			if (world.HardPhase == 3 && !world.HardBattle && world.EnergyExact < 86480.0
				&& world.HardRecoverHpPenaltyDue.HasValue && now >= world.HardRecoverHpPenaltyDue.Value)
			{
				if (!world.HardRecoverHpPenaltyRepeating)
				{
					world.EnergyExact = Math.Min(86480.0, world.EnergyExact + SquadFriendly.ScaleGaugeDelta(208.0));
					world.HardRecoverHpPenaltyRepeating = true;
					world.HardRecoverHpPenaltyDue = world.HardRecoverHpPenaltyDue.Value.AddSeconds(1);
				}
				if (world.HardRecoverHpPenaltyRepeating && world.EnergyExact < 86480.0
					&& now >= world.HardRecoverHpPenaltyDue.Value)
				{
					long penaltySeconds = Math.Min(3600L, 1L + (long)Math.Floor((now - world.HardRecoverHpPenaltyDue.Value).TotalSeconds));
					world.HardRecoverHpPenaltyDue = world.HardRecoverHpPenaltyDue.Value.AddSeconds(penaltySeconds);
					world.EnergyExact = Math.Min(86480.0, world.EnergyExact + SquadFriendly.ScaleGaugeDelta(penaltySeconds * 2080.0));
				}
			}
			if (world.HardPhase == 3)
			{
				world.EnergyValue = Math.Clamp((int)Math.Floor(world.EnergyExact), 0, 100000);
				if (world.EnergyValue >= 86480)
				{
					world.EnergyExact = 86480.0;
					world.EnergyValue = 86480;
					ScheduleDiregieHardPhase4Locked(world, now);
					world.HardPhase4AutoPullPending = true;
					log.Write(ProtocolLogLevel.Info, "RAID", "Diregie hard pollution reached 86480 -> PHASE=4 deal consuming #3 auto-pull");
				}
				else
				{
					int[] consumeThresholds = { 28826, 57653 };
					for (int idx = 1; idx <= consumeThresholds.Length; idx++)
					{
						int threshold = consumeThresholds[idx - 1];
						if (world.HardDealConsumingTimePoint >= idx || world.EnergyValue < threshold)
						{
							continue;
						}
						world.HardDealConsumingTimePoint = idx;
						DiregieObjectState? obj100 = world.Objects.FirstOrDefault(o => !o.Removed && o.Index == 100u);
						DiregieObjectState? feed = world.Objects.FirstOrDefault(o =>
							!o.Removed
							&& o.Index is 108u or 106u or 110u or 101u or 1u or 2u or 5u or 8u or 105u or 3u or 6u or 9u
							&& (!o.SpawnAt.HasValue || o.SpawnAt.GetValueOrDefault() <= now)
							&& !world.HardDealConsumingPending.Any(p => p.FeedInstance == o.Instance));
						if (feed != null && obj100 != null)
						{
							feed.SetBodyFlagsAndInfections(flag1: 1);
							obj100.SetAiState(DiregieWorldCn115.AiDealConsuming, -1);
							DateTimeOffset eatDue = now.AddSeconds(6);
							DateTimeOffset restoreDue = now.AddSeconds(10);
							world.HardDealConsumingPending.Add(new DiregieHardConsumingState
							{
								FeedInstance = feed.Instance,
								EatDue = eatDue,
								RestoreDue = restoreDue
							});
							world.Outbox.Add(new DiregieOutboxPacket
							{
								Due = now,
								Opcode = DiregieWorldCn115.Objects,
								Instance = feed.Instance,
								Body = DiregieWorldCn115.EncodeObjects(new[]
								{
									new DiregieWorldCn115.ObjectRow(feed.Instance, 0u, feed.Index, feed.Node, (byte[])feed.Body.Clone())
								}),
								Note = $"hard phase3 deal consuming mark eating feed={feed.Instance}"
							});
							world.Outbox.Add(new DiregieOutboxPacket
							{
								Due = now,
								Opcode = DiregieWorldCn115.Objects,
								Instance = obj100.Instance,
								Body = DiregieWorldCn115.EncodeObjects(new[]
								{
									new DiregieWorldCn115.ObjectRow(obj100.Instance, 0u, obj100.Index, obj100.Node, (byte[])obj100.Body.Clone())
								}),
								Note = $"hard phase3 deal consuming obj100 aiKind={DiregieWorldCn115.AiDealConsuming} point={idx}"
							});
							world.Outbox.Add(new DiregieOutboxPacket
							{
								Due = now,
								Opcode = DiregieWorldCn115.PhaseMarker,
								Instance = obj100.Instance,
								Body = DiregieWorldCn115.EncodePhaseMarker(checked((int)obj100.Instance), 6, eatDue.ToUnixTimeSeconds()),
								Note = $"hard phase3 deal consuming timer 6s point={idx}"
							});
							List<KeyValuePair<uint, int>> consumeSyms = DiregieNamedSymbolRows(
								("[IS DELEZIE CONSUMING]", 1),
								("[DELEZIE DEAL CONSUMING TIME POINT]", idx));
							if (consumeSyms.Count > 0)
							{
								world.Outbox.Add(new DiregieOutboxPacket
								{
									Due = now,
									Opcode = DiregieWorldCn115.Symbols,
									Body = DiregieWorldCn115.EncodeSymbols(consumeSyms),
									Note = $"hard phase3 deal consuming symbols point={idx}"
								});
							}
						}
						else
						{
							List<KeyValuePair<uint, int>> pointSyms = DiregieNamedSymbolRows(("[DELEZIE DEAL CONSUMING TIME POINT]", idx));
							if (pointSyms.Count > 0)
							{
								world.Outbox.Add(new DiregieOutboxPacket
								{
									Due = now,
									Opcode = DiregieWorldCn115.Symbols,
									Body = DiregieWorldCn115.EncodeSymbols(pointSyms),
									Note = $"hard phase3 deal consuming point={idx} no feed"
								});
							}
						}
					}
				}
			}
			else
			{
				if (SquadFriendly.BlocksWipeFailure)
				{
					if (world.EnergyExact >= 99000.0)
					{
						world.EnergyExact = 99000.0;
					}
				}
				else if (world.EnergyExact >= 100000.0)
				{
					world.EnergyExact = 100000.0;
					world.EnergyFailure = true;
					log.Write(ProtocolLogLevel.Info, "RAID", "Diregie hard phase4 pollution reached 100%");
				}
				world.EnergyValue = Math.Clamp((int)Math.Floor(world.EnergyExact), 0, 100000);
			}
		}
		world.EnergyUpdatedAt = now;
	}

	/// <summary>P0-4: 能量满 100% 失败时立即把仍在房间内的队员退回等待室（S72/S36/Town）并清房间/死亡/移动状态，杜绝软锁。</summary>
	private async Task<bool> FailDiregieByEnergyAsync(ModernRaidRun run, GameConnectionState c, DiregieWorldState world, CancellationToken ct)
	{
		if (world.FailureTriggered || runs == null)
		{
			return true;
		}
		string runKey = run.Id.ToString("N");
		ModernRaidRun.Member member = run.Members.FirstOrDefault(m => m.Connection == c.ConnectionId) ?? run.Members.First();
		SpecialDungeonOwner owner = new SpecialDungeonOwner(member.Account, member.Character);
		DateTimeOffset now = Clock.GetUtcNow();
		bool failed = false;
		SpecialDungeonCommitResult? commit = runs.Execute(owner, runKey, "diregie-energy-fail", new byte[1] { 1 }, now, next =>
		{
			if (next.State != ModernRaidRun.RunState.Fighting)
			{
				throw new InvalidDataException("Diregie energy failure changed raid state");
			}
			next.Fail();
			failed = true;
			return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
		});
		if (commit == null || !failed)
		{
			return false;
		}
		world.FailureTriggered = true;
		world.FailedAt = now;
		log.Write(ProtocolLogLevel.Warn, "RAID", $"Diregie raid failed by energy value={world.EnergyValue} phase={world.Phase}", c.ConnectionId);

		// Evacuate all members currently trapped inside a Diregie node room so client can show failure/return to town cleanly.
		foreach (Cn115RaidDirectory.Member m in DiregieRecipients(run))
		{
			GameConnectionState mc = m.Connection!;
			if (diregieRooms.TryGetValue(mc.ConnectionId, out var rCtx) && rCtx.RunKey == runKey)
			{
				await SendDiregieTownReturnPacketAsync(mc, mc.Session.SelectedCharacterId, ct).ConfigureAwait(false);
				if (mc.QuestAdventure != null)
				{
					mc.QuestAdventure.Clear = true;
					mc.QuestAdventure = null;
					mc.QuestDungeonMenu = false;
				}
				diregieRooms.Remove(mc.ConnectionId);
				ClearDiregieConnectionDeath(mc.ConnectionId);
			}
		}
		foreach (var moveKey in diregieMoves.Keys.Where(k => k.RunKey == runKey).ToArray())
		{
			diregieMoves.Remove(moveKey);
		}
		foreach (var bKey in diregieLoadBarriers.Keys.Where(k => k.RunKey == runKey).ToArray())
		{
			diregieLoadBarriers.Remove(bKey);
		}
		foreach (var dKey in diregieDeaths.Keys.Where(k => k.RunKey == runKey).ToArray())
		{
			diregieDeaths.Remove(dKey);
		}
		foreach (var nodeKey in diregieNodes.Keys.Where(k => k.RunKey == runKey).ToArray())
		{
			diregieNodes[nodeKey] = 0;
		}

		ModernRaidRun? latest = runs.Find(owner, runKey, now);
		if (latest != null)
		{
			await Publish(latest, ct).ConfigureAwait(false);
		}
		return true;
	}

	private bool TryCommitDiregieFinal(ModernRaidRun run, GameConnectionState c, DateTimeOffset now, out SpecialDungeonOwner? owner)
	{
		owner = null;
		if (runs == null)
		{
			return false;
		}
		string runKey = run.Id.ToString("N");
		ModernRaidRun.Member member = run.Members.FirstOrDefault(m => m.Connection == c.ConnectionId && !m.Expired)
			?? run.Members.FirstOrDefault(m => !m.Expired && m.Connection > 0)
			?? run.Members.First();
		owner = new SpecialDungeonOwner(member.Account, member.Character);
		bool cleared = false;
		try
		{
			SpecialDungeonCommitResult? commit = runs.Execute(owner, runKey, "diregie-final-clear", new byte[1] { 1 }, now, next =>
			{
				if (next.State is ModernRaidRun.RunState.Succeeded or ModernRaidRun.RunState.Result)
				{
					cleared = true;
					return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
				}
				cleared = next.ClearDiregieFinalPhase(member.Character, now);
				if (!cleared)
				{
					foreach (ModernRaidRun.Member alt in next.ActiveMembers)
					{
						if (alt.Character != member.Character && next.ClearDiregieFinalPhase(alt.Character, now))
						{
							cleared = true;
							break;
						}
					}
				}
				if (!cleared)
				{
					throw new InvalidDataException("Diregie final phase clear rejected");
				}
				return new ModernRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			});
			if (commit == null)
			{
				return false;
			}
			if (!cleared)
			{
				ModernRaidRun? latest = runs.Find(owner, runKey, now);
				cleared = latest != null && latest.State is ModernRaidRun.RunState.Succeeded or ModernRaidRun.RunState.Result;
			}
			return cleared;
		}
		catch (InvalidDataException ex)
		{
			log.Write(ProtocolLogLevel.Warn, "RAID", "Diregie final commit rejected: " + ex.Message, c.ConnectionId);
			return false;
		}
	}

	private async Task PublishDiregieFinalAsync(string runKey, SpecialDungeonOwner owner, GameConnectionState c, DateTimeOffset now, CancellationToken ct)
	{
		if (runs == null)
		{
			return;
		}
		ModernRaidRun? latest = runs.Find(owner, runKey, now);
		if (latest != null)
		{
			try
			{
				raids.AttachRun(c, runKey);
			}
			catch (Exception attachEx)
			{
				log.Write(ProtocolLogLevel.Warn, "RAID", "Diregie final attach run member: " + attachEx.Message, c.ConnectionId);
			}
			await Publish(latest, ct).ConfigureAwait(false);
		}
	}

	private void OnDiregieNodeCleared(string runKey, int node, int dungeon, uint instance)
	{
		if (!diregieWorlds.TryGetValue(runKey, out DiregieWorldState? world))
		{
			return;
		}
		DateTimeOffset now = Clock.GetUtcNow();
		bool keepHardPhase4Body = world.Difficulty == "hard" && dungeon == 100004600 && world.HardPhase is >= 2 and < 4;
		lock (world)
		{
			if (!keepHardPhase4Body)
			{
				DiregieObjectState? obj = (instance != 0u ? world.Objects.FirstOrDefault(o => o.Instance == instance && !o.Removed) : null)
					?? world.Objects.FirstOrDefault(o => !o.Removed && o.Node == (uint)node)
					?? (world.Difficulty == "hard" && world.HardPhase >= 4 && dungeon == 100004683
						? (world.Objects.FirstOrDefault(o => !o.Removed && o.Index == 100u)
							?? world.Objects.FirstOrDefault(o => !o.Removed && o.Index == 200u))
						: null);
				if (obj != null)
				{
					obj.Removed = true;
					world.BossMoves.RemoveAll(m => m.Instance == obj.Instance);
					foreach (DiregieOutboxPacket pkt in world.Outbox)
					{
						if (!pkt.Cancelled && pkt.Instance == obj.Instance)
						{
							pkt.Cancelled = true;
						}
					}
				}
			}
		}
		if (world.Difficulty == "hard")
		{
			lock (world)
			{
				AdvanceDiregieVariantEnergyLocked(world, now);
				if (world.HardPhase == 1 && (dungeon == 100004601 || dungeon == 100004602 || dungeon == 100004603) && !world.HardSharedCleared)
				{
					world.HardSharedCleared = true;
					ScheduleDiregieHardPhase2Locked(world, now);
				}
				else if (dungeon == 100004600 && world.HardPhase >= 2 && world.HardPhase < 4)
				{
					ScheduleDiregieHardPhase4Locked(world, now);
				}
				else if (dungeon == 100004683 && world.HardPhase >= 4)
				{
					world.HardPhase4Cleared = true;
					world.HardPhase4AiTimerRefreshAt = null;
				}
			}
			return;
		}
		if (world.Difficulty == "single")
		{
			int lockSymbol = dungeon == 100004613 ? 1 : (dungeon == 100004614 ? 2 : (dungeon == 100004615 ? 3 : 0));
			if (lockSymbol > 0)
			{
				try
				{
					IReadOnlyDictionary<string, int>? ids = Content?.GetPvfDiregieRaid().Symbols;
					if (ids != null && ids.TryGetValue($"[GRADE S LOCK {lockSymbol}]", out int symId) && symId > 0)
					{
						lock (world)
						{
							world.Outbox.Add(new DiregieOutboxPacket
							{
								Due = now,
								Opcode = DiregieWorldCn115.Symbols,
								Body = DiregieWorldCn115.EncodeSymbols(new[] { new KeyValuePair<uint, int>((uint)symId, 0) }),
								Note = $"single grade s lock {lockSymbol} unlock"
							});
						}
					}
				}
				catch (Exception ex) when (ex is InvalidDataException or ArgumentException or InvalidOperationException)
				{
				}
			}
			return;
		}
		if (dungeon == 100004609 && world.Phase == 1)
		{
			AdvanceDiregieEnergy(world, now);
			world.Phase1BossDead = true;
			log.Write(ProtocolLogLevel.Info, "RAID", $"Diregie phase1 boss cleared -> stop energy growth value={world.EnergyValue}");
		}
		else if (dungeon == 100004600 && world.Phase == 2)
		{
			AdvanceDiregieEnergy(world, now);
			world.Phase2FinalDead = true;
		}
		if (dungeon == 100004609 && world.Phase == 1 && !world.Phase2Scheduled)
		{
			ScheduleDiregiePhase2(world, now);
		}
	}

	private List<KeyValuePair<uint, int>> DiregieNamedSymbolRows(params (string Name, int Value)[] overrides)
	{
		List<KeyValuePair<uint, int>> rows = new List<KeyValuePair<uint, int>>();
		try
		{
			IReadOnlyDictionary<string, int>? ids = Content?.GetPvfDiregieRaid().Symbols;
			if (ids == null)
			{
				return rows;
			}
			foreach ((string Name, int Value) item in overrides)
			{
				if (ids.TryGetValue(item.Name, out int id) && id > 0)
				{
					rows.Add(new KeyValuePair<uint, int>((uint)id, item.Value));
				}
			}
		}
		catch (Exception ex) when (ex is InvalidDataException or ArgumentException or InvalidOperationException)
		{
			log.Write(ProtocolLogLevel.Warn, "RAID", "Diregie named symbols unavailable: " + ex.Message);
		}
		return rows;
	}

	private void ScheduleDiregieHardPhase2Locked(DiregieWorldState world, DateTimeOffset now)
	{
		if (world.HardPhase2Scheduled)
		{
			return;
		}
		world.HardPhase2Scheduled = true;
		world.HardPhase = 2;
		world.SuccessInfectionCount = 0;
		world.MemberInfections.Clear();
		DateTimeOffset phaseAt = now.AddSeconds(1);
		DateTimeOffset summonAt = now.AddSeconds(3);
		int dirtyBloodSeconds = SquadFriendly.EffectiveWipeTimerSeconds(100);
		world.HardDirtyBloodAt = summonAt.AddSeconds(dirtyBloodSeconds);
		world.HardPollutionTickAt = null;
		world.HardPhase2ParryingPending = true;
		world.HardPhase2ParryingDue = phaseAt;
		world.HardPhase2InfectionPending = true;
		world.HardPhase2InfectionDue = summonAt;
		List<DiregieWorldCn115.ObjectRow> removals = new List<DiregieWorldCn115.ObjectRow>();
		List<DiregieWorldCn115.LocationRow> removalOwners = new List<DiregieWorldCn115.LocationRow>();
		foreach (DiregieObjectState obj in world.Objects)
		{
			if (obj.Removed || (obj.Index != 102u && obj.Index != 103u && obj.Index != 104u && obj.Index != 300u))
			{
				continue;
			}
			obj.Removed = true;
			foreach (DiregieOutboxPacket pkt in world.Outbox)
			{
				if (!pkt.Cancelled && pkt.Instance == obj.Instance)
				{
					pkt.Cancelled = true;
				}
			}
			removals.Add(DiregieWorldCn115.RemoveObject(new DiregieWorldCn115.ObjectRow(obj.Instance, 0u, obj.Index, obj.Node, (byte[])obj.Body.Clone())));
			removalOwners.Add(new DiregieWorldCn115.LocationRow(obj.Node, 0, DiregieWorldCn115.DefaultState, DiregieWorldCn115.NoOwner));
		}
		if (removals.Count > 0)
		{
			world.Outbox.Add(new DiregieOutboxPacket
			{
				Due = phaseAt,
				Opcode = DiregieWorldCn115.Objects,
				Body = DiregieWorldCn115.EncodeObjects(removals),
				Note = $"hard phase2 remove shared bosses rows={removals.Count}"
			});
			world.Outbox.Add(new DiregieOutboxPacket
			{
				Due = phaseAt,
				Opcode = DiregieWorldCn115.Locations,
				Body = DiregieWorldCn115.EncodeLocationUpdate(removalOwners),
				Note = $"hard phase2 clear owners rows={removalOwners.Count}"
			});
		}
		DiregieObjectState? obj100 = world.Objects.FirstOrDefault(o => !o.Removed && o.Index == 100u);
		if (obj100 != null)
		{
			obj100.SetBodyFlagsAndInfections(flag1: 0);
			world.Outbox.Add(new DiregieOutboxPacket
			{
				Due = phaseAt,
				Opcode = DiregieWorldCn115.Objects,
				Instance = obj100.Instance,
				Body = DiregieWorldCn115.EncodeObjects(new[]
				{
					new DiregieWorldCn115.ObjectRow(obj100.Instance, 0u, obj100.Index, obj100.Node, (byte[])obj100.Body.Clone())
				}),
				Note = "hard phase2 unlock obj100 dontenter=0"
			});
		}
		DiregieWorldCn115.BuffRow[] phase2Buffs =
		{
			new DiregieWorldCn115.BuffRow(DiregieWorldCn115.BuffHardBloomingHope, 1, -1),
			new DiregieWorldCn115.BuffRow(DiregieWorldCn115.BuffHardBoundHope, 1, -1)
		};
		world.ActiveHardBuffs.Clear();
		world.ActiveHardBuffs.AddRange(phase2Buffs);
		world.Outbox.Add(new DiregieOutboxPacket
		{
			Due = phaseAt,
			Opcode = DiregieWorldCn115.ObjectHp,
			Body = DiregieWorldCn115.EncodeBuffs(phase2Buffs),
			Note = "hard phase2 buffs 32/33"
		});
		List<KeyValuePair<uint, int>> phaseSymbols = DiregieNamedSymbolRows(("[PHASE]", 2), ("[IS CLEAR SHARED DELEZIE]", 1), ("[IS SKIP HARD 2PHASE]", 0), ("[SUCCESS INFECTION COUNT]", 0));
		world.Outbox.Add(new DiregieOutboxPacket
		{
			Due = phaseAt,
			Opcode = DiregieWorldCn115.PhaseTimer,
			Body = DiregieWorldCn115.EncodeTimer(5001, 0, 0, 0),
			Note = "hard phase1 deadline cancel"
		});
		if (phaseSymbols.Count > 0)
		{
			world.Outbox.Add(new DiregieOutboxPacket
			{
				Due = phaseAt,
				Opcode = DiregieWorldCn115.Symbols,
				Body = DiregieWorldCn115.EncodeSymbols(phaseSymbols),
				Note = "hard phase2 symbols PHASE=2"
			});
		}
		HashSet<uint> occupied = new HashSet<uint>(world.Objects.Where(o => !o.Removed).Select(o => o.Node));
		(uint Index, int Face, uint[] Nodes, int[] Infections)[] specs =
		{
			(108u, 0, new[] { 74u, 75u, 79u, 53u }, new[] { 0, 1, 2 }),
			(106u, 2, new[] { 74u, 75u, 79u, 53u }, new[] { 3, 4, 5 }),
			(110u, 4, new[] { 74u, 75u, 79u, 53u }, new[] { 0, 2, 4 }),
			(101u, 86, new[] { 74u, 75u, 79u, 53u }, new[] { 1, 3, 5 }),
			(105u, 99, new[] { 3u, 60u, 59u, 94u }, new[] { 0 }),
			(3u, 12, new[] { 3u, 60u, 59u, 94u }, new[] { 1 }),
			(6u, 13, new[] { 3u, 60u, 59u, 94u }, new[] { 2 }),
			(9u, 14, new[] { 3u, 60u, 59u, 94u }, new[] { 3 }),
			(1u, 7, new[] { 27u, 31u, 45u, 108u }, new[] { 0, 3 }),
			(2u, 8, new[] { 27u, 31u, 45u, 108u }, new[] { 1, 4 }),
			(5u, 9, new[] { 27u, 31u, 45u, 108u }, new[] { 2, 5 }),
			(8u, 10, new[] { 27u, 31u, 45u, 108u }, new[] { 0, 5 })
		};
		List<DiregieWorldCn115.ObjectRow> spawns = new List<DiregieWorldCn115.ObjectRow>();
		List<DiregieWorldCn115.LocationRow> spawnOwners = new List<DiregieWorldCn115.LocationRow>();
		List<int> hpInstances = new List<int>();
		foreach ((uint Index, int Face, uint[] Nodes, int[] Infections) spec in specs)
		{
			uint chosen = spec.Nodes[0];
			foreach (uint candidate in spec.Nodes)
			{
				if (!occupied.Contains(candidate))
				{
					chosen = candidate;
					break;
				}
			}
			occupied.Add(chosen);
			DiregieObjectState spawned = AppendHardObject(world, spawns, spawnOwners, spec.Index, spec.Face, chosen, summonAt, infections: spec.Infections);
			hpInstances.Add(checked((int)spawned.Instance));
		}
		world.Outbox.Add(new DiregieOutboxPacket
		{
			Due = summonAt,
			Opcode = DiregieWorldCn115.Objects,
			Body = DiregieWorldCn115.EncodeObjects(spawns),
			Note = $"hard phase2 summon objects rows={spawns.Count}"
		});
		world.Outbox.Add(new DiregieOutboxPacket
		{
			Due = summonAt,
			Opcode = DiregieWorldCn115.Locations,
			Body = DiregieWorldCn115.EncodeLocationUpdate(spawnOwners),
			Note = $"hard phase2 summon owners rows={spawnOwners.Count}"
		});
		if (hpInstances.Count > 0)
		{
			world.Outbox.Add(new DiregieOutboxPacket
			{
				Due = summonAt,
				Opcode = DiregieWorldCn115.Gates,
				Body = DiregieWorldCn115.EncodeObjectHp(hpInstances, world.ObjectMaxHp),
				Note = $"hard phase2 object hp rows={hpInstances.Count}"
			});
		}
		world.Outbox.Add(new DiregieOutboxPacket
		{
			Due = summonAt,
			Opcode = DiregieWorldCn115.PhaseTimer,
			Body = DiregieWorldCn115.EncodeTimer(5002, 0, dirtyBloodSeconds, summonAt.AddSeconds(dirtyBloodSeconds).ToUnixTimeSeconds()),
			Note = $"hard phase2 dirty blood {dirtyBloodSeconds}s timer"
		});
	}

	private void ScheduleDiregieHardPhase4Locked(DiregieWorldState world, DateTimeOffset now)
	{
		if (world.HardPhase >= 4)
		{
			return;
		}
		world.HardPhase = 4;
		world.HardBattle = false;
		world.HardPhase4Cleared = false;
		world.HardDirtyBloodAt = null;
		world.HardPhase2InfectionPending = false;
		world.HardRecoverHpPenaltyDue = null;
		world.HardRecoverHpPenaltyRepeating = false;
		world.HardDealConsumingTimePoint = 3;
		world.HardDealConsumingPending.Clear();
		if (world.EnergyExact < 86480.0)
		{
			world.EnergyExact = 86480.0;
		}
		world.EnergyValue = Math.Clamp((int)Math.Floor(world.EnergyExact), 0, 100000);
		world.EnergyFailure = false;
		world.HardPollutionTickAt = now;

		// 1. 保留并复活 100 号本体在 77 号节点，按官方 [CURE HP]=30000（4.0× 血量，EffectiveMaxHp=40000）重置四阶段血量，
		//    切 aiKind=6 (AFTER DEAL CONSUMING) 并发送 N2783 AI 计时器
		DiregieObjectState? obj100 = world.Objects.FirstOrDefault(o => !o.Removed && o.Index == 100u)
			?? world.Objects.LastOrDefault(o => o.Index == 100u);
		if (obj100 == null)
		{
			uint inst100 = (uint)world.NextInstance++;
			DiregieWorldCn115.ObjectRow built100 = DiregieWorldCn115.BuildObject(inst100, 0u, 100u, 77u, -1, DiregieWorldCn115.AiAfterDealConsuming, -1, flag1: 0);
			obj100 = new DiregieObjectState(world)
			{
				Instance = inst100,
				Index = 100u,
				Node = 77u,
				OriginNode = 77u,
				Body = (byte[])built100.Body.Clone(),
				SpawnAt = now
			};
			world.Objects.Add(obj100);
		}
		else
		{
			obj100.Removed = false;
			obj100.Node = 77u;
			if (obj100.Body.Length != DiregieWorldCn115.ObjectWidth - 16)
			{
				obj100.Body = (byte[])DiregieWorldCn115.BuildObject(obj100.Instance, 0u, 100u, 77u, -1, DiregieWorldCn115.AiAfterDealConsuming, -1, flag1: 0).Body.Clone();
			}
			else
			{
				obj100.SetAiState(DiregieWorldCn115.AiAfterDealConsuming, -1);
				obj100.SetBodyFlagsAndInfections(flag1: 0, infections: new[] { -1, -1, -1 });
			}
		}
		foreach (DiregieOutboxPacket old in world.Outbox)
		{
			if (!old.Cancelled && old.Due > now && (old.Instance == obj100.Instance || (old.Note != null && old.Note.StartsWith("hard phase3 deal consuming", StringComparison.Ordinal))))
			{
				old.Cancelled = true;
			}
		}
		obj100.MaxHp = world.ObjectMaxHp;
		obj100.CureHp = world.ScaleHp(30000L);
		obj100.TotalDamage = 0;
		obj100.HpLockIndex = -1;
		Array.Clear(obj100.PartyDamage);
		Array.Clear(obj100.PartyCommitted);
		obj100.PartyDamageOffset.Clear();

		const int phase4AiSeconds = 65;
		world.HardPhase4AiTimerRefreshAt = now.AddSeconds(45);
		DiregieWorldCn115.ObjectRow obj100Row = new DiregieWorldCn115.ObjectRow(obj100.Instance, 0u, obj100.Index, 77u, (byte[])obj100.Body.Clone());
		world.Outbox.Add(new DiregieOutboxPacket
		{
			Due = now,
			Opcode = DiregieWorldCn115.Objects,
			Instance = obj100.Instance,
			Body = DiregieWorldCn115.EncodeObjects(new[] { obj100Row }),
			Note = $"hard phase4 keep obj100 aiKind={DiregieWorldCn115.AiAfterDealConsuming}"
		});
		world.Outbox.Add(new DiregieOutboxPacket
		{
			Due = now,
			Opcode = DiregieWorldCn115.Locations,
			Body = DiregieWorldCn115.EncodeLocationUpdate(new[]
			{
				new DiregieWorldCn115.LocationRow(77u, 0, DiregieWorldCn115.DefaultState, checked((int)obj100.Instance))
			}),
			Note = "hard phase4 obj100 node 77 owner"
		});
		world.Outbox.Add(new DiregieOutboxPacket
		{
			Due = now,
			Opcode = DiregieWorldCn115.PhaseMarker,
			Instance = obj100.Instance,
			Body = DiregieWorldCn115.EncodePhaseMarker(checked((int)obj100.Instance), phase4AiSeconds, now.AddSeconds(phase4AiSeconds).ToUnixTimeSeconds()),
			Note = $"hard phase4 obj100 ai timer {phase4AiSeconds}s"
		});
		world.Outbox.Add(new DiregieOutboxPacket
		{
			Due = now,
			Opcode = DiregieWorldCn115.Gates,
			Instance = obj100.Instance,
			Body = DiregieWorldCn115.EncodeObjectHp(new[] { obj100.ToObjectHpRow() }),
			Note = $"hard phase4 reset obj100 hp {obj100.MaxHp} cureHp {obj100.CureHp}"
		});

		DiregieWorldCn115.BuffRow[] phase4Buffs =
		{
			new DiregieWorldCn115.BuffRow(DiregieWorldCn115.BuffHardBloomingHope, 1, -1),
			new DiregieWorldCn115.BuffRow(DiregieWorldCn115.BuffHardBoundHope, 1, -1)
		};
		world.ActiveHardBuffs.Clear();
		world.ActiveHardBuffs.AddRange(phase4Buffs);
		world.Outbox.Add(new DiregieOutboxPacket
		{
			Due = now,
			Opcode = DiregieWorldCn115.ObjectHp,
			Body = DiregieWorldCn115.EncodeBuffs(phase4Buffs),
			Note = "hard phase4 buffs 32/33"
		});

		// 2. 在 5、6、7 号虚节点生成全部 3 个 200 号占位对象（aiKind=8 IDLE）
		List<DiregieWorldCn115.ObjectRow> rows = new List<DiregieWorldCn115.ObjectRow>();
		List<DiregieWorldCn115.LocationRow> owners = new List<DiregieWorldCn115.LocationRow>();
		List<DiregieWorldCn115.ObjectHpRow> finalHpRows = new List<DiregieWorldCn115.ObjectHpRow>();
		foreach (uint node in new[] { 5u, 6u, 7u })
		{
			if (world.Objects.Any(o => !o.Removed && o.Index == 200u && o.Node == node))
			{
				continue;
			}
			DiregieObjectState spawned = AppendHardObject(world, rows, owners, 200u, -1, node, now, aiKind: DiregieWorldCn115.AiIdle);
			finalHpRows.Add(spawned.ToObjectHpRow());
		}
		if (rows.Count > 0)
		{
			world.Outbox.Add(new DiregieOutboxPacket
			{
				Due = now,
				Opcode = DiregieWorldCn115.Objects,
				Body = DiregieWorldCn115.EncodeObjects(rows),
				Note = $"hard phase4 spawn all obj200 dummies rows={rows.Count}"
			});
			world.Outbox.Add(new DiregieOutboxPacket
			{
				Due = now,
				Opcode = DiregieWorldCn115.Locations,
				Body = DiregieWorldCn115.EncodeLocationUpdate(owners),
				Note = $"hard phase4 obj200 owners rows={owners.Count}"
			});
			if (finalHpRows.Count > 0)
			{
				world.Outbox.Add(new DiregieOutboxPacket
				{
					Due = now,
					Opcode = DiregieWorldCn115.Gates,
					Body = DiregieWorldCn115.EncodeObjectHp(finalHpRows),
					Note = $"hard phase4 obj200 hp rows={finalHpRows.Count}"
				});
			}
		}
		List<KeyValuePair<uint, int>> symbols = DiregieNamedSymbolRows(
			("[PHASE]", 4),
			("[IS DELEZIE BATTLE]", 0),
			("[IS DELEZIE CONSUMING]", 1),
			("[IS DELEZIE LAST DEAL CONSUMING]", 1),
			("[FINAL DELEZIE HP]", checked((int)obj100.EffectiveMaxHp)),
			("[POLLUTION GAUGE]", world.EnergyValue),
			("[DELEZIE DEAL CONSUMING TIME POINT]", 3));
		if (symbols.Count > 0)
		{
			world.Outbox.Add(new DiregieOutboxPacket
			{
				Due = now,
				Opcode = DiregieWorldCn115.Symbols,
				Body = DiregieWorldCn115.EncodeSymbols(symbols),
				Note = $"hard phase4 symbols PHASE=4 FINAL_HP={obj100.EffectiveMaxHp} POLLUTION={world.EnergyValue}"
			});
		}
	}

	private void ScheduleDiregiePhase2(DiregieWorldState world, DateTimeOffset now)
	{
		world.Phase2Scheduled = true;
		AdvanceDiregieEnergy(world, now);
		world.Phase = 2;
		world.Phase2FinalDead = false;
		world.NormalPhase2ConsumingTriggered = false;
		world.NormalPhase2ConsumingRestoreAt = null;
		world.NormalPhase2ConsumingInstance = 0u;
		world.Cradle.Clear();
		world.Fusion = null;
		world.SynthesisDue = null;
		world.SynthesizeCount = 0;
		world.ForcedSynthesizeCount = 0;
		world.BossMoves.Clear();
		world.CoreMoves.Clear();
		DateTimeOffset beginAt = now.AddSeconds(5);
		DateTimeOffset summonAt = beginAt.AddSeconds(2);
		int destroyedIslands = world.IslandHp.Values.Count(hp => hp <= 0);
		int resetEnergy = Math.Min(SquadFriendly.BlocksWipeFailure ? 99900 : 100000, destroyedIslands * 25000);
		world.PendingEnergyReset = resetEnergy;
		world.PendingEnergyResetAt = beginAt;
		if (resetEnergy >= 100000 && !SquadFriendly.BlocksWipeFailure)
		{
			world.EnergyExact = 100000.0;
			world.EnergyValue = 100000;
			world.EnergyFailure = true;
		}
		foreach (DiregieOutboxPacket old in world.Outbox)
		{
			if (!old.Cancelled && old.Due > now)
			{
				old.Cancelled = true;
			}
		}
		world.Outbox.Add(new DiregieOutboxPacket
		{
			Due = beginAt,
			Opcode = DiregieWorldCn115.Symbols,
			Body = DiregieWorldCn115.EncodeSymbols(new[] { new KeyValuePair<uint, int>(111u, resetEnergy) }),
			Note = $"phase2 energy reset islands={destroyedIslands} value={resetEnergy}"
		});
		List<DiregieWorldCn115.ObjectRow> removals = new List<DiregieWorldCn115.ObjectRow>();
		List<DiregieWorldCn115.LocationRow> removeOwners = new List<DiregieWorldCn115.LocationRow>();
		foreach (DiregieObjectState obj in world.Objects)
		{
			if (obj.Removed)
			{
				continue;
			}
			if (obj.SpawnAt.HasValue && obj.SpawnAt.GetValueOrDefault() > now)
			{
				obj.Removed = true;
				continue;
			}
			obj.Removed = true;
			removals.Add(DiregieWorldCn115.RemoveObject(new DiregieWorldCn115.ObjectRow(obj.Instance, 0u, obj.Index, obj.Node, (byte[])obj.Body.Clone())));
			removeOwners.Add(new DiregieWorldCn115.LocationRow(obj.Node, 0, DiregieWorldCn115.DefaultState, DiregieWorldCn115.NoOwner));
		}
		if (removals.Count > 0)
		{
			world.Outbox.Add(new DiregieOutboxPacket
			{
				Due = now,
				Opcode = DiregieWorldCn115.Objects,
				Body = DiregieWorldCn115.EncodeObjects(removals),
				Note = $"phase2 remove objects rows={removals.Count}"
			});
			world.Outbox.Add(new DiregieOutboxPacket
			{
				Due = now,
				Opcode = DiregieWorldCn115.Locations,
				Body = DiregieWorldCn115.EncodeLocationUpdate(removeOwners),
				Note = $"phase2 clear owners rows={removeOwners.Count}"
			});
		}
		int cutMain = 0;
		int cutSub = 0;
		try
		{
			PvfDiregieCatalog.Timer? cut = Content?.GetPvfDiregieRaid().Timers.Values.FirstOrDefault(t => t.Name.Contains("CUTSCENE", StringComparison.OrdinalIgnoreCase) && t.Name.Contains("SALGEIFER", StringComparison.OrdinalIgnoreCase))
				?? Content?.GetPvfDiregieRaid().Timers.Values.FirstOrDefault(t => t.Name.Contains("CUTSCENE", StringComparison.OrdinalIgnoreCase));
			if (cut != null)
			{
				cutMain = cut.Main;
				if (!cut.Subtypes.TryGetValue("[NONE]", out cutSub) && !cut.Subtypes.TryGetValue("NONE", out cutSub) && cut.Subtypes.Count > 0)
				{
					cutSub = cut.Subtypes.Values.First();
				}
			}
		}
		catch (Exception ex) when (ex is InvalidDataException or ArgumentException or InvalidOperationException)
		{
		}
		if (cutMain > 0)
		{
			world.Outbox.Add(new DiregieOutboxPacket
			{
				Due = now,
				Opcode = DiregieWorldCn115.PhaseTimer,
				Body = DiregieWorldCn115.EncodeTimer(cutMain, cutSub, 5, now.ToUnixTimeSeconds() + 5),
				Note = $"Salgeifer cutscene timer main={cutMain} sub={cutSub} 5s"
			});
		}
		List<KeyValuePair<uint, int>> symbolRows = new List<KeyValuePair<uint, int>>();
		try
		{
			IReadOnlyDictionary<string, int>? ids = Content?.GetPvfDiregieRaid().Symbols;
			void AddSymbol(string name, int val)
			{
				if (ids != null && ids.TryGetValue(name, out int id) && id > 0)
				{
					symbolRows.Add(new KeyValuePair<uint, int>((uint)id, val));
				}
			}
			AddSymbol("[ASRAHAN EVENT STATE]", 2);
			AddSymbol("[PHASE]", 2);
			AddSymbol("[SYNTHESIZE COUNT]", 0);
			AddSymbol("[FORCED SYNTHESIZE COUNT]", 0);
			AddSymbol("[NORMAL SUMMON PLAGUE]", 0);
			AddSymbol("[IS MALICE DISASTER BATTLE]", 0);
			AddSymbol("[IS MALICE DEMISE BATTLE]", 0);
			AddSymbol("[IS MALICE WAILING BATTLE]", 0);
		}
		catch (Exception ex) when (ex is InvalidDataException or ArgumentException or InvalidOperationException)
		{
		}
		if (symbolRows.Count > 0)
		{
			world.Outbox.Add(new DiregieOutboxPacket
			{
				Due = beginAt,
				Opcode = DiregieWorldCn115.Symbols,
				Body = DiregieWorldCn115.EncodeSymbols(symbolRows),
				Note = $"phase2 symbols count={symbolRows.Count}"
			});
		}
		List<KeyValuePair<uint, int>> recoveryRows = new List<KeyValuePair<uint, int>>();
		foreach (int symbolId in new[] { 121, 123, 125, 127 })
		{
			int islandHp = world.IslandHp[symbolId];
			if (islandHp > 0)
			{
				int recovered = Math.Min(10000, islandHp + 5000);
				if (recovered != islandHp)
				{
					world.IslandHp[symbolId] = recovered;
					recoveryRows.Add(new KeyValuePair<uint, int>((uint)symbolId, recovered));
				}
			}
		}
		if (recoveryRows.Count > 0)
		{
			world.Outbox.Add(new DiregieOutboxPacket
			{
				Due = beginAt,
				Opcode = DiregieWorldCn115.Symbols,
				Body = DiregieWorldCn115.EncodeSymbols(recoveryRows),
				Note = "phase2 island recovery"
			});
		}
		(uint Index, int Face, int[] Locations)[] specs =
		{
			(106u, 103, new[] { 57, 58, 59, 69, 70, 71 }),
			(108u, 101, new[] { 84, 85, 86, 96, 97, 98 }),
			(110u, 105, new[] { 3, 4, 15, 16, 27, 28 }),
			(105u, 99, new[] { 53, 64, 65, 66, 75, 76, 78, 79, 88, 89, 90, 101 }),
			(101u, -1, new[] { 64, 65, 66, 76, 78, 88, 89, 90 }),
			(112u, 78, new[] { 80, 81, 82, 92, 93, 94 }),
			(113u, 78, new[] { 60, 61, 62, 72, 73, 74 }),
			(114u, 78, new[] { 17, 18, 29, 30, 41, 42 }),
			(107u, 72, new[] { 44 }),
			(107u, 72, new[] { 45 }),
			(107u, 72, new[] { 46 }),
			(107u, 72, new[] { 58 }),
			(109u, 72, new[] { 72 }),
			(109u, 72, new[] { 73 }),
			(111u, 72, new[] { 2 }),
			(111u, 72, new[] { 4 })
		};
		HashSet<uint> occupied = new HashSet<uint>(world.Objects.Where(o => !o.Removed).Select(o => o.Node));
		List<DiregieWorldCn115.ObjectRow> spawns = new List<DiregieWorldCn115.ObjectRow>();
		List<DiregieWorldCn115.LocationRow> spawnOwners = new List<DiregieWorldCn115.LocationRow>();
		List<int> objectHpInstances = new List<int>();
		foreach ((uint Index, int Face, int[] Locations) spec in specs)
		{
			int chosen = spec.Locations[0];
			foreach (int candidate in spec.Locations)
			{
				if (!occupied.Contains((uint)candidate))
				{
					chosen = candidate;
					break;
				}
			}
			occupied.Add((uint)chosen);
			uint inst = (uint)world.NextInstance++;
			if (spec.Index is 106u or 108u or 110u or 105u or 101u)
			{
				objectHpInstances.Add(checked((int)inst));
			}
			DiregieWorldCn115.ObjectRow row = DiregieWorldCn115.BuildObject(inst, 0u, spec.Index, (uint)chosen, spec.Face, 8, -1);
			spawns.Add(row);
			spawnOwners.Add(new DiregieWorldCn115.LocationRow((uint)chosen, 0, DiregieWorldCn115.DefaultState, (int)inst));
			world.Objects.Add(new DiregieObjectState(world)
			{
				Instance = inst,
				Index = spec.Index,
				Node = (uint)chosen,
				OriginNode = (uint)chosen,
				Body = (byte[])row.Body.Clone(),
				SpawnAt = summonAt
			});
		}
		world.Outbox.Add(new DiregieOutboxPacket
		{
			Due = summonAt,
			Opcode = DiregieWorldCn115.Objects,
			Body = DiregieWorldCn115.EncodeObjects(spawns),
			Note = $"phase2 summon objects rows={spawns.Count}"
		});
		if (objectHpInstances.Count > 0)
		{
			world.Outbox.Add(new DiregieOutboxPacket
			{
				Due = summonAt,
				Opcode = DiregieWorldCn115.Gates,
				Body = DiregieWorldCn115.EncodeObjectHp(objectHpInstances, world.ObjectMaxHp),
				Note = $"phase2 object hp rows={objectHpInstances.Count}"
			});
		}
		world.Outbox.Add(new DiregieOutboxPacket
		{
			Due = summonAt,
			Opcode = DiregieWorldCn115.Locations,
			Body = DiregieWorldCn115.EncodeLocationUpdate(spawnOwners),
			Note = $"phase2 summon owners rows={spawnOwners.Count}"
		});
	}

	public async Task<bool> HandleRaidCountdownAsync(GameConnectionState c, CancellationToken ct)
	{
		Cn115RaidDirectory.Snapshot? raid = raids.Find(c);
		if (raid == null || raid.Options == null || (raid.Options.Raid != DiregieRaidCn115.RaidId && raid.Options.Raid != PvfMichaelaCatalog.RaidId))
		{
			return false;
		}
		if (diregieSingleRunsR1740.TryGetValue(raid.Key, out _))
		{
			return false;
		}
		long account = c.Session.AccountId ?? 0;
		long character = c.Session.SelectedCharacterId ?? 0;
		if (account <= 0 || character <= 0 || runs == null || string.IsNullOrEmpty(raid.RunId))
		{
			return true;
		}
		DateTimeOffset now = Clock.GetUtcNow();
		ModernRaidRun? run = runs.Find(new SpecialDungeonOwner(account, character), raid.RunId, now);
		if (run == null || run.Closed || !run.Owns(account, character, c.ConnectionId))
		{
			return true;
		}
		if (raid.Options.Raid == DiregieRaidCn115.RaidId)
		{
			if (run.State != ModernRaidRun.RunState.Fighting && run.State != ModernRaidRun.RunState.Waiting)
			{
				return true;
			}
			DateTimeOffset? startedAt = run.Capture().PhaseStartedAt;
			if (startedAt.HasValue && now < startedAt.Value.AddSeconds(25))
			{
				return true;
			}
			string worldKey = run.Id.ToString("N");
			if (!diregieWorlds.ContainsKey(worldKey))
			{
				log.Write(ProtocolLogLevel.Info, "RAID", $"Diregie C166 countdown reached run={worldKey}; projecting native world", c.ConnectionId);
				await Publish(run, ct).ConfigureAwait(false);
			}
			return true;
		}
		if (michaelaLobbies.TryGetValue(raid.Key, out Lobby31? lobby) && raid.RunId == lobby.Id && !lobby.NativeWorldProjectedR1784)
		{
			if (lobby.NativePartyPendingR1784 && lobby.Clock.Ready(now))
			{
				await AdvanceMichaelaNativeWorldR1794(c, raid, lobby, ct).ConfigureAwait(false);
			}
		}
		return true;
	}

	public async Task<bool> HandleDiregieLoadAsync(GameConnectionState c, ushort op, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (op == 166)
		{
			return await HandleRaidCountdownAsync(c, ct).ConfigureAwait(false);
		}
		if (!diregieRooms.ContainsKey(c.ConnectionId))
		{
			return false;
		}
		switch (op)
		{
		case 37:
		{
			if (frame.Length != 29)
			{
				return false;
			}
			if (!await TrySend(c, 1, 37, Convert.FromHexString("01B2CE8D594000000000000000000000"), ct).ConfigureAwait(false))
			{
				return true;
			}
			if (diregieRooms.TryGetValue(c.ConnectionId, out var loadCtx)
				&& diregieLoadBarriers.TryGetValue((loadCtx.RunKey, loadCtx.Party), out DiregieRoomLoadBarrier? barrier)
				&& barrier.Expected.Count > 1)
			{
				barrier.Expected[c.ConnectionId] = c;
				barrier.Loaded.Add(c.ConnectionId);
				if (barrier.Released)
				{
					await SendDiregieBattleStartAsync(c, ct).ConfigureAwait(false);
					return true;
				}
				if (IsDiregieBarrierReady(barrier, loadCtx.RunKey, loadCtx.Party, Clock.GetUtcNow()))
				{
					await ReleaseDiregieBarrierAsync(barrier, loadCtx.RunKey, loadCtx.Party, "all-loaded", ct).ConfigureAwait(false);
				}
				else
				{
					log.Write(ProtocolLogLevel.Info, "RAID", $"Diregie C37 waiting party={loadCtx.Party} loaded={barrier.Loaded.Count}/{barrier.Expected.Count}", c.ConnectionId);
				}
				return true;
			}
			await SendDiregieBattleStartAsync(c, ct).ConfigureAwait(false);
			return true;
		}
		case 117:
		{
			// BOSS_DIE_CHECK：收到客户端确认 Boss 死亡动画后，将待切场地副本的延迟收敛至 600ms
			if (diregieRooms.TryGetValue(c.ConnectionId, out var bossCtx)
				&& diregiePendingField.TryGetValue((bossCtx.RunKey, bossCtx.Party), out DiregiePendingFieldTransition? pendingField))
			{
				DateTimeOffset targetDue = Clock.GetUtcNow().AddMilliseconds(600);
				if (targetDue < pendingField.Due)
				{
					diregiePendingField[(bossCtx.RunKey, bossCtx.Party)] = pendingField with { Due = targetDue };
				}
			}
			log.Write(ProtocolLogLevel.Info, "RAID", $"Diregie C117 BOSS_DIE_CHECK observed len={frame.Length}", c.ConnectionId);
			return true;
		}
		case 585:
			await TrySend(c, 0, 102, Convert.FromHexString("0E009400000000000000000000000000"), ct).ConfigureAwait(false);
			return true;
		case 897:
			await TrySend(c, 1, 897, Convert.FromHexString("0101000000000000000000000000000000005589266B00000000000000000000000000005589266B09000000005589266B00000000005589266B00000000005589266B00000000005589266B00000000"), ct).ConfigureAwait(false);
			return true;
		case 1716:
			await TrySend(c, 1, 1716, Convert.FromHexString("011C2CCE00000000"), ct).ConfigureAwait(false);
			return true;
		default:
			log.Write(ProtocolLogLevel.Info, "RAID", $"Diregie load C{op} observed len={frame.Length}", c.ConnectionId);
			return true;
		}
	}

	public async Task<bool> HandleDiregiePartyAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		Cn115RaidDirectory.Snapshot? raid = raids.Find(c);
		if (raid == null || raid.Options.Raid != DiregieRaidCn115.RaidId || string.IsNullOrEmpty(raid.RunId))
		{
			return false;
		}
		if (!UseDiregieInteractiveBoard || diregieSingleRunsR1740.ContainsKey(raid.Key))
		{
			return false;
		}
		byte[]? cn115KeyMaterial = c.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334 || frame.Length <= 13
			|| !c.Session.AccountId.HasValue || !c.Session.SelectedCharacterId.HasValue)
		{
			return false;
		}
		long account = c.Session.AccountId.Value;
		long character = c.Session.SelectedCharacterId.Value;
		try
		{
			ModernRaidRun? run = runs.Find(new SpecialDungeonOwner(account, character), raid.RunId, Clock.GetUtcNow());
			if (run == null || run.RaidId != DiregieRaidCn115.RaidId || run.Closed || !run.Owns(account, character, c.ConnectionId))
			{
				return false;
			}
			PartyCn115.CreateRequest options2 = PartyCn115.ParseCreate(Cn115PacketCipher.Transform(cn115KeyMaterial, 12, frame.Span.Slice(13), encrypt: false));
			byte myParty = ResolveDiregieParty(raid, run, character);
			Cn115RaidDirectory.Member[] group = run.ActiveMembers
				.Where(m => (m.Party == 0 ? (byte)1 : m.Party) == myParty)
				.OrderBy(m => m.Seat)
				.Select(m => raid.Members.Single(r => r.Account == m.Account && r.Character == m.Character))
				.ToArray();
			if (group.Length == 0 || group.Length > 8)
			{
				throw new InvalidDataException("Diregie combat party size outside native roster");
			}
			if (options2.Capacity < group.Length)
			{
				options2 = options2 with { Capacity = checked((byte)group.Length) };
			}
			byte leaderSeat = ResolveRaidSquadLeaderSeat(group, run.Leader);
			byte[] body = PartyCn115.EncodeRoster(
				(ushort)(raid.Key & 0xFFFFu),
				raid.Server,
				raid.Channel,
				options2,
				group.Select((m, seat) => checked(new PartyCn115.Member((byte)seat, (ushort)m.Character, Convert.FromHexString(MistPartyWire.MemberHex)))).ToArray(),
				leaderSeat,
				Convert.FromHexString(MistPartyWire.InfoHex),
				Convert.FromHexString(MistPartyWire.TailHex),
				default,
				0,
				default);
			body = Cn110PartyRosterFatigue.FromMembers(body, 0, RosterFatigue, group.Select(m => (m.Account, m.Character)));
			bool delivered = false;
			foreach (Cn115RaidDirectory.Member member in group.Where(Current))
			{
				if (!await SendRaidPartyNetworkPreludeAsync(group, member, raid.Key, "Diregie", ct, party: myParty).ConfigureAwait(false)) continue;
				if (await TrySend(member.Connection!, 0, 9, body, ct).ConfigureAwait(false) && member.Connection == c)
				{
					delivered = true;
				}
			}
			await TrySend(c, 1, 12, delivered ? new byte[1] { 1 } : LegionCommandCn115.Failure(MistPartyWire.FailureCode), ct).ConfigureAwait(false);
			log.Write(ProtocolLogLevel.Info, "RAID", $"Diregie C12 party roster party={myParty} leaderSeat={leaderSeat} members={group.Length} bytes={body.Length}", c.ConnectionId);
		}
		catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException)
		{
			log.Write(ProtocolLogLevel.Warn, "RAID", "Diregie C12 rejected: " + ex.Message, c.ConnectionId);
			await TrySend(c, 1, 12, LegionCommandCn115.Failure(MistPartyWire.FailureCode), ct).ConfigureAwait(false);
		}
		return true;
	}

	private async Task ReconcileDiregieInteractiveRoomAsync(GameConnectionState c, ModernRaidRun run, Cn115RaidDirectory.Snapshot raid, CancellationToken ct, bool justReconnected = false)
	{
		if (run.RaidId != DiregieRaidCn115.RaidId || run.Closed || run.State != ModernRaidRun.RunState.Fighting)
		{
			return;
		}
		string runKey = run.Id.ToString("N");
		if (!diregieWorlds.ContainsKey(runKey) || c.Session.SelectedCharacterId is not long character)
		{
			return;
		}
		// 清理同一攻坚局中已经断开的旧连接房间绑定
		foreach (var kv in diregieRooms.Where(kv => kv.Value.RunKey == runKey).ToArray())
		{
			if (kv.Key != c.ConnectionId && !raid.Members.Any(m => Current(m) && m.Connection?.ConnectionId == kv.Key))
			{
				diregieRooms.Remove(kv.Key);
			}
		}
		byte party = ResolveDiregieParty(raid, run, character);
		Cn115RaidDirectory.Member[] group = DiregieRecipients(run, party);
		Cn115RaidDirectory.Member? selfMember = group.FirstOrDefault(m => m.Character == character && m.Connection == c);
		if (selfMember == null)
		{
			return;
		}
		bool alreadyInRoom = diregieRooms.ContainsKey(c.ConnectionId);
		bool hasActiveCombat = !alreadyInRoom && diregieMoves.TryGetValue((runKey, party), out DiregieMoveState? move) && !move.Cleared;
		bool teammatesInField = !alreadyInRoom && !hasActiveCombat
			&& group.Any(m => m.Character != character && m.Connection != null && diregieRooms.ContainsKey(m.Connection.ConnectionId));
		// 仅在真实断线重连或跨连接重绑战斗/安全区房间时重推小队 N11/N9，禁止在常规战斗或等候室每包轰炸 N9/N11。
		if (group.Length > 1 && (justReconnected || hasActiveCombat || teammatesInField))
		{
			if (!await SendRaidPartyNetworkPreludeAsync(group, selfMember, raid.Key, "Diregie-Reconnect", ct, party: party).ConfigureAwait(false)) return;
			PartyCn115.CreateRequest partyOpts = new PartyCn115.CreateRequest(0, 0, Encoding.ASCII.GetBytes($"Party : {party}"), checked((byte)Math.Max(group.Length, 4)), uint.MaxValue, 5, 0, 0, 0, 0, new byte[8] { 7, 7, 7, 7, 7, 7, 7, 7 }, 0u, 0u, 0, 0, 0u);
			byte leaderSeat = ResolveRaidSquadLeaderSeat(group, run.Leader);
			byte[] rosterBody = PartyCn115.EncodeRoster(
				(ushort)(raid.Key & 0xFFFFu),
				raid.Server,
				raid.Channel,
				partyOpts,
				group.Select((m, seat) => checked(new PartyCn115.Member((byte)seat, (ushort)m.Character, Convert.FromHexString(MistPartyWire.MemberHex)))).ToArray(),
				leaderSeat,
				Convert.FromHexString(MistPartyWire.InfoHex),
				Convert.FromHexString(MistPartyWire.TailHex),
				default,
				0,
				default);
			rosterBody = Cn110PartyRosterFatigue.FromMembers(rosterBody, 0, RosterFatigue, group.Select(m => (m.Account, m.Character)));
			await TrySend(c, 0, 9, rosterBody, ct).ConfigureAwait(false);
			foreach (Cn115RaidDirectory.Member peer in group)
			{
				if (peer.Character != character)
				{
					await SendRaidPartyNetworkPreludeAsync(group, peer, raid.Key, "Diregie-PeerReconnect", ct, sendAppearances: false, party: party).ConfigureAwait(false);
				}
			}
		}
		if (alreadyInRoom)
		{
			return;
		}
		int mySlot = Math.Max(0, Array.FindIndex(group, m => m.Character == character));
		if (hasActiveCombat && diregieMoves.TryGetValue((runKey, party), out DiregieMoveState? activeMove) && !activeMove.Cleared)
		{
			PvfGameContent.DiregieNodeRoom? room = ResolveDiregieEnteredRoom(runKey, activeMove.Dungeon, activeMove.Target);
			if (room != null)
			{
				uint mapId = room.SubRooms.TryGetValue((activeMove.CurrentRoomX, activeMove.CurrentRoomY), out PvfGameContent.DiregieSubRoom? sub)
					? sub.MapId
					: room.MapId;
				byte[][] rebindRecords;
				if (activeMove.AllocatedRoomRecords.TryGetValue((activeMove.CurrentRoomX, activeMove.CurrentRoomY), out var cachedRoom))
				{
					List<byte[]> filtered = new List<byte[]>(cachedRoom.Records.Length);
					foreach (byte[] rec in cachedRoom.Records)
					{
						ushort entityId = rec.Length >= 8 ? BinaryPrimitives.ReadUInt16LittleEndian(rec.AsSpan(6)) : (ushort)0;
						if (!cachedRoom.CombatEntities.Contains(entityId) || activeMove.RemainingMonsters.Contains(entityId))
						{
							filtered.Add((byte[])rec.Clone());
						}
					}
					rebindRecords = filtered.ToArray();
				}
				else
				{
					rebindRecords = Array.Empty<byte[]>();
				}
				if (await SendDiregieSingleReconnectRoomAsync(runKey, party, group, mySlot, c, character, room.Dungeon, mapId, activeMove.BossX, activeMove.BossY, activeMove.CurrentRoomX, activeMove.CurrentRoomY, rebindRecords, ct, combat: true).ConfigureAwait(false))
				{
					await SendDiregieRoomSundryToPartyAsync(new[] { selfMember }, ct).ConfigureAwait(false);
					foreach (var deathKv in diregieDeaths.Where(kv => kv.Key.RunKey == runKey && kv.Key.Party == party))
					{
						await TrySend(c, 0, 32, CharacterLifeCn115.State(checked((ushort)deathKv.Key.Character), alive: false, deathKv.Value.X, deathKv.Value.Y), ct).ConfigureAwait(false);
					}
					log.Write(ProtocolLogLevel.Info, "RAID", $"Diregie reconnect rebound combat room party={party} node={activeMove.Target} dungeon={room.Dungeon} room=({activeMove.CurrentRoomX},{activeMove.CurrentRoomY})", c.ConnectionId);
				}
			}
			return;
		}
		if (teammatesInField && Content?.GetDiregieFieldRoom() is { } field)
		{
			if (await SendDiregieSingleReconnectRoomAsync(runKey, party, group, mySlot, c, character, field.Dungeon, field.MapId, field.BossX, field.BossY, field.StartX, field.StartY, Array.Empty<byte[]>(), ct).ConfigureAwait(false))
			{
				await SendDiregieRoomSundryToPartyAsync(new[] { selfMember }, ct).ConfigureAwait(false);
				log.Write(ProtocolLogLevel.Info, "RAID", $"Diregie reconnect rebound shift_map field party={party} dungeon={field.Dungeon}", c.ConnectionId);
			}
		}
	}

	private async Task<bool> SendDiregieSingleReconnectRoomAsync(
		string runKey,
		byte party,
		Cn115RaidDirectory.Member[] partyMembers,
		int partySlotIndex,
		GameConnectionState mc,
		long character,
		int dungeon,
		uint mapId,
		byte bossX,
		byte bossY,
		byte startX,
		byte startY,
		byte[][] records,
		CancellationToken ct, bool combat = false)
	{
		byte[] selection = Convert.FromHexString(DiregieSelectionHex);
		byte[] info = Convert.FromHexString(DiregieInfoHex);
		BinaryPrimitives.WriteUInt32LittleEndian(info.AsSpan(0), (uint)dungeon);
		info[7] = 0;
		info[8] = bossX;
		info[9] = bossY;
		byte[] mapPrefix = Convert.FromHexString(DiregieMapPrefixHex);
		mapPrefix[0] = startX;
		mapPrefix[1] = startY;
		byte[] mapTrailer = Convert.FromHexString(DiregieMapTrailerHex);
		byte[] adventureStatus = Convert.FromHexString(DiregieAdventureStatusHex);
		byte[] userWire = BuildDiregieSceneUserWire(character, partyMembers.Length);
		if (!await TrySend(mc, 0, 27, selection, ct).ConfigureAwait(false)) return false;
		if (!await TrySend(mc, 0, 3, userWire, ct).ConfigureAwait(false)) return false;
		if (adventure != null)
		{
			await adventure.SuspendCompanionTownPartyBeforeDungeonAsync(mc, ct).ConfigureAwait(false);
			if ((!combat || partyMembers.Length >= 4) && adventure.AiCompanions is { } preAi)
			{
				await preAi.ClearBoardSceneBeforeN28Async(mc, ct, advanceAttempt: false).ConfigureAwait(false);
			}
		}
		if (!await TrySend(mc, 0, 28, info, ct).ConfigureAwait(false)) return false;
		byte[] map = StartMapCn115.Build(new StartMapCn115.Body(mapPrefix, mapId, records, checked((byte)partySlotIndex), mapTrailer), compressed: true);
		if (!await TrySendCompressed(mc, 0, 29, map, ct).ConfigureAwait(false)) return false;
		if (!await TrySend(mc, 0, 36, adventureStatus, ct).ConfigureAwait(false)) return false;
		if (!await TrySend(mc, 0, 3, userWire, ct).ConfigureAwait(false)) return false;
		foreach (Cn115RaidDirectory.Member peer in partyMembers)
		{
			if (peer.Character == character) continue;
			await TrySend(mc, 0, 3, BuildDiregieSceneUserWire(peer.Character, partyMembers.Length), ct).ConfigureAwait(false);
		}
		if (adventure?.AiCompanions is { } ai)
		{
			(long AccountId, long CharacterId)[] sharedAiParty = partyMembers
				.Select(m => (m.Account, m.Character))
				.ToArray();
			await ai.SyncBoardSceneAsync(mc, partyMembers[partySlotIndex].Account, character, runKey,
				party, dungeon, partyMembers.Length, combat, ct, sharedAiParty).ConfigureAwait(false);
		}
		diregieRooms[mc.ConnectionId] = (runKey, party);
		return true;
	}

	private async Task FlushDiregiePendingTownReturnsAsync(CancellationToken ct)
	{
		if (diregieTownPending.Count == 0)
		{
			return;
		}
		DateTimeOffset now = Clock.GetUtcNow();
		foreach (var kv in diregieTownPending.ToArray())
		{
			if (now < kv.Value.Due)
			{
				continue;
			}
			diregieTownPending.Remove(kv.Key);
			GameConnectionState? c = ResolveConnectionForPendingTown(kv.Key, kv.Value.Account, kv.Value.Character);
			if (c == null || c.Disconnected.IsCancellationRequested || c.Session.State != SessionState.CharacterSelected)
			{
				continue;
			}
			if (await SendDiregieTownReturnPacketAsync(c, kv.Value.Character, ct).ConfigureAwait(false))
			{
				if (c.QuestAdventure != null)
				{
					c.QuestAdventure.Clear = true;
					c.QuestAdventure = null;
					c.QuestDungeonMenu = false;
				}
				diregieRooms.Remove(c.ConnectionId);
				ClearDiregieConnectionDeath(c.ConnectionId);
				log.Write(ProtocolLogLevel.Info, "RAID", $"Diregie delayed town return sent char={kv.Value.Character} conn={c.ConnectionId}", c.ConnectionId);
			}
			else
			{
				diregieTownPending[kv.Key] = (kv.Value.Account, kv.Value.Character, now.AddSeconds(1), kv.Value.RunKey);
			}
		}
	}

	private GameConnectionState? ResolveConnectionForPendingTown(long connId, long account, long character)
	{
		Cn115RaidDirectory.Snapshot? owned = raids.FindOwned(account, character);
		if (owned != null)
		{
			Cn115RaidDirectory.Member? match = owned.Members.FirstOrDefault(m => m.Character == character && m.Connection != null);
			if (match?.Connection != null && match.Connection.ConnectionId == connId && match.Connection.Session.AccountId == account && match.Connection.Session.SelectedCharacterId == character)
			{
				return match.Connection;
			}
		}
		return null;
	}
}
