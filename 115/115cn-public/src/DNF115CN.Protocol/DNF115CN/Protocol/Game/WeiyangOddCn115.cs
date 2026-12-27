using System;
using System.Collections.Generic;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class WeiyangOddCn115
{
	public sealed record Option(byte Id, int Value);

	public static Option[] Read(ReadOnlySpan<byte> core, bool real)
	{
		if (core.Length != 212)
		{
			throw new InvalidDataException("Expected complete odd instance");
		}
		Option[] array = new Option[4];
		for (int i = 0; i < 4; i++)
		{
			array[i] = new Option(core[128 + i], real ? ((int)(sbyte)core[132 + i]) : ((int)core[132 + i]));
		}
		return array;
	}

	public static byte[] WithOptions(ReadOnlySpan<byte> core, IReadOnlyList<Option> options, bool real)
	{
		if (core.Length != 212 || options.Count > 4)
		{
			throw new ArgumentException("Invalid odd instance/options");
		}
		byte[] array = core.ToArray();
		array.AsSpan(128, 8).Clear();
		for (int i = 0; i < options.Count; i++)
		{
			Option option = options[i];
			bool flag2;
			if (real)
			{
				int value = option.Value;
				bool flag = ((value < -128 || value > 127) ? true : false);
				flag2 = flag;
			}
			else
			{
				int value = option.Value;
				bool flag = ((value < 0 || value > 255) ? true : false);
				flag2 = flag;
			}
			if (flag2)
			{
				throw new ArgumentOutOfRangeException("options");
			}
			array[128 + i] = option.Id;
			array[132 + i] = (byte)option.Value;
		}
		return array;
	}
}
