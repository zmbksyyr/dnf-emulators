using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class AvatarDisjointCn115
{
	public sealed record Request(ushort Slot, uint Item);

	public sealed record Reward(ushort Slot, uint Item, uint Count);

	public const ushort OpCode = 202;

	public static Request Parse(ReadOnlySpan<byte> body)
	{
		if (body.Length != 8 || body[6] != 0 || body[7] != 0)
		{
			throw new InvalidDataException("Invalid avatar disjoint request");
		}
		Request request = new Request(BinaryPrimitives.ReadUInt16LittleEndian(body), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(2)));
		bool flag = request.Slot > 32767;
		if (!flag)
		{
			uint item = request.Item;
			bool flag2 = ((item > int.MaxValue || item == 0) ? true : false);
			flag = flag2;
		}
		if (flag)
		{
			throw new InvalidDataException("Invalid avatar identity");
		}
		return request;
	}

	public static byte[] Success(ushort sourceSlot, IReadOnlyList<Reward> rewards)
	{
		bool flag = sourceSlot > 32767;
		if (!flag)
		{
			int count = rewards.Count;
			bool flag2 = ((count > 64 || count == 0) ? true : false);
			flag = flag2;
		}
		if (flag || rewards.Any(delegate(Reward r)
		{
			bool flag3 = r.Slot > 32767;
			if (!flag3)
			{
				uint item = r.Item;
				bool flag4 = ((item > int.MaxValue || item == 0) ? true : false);
				flag3 = flag4;
			}
			return flag3 || r.Count == 0;
		}) || rewards.Select((Reward r) => r.Slot).Distinct().Count() != rewards.Count)
		{
			throw new ArgumentException("Invalid avatar disjoint rewards");
		}
		byte[] array = new byte[(5 + rewards.Count * 10 + 7) / 8 * 8];
		array[0] = 1;
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), sourceSlot);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(3), checked((ushort)rewards.Count));
		for (int num = 0; num < rewards.Count; num++)
		{
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(5 + num * 10), rewards[num].Slot);
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(7 + num * 10), rewards[num].Item);
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(11 + num * 10), rewards[num].Count);
		}
		return array;
	}

	public static byte[] Failure(ushort code = 23)
	{
		byte[] array = new byte[8];
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), code);
		return array;
	}
}
