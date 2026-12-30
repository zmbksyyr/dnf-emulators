using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class TournamentCn115
{
	public static byte[] Bracket(uint dungeon, byte difficulty, TournamentParticipant[][] rounds, TournamentActor[] actors)
	{
		if (rounds.Length != 4 || actors.Length != 4)
		{
			throw new ArgumentException("Four tournament rounds required");
		}
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write(dungeon);
		binaryWriter.Write(difficulty);
		binaryWriter.Write((byte)1);
		for (int i = 0; i < 4; i++)
		{
			if (rounds[i].Length != 16 >> i)
			{
				throw new ArgumentException("Invalid solo bracket");
			}
			binaryWriter.Write((byte)(i + 1));
			binaryWriter.Write((byte)rounds[i].Length);
			for (int j = 0; j < rounds[i].Length; j++)
			{
				binaryWriter.Write((byte)j);
				binaryWriter.Write(rounds[i][j].Code);
				binaryWriter.Write(rounds[i][j].Strength);
			}
		}
		for (int k = 0; k < 4; k++)
		{
			binaryWriter.Write((byte)(k + 1));
			binaryWriter.Write(actors[k].Entity);
			binaryWriter.Write(actors[k].Code);
			binaryWriter.Write(actors[k].Level);
			binaryWriter.Write(actors[k].Rank);
		}
		return memoryStream.ToArray();
	}

	public static byte[] Arena(uint map, uint seed)
	{
		byte[] array = new byte[15];
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(2), seed);
		array[7] = 1;
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(8), map);
		return array;
	}

	public static byte[] Rewards(TournamentCard[][] cards)
	{
		if (cards.Length != 2 || cards.Any((TournamentCard[] g) => g.Length != 2))
		{
			throw new ArgumentException("Two pairs of cards required");
		}
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write((byte)4);
		binaryWriter.Write(0u);
		binaryWriter.Write((byte)0);
		foreach (TournamentCard[] obj in cards)
		{
			binaryWriter.Write((byte)2);
			TournamentCard[] array = obj;
			foreach (TournamentCard tournamentCard in array)
			{
				binaryWriter.Write(tournamentCard.Item);
				binaryWriter.Write(tournamentCard.Count);
				binaryWriter.Write((ushort)0);
			}
		}
		return memoryStream.ToArray();
	}

	public static byte[] Open()
	{
		return new byte[9] { 1, 0, 0, 0, 0, 0, 0, 0, 0 };
	}

	public static byte[] Selection(int top, int bottom)
	{
		byte[] obj = new byte[7] { 1, 2, 0, 0, 2, 0, 0 };
		obj[2] = (byte)((top != 0) ? byte.MaxValue : 0);
		obj[3] = (byte)((top != 1) ? byte.MaxValue : 0);
		obj[5] = (byte)((bottom != 0) ? byte.MaxValue : 0);
		obj[6] = (byte)((bottom != 1) ? byte.MaxValue : 0);
		return obj;
	}

	public static byte[] Failure(ushort error)
	{
		return new byte[3]
		{
			0,
			(byte)error,
			(byte)(error >> 8)
		};
	}
}
