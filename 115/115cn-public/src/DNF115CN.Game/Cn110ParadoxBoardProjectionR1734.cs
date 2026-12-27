using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public static class Cn110ParadoxBoardProjectionR1734
{
	public const int PlainLength = 226;

	private const int CellOffset = 6;

	private const int CellLength = 6;

	private static readonly IReadOnlyDictionary<string, byte> StageTypes = new Dictionary<string, byte>(StringComparer.Ordinal)
	{
		["EMPTY"] = 0,
		["MAIN"] = 1,
		["BUFF"] = 2,
		["RANDOM_EQUIPMENT"] = 3,
		["RANDOM_CLUE"] = 4,
		["EQUIPMENT_SELECT"] = 5,
		["CLUE_SELECT"] = 6,
		["EQUIPMENT_DROP"] = 7,
		["CLUE_DROP"] = 8,
		["BONUS"] = 9,
		["LABYRINTH_PURSUIT"] = 10,
		["LABYRINTH_ANNIHILATION"] = 11,
		["MALEFICENTS"] = 12,
		["HIGHER_COMPRESSED"] = 13,
		["LEGION_COMPRESSED"] = 14,
		["ANY"] = 15
	};

	public static byte[] Build(byte selector, Cn110ParadoxBoardR25 catalog, Cn110ParadoxBattleStoreR26.Board board, byte mercenaryLevel = 1)
	{
		int region = board.Region;
		bool flag = ((region < 0 || region > 255) ? true : false);
		bool flag2 = flag;
		if (!flag2)
		{
			int preset = board.Preset;
			bool flag3 = ((preset < 0 || preset > 65535) ? true : false);
			flag2 = flag3;
		}
		bool flag4 = flag2 || board.Preset >= catalog.PresetCount(board.Region);
		if (!flag4)
		{
			int preset = board.Center;
			bool flag3 = ((preset < 0 || preset > 65535) ? true : false);
			flag4 = flag3;
		}
		bool flag5 = flag4;
		if (!flag5)
		{
			int preset = board.Side;
			bool flag3 = ((preset < 0 || preset > 65535) ? true : false);
			flag5 = flag3;
		}
		bool flag6 = flag5;
		if (!flag6)
		{
			int preset = board.Discovery;
			bool flag3 = ((preset < 0 || preset > 65535) ? true : false);
			flag6 = flag3;
		}
		if (flag6 || (board.Visible & -34359738368L) != 0L || (board.Cleared & -34359738368L) != 0L || (board.Cleared & ~board.Visible) != 0L)
		{
			throw new InvalidDataException("Paradox board cannot be represented by S2839");
		}
		byte[] array = new byte[226];
		array[0] = selector;
		checked
		{
			array[1] = (byte)board.Region;
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(2), (ushort)(1 + unchecked(checked(board.Region * 257 + board.Preset) % 65535)));
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(4), (ushort)board.Preset);
		}
		for (int i = 0; i < 5; i++)
		{
			for (int j = 0; j < 7; j++)
			{
				int num = i * 7 + j;
				long num2 = 1L << num;
				int num3 = 6 + num * 6;
				int value = (((board.Cleared & num2) != 0L) ? 2 : (((board.Visible & num2) != 0) ? 1 : 0));
				BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(num3), value);
				string item = catalog.Cell(board.Region, board.Preset, i, j).Type;
				if (!StageTypes.TryGetValue(item, out var value2))
				{
					throw new InvalidDataException("Unknown paradox stage type " + item);
				}
				array[num3 + 4] = value2;
				array[num3 + 5] = 1;
			}
		}
		checked
		{
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(216), (ushort)board.Center);
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(218), (ushort)board.Side);
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(220), (ushort)board.Discovery);
			array[222] = 0;
			array[223] = 0;
			array[224] = 3;
			array[225] = Math.Clamp(mercenaryLevel, (byte)1, (byte)11);
			return array;
		}
	}
}
