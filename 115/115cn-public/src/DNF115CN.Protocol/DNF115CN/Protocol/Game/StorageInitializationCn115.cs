using System;
using System.Buffers.Binary;

namespace DNF115CN.Protocol.Game;

public static class StorageInitializationCn115
{
	public static byte[] Build(byte space, ushort capacity)
	{
		bool flag = ((space == 2 || space == 49) ? true : false);
		if (!flag || capacity < 8 || capacity > 264 || (capacity - 8) % 16 != 0)
		{
			throw new ArgumentOutOfRangeException("capacity", "Invalid storage space or native capacity tier");
		}
		byte[] array = new byte[8] { space, 0, 0, 0, 0, 0, 0, 0 };
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), capacity);
		return array;
	}
}
