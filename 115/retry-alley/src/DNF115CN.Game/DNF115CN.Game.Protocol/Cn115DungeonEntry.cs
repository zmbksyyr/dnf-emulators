using System;
using System.Buffers.Binary;

namespace DNF115CN.Game.Protocol;

public readonly record struct Cn115DungeonEntry(uint Dungeon, ushort Quest, byte Difficulty = 0, byte Mode = 0)
{
	public static bool IsMenuRequest(ReadOnlySpan<byte> body, uint? previousDungeon)
	{
		if (body.Length != 8 || body.Slice(4).IndexOfAnyExcept((byte)0) >= 0)
		{
			return false;
		}
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(body);
		if (num != 0)
		{
			return num == previousDungeon;
		}
		return true;
	}

	public static byte[] Failure()
	{
		return Failure(4);
	}

	public static byte[] Failure(ushort error)
	{
		return new byte[4]
		{
			0,
			(byte)error,
			(byte)(error >> 8),
			0
		};
	}

	



	public static Cn115DungeonEntry? Parse(ReadOnlySpan<byte> body, bool allowLegacyHell = false, bool allowTrainingRoom = false)
	{
		return Parse(body, allowLegacyHell, allowTrainingRoom, allowPractice: false, out _, out _);
	}

	
















	public static Cn115DungeonEntry? Parse(ReadOnlySpan<byte> body, bool allowLegacyHell, bool allowTrainingRoom, bool allowPractice, out byte practiceMarker, out int practiceOffset)
	{
		practiceMarker = 0;
		practiceOffset = -1;
		if (body.Length != 32)
		{
			return null;
		}
		byte[] array = new byte[32];
		array[9] = byte.MaxValue;
		array[10] = byte.MaxValue;
		if ((int)body[7] > (allowLegacyHell ? 1 : 0))
		{
			return null;
		}
		array[7] = body[7];
		if (allowTrainingRoom && BinaryPrimitives.ReadUInt32LittleEndian(body) == 5000 && body[7] == 0)
		{
			array[8] = 1;
		}
		body.Slice(0, 5).CopyTo(array);
		body.Slice(16, 2).CopyTo(array.AsSpan(16));
		if (!body.SequenceEqual(array) && (!allowPractice || !TryPracticeMarker(body, array, out practiceMarker, out practiceOffset)))
		{
			return null;
		}
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(body);
		if (num != 0)
		{
			return new Cn115DungeonEntry(num, BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(16)), body[4], body[7]);
		}
		return null;
	}

	/// <summary>Offsets that the canonical entry form leaves free (see the Parse overload above).</summary>
	private static readonly int[] PracticeOffsets = new int[3] { 5, 6, 8 };

	private static bool TryPracticeMarker(ReadOnlySpan<byte> body, byte[] canonical, out byte marker, out int offset)
	{
		marker = 0;
		offset = -1;
		foreach (int candidate in PracticeOffsets)
		{
			if (body[candidate] == 0 || canonical[candidate] != 0)
			{
				continue;
			}
			byte[] probe = body.ToArray();
			probe[candidate] = 0;
			if (!probe.AsSpan().SequenceEqual(canonical))
			{
				continue;
			}
			if (offset >= 0)
			{
				marker = 0;
				offset = -1;
				return false;
			}
			marker = body[candidate];
			offset = candidate;
		}
		return offset >= 0;
	}
}
