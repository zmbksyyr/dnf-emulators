using System;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class EquipmentForgingCn115
{
	public const int LevelOffset = 87;

	public static byte Read(ReadOnlySpan<byte> core)
	{
		if (core.Length != 212)
		{
			throw new InvalidDataException("Invalid equipment core");
		}
		return core[87];
	}

	public static byte[] Apply(ReadOnlySpan<byte> core, byte level)
	{
		Read(core);
		if (level > 127)
		{
			throw new InvalidDataException("Invalid forging level encoding");
		}
		byte[] array = core.ToArray();
		array[87] = level;
		return array;
	}
}
