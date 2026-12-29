using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class OdysseyAccountCn115
{
	public sealed record Entry(byte OpaquePrefix, byte Job, ushort Level, byte Growth, byte Awakening, byte[] Name);

	public const ushort OpCode = 2849;

	public const int Capacity = 50;

	public const int NameCapacity = 30;

	public static byte[] Build(uint monthlyCreated, IReadOnlyList<Entry> characters)
	{
		if (characters.Count > 50 || characters.Any((Entry c) => c.Level == 0 || c.Name.Length >= 30 || c.Name.Length == 0 || ((ReadOnlySpan<byte>)c.Name).Contains((byte)0)))
		{
			throw new ArgumentException("Invalid Odyssey account character list");
		}
		byte[] array = new byte[1808];
		BinaryPrimitives.WriteUInt32LittleEndian(array, monthlyCreated);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(4), checked((uint)characters.Count));
		for (int num = 0; num < characters.Count; num++)
		{
			Entry entry = characters[num];
			Span<byte> span = array.AsSpan(8 + num * 36, 36);
			span[0] = entry.OpaquePrefix;
			span[1] = entry.Job;
			BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(2), entry.Level);
			span[4] = entry.Growth;
			span[5] = entry.Awakening;
			entry.Name.CopyTo(span.Slice(6));
		}
		return array;
	}
}
