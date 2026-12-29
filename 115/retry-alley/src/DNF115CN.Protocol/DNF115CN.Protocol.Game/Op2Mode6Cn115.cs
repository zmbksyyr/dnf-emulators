using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class Op2Mode6Cn115
{
	public sealed record Body(byte[][] Records, byte[] Trailer);

	public const int RecordSize = 61;

	public static Body Parse(byte[] plain, bool compressed)
	{
		if (plain.Length < 3 || plain[0] != 6)
		{
			throw new InvalidDataException("Expected OP2 mode6");
		}
		ushort num = BinaryPrimitives.ReadUInt16LittleEndian(plain.AsSpan(1));
		int num2 = 3 + num * 61;
		bool num3;
		if (!compressed)
		{
			if (num != 1)
			{
				goto IL_0051;
			}
			num3 = plain.Length != 80;
		}
		else
		{
			num3 = plain.Length != num2;
		}
		if (!num3)
		{
			if (!compressed && ((ReadOnlySpan<byte>)plain.AsSpan(num2 + 5)).IndexOfAnyExcept((byte)0) >= 0)
			{
				throw new InvalidDataException("Nonzero mode6 block padding");
			}
			byte[][] array = new byte[num][];
			for (int i = 0; i < num; i++)
			{
				array[i] = plain.AsSpan(3 + i * 61, 61).ToArray();
			}
			return new Body(array, compressed ? Array.Empty<byte>() : plain.AsSpan(num2, 5).ToArray());
		}
		goto IL_0051;
		IL_0051:
		throw new InvalidDataException("Unrecognized mode6 length/count combination");
	}

	public static byte[] Build(Body body, bool compressed)
	{
		if (body.Records.Length <= 65535)
		{
			bool num;
			if (!compressed)
			{
				if (body.Records.Length != 1)
				{
					goto IL_003c;
				}
				num = body.Trailer.Length != 5;
			}
			else
			{
				num = body.Trailer.Length != 0;
			}
			if (!num)
			{
				int num2 = 3 + body.Records.Length * 61;
				byte[] array = new byte[compressed ? num2 : 80];
				array[0] = 6;
				BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), (ushort)body.Records.Length);
				for (int i = 0; i < body.Records.Length; i++)
				{
					if (body.Records[i].Length != 61)
					{
						throw new ArgumentException("Invalid mode6 record width");
					}
					body.Records[i].CopyTo(array, 3 + i * 61);
				}
				body.Trailer.CopyTo(array, num2);
				return array;
			}
		}
		goto IL_003c;
		IL_003c:
		throw new ArgumentException("Invalid mode6 count/trailer");
	}
}
