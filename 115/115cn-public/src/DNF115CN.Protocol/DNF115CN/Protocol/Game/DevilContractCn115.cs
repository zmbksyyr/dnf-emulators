using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class DevilContractCn115
{
	public sealed record Service(byte Slot, uint Expiry, byte Used);

	public static byte[] State(IReadOnlyList<Service> services, ushort opaqueHeader = 0, IReadOnlyList<uint>? opaqueRows = null)
	{
		if (opaqueRows != null && opaqueRows.Count != 8)
		{
			throw new ArgumentException("Expected eight opaque service values");
		}
		if (services.Any((Service s) => s.Slot > 7 || s.Expiry > int.MaxValue) || services.Select((Service s) => s.Slot).Distinct().Count() != services.Count)
		{
			throw new ArgumentException("Invalid devil contract state");
		}
		byte[] array = new byte[80];
		array[0] = 1;
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), 1);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(3), opaqueHeader);
		for (int num = 0; num < 8; num++)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(5 + 9 * num), opaqueRows?[num] ?? 0);
		}
		foreach (Service service in services)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(9 + 9 * service.Slot), service.Expiry);
			array[13 + 9 * service.Slot] = service.Used;
		}
		return array;
	}

	public static ushort Request(ReadOnlySpan<byte> body)
	{
		if (body.Length != 80 || BinaryPrimitives.ReadUInt16LittleEndian(body) != 1)
		{
			throw new InvalidDataException("Invalid devil service request");
		}
		return BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(2));
	}

	public static byte[] Failure()
	{
		return new byte[8];
	}
}
