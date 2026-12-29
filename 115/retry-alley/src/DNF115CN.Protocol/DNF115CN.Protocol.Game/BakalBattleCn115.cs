using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class BakalBattleCn115
{
	public sealed record Monster(sbyte X, sbyte Y, int Actor, uint Code, byte Level, byte Rank, int SpawnX, int SpawnY)
	{
		public byte NativeFlag { get; init; }

		public int NativeValue { get; init; } = 100;

		public byte[] NativeTail { get; init; } = new byte[8];
	}

	public sealed record Movement(byte NativePrefix, int X, int Y, byte[] Placement)
	{
		public ushort SpawnX => BinaryPrimitives.ReadUInt16LittleEndian(Placement.AsSpan(6));

		public ushort SpawnY => BinaryPrimitives.ReadUInt16LittleEndian(Placement.AsSpan(8));

		public ushort Width => BinaryPrimitives.ReadUInt16LittleEndian(Placement.AsSpan(12));

		public ushort Height => BinaryPrimitives.ReadUInt16LittleEndian(Placement.AsSpan(14));
	}

	public sealed record Crossing(byte NativePrefix, int Dungeon, int Difficulty, int X, int Y, int SpawnX, int SpawnY, int Width, int Height, byte NativeMode);

	public sealed record SymbolChange(int Id, int Value, byte Operation);

	public const ushort Spawn = 2194;

	public const ushort Move = 2070;

	public const ushort Cross = 2062;

	public const ushort ChangeSymbol = 654;

	public const ushort DungeonAvailability = 573;

	public const int SpawnRecordLength = 33;

	public const int MoveSemanticLength = 27;

	public const int MoveAlignedLength = 32;

	public static byte[] Loading(ReadOnlySpan<byte> envelope)
	{
		if (envelope.Length < 3)
		{
			throw new InvalidDataException("Missing raid loading envelope");
		}
		byte[] array = envelope.ToArray();
		array[0] = 1;
		array[1] = 1;
		array[2] = 61;
		return array;
	}

	public static byte[] CrossingAccepted()
	{
		return new byte[1] { 1 };
	}

	public static byte[] EncodeAvailability(int dungeon, byte phase, bool open)
	{
		if (dungeon <= 0)
		{
			throw new ArgumentOutOfRangeException("dungeon");
		}
		byte[] array = new byte[6];
		BinaryPrimitives.WriteInt32LittleEndian(array, dungeon);
		array[4] = phase;
		array[5] = (byte)((!open) ? 2 : 0);
		return array;
	}

	public static SymbolChange ParseSymbolChange(ReadOnlySpan<byte> body)
	{
		if (body.Length != 12)
		{
			throw new InvalidDataException("Invalid CN raid symbol extent");
		}
		return new SymbolChange(BinaryPrimitives.ReadInt32LittleEndian(body), BinaryPrimitives.ReadInt32LittleEndian(body.Slice(4)), body[8]);
	}

	public static Crossing ParseCrossing(ReadOnlySpan<byte> body)
	{
		if (body.Length != 48)
		{
			throw new InvalidDataException("Invalid CN cross-dungeon extent");
		}
		return new Crossing(body[0], BinaryPrimitives.ReadInt32LittleEndian(body.Slice(1)), BinaryPrimitives.ReadInt32LittleEndian(body.Slice(5)), BinaryPrimitives.ReadInt32LittleEndian(body.Slice(9)), BinaryPrimitives.ReadInt32LittleEndian(body.Slice(13)), BinaryPrimitives.ReadInt32LittleEndian(body.Slice(17)), BinaryPrimitives.ReadInt32LittleEndian(body.Slice(21)), BinaryPrimitives.ReadInt32LittleEndian(body.Slice(25)), BinaryPrimitives.ReadInt32LittleEndian(body.Slice(29)), body[33]);
	}

	public static byte[] EncodeMonsters(IReadOnlyList<Monster> monsters)
	{
		if (monsters.Count > 255 || monsters.Any((Monster m) => m.Actor <= 0 || m.Code == 0 || m.NativeTail.Length != 8))
		{
			throw new ArgumentException("Invalid CN dynamic monster records");
		}
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write((byte)monsters.Count);
		foreach (Monster monster in monsters)
		{
			binaryWriter.Write(monster.X);
			binaryWriter.Write(monster.Y);
			binaryWriter.Write(monster.Actor);
			binaryWriter.Write(monster.Code);
			binaryWriter.Write(monster.Level);
			binaryWriter.Write(monster.Rank);
			binaryWriter.Write(monster.NativeFlag);
			binaryWriter.Write(monster.NativeValue);
			binaryWriter.Write(monster.SpawnX);
			binaryWriter.Write(monster.SpawnY);
			binaryWriter.Write(monster.NativeTail);
		}
		return memoryStream.ToArray();
	}

	public static Movement ParseMovement(ReadOnlySpan<byte> body)
	{
		if (body.Length != 32)
		{
			throw new InvalidDataException("Invalid CN Bakal map-move extent");
		}
		return new Movement(body[0], BinaryPrimitives.ReadInt32LittleEndian(body.Slice(1)), BinaryPrimitives.ReadInt32LittleEndian(body.Slice(5)), body.Slice(9, 18).ToArray());
	}
}
