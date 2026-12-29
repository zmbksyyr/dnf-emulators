using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class StartMapCn115
{
	public sealed record Body(byte[] Prefix, uint MapId, byte[][] Records, byte PartySlot, byte[] Trailer)
	{
		public bool HellFog { get; init; }
	}

	public const int PrefixSize = 32;

	public const int RecordSize = 22;

	public static byte[] BuildRevisit(byte[] prefix, byte partySlot)
	{
		if (prefix.Length != 32 || prefix[2] > 2)
		{
			throw new ArgumentException("Invalid revisit prefix");
		}
		byte[] array = new byte[34];
		prefix.CopyTo(array, 0);
		array[31] = 0;
		array[33] = partySlot;
		return array;
	}

	public static Body Parse(byte[] plain, bool compressed)
	{
		if (plain.Length < 46 || plain[31] != 1)
		{
			throw new InvalidDataException("Expected observed initial-room notification29");
		}
		byte b = plain[36];
		int num = 37 + b * 22;
		int num2 = num + 9;
		int num3 = (compressed ? num2 : ((num2 + 7) & -8));
		if (plain.Length != num3)
		{
			throw new InvalidDataException("Unrecognized notification29 record count/length");
		}
		if (plain[num] != 0 || plain[num + 1] > 1 || plain[num + 2] != 0)
		{
			throw new InvalidDataException("Unsupported notification29 auxiliary collections");
		}
		if (((ReadOnlySpan<byte>)plain.AsSpan(num2)).IndexOfAnyExcept((byte)0) >= 0)
		{
			throw new InvalidDataException("Nonzero notification29 block padding");
		}
		byte[][] array = new byte[b][];
		for (int i = 0; i < array.Length; i++)
		{
			array[i] = plain.AsSpan(37 + i * 22, 22).ToArray();
		}
		return new Body(plain[..32], BinaryPrimitives.ReadUInt32LittleEndian(plain.AsSpan(32)), array, plain[num + 3], plain.AsSpan(num + 4, 5).ToArray())
		{
			HellFog = (plain[num + 1] != 0)
		};
	}

	public static byte[] Build(Body body, bool compressed)
	{
		if (body.Prefix.Length != 32 || body.Prefix[31] != 1 || body.Records.Length > 255 || body.Trailer.Length != 5)
		{
			throw new ArgumentException("Invalid initial-room fields");
		}
		int num = 37 + body.Records.Length * 22;
		int num2 = num + 9;
		byte[] array = new byte[compressed ? num2 : ((num2 + 7) & -8)];
		body.Prefix.CopyTo(array, 0);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(32), body.MapId);
		array[36] = (byte)body.Records.Length;
		for (int i = 0; i < body.Records.Length; i++)
		{
			if (body.Records[i].Length != 22)
			{
				throw new ArgumentException("Invalid notification29 record width");
			}
			body.Records[i].CopyTo(array, 37 + i * 22);
		}
		array[num + 1] = (body.HellFog ? ((byte)1) : ((byte)0));
		array[num + 3] = body.PartySlot;
		body.Trailer.CopyTo(array, num + 4);
		return array;
	}
}
