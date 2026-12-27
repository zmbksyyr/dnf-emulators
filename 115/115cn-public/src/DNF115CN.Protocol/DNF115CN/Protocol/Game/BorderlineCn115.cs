using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace DNF115CN.Protocol.Game;

/// <summary>
/// Borderline / Otherworld Boundary (异面边界, ch13, [borderline], type 95, dungeon 100003694).
/// Byte layouts verified against DNF(1).exe (56.2.17) and Script.pvf (contents/2024/theborderline/etc/theborderline.cos).
/// </summary>
public static class BorderlineCn115
{
	public const int ChannelType = 95; // 0x5f
	public const string ChannelTag = "[borderline]";
	public const uint TownId = 199u;
	public const uint RecruitingArea = 1u;
	public const uint WaitingArea = 2u;
	public const byte PartyMode = 20; // 0x14 (TheBorderlineManager FUN_14710ee80)
	public const int MainDungeonId = 100003694; // theborderline.dgn
	public const int RewardPreviewDungeonId = 100003898;
	public const byte MinimumLevel = 110;
	public const int ChannelUnlockQuest = 22599;
	public const int PartyJoinQuest = 22600;
	public const ushort FatigueCost = 30;
	public const int TimeLimitSeconds = 1800;
	public const int WeeklyEntries = 3;
	public const int WeeklyRewards = 2;
	public const uint SyncCategory = 23u; // 0x17
	public const uint SyncCostItem = 10344910u; // 500 per grade, refunded on reset to 0
	public const uint SyncCostPerGrade = 500u;
	public const int MaxSyncLevel = 4;

	public static readonly uint[] DifficultyFame = [21727u, 26467u, 27547u]; // Normal / Adventure / Hero

	public static readonly int[] MemoryPassiveIds =
	[
		109117556, 109117557, 109117558,
		109117559, 109117560, 109117561,
		109117562, 109117563, 109117564
	];

	// C2S Opcodes (Category 1) verified against DNF(1).exe
	public const ushort LeavePartyOp = 13;
	public const ushort AbandonOp = 1736; // 0x6c8 SEMIRAID_FAIL (0B)
	public const ushort StartOp = 2164; // 0x874 BORDERLINE_START (0B)
	public const ushort AcquireBenefitOp = 2165; // 0x875 BORDERLINE_ACQUIRE_BENEFIT (4B -> 8B)
	public const ushort SelectHigherBuffOp = 2166; // 0x876 SELECT_HIGHER_DUNGEON_BUFF (9B -> 16B)

	// S2C NOTIs (Category 0) verified against DNF(1).exe
	public const ushort InfoNoti = 2491; // 0x9bb BORDERLINE_INFO (44B)
	public const ushort DropPassiveInfoNoti = 2492; // 0x9bc BORDERLINE_DROP_PASSIVE_INFO (13B)
	public const ushort HigherDungeonBuffNoti = 2493; // 0x9bd BORDERLINE_HIGHER_DUNGEON_BUFF (8B)

	public static readonly ushort[] AllOps =
	[
		LeavePartyOp, AbandonOp, StartOp, AcquireBenefitOp, SelectHigherBuffOp
	];

	public sealed record SelectHigherBuffRequest(uint Category, int TargetSyncLevel);

	public static uint ParseAcquireBenefit(ReadOnlySpan<byte> body)
	{
		// Verified @ 0x142b6af84 (C2165): 4B -> 8B [0..3]=u32 passiveId.
		if (body.Length < 4)
		{
			throw new InvalidDataException("Borderline acquire-benefit requires 4 bytes");
		}
		return BinaryPrimitives.ReadUInt32LittleEndian(body);
	}

	public static SelectHigherBuffRequest ParseSelectHigherBuff(ReadOnlySpan<byte> body)
	{
		// Verified @ 0x147111960 (C2166): 9B -> 16B [0]=u8 0, [1..4]=u32 23, [5..8]=i32 targetSyncLevel (0..4).
		if (body.Length < 9)
		{
			throw new InvalidDataException("Borderline select-higher-buff requires 9 bytes");
		}
		uint category = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(1));
		int targetLevel = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(5));
		return new SelectHigherBuffRequest(category, targetLevel);
	}

	public static byte[] EncodeSelectHigherBuffRequest(int targetSyncLevel, uint category = SyncCategory)
	{
		byte[] buf = new byte[9];
		buf[0] = 0;
		BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(1), category);
		BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(5), targetSyncLevel);
		return buf;
	}

	public static byte[] EncodeInfo(
		int state,
		int reason,
		int elapsedOrParam,
		int routeId,
		int difficulty,
		int stage,
		short fieldA = 0,
		short fieldB = 0,
		ushort fieldC = 0,
		ushort fieldD = 0,
		IReadOnlyList<(ushort Id, byte State)>? slots = null)
	{
		// Verified @ 0x147110c50 (N2491 / 0x9bb, BORDERLINE_INFO): exact 44 bytes.
		byte[] buf = new byte[44];
		BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(0x00), state);
		BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(0x04), reason);
		BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(0x08), elapsedOrParam);
		BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(0x0C), routeId);
		BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(0x10), difficulty);
		BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(0x14), stage);
		BinaryPrimitives.WriteInt16LittleEndian(buf.AsSpan(0x18), fieldA);
		BinaryPrimitives.WriteInt16LittleEndian(buf.AsSpan(0x1A), fieldB);
		BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(0x1C), fieldC);
		BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(0x1E), fieldD);
		if (slots != null)
		{
			for (int i = 0; i < 4 && i < slots.Count; i++)
			{
				int off = 0x20 + i * 3;
				BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(off), slots[i].Id);
				buf[off + 2] = slots[i].State;
			}
		}
		return buf;
	}

	public static byte[] EncodeDropPassiveInfo(int passive0, int passive1, int passive2, byte flag = 0)
	{
		// Verified @ 0x14710db80 (N2492 / 0x9bc, BORDERLINE_DROP_PASSIVE_INFO): exact 13 bytes.
		byte[] buf = new byte[13];
		BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(0), passive0);
		BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(4), passive1);
		BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(8), passive2);
		buf[12] = flag;
		return buf;
	}

	public static byte[] EncodeHigherDungeonBuff(int currentSyncLevel, uint extra = 0u)
	{
		// Verified @ 0x14710dd40 (N2493 / 0x9bd, BORDERLINE_HIGHER_DUNGEON_BUFF): exact 8 bytes.
		byte[] buf = new byte[8];
		BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(0), Math.Clamp(currentSyncLevel, 0, MaxSyncLevel));
		BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(4), extra);
		return buf;
	}
}
