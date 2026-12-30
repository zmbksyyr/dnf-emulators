using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class CubeContractCn115
{
	public sealed record Request(byte Opaque, byte Selection);

	public const ushort SelectOpCode = 527;

	public const ushort SnapshotOpCode = 889;

	public const byte None = byte.MaxValue;

	public static Request Parse(ReadOnlySpan<byte> body)
	{
		if (body.Length != 16)
		{
			throw new InvalidDataException("Invalid cube selection length");
		}
		return new Request(body[0], body[1]);
	}

	public static byte[] Reply(Request request)
	{
		return new byte[16]
		{
			1, request.Opaque, request.Selection, 0, 0, 0, 0, 0, 0, 0,
			0, 0, 0, 0, 0, 0
		};
	}

	public static byte[] Failure(ushort code)
	{
		byte[] array = new byte[16];
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), code);
		return array;
	}

	public static byte[] Snapshot(byte opaque, byte selection)
	{
		return new byte[8] { opaque, selection, 0, 0, 0, 0, 0, 0 };
	}
}
