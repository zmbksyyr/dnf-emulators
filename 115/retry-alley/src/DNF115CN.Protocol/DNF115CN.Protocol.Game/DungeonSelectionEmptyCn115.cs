using System;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class DungeonSelectionEmptyCn115
{
	public sealed record Body(byte[] Fields, byte[] Trailer);

	public const int PayloadSize = 45;

	public const int PaddedSize = 56;

	private static readonly int[] EmptyFields = new int[7] { 11, 16, 17, 18, 27, 43, 44 };

	private static bool Supported(ReadOnlySpan<byte> fields)
	{
		if (fields.Length != 45)
		{
			return false;
		}
		int[] emptyFields = EmptyFields;
		foreach (int index in emptyFields)
		{
			if (fields[index] != 0)
			{
				return false;
			}
		}
		return true;
	}

	public static Body Parse(byte[] plain)
	{
		if (plain.Length != 56 || !Supported(plain.AsSpan(0, 45)))
		{
			throw new InvalidDataException("Expected the observed empty notification27 form");
		}
		if (((ReadOnlySpan<byte>)plain.AsSpan(50)).IndexOfAnyExcept((byte)0) >= 0)
		{
			throw new InvalidDataException("Nonzero notification27 block padding");
		}
		return new Body(plain[..45], plain[45..50]);
	}

	public static byte[] Build(Body body)
	{
		if (!Supported(body.Fields) || body.Trailer.Length != 5)
		{
			throw new ArgumentException("Unsupported notification27 fields/trailer");
		}
		byte[] array = new byte[56];
		body.Fields.CopyTo(array, 0);
		body.Trailer.CopyTo(array, 45);
		return array;
	}
}
