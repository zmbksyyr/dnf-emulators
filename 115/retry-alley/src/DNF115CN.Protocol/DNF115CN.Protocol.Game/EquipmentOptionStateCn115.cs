using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class EquipmentOptionStateCn115
{
	public const int TransferOffset = 166;

	public const int ExperienceOffset = 167;

	private static void Check(ReadOnlySpan<byte> core)
	{
		if (core.Length != 212)
		{
			throw new InvalidDataException("Invalid CN115 equipment core");
		}
	}

	public static ulong Experience(ReadOnlySpan<byte> core)
	{
		Check(core);
		return BinaryPrimitives.ReadUInt64LittleEndian(core.Slice(167));
	}

	public static byte TransferMask(ReadOnlySpan<byte> core)
	{
		Check(core);
		return core[166];
	}

	public static byte[] WithExperience(byte[] core, ulong experience)
	{
		Check(core);
		byte[] array = core.ToArray();
		BinaryPrimitives.WriteUInt64LittleEndian(array.AsSpan(167), experience);
		return array;
	}

	public static byte[] WithTransfer(byte[] core, byte index, ushort option, ulong experience)
	{
		if (index > 3 || option == 0)
		{
			throw new InvalidDataException("Invalid custom option transfer");
		}
		byte[] array = WithExperience(core, experience);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(154 + index * 2), option);
		array[166] = (byte)(1 << (int)index);
		return array;
	}
}
