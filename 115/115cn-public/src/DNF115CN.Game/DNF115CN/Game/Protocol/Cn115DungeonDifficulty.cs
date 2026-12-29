using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace DNF115CN.Game.Protocol;

public static class Cn115DungeonDifficulty
{
	public static byte[] StorySlots(JsonElement fields, int objectiveDifficulty)
	{
		SortedSet<byte> sortedSet = new SortedSet<byte> { 0 };
		if (fields.TryGetProperty("[difficulty level]", out var value))
		{
			if (value.GetArrayLength() == 0 || value[0].GetArrayLength() > 256)
			{
				throw new InvalidDataException("Ambiguous PVF dungeon difficulty slots");
			}
			JsonElement[] values = value[0].EnumerateArray().ToArray();
			if (value.EnumerateArray().Skip(1).Any((JsonElement row) => !(from v in row.EnumerateArray()
				select v.GetInt32()).SequenceEqual(values.Select((JsonElement v) => v.GetInt32()))))
			{
				throw new InvalidDataException("Conflicting PVF dungeon difficulty slots");
			}
			for (int num = 1; num < values.Length; num++)
			{
				if (values[num].GetInt32() > 0)
				{
					sortedSet.Add(checked((byte)num));
				}
			}
		}
		if (fields.TryGetProperty("[difficulty size]", out var size))
		{
			bool flag = size.GetArrayLength() != 1 || size[0].GetArrayLength() != 1;
			if (!flag)
			{
				int @int = size[0][0].GetInt32();
				bool flag2 = ((@int < 1 || @int > 256) ? true : false);
				flag = flag2;
			}
			if (flag)
			{
				throw new InvalidDataException("Ambiguous PVF story difficulty size");
			}
			sortedSet.RemoveWhere((byte slot) => slot >= size[0][0].GetInt32());
		}
		return sortedSet.Where((byte slot) => objectiveDifficulty == -1 || slot == objectiveDifficulty).ToArray();
	}
}
