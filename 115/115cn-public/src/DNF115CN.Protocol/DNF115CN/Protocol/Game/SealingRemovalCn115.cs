using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class SealingRemovalCn115
{
	public sealed record Request(ushort Slot, ushort MaterialSlot, uint Count, uint? Item, uint? Material);

	public static Request Parse(ushort opcode, ReadOnlySpan<byte> body)
	{
		bool flag = ((opcode == 208 || opcode == 1122) ? true : false);
		if (!flag || body.Length != 16 || body[0] != 0)
		{
			throw new InvalidDataException("Invalid notebook request");
		}
		ushort slot = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(1));
		if (opcode == 208)
		{
			return new Request(slot, BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(3)), 1u, null, null);
		}
		ushort num = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(13));
		if ((num > 100 || num == 0) ? true : false)
		{
			throw new InvalidDataException("Invalid notebook batch size");
		}
		return new Request(slot, BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(7)), num, BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(3)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(9)));
	}

	public static byte[] Success(ushort opcode, Request request, IReadOnlyList<byte[]> rewardCores, byte resultFlag, ushort batchTail)
	{
		bool flag = ((opcode == 208 || opcode == 1122) ? true : false);
		bool flag2 = !flag;
		if (!flag2)
		{
			int count = rewardCores.Count;
			bool flag3 = ((count > 1024 || count == 0) ? true : false);
			flag2 = flag3;
		}
		if (flag2 || rewardCores.Any((byte[] c) => c.Length != 212))
		{
			throw new ArgumentException("Invalid notebook rewards");
		}
		bool flag4 = opcode == 1122;
		int num = 9 + rewardCores.Count * 212 + (flag4 ? 6 : 0);
		byte[] body = new byte[(num + 15) / 16 * 16];
		body[0] = 1;
		body[2] = resultFlag;
		int offset = 3;
		checked
		{
			if (flag4)
			{
				U((ushort)request.Count);
			}
			U(request.Slot);
			U(request.MaterialSlot);
			U((ushort)rewardCores.Count);
		}
		foreach (byte[] rewardCore in rewardCores)
		{
			rewardCore.CopyTo(body, offset);
			offset += rewardCore.Length;
		}
		if (flag4)
		{
			U(batchTail);
			U(0);
		}
		return body;
		void U(ushort value)
		{
			BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(offset), value);
			offset += 2;
		}
	}

	public static byte[] Failure(ushort error)
	{
		byte[] array = new byte[16];
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), error);
		return array;
	}
}
