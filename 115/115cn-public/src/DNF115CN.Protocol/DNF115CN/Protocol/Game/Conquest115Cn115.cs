using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class Conquest115Cn115
{
	public readonly record struct RoomCoord(int X, int Y);

	public sealed record PartyCounter(byte EntriesRemaining, byte RewardsRemaining);

	public sealed record ApostateSnapshot(
		int Phase,
		int Outcome,
		int RemainingSeconds,
		ushort RemainingCoins,
		ushort CoinsUsed,
		ushort KeyGauge,
		int BuffPattern,
		bool HiddenNamedAlive,
		IReadOnlyList<RoomCoord> ClearedRooms,
		int Field9C = 0,
		int Field98 = 0);

	public sealed record FinalTrialSnapshot(
		int Phase,
		int Outcome,
		long DeadlineEpochSeconds,
		int RemainingCoins,
		int ClearedFloors,
		int RotationIndex,
		int NormalTrialIndex,
		int SpecialTrialIndex,
		int SelectedTrialGroup,
		int SelectedTrialIndex);

	public sealed record FinalTrialSelectionRequest(int Group, int TrialIndex);

	public sealed record ZodiacLibrarySpawnRequest(byte Mode, uint MonsterId, int X, int Y);

	public sealed record ZodiacLibrarySnapshot(
		int Phase,
		int Outcome,
		int RemainingSeconds,
		int RemainingCoins,
		int CoinsUsed,
		uint BossDeadlineEpoch,
		byte SavePoint,
		uint MemoryBuff0,
		uint MemoryBuff1,
		uint NamedKillBuff0,
		uint NamedKillBuff1,
		bool MemoryBuff0Active,
		bool MemoryBuff1Active,
		bool NamedKillBuff0Active,
		bool NamedKillBuff1Active,
		uint Named0MonsterId,
		uint Named1MonsterId,
		uint Named2MonsterId,
		bool Named0Killed,
		bool Named1Killed,
		bool Named2Killed,
		uint Field3C = 0,
		uint Field40 = 0,
		byte Field44 = 0,
		uint RushGauge = 0,
		uint RushAlert = 0);

	public readonly record struct MoonLakeNamedState(int X, int Y, sbyte State);

	public sealed record MoonLakeSnapshot(
		int Phase,
		int Outcome,
		long DeadlineEpochSeconds,
		byte CoinsUsed,
		uint Floor,
		RoomCoord GatekeeperPos,
		IReadOnlyList<MoonLakeNamedState> NamedStates,
		RoomCoord ZermioPos,
		bool ZermioKilled,
		ulong ZermioHp,
		uint TroopScore,
		uint FeverScore);

	public sealed record MoonLakeZermioReport(byte Flag, ulong Hp, uint Param);

	public sealed record TempleOfDeathSnapshot(
		int Phase,
		int Outcome,
		uint CurrentDungeonPhase,
		uint DeadlineEpochSeconds,
		uint SubTimerDeadlineEpoch,
		uint VeroroState,
		byte[] MajorMonsterKilled,
		short MaxCoins,
		short CoinsUsed,
		byte ModeFlag,
		uint MoraleLevel,
		uint MoraleExp,
		uint Stage0State,
		uint Stage1State,
		uint Stage2State);

	public sealed record TempleOfDeathMonsterGroupRequest(uint MapId, int GroupIndex, int X, int Y);

	public sealed record TempleOfDeathMonsterGroupEntry(int GroupIndex, IReadOnlyList<uint> Monsters);

	public readonly record struct TempleOfDeathObjectSlot(int X, int Y, int InteractiveType, int State);

	public sealed record TempleOfDeathCardSnapshot(
		int Action,
		int[] MainEffects,
		bool[] MainActive,
		int[] SubEffects,
		bool[] SubActive);

	public readonly record struct TempleOfDeathDetailObject(short X, short Y, int ObjectId, int InteractiveType);

	public sealed record NightmareWeeklyStateSnapshot(
		int Phase,
		uint Outcome,
		int RemainingTimeMs,
		uint RemainingCoins,
		uint MaxCoins);

	public sealed record NightmareChallengeScoreSnapshot(
		uint SlotIndex,
		int KillScore,
		int TimePenalty,
		int HitPenalty,
		int PotionPenalty,
		int DiePenalty);

	public sealed record NightmareChallengeStateSnapshot(
		int Phase,
		uint Outcome,
		int RemainingTimeMs,
		int DiePenaltyTotal);

	public sealed record EmberStateSnapshot(
		int Phase,
		uint Outcome,
		uint[] RouteDungeons,
		int BonusDungeonId,
		int CurrentStageIndex,
		short[,] SelectedCards,
		short[,] CandidateCards,
		int CardUiCommand);

	public sealed record EmberCardRequest(byte Action, byte Slot, int CardId);

	public sealed record WorldBossDamageSync(byte Flag, uint DungeonId, ulong CurrentDamage, ulong TotalDamage);

	public sealed record WorldBossStateSnapshot(uint Phase, uint Outcome, long ElapsedSeconds, uint CoinsUsed);

	public sealed record WorldBossRecordSnapshot(
		int ModeFlag,
		ulong BestDamage,
		ulong TotalDamage,
		ulong ContributionScore,
		uint Rank,
		uint TotalPlayers,
		bool HasRecord,
		bool HasRankReward);

	public sealed record DreamTowerFloorRecord(bool Cleared, uint ProgressScaled, long Score);

	public sealed record DreamTowerTownSnapshot(ulong SeasonScore, uint CurrentFloor, DreamTowerFloorRecord[] Floors);

	public sealed record DreamTowerStateSnapshot(int Phase, uint Outcome, byte Flag, long ElapsedSeconds, uint CoinsUsed);

	public sealed record DreamTowerHpReport(byte Flag, uint MonsterId, uint Phase, long MaxHp, long CurrentHp);

	public const ushort Start = AzureMainCn115.Start; // 2285 (0x8ed)

	public const ushort Abandon = 1736; // 0x6c8

	public const ushort Movie = 1646; // 0x66e

	public const ushort LeaveParty = 13;

	public const ulong ApostateContentId = 36uL; // 0x24

	public const ulong FinalTrialContentId = 37uL; // 0x25

	public const ulong ZodiacLibraryContentId = 35uL; // 0x23

	public const ulong MoonLakeContentId = 24uL; // 0x18

	public const ulong TempleOfDeathContentId = 26uL; // 0x1a

	public const ulong NightmareWeeklyContentId = 31uL; // 0x1f

	public const ulong NightmareChallengeContentId = 32uL; // 0x20

	public const ulong EmberResistanceContentId = 40uL; // 0x28

	public const byte EmberResistancePartyMode = 47; // 0x2f

	public const byte EmberResistancePartyRoute = 98; // 0x62

	public const ushort EmberStateNoti = 2953; // 0xb89 (132B / 0x84)

	public const int EmberStateLength = 132; // 0x84

	public const ushort EmberMultiplierNoti = 2954; // 0xb8a (5B)

	public const ushort EmberDamageMvpNoti = 2955; // 0xb8b (32B)

	public const ushort EmberOptionNoti = 2956; // 0xb8c (3B)

	public const ushort EmberCardOp = 2471; // 0x9a7 (6B)

	public const ushort EmberDamageReportOp = 2472; // 0x9a8 (8B)

	public const ulong WorldBossContentId = 33uL; // 0x21

	public const byte WorldBossPartyMode = 39; // 0x27

	public const byte WorldBossPartyRoute = 82; // 0x52

	public const ushort WorldBossModeNoti = 2762; // 0xaca (4B)

	public const ushort WorldBossGaugeNoti = 2763; // 0xacb (24B)

	public const ushort WorldBossStateNoti = 2764; // 0xacc (20B)

	public const ushort WorldBossIncomingNoti = 2765; // 0xacd (0B)

	public const ushort WorldBossResultUiNoti = 2766; // 0xace (120B)

	public const ushort WorldBossTownInfoNoti = 2767; // 0xacf (502B)

	public const ushort WorldBossRecordNoti = 2768; // 0xad0 (38B)

	public const ushort WorldBossReadyPingNoti = 2769; // 0xad1 (0B)

	public const ushort WorldBossScoreSubmitOp = 2350; // 0x92e (56B)

	public const ushort WorldBossDamageSyncOp = 2351; // 0x92f (29B)

	public const ushort WorldBossReadyAckOp = 2352; // 0x930 (1B)

	public const ushort WorldBossModeSelectOp = 2353; // 0x931 (4B)

	public const ulong DreamTowerContentId = 30uL; // 0x1e

	public const byte DreamTowerPartyMode = 32; // 0x20 (scoped to Town 208 / Selection 0 or 100004196..100004205)

	public const byte DreamTowerPartyRoute = 42; // 0x2a

	public const ushort DreamTowerTownInfoNoti = 2626; // 0xa42 (279B / 0x117)

	public const ushort DreamTowerStateNoti = 2627; // 0xa43 (21B / 0x15)

	public const ushort DreamTowerProgressPingNoti = 2628; // 0xa44 (0B)

	public const ushort DreamTowerMilestoneNoti = 2629; // 0xa45 (40B / 0x28)

	public const ushort DreamTowerResultUiNoti = 2630; // 0xa46 (152B / 0x98)

	public const ushort DreamTowerHpReportOp = 2281; // 0x8e9 (25B / 0x19)

	public const ushort DreamTowerTownSyncOp = 2282; // 0x8ea (0B)

	public const ushort DreamTowerScoreSubmitOp = 2283; // 0x8eb (72B / 0x48)

	public const ulong AzureMainContentId = AzureMainCn115.StartContent; // 25 (0x19)

	public const byte NightmareWeeklyPartyMode = 35; // 0x23

	public const byte NightmareWeeklyPartyRoute = 78; // 0x4e

	public const ushort NightmareWeeklyDungeonInfo = 2694; // 0xa86 (4B)

	public const ushort NightmareWeeklyState = 2695; // 0xa87 (32B)

	public const int NightmareWeeklyStateLength = 32; // 0x20

	public const byte NightmareChallengePartyMode = 36; // 0x24

	public const byte NightmareChallengePartyRoute = 79; // 0x4f

	public const ushort NightmareChallengeInfo = 2698; // 0xa8a (24B)

	public const ushort NightmareChallengeState = 2699; // 0xa8b (44B)

	public const int NightmareChallengeStateLength = 44; // 0x2c

	public const ushort NightmareChallengeResult = 2700; // 0xa8c (24B)

	public const ushort NightmareChallengeRetryUi = 2701; // 0xa8d (1B)

	public const ushort NightmareChallengeRetry = 2316; // 0x90c

	public const byte TempleOfDeathPartyMode = 30; // 0x1e

	public const byte TempleOfDeathPartyRoute = 40; // 0x28

	public const ushort TempleOfDeathInfo = 2612; // 0xa34

	public const int TempleOfDeathInfoLength = 60; // 0x3c

	public const ushort TempleOfDeathMonsterGroup = 2613; // 0xa35

	public const ushort TempleOfDeathObjectInfo = 2614; // 0xa36

	public const int TempleOfDeathObjectInfoLength = 160; // 0xa0

	public const ushort TempleOfDeathCardInfo = 2615; // 0xa37

	public const int TempleOfDeathCardInfoLength = 44; // 0x2c

	public const ushort TempleOfDeathTimer = 2616; // 0xa38

	public const ushort TempleOfDeathSurvivalDetail = 2617; // 0xa39

	public const ushort TempleOfDeathCmdMove = 2268; // 0x8dc (REQUEST_PHASE_CLEAR)

	public const ushort TempleOfDeathCmdInteract = 2269; // 0x8dd (REQUEST_MONSTER_GROUP)

	public const ushort TempleOfDeathCmdAction = 2270; // 0x8de (REQUEST_SURVIVAL_SUPPORT)

	public const ushort TempleOfDeathCmdSupport = 2271; // 0x8df (REMOVE_DETAIL_OBJECT)

	public const byte MoonLakePartyMode = 27; // 0x1b

	public const byte MoonLakePartyRoute = 45; // 0x2d

	public const ushort MoonLakeInfo = 2622; // 0xa3e

	public const int MoonLakeInfoLength = 126; // 0x7e

	public const ushort MoonLakeFever = 2277; // 0x8e5

	public const ushort MoonLakeZermio = 2278; // 0x8e6

	public const byte ZodiacLibraryPartyMode = 41; // 0x29

	public const byte ZodiacLibraryPartyRoute = 87; // 0x57

	public const ushort ZodiacLibraryInfo = 2837; // 0xb15

	public const int ZodiacLibraryInfoLength = 77; // 0x4d

	public const ushort ZodiacLibraryGetBuff = 2392; // 0x958 ([GCTL GET BUFF], 5B: u8 uninit + i32 slot 0|1)

	public const ushort ZodiacLibrarySpawnMonster = 2372; // 0x944 ([SPAWN MONSTER], 14B: u8 uninit + u8 mode(0=req,1=ack) + u32 monsterId + i32 x + i32 y)

	public const byte AzureMainPartyMode = AzureMainCn115.PartyMode; // 31 (0x1f)

	public const byte AzureMainPartyRoute = AzureMainCn115.PartyRoute; // 41 (0x29)

	public const ushort AzureMainInfo = AzureMainCn115.Info; // 2621 (0xa3d)

	public const ushort AzureMainKraken = AzureMainCn115.Kraken; // 2275 (0x8e3)

	public const byte ApostatePartyMode = 42; // 0x2a

	public const byte ApostatePartyRoute = 88; // 0x58

	public const ushort ApostateInfo = 2838; // 0xb16

	public const int ApostateInfoLength = 195; // 0xc3

	public const int ApostateMaximumClearedRooms = 20;

	public const byte FinalTrialPartyMode = 43; // 0x2b

	public const byte FinalTrialPartyRoute = 92; // 0x5c

	public const ushort FinalTrialInfo = 2867; // 0xb33

	public const int FinalTrialInfoLength = 56; // 0x38

	public const ushort FinalTrialSelectTrial = 2422; // 0x976

	public const ushort FinalTrialEnterFloor = 2423; // 0x977

	public const ushort FinalTrialFloorAction = 2424; // 0x978

	public const byte MatchingNativeByte5 = 7;

	public const ushort MatchingModeValue = 7;

	public const int FinalTrialUnselectedGroup = 2;

	public static bool IsConquest115PartyMode(byte mode) =>
		mode is ApostatePartyMode or FinalTrialPartyMode or AzureMainPartyMode or ZodiacLibraryPartyMode
			or MoonLakePartyMode or TempleOfDeathPartyMode or NightmareWeeklyPartyMode or NightmareChallengePartyMode
			or EmberResistancePartyMode or WorldBossPartyMode;

	public static bool IsDreamTowerParty(byte mode, uint townId, uint selection) =>
		mode == DreamTowerPartyMode &&
		(townId == 208u || selection == 0u || (selection >= 100004196u && selection <= 100004205u));

	public static bool IsConquest115Party(byte mode, uint townId, uint selection) =>
		IsConquest115PartyMode(mode) || IsDreamTowerParty(mode, townId, selection);

	public static byte PartyRouteFor(byte mode) => mode switch
	{
		ApostatePartyMode => ApostatePartyRoute,
		FinalTrialPartyMode => FinalTrialPartyRoute,
		AzureMainPartyMode => AzureMainPartyRoute,
		ZodiacLibraryPartyMode => ZodiacLibraryPartyRoute,
		MoonLakePartyMode => MoonLakePartyRoute,
		TempleOfDeathPartyMode => TempleOfDeathPartyRoute,
		NightmareWeeklyPartyMode => NightmareWeeklyPartyRoute,
		NightmareChallengePartyMode => NightmareChallengePartyRoute,
		EmberResistancePartyMode => EmberResistancePartyRoute,
		WorldBossPartyMode => WorldBossPartyRoute,
		DreamTowerPartyMode => DreamTowerPartyRoute,
		_ => throw new ArgumentOutOfRangeException(nameof(mode))
	};

	public static ulong ParseStart(ReadOnlySpan<byte> body) => AzureMainCn115.ParseStart(body);

	public static byte[] StartReply(bool accepted, ushort error = 0, IReadOnlyList<uint>? actors = null) =>
		AzureMainCn115.StartReply(accepted, error, actors);

	public static byte[] EncodePartyCounters(IReadOnlyList<PartyCounter> counters)
	{
		if (counters.Count > 8)
		{
			throw new ArgumentException("Conquest party counters support at most 8 members", nameof(counters));
		}
		byte[] buffer = new byte[4 + counters.Count * 2];
		BinaryPrimitives.WriteUInt32LittleEndian(buffer, checked((uint)counters.Count));
		for (int i = 0; i < counters.Count; i++)
		{
			buffer[4 + i * 2] = counters[i].EntriesRemaining;
			buffer[5 + i * 2] = counters[i].RewardsRemaining;
		}
		return buffer;
	}

	public static byte[] EncodeEmberPartyCounters(IReadOnlyList<(byte Enabled, uint Multiplier)> counters)
	{
		// Verified against DNF.exe sub_1445755b0 (Route 98 vtable +0x158): u32 count + 5B/member [u8 enabled, u32 multiplier].
		if (counters.Count > 8)
		{
			throw new ArgumentException("Ember party counters support at most 8 members", nameof(counters));
		}
		byte[] buffer = new byte[4 + counters.Count * 5];
		BinaryPrimitives.WriteUInt32LittleEndian(buffer, checked((uint)counters.Count));
		for (int i = 0; i < counters.Count; i++)
		{
			int off = 4 + i * 5;
			buffer[off] = counters[i].Enabled;
			BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(off + 1), counters[i].Multiplier);
		}
		return buffer;
	}

	public static byte[] EncodeApostateInfo(ApostateSnapshot value)
	{
		if (value.ClearedRooms.Count > ApostateMaximumClearedRooms ||
			value.ClearedRooms.Any(r => r.X < 0 || r.Y < 0 || r == new RoomCoord(0, 0)))
		{
			throw new ArgumentException("Invalid Castle of the Apostate cleared room list", nameof(value));
		}
		byte[] buffer = new byte[ApostateInfoLength];
		BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(0x00), value.Phase);
		BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(0x04), value.Outcome);
		BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(0x08), Math.Max(0, value.RemainingSeconds));
		BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(0x0c), 0);
		BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(0x10), value.Field9C);
		BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(0x14), value.Field98);
		BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(0x18), value.RemainingCoins);
		BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(0x1a), value.CoinsUsed);
		BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(0x1c), value.KeyGauge);
		BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(0x1e), value.BuffPattern);
		buffer[0x22] = value.HiddenNamedAlive ? (byte)1 : (byte)0;
		for (int i = 0; i < value.ClearedRooms.Count; i++)
		{
			BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(0x23 + i * 8), value.ClearedRooms[i].X);
			BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(0x27 + i * 8), value.ClearedRooms[i].Y);
		}
		for (int i = value.ClearedRooms.Count; i < ApostateMaximumClearedRooms; i++)
		{
			BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(0x23 + i * 8), 0);
			BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(0x27 + i * 8), 2);
		}
		return buffer;
	}

	public static byte[] EncodeFinalTrialInfo(FinalTrialSnapshot value)
	{
		byte[] buffer = new byte[FinalTrialInfoLength];
		BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(0x00), value.Phase);
		BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(0x04), value.Outcome);
		BinaryPrimitives.WriteInt64LittleEndian(buffer.AsSpan(0x08), Math.Max(0L, value.DeadlineEpochSeconds));
		BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(0x10), value.ClearedFloors);
		BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(0x14), 0);
		BinaryPrimitives.WriteInt64LittleEndian(buffer.AsSpan(0x18), 0L);
		BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(0x20), Math.Max(0, value.RemainingCoins));
		BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(0x24), value.RotationIndex);
		BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(0x28), value.NormalTrialIndex);
		BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(0x2c), value.SpecialTrialIndex);
		BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(0x30), value.SelectedTrialGroup);
		BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(0x34), value.SelectedTrialIndex);
		return buffer;
	}

	public static FinalTrialSelectionRequest ParseFinalTrialSelectTrial(ReadOnlySpan<byte> body)
	{
		if (body.Length < 9 || body.Length > 32)
		{
			throw new InvalidDataException("Final Trial trial selection requires 9 bytes (or padded cipher block)");
		}
		int group = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(1));
		int index = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(5));
		return new FinalTrialSelectionRequest(group, index);
	}

	public static uint ParseFinalTrialFloorAction(ReadOnlySpan<byte> body)
	{
		if (body.Length < 5 || body.Length > 16)
		{
			throw new InvalidDataException("Final Trial floor action requires 5 bytes (or padded cipher block)");
		}
		return BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(1));
	}

	public static byte[] EncodeFinalTrialReply(bool accepted, ushort error = 0)
	{
		byte[] buffer = new byte[3];
		buffer[0] = accepted ? (byte)1 : (byte)0;
		BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(1), accepted ? (ushort)0 : error);
		return buffer;
	}

	public static byte[] EncodeZodiacLibraryInfo(ZodiacLibrarySnapshot value)
	{
		// Exact 0x4d (77-byte) wire layout verified against DNF(1).exe sub_1450bbd00 (N2837 / 0xb15).
		byte[] buffer = new byte[ZodiacLibraryInfoLength];
		BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(0x00), value.Phase);
		BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(0x04), value.Outcome);
		BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(0x08), Math.Max(0, value.RemainingSeconds));
		BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(0x0c), Math.Max(0, value.RemainingCoins));
		BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(0x10), Math.Max(0, value.CoinsUsed));
		BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0x14), value.BossDeadlineEpoch);
		buffer[0x18] = value.SavePoint;
		BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0x19), value.MemoryBuff0);
		BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0x1d), value.MemoryBuff1);
		BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0x21), value.NamedKillBuff0);
		BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0x25), value.NamedKillBuff1);
		buffer[0x29] = value.MemoryBuff0Active ? (byte)1 : (byte)0;
		buffer[0x2a] = value.MemoryBuff1Active ? (byte)1 : (byte)0;
		buffer[0x2b] = value.NamedKillBuff0Active ? (byte)1 : (byte)0;
		buffer[0x2c] = value.NamedKillBuff1Active ? (byte)1 : (byte)0;
		BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0x2d), value.Named0MonsterId);
		BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0x31), value.Named1MonsterId);
		BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0x35), value.Named2MonsterId);
		buffer[0x39] = value.Named0Killed ? (byte)1 : (byte)0;
		buffer[0x3a] = value.Named1Killed ? (byte)1 : (byte)0;
		buffer[0x3b] = value.Named2Killed ? (byte)1 : (byte)0;
		BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0x3c), value.Field3C);
		BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0x40), value.Field40);
		buffer[0x44] = value.Field44;
		BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0x45), value.RushGauge);
		BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0x49), value.RushAlert);
		return buffer;
	}

	public static int ParseZodiacLibraryGetBuff(ReadOnlySpan<byte> body)
	{
		// Verified against DNF(1).exe sub_1450b9c80: 5 bytes [u8 uninit stack slot][i32 LE buffSlot (0 or 1)],
		// encrypted in a 16-byte cipher block (2392 % 14 == 12). Byte 0 MUST be ignored.
		if (body.Length < 5 || body.Length > 32)
		{
			throw new InvalidDataException("Zodiac Library buff acquire requires 5 bytes (or padded cipher block)");
		}
		int slot = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(1));
		if (slot != 0 && slot != 1)
		{
			throw new InvalidDataException($"Invalid Zodiac Library memory buff slot {slot}");
		}
		return slot;
	}

	public static ZodiacLibrarySpawnRequest ParseZodiacLibrarySpawnMonster(ReadOnlySpan<byte> body)
	{
		// Verified against DNF(1).exe 0x142b74e00 ([SPAWN MONSTER] sender, mode=0) and
		// 0x1450bcbd0 (GrandConstellationTurtleLibrary summon confirm sender, mode=1):
		// 14 bytes [u8 uninit stack pad][u8 mode][u32 LE monsterId][i32 LE x][i32 LE y],
		// padded to 8-byte cipher block (2372 % 14 == 6 -> 16B). Byte 0 MUST be ignored.
		if (body.Length < 14 || body.Length > 32)
		{
			throw new InvalidDataException("Zodiac Library spawn monster requires 14 bytes (or padded cipher block)");
		}
		byte mode = body[1];
		uint monsterId = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(2));
		int x = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(6));
		int y = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(10));
		if (mode > 1 || monsterId == 0)
		{
			throw new InvalidDataException($"Invalid Zodiac Library spawn request mode={mode} monster={monsterId}");
		}
		return new ZodiacLibrarySpawnRequest(mode, monsterId, x, y);
	}

	public static byte[] EncodeMoonLakeInfo(MoonLakeSnapshot value)
	{
		// Exact 0x7e (126-byte) wire layout verified against DNF(1).exe sub_1460854a0 + FUN_14608f8e0 (N2622 / 0xa3e).
		byte[] buffer = new byte[MoonLakeInfoLength];
		BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(0x00), value.Phase);
		BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(0x04), value.Outcome);
		BinaryPrimitives.WriteInt64LittleEndian(buffer.AsSpan(0x08), Math.Max(0L, value.DeadlineEpochSeconds));
		buffer[0x10] = value.CoinsUsed;
		BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0x1d), value.Floor);
		BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(0x21), value.GatekeeperPos.X);
		BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(0x25), value.GatekeeperPos.Y);
		for (int i = 0; i < 4; i++)
		{
			int offset = 0x29 + i * 9;
			MoonLakeNamedState slot = i < value.NamedStates.Count
				? value.NamedStates[i]
				: new MoonLakeNamedState(-1, -1, -1);
			BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(offset), slot.X);
			BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(offset + 4), slot.Y);
			buffer[offset + 8] = unchecked((byte)slot.State);
		}
		BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(0x61), value.ZermioPos.X);
		BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(0x65), value.ZermioPos.Y);
		buffer[0x69] = value.ZermioKilled ? (byte)1 : (byte)0;
		BinaryPrimitives.WriteUInt64LittleEndian(buffer.AsSpan(0x6a), value.ZermioHp);
		BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0x72), value.TroopScore);
		BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0x76), value.FeverScore);
		return buffer;
	}

	public static byte[] EncodeMoonLakeFeverReply(bool accepted, uint feverScore = 0)
	{
		// Verified against DNF(1).exe sub_1460853a0 (S2C 1, 0x8e5): [ok:u8] + when ok=1 [score:u32].
		if (!accepted)
		{
			return [0];
		}
		byte[] buffer = new byte[5];
		buffer[0] = 1;
		BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(1), feverScore);
		return buffer;
	}

	public static MoonLakeZermioReport ParseMoonLakeZermio(ReadOnlySpan<byte> body)
	{
		// Verified against DNF(1).exe FUN_146085600 (C2278 / 0x8e6): 13 bytes [flag:u8, hp:u64, param:u32].
		if (body.Length < 13 || body.Length > 32)
		{
			throw new InvalidDataException("Moon Lake Zermio report requires 13 bytes (or padded cipher block)");
		}
		return new MoonLakeZermioReport(
			body[0],
			BinaryPrimitives.ReadUInt64LittleEndian(body.Slice(1)),
			BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(9)));
	}

	public static byte[] EncodeTempleOfDeathInfo(TempleOfDeathSnapshot value)
	{
		// Exact 0x3c (60-byte) wire layout verified against DNF(1).exe sub_1470cb530 (N2612 / 0xa34).
		// Note: 0x23 is MaxCoins (i16) and 0x25 is CoinsUsed (i16); client renders MaxCoins - CoinsUsed.
		// 0x28 is MoraleLevel (u32, init 4) and 0x2c is MoraleExp (u32, 0..99).
		byte[] buffer = new byte[TempleOfDeathInfoLength];
		BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(0x00), value.Phase);
		BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(0x04), value.Outcome);
		BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0x08), value.CurrentDungeonPhase);
		BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0x0c), value.DeadlineEpochSeconds);
		BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0x10), 0u);
		BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0x14), value.SubTimerDeadlineEpoch);
		BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0x18), value.VeroroState);
		for (int i = 0; i < 7 && i < value.MajorMonsterKilled.Length; i++)
		{
			buffer[0x1c + i] = value.MajorMonsterKilled[i];
		}
		BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan(0x23), value.MaxCoins);
		BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan(0x25), value.CoinsUsed);
		buffer[0x27] = value.ModeFlag;
		BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0x28), value.MoraleLevel);
		BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0x2c), value.MoraleExp);
		BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0x30), value.Stage0State);
		BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0x34), value.Stage1State);
		BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0x38), value.Stage2State);
		return buffer;
	}

	public static TempleOfDeathMonsterGroupRequest ParseTempleOfDeathMonsterGroupRequest(ReadOnlySpan<byte> body)
	{
		// Verified against DNF(1).exe FUN_1470d0f00 (C2269 / 0x8dd): 17B [u8, u32 mapId, i32 groupIndex, i32 x, i32 y].
		if (body.Length < 17 || body.Length > 32)
		{
			throw new InvalidDataException("Temple of Death monster group request requires 17 bytes (or padded cipher block)");
		}
		return new TempleOfDeathMonsterGroupRequest(
			BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(1)),
			BinaryPrimitives.ReadInt32LittleEndian(body.Slice(5)),
			BinaryPrimitives.ReadInt32LittleEndian(body.Slice(9)),
			BinaryPrimitives.ReadInt32LittleEndian(body.Slice(13)));
	}

	public static byte[] EncodeTempleOfDeathInteractReply(uint mapId, int groupIndex, int x, int y)
	{
		// Verified against DNF(1).exe sub_1470c1610 (S2C 1, 0x8dd): [ok:u8, err:i32, mapId:u32, groupIndex:i32, x:i32, y:i32].
		byte[] buffer = new byte[21];
		buffer[0] = 1;
		BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(5), mapId);
		BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(9), groupIndex);
		BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(13), x);
		BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(17), y);
		return buffer;
	}

	public static int ParseTempleOfDeathSurvivalSupportRequest(ReadOnlySpan<byte> body)
	{
		// Verified against DNF(1).exe FUN_1470d07f0 / FUN_1470d0b50 (C2270 / 0x8de): 5B [u8, i32 interactiveObjType].
		if (body.Length < 5 || body.Length > 32)
		{
			throw new InvalidDataException("Temple of Death survival support request requires 5 bytes (or padded cipher block)");
		}
		return BinaryPrimitives.ReadInt32LittleEndian(body.Slice(1));
	}

	public static byte[] EncodeTempleOfDeathMonsterGroup(int x, int y, IReadOnlyList<TempleOfDeathMonsterGroupEntry> groups)
	{
		// Verified against DNF(1).exe sub_1470cbfe0 (N2613 / 0xa35): [u32 x, u32 y, i32 groupCount, (i32 groupIndex, i32 mobCount, u32[mobCount])...].
		int totalBytes = 12;
		foreach (TempleOfDeathMonsterGroupEntry g in groups)
		{
			totalBytes += 8 + g.Monsters.Count * 4;
		}
		byte[] buffer = new byte[totalBytes];
		int pos = 0;
		BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(pos), x);
		pos += 4;
		BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(pos), y);
		pos += 4;
		BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(pos), groups.Count);
		pos += 4;
		foreach (TempleOfDeathMonsterGroupEntry g in groups)
		{
			BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(pos), g.GroupIndex);
			pos += 4;
			BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(pos), g.Monsters.Count);
			pos += 4;
			for (int i = 0; i < g.Monsters.Count; i++)
			{
				BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(pos), g.Monsters[i]);
				pos += 4;
			}
		}
		return buffer;
	}

	public static byte[] EncodeTempleOfDeathObjectInfo(
		IReadOnlyList<TempleOfDeathObjectSlot> bossSlots,
		IReadOnlyList<TempleOfDeathObjectSlot> normalSupportSlots,
		IReadOnlyList<TempleOfDeathObjectSlot> bonusSupportSlots)
	{
		// Exact 0xa0 (160B) layout verified against DNF(1).exe sub_1470cc850 (N2614 / 0xa36):
		// 0x00..0x4f: 5 boss/interactive slots (16B each: i32 x, i32 y, i32 type, i32 state)
		// 0x50..0x7f: 3 normal survival support slots (16B each)
		// 0x80..0x9f: 2 Veroro/Cenir bonus survival support slots (16B each)
		byte[] buffer = new byte[TempleOfDeathObjectInfoLength];
		static void WriteSlot(Span<byte> dst, TempleOfDeathObjectSlot slot)
		{
			BinaryPrimitives.WriteInt32LittleEndian(dst.Slice(0), slot.X);
			BinaryPrimitives.WriteInt32LittleEndian(dst.Slice(4), slot.Y);
			BinaryPrimitives.WriteInt32LittleEndian(dst.Slice(8), slot.InteractiveType);
			BinaryPrimitives.WriteInt32LittleEndian(dst.Slice(12), slot.State);
		}
		TempleOfDeathObjectSlot emptyBoss = new(-1, -1, 0, 0);
		TempleOfDeathObjectSlot emptySupport = new(-1, -1, 0, 1);
		for (int i = 0; i < 5; i++)
		{
			WriteSlot(buffer.AsSpan(i * 16, 16), i < bossSlots.Count ? bossSlots[i] : emptyBoss);
		}
		for (int i = 0; i < 3; i++)
		{
			WriteSlot(buffer.AsSpan(0x50 + i * 16, 16), i < normalSupportSlots.Count ? normalSupportSlots[i] : emptySupport);
		}
		for (int i = 0; i < 2; i++)
		{
			WriteSlot(buffer.AsSpan(0x80 + i * 16, 16), i < bonusSupportSlots.Count ? bonusSupportSlots[i] : emptySupport);
		}
		return buffer;
	}

	public static byte[] EncodeTempleOfDeathCardInfo(TempleOfDeathCardSnapshot value)
	{
		// Exact 0x2c (44B) layout verified against DNF(1).exe sub_1470cb320 (N2615 / 0xa37):
		// 0x00: i32 action (0=init, 1=reveal/sub, 2=change)
		// 0x04..0x13: i32[4] mainEffects (-1 if none)
		// 0x14..0x17: u8[4] mainActive
		// 0x18..0x27: i32[4] subEffects (-1 if none)
		// 0x28..0x2b: u8[4] subActive
		byte[] buffer = new byte[TempleOfDeathCardInfoLength];
		BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(0x00), value.Action);
		for (int i = 0; i < 4; i++)
		{
			int mainEff = i < value.MainEffects.Length ? value.MainEffects[i] : -1;
			BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(0x04 + i * 4), mainEff);
			buffer[0x14 + i] = i < value.MainActive.Length && value.MainActive[i] ? (byte)1 : (byte)0;
			int subEff = i < value.SubEffects.Length ? value.SubEffects[i] : -1;
			BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(0x18 + i * 4), subEff);
			buffer[0x28 + i] = i < value.SubActive.Length && value.SubActive[i] ? (byte)1 : (byte)0;
		}
		return buffer;
	}

	public static byte[] EncodeTempleOfDeathVeroroTime(int elapsedSeconds)
	{
		// Exact 4B layout verified against DNF(1).exe sub_1470c1810 (N2616 / 0xa38).
		byte[] buffer = new byte[4];
		BinaryPrimitives.WriteInt32LittleEndian(buffer, Math.Max(0, elapsedSeconds));
		return buffer;
	}

	public static byte[] EncodeTempleOfDeathSurvivalDetailObjects(IReadOnlyList<TempleOfDeathDetailObject> items)
	{
		// Exact layout verified against DNF(1).exe sub_1470cdd70 (N2617 / 0xa39): [u32 count, (i16 x, i16 y, i32 objId, i32 type)...].
		byte[] buffer = new byte[4 + items.Count * 12];
		BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0), checked((uint)items.Count));
		for (int i = 0; i < items.Count; i++)
		{
			int off = 4 + i * 12;
			BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan(off), items[i].X);
			BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan(off + 2), items[i].Y);
			BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(off + 4), items[i].ObjectId);
			BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(off + 8), items[i].InteractiveType);
		}
		return buffer;
	}

	public static byte[] EncodeTempleOfDeathSupportReply(int id, short x, short y)
	{
		// Verified against DNF(1).exe sub_1470c1580 (S2C 1, 0x8df): [ok:u8] + 0x0c (12B) [u32, i32, i16, i16].
		byte[] buffer = new byte[13];
		buffer[0] = 1;
		BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(1), 0u);
		BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(5), id);
		BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan(9), x);
		BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan(11), y);
		return buffer;
	}

	public static byte[] EncodeNightmareWeeklyDungeon(uint rotationIndex)
	{
		// Exact 4-byte wire layout verified against DNF(1).exe sub_1473a2880 (N2694 / 0xa86).
		byte[] buffer = new byte[4];
		BinaryPrimitives.WriteUInt32LittleEndian(buffer, rotationIndex);
		return buffer;
	}

	public static byte[] EncodeNightmareWeeklyState(NightmareWeeklyStateSnapshot value)
	{
		// Exact 0x20 (32-byte) wire layout verified against DNF(1).exe sub_1473a2900 (N2695 / 0xa87).
		byte[] buffer = new byte[NightmareWeeklyStateLength];
		BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(0x00), value.Phase);
		BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0x04), value.Outcome);
		BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(0x08), Math.Max(0, value.RemainingTimeMs));
		BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0x0c), 0u);
		BinaryPrimitives.WriteUInt64LittleEndian(buffer.AsSpan(0x10), 0uL);
		BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0x18), value.RemainingCoins);
		BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0x1c), value.MaxCoins);
		return buffer;
	}

	// N2399: 仅一条动态名望记录；两个挑战窗口都按第一个副本的键读取五档门槛。
	public static byte[] EncodeNightmareChallengeFame(int requiredFame)
	{
		ArgumentOutOfRangeException.ThrowIfNegativeOrZero(requiredFame);
		byte[] body = new byte[28];
		BinaryPrimitives.WriteInt32LittleEndian(body, 1);
		BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(4), 100004530);
		for (int i = 8; i < body.Length; i += 4)
			BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(i), requiredFame);
		return body;
	}

	public static byte[] EncodeNightmareChallengeScore(NightmareChallengeScoreSnapshot value)
	{
		// Exact 0x18 (24-byte) wire layout verified against DNF(1).exe sub_1473a26e0 (N2698 / 0xa8a) & sub_1473a2800 (N2700 / 0xa8c).
		byte[] buffer = new byte[24];
		BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0x00), value.SlotIndex);
		BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(0x04), value.KillScore);
		BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(0x08), value.TimePenalty);
		BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(0x0c), value.HitPenalty);
		BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(0x10), value.PotionPenalty);
		BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(0x14), value.DiePenalty);
		return buffer;
	}

	public static byte[] EncodeNightmareChallengeState(NightmareChallengeStateSnapshot value)
	{
		// Exact 0x2c (44-byte) wire layout verified against DNF(1).exe sub_1473a7010 (N2699 / 0xa8b).
		byte[] buffer = new byte[NightmareChallengeStateLength];
		BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(0x00), value.Phase);
		BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0x04), value.Outcome);
		BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(0x08), Math.Max(0, value.RemainingTimeMs));
		BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(0x1c), value.DiePenaltyTotal);
		return buffer;
	}

	public static byte[] EncodeNightmareChallengeRetryUi(bool enabled) => [enabled ? (byte)1 : (byte)0];

	public static byte[] EncodeEmberState(EmberStateSnapshot value)
	{
		// Exact 0x84 (132-byte) wire layout verified against DNF(1).exe sub_144571bc0 + sub_144575170 (N2953 / 0xb89).
		byte[] buffer = new byte[EmberStateLength];
		BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(0x00), value.Phase);
		BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0x04), value.Outcome);
		for (int i = 0; i < 6 && i < value.RouteDungeons.Length; i++)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0x08 + i * 4), value.RouteDungeons[i]);
		}
		BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(0x20), value.BonusDungeonId);
		BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(0x24), value.CurrentStageIndex);
		for (int m = 0; m < 4; m++)
		{
			int baseOff = 0x28 + m * 16;
			BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(baseOff), -1);
			for (int s = 0; s < 6; s++)
			{
				short card = m < value.SelectedCards.GetLength(0) && s < value.SelectedCards.GetLength(1)
					? value.SelectedCards[m, s]
					: (short)-1;
				BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan(baseOff + 4 + s * 2), card);
			}
		}
		for (int m = 0; m < 4; m++)
		{
			int candOff = 0x68 + m * 6;
			for (int k = 0; k < 3; k++)
			{
				short card = m < value.CandidateCards.GetLength(0) && k < value.CandidateCards.GetLength(1)
					? value.CandidateCards[m, k]
					: (short)-1;
				BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan(candOff + k * 2), card);
			}
		}
		BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(0x80), value.CardUiCommand);
		return buffer;
	}

	public static byte[] EncodeEmberMultiplier(byte enabled, uint multiplier)
	{
		// Verified against DNF(1).exe sub_1445724d0 + sub_144572f00 (N2954 / 0xb8a): 5 bytes [u8 enabled, u32 multiplier].
		byte[] buffer = new byte[5];
		buffer[0] = enabled;
		BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(1), multiplier);
		return buffer;
	}

	public static byte[] EncodeEmberDamageMvp(ReadOnlySpan<ulong> damages)
	{
		// Verified against DNF(1).exe sub_144572350 (N2955 / 0xb8b): 32 bytes u64[4].
		byte[] buffer = new byte[32];
		for (int i = 0; i < 4 && i < damages.Length; i++)
		{
			BinaryPrimitives.WriteUInt64LittleEndian(buffer.AsSpan(i * 8), damages[i]);
		}
		return buffer;
	}

	public static byte[] EncodeEmberOption(byte a, byte b, byte c) => [a, b, c];

	public static EmberCardRequest ParseEmberCardRequest(ReadOnlySpan<byte> body)
	{
		// Verified against DNF(1).exe sub_144575a60/sub_144576000/sub_1445764a0 (C2471 / 0x9a7): 6 bytes [u8 action, u8 slot, i32 cardId].
		if (body.Length < 6 || body.Length > 32)
		{
			throw new InvalidDataException("Ember Resistance card action requires 6 bytes (or padded cipher block)");
		}
		return new EmberCardRequest(body[0], body[1], BinaryPrimitives.ReadInt32LittleEndian(body.Slice(2)));
	}

	public static long ParseEmberDamageReport(ReadOnlySpan<byte> body)
	{
		// Verified against DNF(1).exe sub_144576390 (C2472 / 0x9a8): 8 bytes [i64 stageDamageDiv1024].
		if (body.Length < 8 || body.Length > 32)
		{
			throw new InvalidDataException("Ember Resistance damage report requires 8 bytes (or padded cipher block)");
		}
		return BinaryPrimitives.ReadInt64LittleEndian(body);
	}

	public static byte[] EncodeWorldBossMode(uint mode)
	{
		// Verified against DNF(1).exe sub_147526740 (N2762 / 0xaca): 4B u32.
		byte[] buffer = new byte[4];
		BinaryPrimitives.WriteUInt32LittleEndian(buffer, mode);
		return buffer;
	}

	public static byte[] EncodeWorldBossGauge(uint normalRotation, long normalTotalDamage, uint activeRotation, long challengeTotalDamage)
	{
		// Verified against DNF(1).exe sub_147526560 (N2763 / 0xacb): 0x18 (24B) = 2x [u32 rot, i64 dmg].
		byte[] buffer = new byte[24];
		BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0x00), normalRotation);
		BinaryPrimitives.WriteInt64LittleEndian(buffer.AsSpan(0x04), Math.Max(0L, normalTotalDamage));
		BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0x0c), activeRotation);
		BinaryPrimitives.WriteInt64LittleEndian(buffer.AsSpan(0x10), Math.Max(0L, challengeTotalDamage));
		return buffer;
	}

	public static byte[] EncodeWorldBossState(WorldBossStateSnapshot value)
	{
		// Verified against DNF(1).exe sub_147526780 (N2764 / 0xacc): 0x14 (20B) [u32 phase, u32 outcome, i64 elapsedSec, u32 coinsUsed].
		byte[] buffer = new byte[20];
		BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0x00), value.Phase);
		BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0x04), value.Outcome);
		BinaryPrimitives.WriteInt64LittleEndian(buffer.AsSpan(0x08), value.ElapsedSeconds);
		BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0x10), value.CoinsUsed);
		return buffer;
	}

	public static byte[] EncodeWorldBossResultUi(ulong totalDamage, uint dungeonId, uint elapsedSec)
	{
		// Verified against DNF(1).exe sub_1475268d0 (N2766 / 0xace): 0x78 (120B) UI 0xf17, +0x70 = u64 totalDamage/score.
		byte[] buffer = new byte[120];
		BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0x00), dungeonId);
		BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0x04), elapsedSec);
		BinaryPrimitives.WriteUInt64LittleEndian(buffer.AsSpan(0x08), totalDamage);
		BinaryPrimitives.WriteUInt64LittleEndian(buffer.AsSpan(0x70), totalDamage);
		return buffer;
	}

	public static byte[] EncodeWorldBossTownInfo(uint modeValue, bool hasNormalReward = false, bool hasChallengeReward = false)
	{
		// Verified against DNF(1).exe sub_14752adc0 (N2767 / 0xacf): 0x1f6 (502B).
		// 3 groups x 2 entries x 0x52B (492B) + 2x u32 (8B) + 2x u8 flags (2B) = 502B.
		byte[] buffer = new byte[502];
		for (int g = 0; g < 3; g++)
		{
			for (int slot = 0; slot < 2; slot++)
			{
				int off = (g * 2 + slot) * 0x52;
				buffer[off] = 0;
				BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(off + 1), uint.MaxValue);
				buffer[off + 5] = 0xff;
				BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(off + 7), modeValue);
			}
		}
		buffer[500] = hasNormalReward ? (byte)1 : (byte)0;
		buffer[501] = hasChallengeReward ? (byte)1 : (byte)0;
		return buffer;
	}

	public static byte[] EncodeWorldBossRecord(WorldBossRecordSnapshot value)
	{
		// Verified against DNF(1).exe sub_147526400 (N2768 / 0xad0): 0x26 (38B).
		byte[] buffer = new byte[38];
		BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(0x00), value.ModeFlag);
		BinaryPrimitives.WriteUInt64LittleEndian(buffer.AsSpan(0x04), value.BestDamage);
		BinaryPrimitives.WriteUInt64LittleEndian(buffer.AsSpan(0x0c), value.TotalDamage);
		BinaryPrimitives.WriteUInt64LittleEndian(buffer.AsSpan(0x14), value.ContributionScore);
		BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0x1c), value.Rank);
		BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0x20), value.TotalPlayers);
		buffer[0x24] = value.HasRecord ? (byte)1 : (byte)0;
		buffer[0x25] = value.HasRankReward ? (byte)1 : (byte)0;
		return buffer;
	}

	public static WorldBossDamageSync ParseWorldBossDamageSync(ReadOnlySpan<byte> body)
	{
		// Verified against DNF(1).exe sub_14752e390 (C2351 / 0x92f): 0x1d (29B) [u8 flag, u32 dgn, u64 cur, u64 total, ...].
		if (body.Length < 21 || body.Length > 48)
		{
			throw new InvalidDataException("World Boss damage sync requires at least 21 bytes");
		}
		return new WorldBossDamageSync(
			body[0],
			BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(1)),
			BinaryPrimitives.ReadUInt64LittleEndian(body.Slice(5)),
			BinaryPrimitives.ReadUInt64LittleEndian(body.Slice(13)));
	}

	public static ulong ParseWorldBossScoreSubmit(ReadOnlySpan<byte> body)
	{
		// Verified against DNF(1).exe sub_147529970 (C2350 / 0x92e): 0x38 (56B).
		if (body.Length < 8 || body.Length > 80)
		{
			throw new InvalidDataException("World Boss score submit requires 56 bytes (or padded cipher block)");
		}
		return BinaryPrimitives.ReadUInt64LittleEndian(body);
	}

	public static uint ParseWorldBossModeSelect(ReadOnlySpan<byte> body)
	{
		// Verified against DNF(1).exe sub_14752d0d0 (C2353 / 0x931): 4B u32 mode.
		if (body.Length < 4 || body.Length > 16)
		{
			throw new InvalidDataException("World Boss mode select requires 4 bytes");
		}
		return BinaryPrimitives.ReadUInt32LittleEndian(body);
	}

	public static byte[] EncodeDreamTowerTownInfo(DreamTowerTownSnapshot value)
	{
		// Verified against DNF(1).exe sub_145d56870 (N2626 / 0xa42): 0x117 (279B).
		// [u64 seasonScore, u32 currentFloor, 15 x 13B (u8 cleared, u32 progressScaled, i64 score), 8 x 9B (u8 flag, i32 charId, u32 data)].
		byte[] buffer = new byte[279];
		BinaryPrimitives.WriteUInt64LittleEndian(buffer.AsSpan(0x00), value.SeasonScore);
		BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0x08), Math.Max(1u, value.CurrentFloor));
		for (int i = 0; i < 15; i++)
		{
			int off = 0x0c + i * 13;
			if (i < value.Floors.Length)
			{
				DreamTowerFloorRecord f = value.Floors[i];
				buffer[off] = f.Cleared ? (byte)1 : (byte)0;
				BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(off + 1), Math.Min(10000u, f.ProgressScaled));
				BinaryPrimitives.WriteInt64LittleEndian(buffer.AsSpan(off + 5), Math.Max(0L, f.Score));
			}
		}
		for (int i = 0; i < 8; i++)
		{
			int off = 0xcf + i * 9;
			buffer[off] = 0;
			BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(off + 1), -1);
			BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(off + 5), 0u);
		}
		return buffer;
	}

	public static byte[] EncodeDreamTowerState(DreamTowerStateSnapshot value)
	{
		// Verified against DNF(1).exe sub_145d53a10 (N2627 / 0xa43): 0x15 (21B).
		byte[] buffer = new byte[21];
		BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(0x00), value.Phase);
		BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0x04), value.Outcome);
		buffer[0x08] = value.Flag;
		BinaryPrimitives.WriteInt64LittleEndian(buffer.AsSpan(0x09), value.ElapsedSeconds);
		BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0x11), value.CoinsUsed);
		return buffer;
	}

	public static byte[] EncodeDreamTowerMilestones(int unlockedCount)
	{
		// Verified against DNF(1).exe sub_145d57100 (N2629 / 0xa45): 0x28 (40B) u32[10], 0xffffffff = locked.
		byte[] buffer = new byte[40];
		int count = Math.Clamp(unlockedCount, 0, 10);
		for (int i = 0; i < 10; i++)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(i * 4), i < count ? (uint)i : uint.MaxValue);
		}
		return buffer;
	}

	public static byte[] EncodeDreamTowerResultUi(ulong totalScore, uint floorLevel, uint elapsedSec)
	{
		// Verified against DNF(1).exe sub_145d53b80 (N2630 / 0xa46): 0x98 (152B), +0x90 = u64 totalScore.
		byte[] buffer = new byte[152];
		BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0x00), floorLevel);
		BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0x04), elapsedSec);
		BinaryPrimitives.WriteUInt64LittleEndian(buffer.AsSpan(0x90), totalScore);
		return buffer;
	}

	public static DreamTowerHpReport ParseDreamTowerHpReport(ReadOnlySpan<byte> body)
	{
		// Verified against DNF(1).exe sub_145d57d10 / sub_145d58940 (C2281 / 0x8e9): 0x19 (25B).
		if (body.Length < 25 || body.Length > 48)
		{
			throw new InvalidDataException("Dream Tower HP report requires 25 bytes");
		}
		return new DreamTowerHpReport(
			body[0],
			BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(1)),
			BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(5)),
			BinaryPrimitives.ReadInt64LittleEndian(body.Slice(9)),
			BinaryPrimitives.ReadInt64LittleEndian(body.Slice(17)));
	}
}
