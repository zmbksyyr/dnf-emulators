using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class OathSelectionCn115
{
	public sealed record Request(byte Opaque, uint Item, uint Choice);

	public const ushort SelectOpCode = 2382;

	public const ushort SnapshotOpCode = 2833;

	public static Request Parse(ReadOnlySpan<byte> body)
	{
		int length = body.Length;
		if ((length != 9 && length != 16) || 1 == 0)
		{
			throw new InvalidDataException("Invalid CN oath selection length");
		}
		return new Request(body[0], BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(1)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(5)));
	}

	public static byte[] Result(bool success, ushort error = 0)
	{
		byte[] array = new byte[16]
		{
			success ? ((byte)1) : ((byte)0),
			0,
			0,
			0,
			0,
			0,
			0,
			0,
			0,
			0,
			0,
			0,
			0,
			0,
			0,
			0
		};
		if (!success)
		{
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), error);
		}
		return array;
	}

	public static byte[] Snapshot(uint choice, ReadOnlySpan<byte> unresolved)
	{
		if (unresolved.Length != 11)
		{
			throw new ArgumentException("CN oath unresolved state must contain eleven bytes");
		}
		byte[] array = new byte[16];
		BinaryPrimitives.WriteUInt32LittleEndian(array, choice);
		unresolved.CopyTo(array.AsSpan(4));
		return array;
	}
}
