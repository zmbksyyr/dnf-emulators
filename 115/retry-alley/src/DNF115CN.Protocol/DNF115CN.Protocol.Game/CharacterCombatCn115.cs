using System;
using System.Buffers.Binary;

namespace DNF115CN.Protocol.Game;

public static class CharacterCombatCn115
{
	public const int Size = 87;

	public const int FieldCount = 19;

	private static readonly int[] Offsets = new int[19]
	{
		0, 4, 8, 10, 12, 14, 16, 18, 20, 22,
		62, 66, 68, 70, 74, 76, 78, 80, 82
	};

	public static byte[] Build(ReadOnlySpan<long> fields, ReadOnlySpan<byte> template)
	{
		if (fields.Length != 19 || template.Length != 87)
		{
			throw new ArgumentException("Invalid CN115 combat vector or template");
		}
		byte[] array = template.ToArray();
		for (int i = 0; i < fields.Length; i++)
		{
			Span<byte> destination = array.AsSpan(Offsets[i]);
			if (((uint)i <= 1u || i == 13) ? true : false)
			{
				BinaryPrimitives.WriteUInt32LittleEndian(destination, checked((uint)fields[i]));
				continue;
			}
			checked
			{
				if ((i == 10 || i == 18) ? true : false)
				{
					BinaryPrimitives.WriteInt32LittleEndian(destination, (int)fields[i]);
					continue;
				}
				bool flag;
				switch (i)
				{
				case 2:
				case 3:
				case 4:
				case 5:
				case 14:
				case 15:
					flag = true;
					break;
				default:
					flag = false;
					break;
				}
				if (flag)
				{
					BinaryPrimitives.WriteUInt16LittleEndian(destination, (ushort)fields[i]);
				}
				else
				{
					BinaryPrimitives.WriteInt16LittleEndian(destination, (short)fields[i]);
				}
			}
		}
		return array;
	}
}
