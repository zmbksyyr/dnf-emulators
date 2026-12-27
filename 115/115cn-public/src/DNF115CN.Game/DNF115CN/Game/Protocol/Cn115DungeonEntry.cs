using System;
using System.Buffers.Binary;

namespace DNF115CN.Game.Protocol;

public readonly record struct Cn115DungeonEntry(uint Dungeon, ushort Quest, byte Difficulty = 0, byte Mode = 0, bool Practice = false)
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

	public static Cn115DungeonEntry? Parse(ReadOnlySpan<byte> body, bool allowLegacyHell = false, bool allowTrainingRoom = false, bool allowPractice = false)
	{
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
		if (allowTrainingRoom && Cn110TrainingRooms.IsTrainingId(BinaryPrimitives.ReadUInt32LittleEndian(body)) && body[7] == 0)
		{
			array[8] = 1;
		}
		bool practice = allowPractice && body[8] == 1 && body[7] == 0 &&
            BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(16)) == 0 &&
            !(allowTrainingRoom && Cn110TrainingRooms.IsTrainingId(BinaryPrimitives.ReadUInt32LittleEndian(body)));
        if (practice) array[8] = 1;
		body.Slice(0, 5).CopyTo(array);
		body.Slice(16, 2).CopyTo(array.AsSpan(16));
		if (!body.SequenceEqual(array))
		{
			return null;
		}
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(body);
		if (num != 0)
		{
			return new Cn115DungeonEntry(num, BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(16)), body[4], body[7], practice);
		}
		return null;
	}
}
