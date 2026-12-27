using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class StackableUseCn115
{
	public sealed record Request(short Slot, byte Space, uint Instance, uint Item);

	public static Request Parse(ReadOnlySpan<byte> body)
	{
		if (body.Length != 16 || body.Slice(11).IndexOfAnyExcept((byte)0) >= 0)
		{
			throw new InvalidDataException("Unverified C44 request layout");
		}
		Request request = new Request(BinaryPrimitives.ReadInt16LittleEndian(body), body[2], BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(3)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(7)));
		int num;
		if (request.Space != 0 || request.Slot < 3)
		{
			if (request.Space == 7)
			{
				short slot = request.Slot;
				num = ((slot < 376 || slot > 431) ? 1 : 0);
			}
			else
			{
				num = 1;
			}
		}
		else
		{
			num = 0;
		}
		bool flag = (byte)num != 0;
		if (!flag)
		{
			uint item = request.Item;
			bool flag2 = ((item == 0 || item == uint.MaxValue) ? true : false);
			flag = flag2;
		}
		if (flag)
		{
			throw new InvalidDataException("Invalid consumable source");
		}
		return request;
	}

	public static byte[] BuildSuccess(Request request)
	{
		byte[] array = new byte[32];
		array[0] = 1;
		BinaryPrimitives.WriteInt16LittleEndian(array.AsSpan(1), request.Slot);
		array[3] = request.Space;
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(4), request.Instance);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(8), request.Item);
		return array;
	}

	public static byte[] BuildFailure(Request request)
	{
		byte[] array = new byte[32];
		array[1] = 1;
		array[3] = request.Space;
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(4), request.Instance);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(8), request.Item);
		return array;
	}
}
