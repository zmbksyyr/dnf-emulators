using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class CreatureWorldCn115
{
	public sealed record Entry(uint Item, byte[] Name, bool Present);

	public const int Offset = 31;

	public const int EmptySize = 9;

	public static Entry Read(ReadOnlySpan<byte> tail)
	{
		if (tail.Length < 261)
		{
			throw new InvalidDataException("Missing creature appearance");
		}
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(tail.Slice(35));
		if (num >= 31 || tail.Length < 261 + num)
		{
			throw new InvalidDataException("Unrecognized creature name or entity tail");
		}
		uint num2 = BinaryPrimitives.ReadUInt32LittleEndian(tail.Slice((int)(46 + num)));
		if (num2 >= 64 || tail.Length != 261 + num + num2)
		{
			throw new InvalidDataException("Unrecognized creature name or entity tail");
		}
		return new Entry(BinaryPrimitives.ReadUInt32LittleEndian(tail.Slice(31)), tail.Slice(39, (int)num).ToArray(), tail[(int)(39 + num)] != 0);
	}

	public static int VariableOffset(ReadOnlySpan<byte> tail)
	{
		Entry entry = Read(tail);
		checked
		{
			int num = (int)BinaryPrimitives.ReadUInt32LittleEndian(tail.Slice(46 + entry.Name.Length));
			return entry.Name.Length + num;
		}
	}

	public static byte[] Apply(ReadOnlySpan<byte> tail, uint item, ReadOnlySpan<byte> name)
	{
		Entry entry = Read(tail);
		if (name.Length >= 31 || name.IndexOf((byte)0) >= 0 || (item == 0 && name.Length != 0))
		{
			throw new ArgumentException("Invalid creature world identity");
		}
		if (tail[8] != 0)
		{
			throw new InvalidDataException("Unsupported variable mode0 prefix");
		}
		byte[] array = new byte[tail.Length - entry.Name.Length + name.Length];
		tail.Slice(0, 31).CopyTo(array);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(31), item);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(35), name.Length);
		name.CopyTo(array.AsSpan(39));
		array[39 + name.Length] = ((item != 0) ? ((byte)1) : ((byte)0));
		tail.Slice(40 + entry.Name.Length).CopyTo(array.AsSpan(40 + name.Length));
		return array;
	}
}
