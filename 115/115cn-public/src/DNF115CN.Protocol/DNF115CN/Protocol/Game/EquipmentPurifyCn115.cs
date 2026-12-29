using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

// C204 / S204 (ENUM_CMDPACKET_PURIFY_ITEM, 0xCC).
// Wire layout verified against CN115 client DNF(1).exe v56.2.17.0:
//   C2S: 0x14331AFB0 (12B body padded to 16B under XTEA-LE 8B blocks)
//   S2C: 0x144FA31D0 (RegCoreCmd 0xCC at 0x144FC10F3; 12B success or 3B failure padded to 16B)
//   State encoding:
//     State[10] & 0x1F = Reinforcement (0..31)
//     State[19]        = AmplifyType (0=none, 1=体力, 2=精神, 3=力量, 4=智力, 0x80=unpurified/cursed)
//     State[20..21]    = AmplifyValue (u16 LE)
//     State[121..122]  = cleared by 0x1430E7E90(equip, 0, 0) on purify
//     State[175..184]  = cleared by 0x1430AA2A0(equip) on purify
public static class EquipmentPurifyCn115
{
	public const ushort OpCode = 204;

	public const byte UnpurifiedFlag = 0x80;

	public const ushort DefaultFailureCode = 19;

	public sealed record Request(short TargetSlot, uint TargetItem, short ScrollSlot, uint ScrollItem);

	public static Request Parse(ReadOnlySpan<byte> body)
	{
		if (body.Length != 16 && body.Length != 12)
		{
			throw new InvalidDataException($"Unsupported C204 purify request length {body.Length}");
		}
		if (body.Length == 16 && body.Slice(12).IndexOfAnyExcept((byte)0) >= 0)
		{
			throw new InvalidDataException("Unsupported C204 purify request extension: trailing bytes are not zero " + Convert.ToHexString(body.Slice(12)));
		}
		ushort targetSlot = BinaryPrimitives.ReadUInt16LittleEndian(body);
		uint targetItem = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(2));
		ushort scrollSlot = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(6));
		uint scrollItem = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(8));
		if (targetSlot > short.MaxValue
			|| scrollSlot == 0
			|| scrollSlot > short.MaxValue
			|| targetSlot == scrollSlot
			|| targetItem is 0 or uint.MaxValue
			|| scrollItem is 0 or uint.MaxValue)
		{
			throw new InvalidDataException($"Invalid C204 purify parameters target=({targetSlot},{targetItem}) scroll=({scrollSlot},{scrollItem})");
		}
		return new Request((short)targetSlot, targetItem, (short)scrollSlot, scrollItem);
	}

	public static bool IsUnpurified(byte amplifyType)
	{
		return (amplifyType & UnpurifiedFlag) != 0 || amplifyType > 4;
	}

	public static bool IsUnpurified(ReadOnlySpan<byte> core)
	{
		return IsUnpurified(EquipmentEnhancementCn115.Read(core).AmplifyType);
	}

	public static bool IsAmplified(byte amplifyType)
	{
		return amplifyType is >= 1 and <= 4;
	}

	public static byte[] ApplyPurifiedState(ReadOnlySpan<byte> core, byte amplifyOption, ushort amplifyValue, byte reinforcement = 0)
	{
		if (amplifyOption > 4 || reinforcement > 31)
		{
			throw new InvalidDataException("Invalid purified equipment amplification state");
		}
		EquipmentEnhancementCn115.State state = EquipmentEnhancementCn115.Read(core) with
		{
			Reinforcement = reinforcement,
			AmplifyType = amplifyOption,
			AmplifyValue = amplifyValue
		};
		byte[] next = EquipmentEnhancementCn115.Apply(core, state);
		next.AsSpan(121, 2).Clear();
		next.AsSpan(175, 10).Clear();
		return next;
	}

	public static byte[] Success(short scrollSlot, uint scrollRemainingCount, short targetSlot, byte amplifyOption, ushort amplifyValue)
	{
		if (scrollSlot <= 0 || targetSlot < 0 || amplifyOption > 4)
		{
			throw new ArgumentException("Invalid C204 purify response fields");
		}
		byte[] result = new byte[16];
		result[0] = 1;
		BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(1), checked((ushort)scrollSlot));
		BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(3), scrollRemainingCount);
		BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(7), checked((ushort)targetSlot));
		result[9] = amplifyOption;
		BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(10), amplifyValue);
		return result;
	}

	public static byte[] Failure(ushort reason = DefaultFailureCode)
	{
		byte[] result = new byte[16];
		result[0] = 0;
		BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(1), reason);
		return result;
	}
}
