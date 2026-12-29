using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class ExplorerEffectCn115
{
	public static byte[] Footer(ReadOnlySpan<byte> template, uint level)
	{
		if (template.Length != 19 || template[3] != 0 || BinaryPrimitives.ReadUInt32LittleEndian(template.Slice(4)) != 0)
		{
			throw new InvalidDataException("Unsupported mode1 explorer footer");
		}
		byte[] array = template.ToArray();
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(8), level);
		return array;
	}
}
