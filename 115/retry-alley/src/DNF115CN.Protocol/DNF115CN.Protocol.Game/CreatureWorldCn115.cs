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
		var layout = GuildDisplayEntityCn115.Layout(tail);
		return new Entry(BinaryPrimitives.ReadUInt32LittleEndian(tail.Slice(31)), tail.Slice(39, layout.CreatureNameLength).ToArray(), tail[39 + layout.CreatureNameLength] != 0);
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
