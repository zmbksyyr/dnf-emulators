using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class LegacyRaidWorldCn115
{
	public sealed record DungeonState(int Dungeon, byte State);

	public sealed record Party(int Dungeon, byte Operation, ushort[] Characters);

	public const ushort Participants = 571;

	public const ushort Board = 572;

	public const ushort Dungeon = 573;

	public const ushort PhaseClock = 584;

	public static byte[] EncodeParticipants(IReadOnlyList<Party> parties)
	{
		if (parties.Count > 255 || parties.Any((Party p) => p.Dungeon <= 0 || p.Operation > 4 || p.Characters.Length > 255 || ((ReadOnlySpan<ushort>)p.Characters).Contains((ushort)0) || p.Characters.Distinct().Count() != p.Characters.Length))
		{
			throw new ArgumentException("Invalid legacy battle participants");
		}
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write((byte)parties.Count);
		foreach (Party party in parties)
		{
			binaryWriter.Write(party.Dungeon);
			binaryWriter.Write(party.Operation);
			binaryWriter.Write((byte)party.Characters.Length);
			ushort[] characters = party.Characters;
			foreach (ushort value in characters)
			{
				binaryWriter.Write(value);
			}
		}
		return memoryStream.ToArray();
	}

	public static byte[] EncodeBoard(byte phase, IReadOnlyList<DungeonState> dungeons, int current)
	{
		if (dungeons.Count > 255 || dungeons.Any((DungeonState d) => d.Dungeon <= 0 || d.State > 3) || dungeons.Select((DungeonState d) => d.Dungeon).Distinct().Count() != dungeons.Count || current < 0)
		{
			throw new ArgumentException("Invalid legacy dungeon board");
		}
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write(phase);
		binaryWriter.Write((byte)dungeons.Count);
		foreach (DungeonState dungeon in dungeons)
		{
			binaryWriter.Write(dungeon.Dungeon);
			binaryWriter.Write(dungeon.State);
		}
		binaryWriter.Write(current);
		return memoryStream.ToArray();
	}

	public static byte[] EncodeDungeon(byte header, DungeonState dungeon)
	{
		if (dungeon.Dungeon <= 0 || dungeon.State > 3)
		{
			throw new ArgumentException("Invalid legacy dungeon state");
		}
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write(dungeon.Dungeon);
		binaryWriter.Write(header);
		binaryWriter.Write(dungeon.State);
		return memoryStream.ToArray();
	}

	public static byte[] EncodeClock(byte key, int remaining, int nativeValue)
	{
		if (remaining < 0)
		{
			throw new ArgumentOutOfRangeException("remaining");
		}
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write(key);
		binaryWriter.Write(remaining);
		binaryWriter.Write(nativeValue);
		return memoryStream.ToArray();
	}
}
