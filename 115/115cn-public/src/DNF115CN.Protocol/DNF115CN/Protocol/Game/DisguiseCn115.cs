using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class DisguiseCn115
{
	public sealed record Request(byte Kind, uint Monster, uint Item);

	public static Request Parse(ReadOnlySpan<byte> body)
	{
		if (body.Length != 16 || body.Slice(9).IndexOfAnyExcept((byte)0) >= 0 || body[0] != 2)
		{
			throw new InvalidDataException("Unsupported monster disguise request");
		}
		Request request = new Request(body[0], BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(1)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(5)));
		uint monster = request.Monster;
		bool flag = ((monster == 0 || monster == uint.MaxValue) ? true : false);
		if (!flag)
		{
			uint item = request.Item;
			flag = ((item == 0 || item == uint.MaxValue) ? true : false);
		}
		if (flag)
		{
			throw new InvalidDataException("Empty disguise identity");
		}
		return request;
	}

	public static byte[] Tail(ReadOnlySpan<byte> tail, uint monster)
	{
		int num = 68 + CreatureWorldCn115.VariableOffset(tail);
		byte[] array = tail.ToArray();
		array[num] = (byte)((monster != 0) ? 2u : 0u);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(num + 1), monster);
		return array;
	}
}
