using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class PersonalStorageUpgradeCn115
{
	public static byte[] Build(byte space, ushort capacity)
	{
		bool flag = ((space == 2 || space == 49) ? true : false);
		bool flag2 = !flag;
		if (!flag2)
		{
			bool flag3 = ((capacity < 8 || capacity > 264) ? true : false);
			flag2 = flag3;
		}
		if (flag2 || (capacity - 8) % 16 != 0)
		{
			throw new InvalidDataException("Invalid personal storage capacity");
		}
		byte[] array = new byte[4];
		BinaryPrimitives.WriteUInt16LittleEndian(array, (ushort)((space == 2) ? 1 : 19));
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(2), capacity);
		return array;
	}
}
