using System;
using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;

namespace DNF115CN.Protocol.Game;

// C81 / S81 (ENUM_CMDPACKET_RESET_ITEM_ATTR, 0x51).
// Wire layout verified against live CN115 client DNF(1).exe v56.2.17.0:
//   C2S: 0x14330F59A / 0x147289DFD / 0x146ED5EAD (15B body padded to 16B)
//   S2C: 0x144FAF120..0x144FAFA2D (RegCoreCmd 0x51 at 0x144FC0C0B)
//   Quality seed math: 0x1430BEB40 + 0x147F05AB0 + 0x14921A620 (glibc rand_r)
public static class EquipmentQualityCn115
{
	public const ushort OpCode = 81;

	public const uint MaxSuperiorQualitySeed = 999_999_998u;

	public const uint FixedPercentSeedBase = 999_999_893u;

	public const uint MaxRandomQualitySeed = 999_999_800u;

	public const ushort ResultKeepWindow = 1;

	public const ushort ResultCloseWithMessage = 2;

	public const ushort ErrorInvalidTarget = 17;

	public const ushort ErrorLockedOrSealed = 18;

	public const ushort ErrorGeneral = 19;

	public const ushort ErrorInsufficientMaterial = 22;

	public sealed record Request(
		short TargetSlot,
		uint TargetItem,
		byte TargetSpace,
		short BoxSlot,
		byte Mode,
		byte UseVault,
		uint BoxItem);

	public static Request Parse(ReadOnlySpan<byte> body)
	{
		if (body.Length != 16 || body[15] != 0)
		{
			throw new InvalidDataException($"Unsupported C81 quality-reset request length or suffix (len={body.Length})");
		}
		short targetSlot = BinaryPrimitives.ReadInt16LittleEndian(body);
		uint targetItem = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(2));
		byte targetSpace = body[6];
		short boxSlot = BinaryPrimitives.ReadInt16LittleEndian(body.Slice(7));
		byte mode = body[9];
		byte useVault = body[10];
		uint boxItem = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(11));
		if (targetSlot < 0 || targetItem is 0 or uint.MaxValue || targetSpace is not (0 or 3 or 7) || boxSlot < 0 || mode > 1)
		{
			throw new InvalidDataException($"Invalid C81 quality-reset parameters target=({targetSpace},{targetSlot},{targetItem}) box=({boxSlot},{boxItem}) mode={mode}");
		}
		if (mode == 0 && boxSlot == 0 && useVault == 0)
		{
			throw new InvalidDataException("C81 bag mode requires a non-zero kaleido box slot");
		}
		return new Request(targetSlot, targetItem, targetSpace, boxSlot, mode, useVault, boxItem);
	}

	public static byte[] Success(ushort boxSlot, uint remainingBoxCount, ushort resultType = ResultKeepWindow, ReadOnlySpan<byte> trailer = default)
	{
		byte[] result = new byte[16];
		result[0] = 1;
		BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(1), boxSlot);
		BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(3), remainingBoxCount);
		BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(7), resultType);
		if (trailer.Length == 5)
		{
			trailer.CopyTo(result.AsSpan(9));
		}
		return result;
	}

	public static byte[] Failure(ushort reason = ErrorGeneral)
	{
		byte[] result = new byte[16];
		result[0] = 0;
		BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(1), reason);
		return result;
	}

	public static uint ReadSeed(ReadOnlySpan<byte> core)
	{
		if (core.Length != 212)
		{
			throw new InvalidDataException("Invalid equipment core");
		}
		return BinaryPrimitives.ReadUInt32LittleEndian(core.Slice(6));
	}

	public static byte[] ApplySeed(ReadOnlySpan<byte> core, uint seed)
	{
		if (core.Length != 212)
		{
			throw new InvalidDataException("Invalid equipment core");
		}
		byte[] next = core.ToArray();
		BinaryPrimitives.WriteUInt32LittleEndian(next.AsSpan(6), seed);
		return next;
	}

	// Bit-exact match with client 0x14921A620 (glibc rand_r).
	public static uint RandR(ref uint seed)
	{
		seed = unchecked(seed * 1103515245u + 12345u);
		uint result = (seed >> 16) & 0x7FFu;
		seed = unchecked(seed * 1103515245u + 12345u);
		result = (result << 10) ^ ((seed >> 16) & 0x3FFu);
		seed = unchecked(seed * 1103515245u + 12345u);
		result = (result << 10) ^ ((seed >> 16) & 0x3FFu);
		return result & 0x7FFFFFFFu;
	}

	// Matches client 0x1430BEB40 and 0x147F05AB0.
	public static int QualityPercent(uint seed)
	{
		switch (seed)
		{
		case 999_999_998u:
			return 100;
		case 999_999_995u:
			return 95;
		case 999_999_999u:
			return 79;
		case 999_999_996u:
			return 59;
		case 999_999_993u:
			return 39;
		}
		if (seed >= FixedPercentSeedBase + 1 && seed <= FixedPercentSeedBase + 99)
		{
			return (int)(seed - FixedPercentSeedBase);
		}
		uint s = seed;
		return (int)(RandR(ref s) % 100u);
	}

	public static int QualityGrade(uint seed)
	{
		int pct = QualityPercent(seed);
		if (pct < 20) return 0;
		if (pct < 40) return 1;
		if (pct < 60) return 2;
		if (pct < 80) return 3;
		return 4;
	}

	public static uint RollSeed(int minPercent, int maxPercent, uint previousSeed, Func<int, int>? draw = null)
	{
		int min = Math.Clamp(minPercent, 0, 100);
		int max = Math.Clamp(maxPercent, min, 100);
		if (min >= 100)
		{
			return MaxSuperiorQualitySeed;
		}
		draw ??= RandomNumberGenerator.GetInt32;
		int targetPercent = min == max ? min : min + draw(max - min + 1);
		if (targetPercent >= 100)
		{
			return MaxSuperiorQualitySeed;
		}
		int previousPercent = QualityPercent(previousSeed);
		if (min < max && targetPercent == previousPercent)
		{
			int retry = min + draw(max - min + 1);
			if (retry != previousPercent)
			{
				targetPercent = retry;
				if (targetPercent >= 100)
				{
					return MaxSuperiorQualitySeed;
				}
			}
		}
		for (int attempt = 0; attempt < 2048; attempt++)
		{
			uint candidate = (uint)(1 + draw((int)MaxRandomQualitySeed));
			if (candidate != previousSeed && QualityPercent(candidate) == targetPercent)
			{
				return candidate;
			}
		}
		if (targetPercent >= 1 && targetPercent <= 99)
		{
			uint fixedSeed = FixedPercentSeedBase + (uint)targetPercent;
			if (fixedSeed != previousSeed)
			{
				return fixedSeed;
			}
		}
		for (uint candidate = 1; candidate < 10000; candidate++)
		{
			if (candidate != previousSeed && QualityPercent(candidate) == targetPercent)
			{
				return candidate;
			}
		}
		return MaxSuperiorQualitySeed;
	}
}
