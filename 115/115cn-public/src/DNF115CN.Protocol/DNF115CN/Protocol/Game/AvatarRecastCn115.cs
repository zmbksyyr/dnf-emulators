using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class AvatarRecastCn115
{
	public sealed record Source(ushort Slot, uint Item);

	public sealed record Request(ushort Mode, Source[] Sources, ushort Option);

	public const ushort OpCode = 795;

	public static Request Parse(ReadOnlySpan<byte> body)
	{
		if (body.Length < 2)
		{
			throw new InvalidDataException("Short avatar recast request");
		}
		ushort num = BinaryPrimitives.ReadUInt16LittleEndian(body);
		int num2 = num switch
		{
			0 => 6, 
			1 => 1, 
			_ => throw new InvalidDataException("Invalid recast mode"), 
		};
		int num3 = 4 + 6 * num2;
		if (body.Length != (num3 + 7) / 8 * 8 || body.Slice(num3).ContainsAnyExcept((byte)0))
		{
			throw new InvalidDataException("Invalid recast length/padding");
		}
		Source[] array = new Source[num2];
		for (int i = 0; i < num2; i++)
		{
			array[i] = new Source(BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(2 + 6 * i)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(4 + 6 * i)));
			bool flag = array[i].Slot > 32767;
			if (!flag)
			{
				uint item = array[i].Item;
				bool flag2 = ((item > int.MaxValue || item == 0) ? true : false);
				flag = flag2;
			}
			if (flag)
			{
				throw new InvalidDataException("Invalid recast source");
			}
		}
		if (array.Select((Source s) => s.Slot).Distinct().Count() != num2)
		{
			throw new InvalidDataException("Duplicate recast slot");
		}
		return new Request(num, array, BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(2 + 6 * num2)));
	}

	public static byte[] Success(Request request, ushort slot, uint item, uint instance)
	{
		bool flag = request.Sources.Length != ((request.Mode == 0) ? 6 : ((request.Mode == 1) ? 1 : 0)) || slot > 32767;
		if (!flag)
		{
			bool flag2 = ((item > int.MaxValue || item == 0) ? true : false);
			flag = flag2;
		}
		if (flag || instance == 0)
		{
			throw new ArgumentException("Invalid avatar recast result");
		}
		int num = 2 + request.Sources.Length * 4;
		byte[] array = new byte[(num + 20 + 7) / 8 * 8];
		array[0] = 1;
		array[1] = checked((byte)request.Sources.Length);
		for (int i = 0; i < request.Sources.Length; i++)
		{
			array[2 + i * 4] = 1;
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(3 + i * 4), request.Sources[i].Slot);
			array[5 + i * 4] = 1;
		}
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(num), slot);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(num + 2), item);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(num + 6), instance);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(num + 10), request.Option);
		return array;
	}

	public static byte[] Failure(ushort code = 23)
	{
		byte[] array = new byte[8];
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), code);
		return array;
	}
}
