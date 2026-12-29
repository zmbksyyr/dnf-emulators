using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace DNF115CN.Game.Protocol;








public static class Cn115DungeonDifficulty
{
	public const int MaximumSlots = 256;

	private const string LevelTag = "[difficulty level]";

	private const string SizeTag = "[difficulty size]";

	/// <summary>
	/// PVF 声明的难度槽（逐槽判定，含 0=普通）；PVF 未声明任何难度表时返回 null，
	/// 由调用方决定回填（固定难度副本回填 ObjectRaidDifficulties）。
	/// </summary>
	public static byte[] Declared(IReadOnlyDictionary<string, List<object[]>> fields)
	{
		List<int[]> rows = Rows(fields);
		int? size = Size(fields);
		if (rows.Count == 0 && !size.HasValue)
		{
			return null;
		}
		return Slots(rows, size);
	}

	public static byte[] Declared(JsonElement fields)
	{
		List<int[]> rows = Rows(fields);
		int? size = Size(fields);
		if (rows.Count == 0 && !size.HasValue)
		{
			return null;
		}
		return Slots(rows, size);
	}

	/// <summary>入场放行档位：PVF 声明则逐槽放行，未声明则整份回填固定难度档位。</summary>
	public static byte[] EntrySlots(IReadOnlyDictionary<string, List<object[]>> fields, byte[] fixedDifficultySlots)
	{
		return Declared(fields) ?? Copy(fixedDifficultySlots);
	}

	public static byte[] EntrySlots(JsonElement fields, byte[] fixedDifficultySlots)
	{
		return Declared(fields) ?? Copy(fixedDifficultySlots);
	}

	/// <summary>
	/// 作者指定难度（任务 [dungeon info] / [int data]）在声明槽位中的落点，用于挑初始难度；
	/// 作者未指定（&lt;0）时返回全部声明槽位，声明缺失时返回空数组。
	/// </summary>
	public static byte[] StorySlots(JsonElement fields, int objectiveDifficulty)
	{
		return Narrow(Declared(fields), objectiveDifficulty);
	}

	public static byte[] StorySlots(IReadOnlyDictionary<string, List<object[]>> fields, int objectiveDifficulty)
	{
		return Narrow(Declared(fields), objectiveDifficulty);
	}

	private static byte[] Narrow(byte[] declared, int objectiveDifficulty)
	{
		if (declared == null)
		{
			return Array.Empty<byte>();
		}
		if (objectiveDifficulty < 0)
		{
			return declared;
		}
		return declared.Where((byte slot) => slot == objectiveDifficulty).ToArray();
	}

	private static byte[] Copy(byte[] slots)
	{
		return (slots == null) ? Array.Empty<byte>() : (byte[])slots.Clone();
	}

	private static byte[] Slots(List<int[]> rows, int? size)
	{
		SortedSet<byte> slots = new SortedSet<byte> { 0 };
		if (rows.Count != 0)
		{
			// 首行即逐槽开关；多行表的后续行不参与放行判定。
			int[] first = rows[0];
			if (first.Length == 0 || first.Length > MaximumSlots)
			{
				throw new InvalidDataException("Ambiguous PVF dungeon difficulty slots");
			}
			for (int slot = 1; slot < first.Length; slot++)
			{
				if (first[slot] > 0)
				{
					slots.Add(checked((byte)slot));
				}
			}
		}
		else if (size.HasValue)
		{
			for (int slot = 1; slot < size.Value; slot++)
			{
				slots.Add(checked((byte)slot));
			}
		}
		if (size.HasValue)
		{
			int limit = size.Value;
			if (limit < 1 || limit > MaximumSlots)
			{
				throw new InvalidDataException("Ambiguous PVF story difficulty size");
			}
			slots.RemoveWhere((byte slot) => slot >= limit);
		}
		return slots.ToArray();
	}

	private static List<int[]> Rows(IReadOnlyDictionary<string, List<object[]>> fields)
	{
		List<int[]> rows = new List<int[]>();
		if (fields == null || !fields.TryGetValue(LevelTag, out List<object[]> values) || values == null || values.Count == 0)
		{
			return rows;
		}
		foreach (object[] row in values)
		{
			if (row == null || row.Length == 0)
			{
				throw new InvalidDataException("Ambiguous PVF dungeon difficulty slots");
			}
			int[] cells = new int[row.Length];
			for (int i = 0; i < row.Length; i++)
			{
				if (!(row[i] is int value))
				{
					throw new InvalidDataException("Ambiguous PVF dungeon difficulty slots");
				}
				cells[i] = value;
			}
			rows.Add(cells);
		}
		return rows;
	}

	private static List<int[]> Rows(JsonElement fields)
	{
		List<int[]> rows = new List<int[]>();
		if (fields.ValueKind != JsonValueKind.Object || !fields.TryGetProperty(LevelTag, out JsonElement level))
		{
			return rows;
		}
		if (level.ValueKind != JsonValueKind.Array || level.GetArrayLength() == 0)
		{
			throw new InvalidDataException("Ambiguous PVF dungeon difficulty slots");
		}
		foreach (JsonElement row in level.EnumerateArray())
		{
			if (row.ValueKind != JsonValueKind.Array)
			{
				throw new InvalidDataException("Ambiguous PVF dungeon difficulty slots");
			}
			int[] cells = new int[row.GetArrayLength()];
			int index = 0;
			foreach (JsonElement cell in row.EnumerateArray())
			{
				if (cell.ValueKind != JsonValueKind.Number || !cell.TryGetInt32(out cells[index]))
				{
					throw new InvalidDataException("Ambiguous PVF dungeon difficulty slots");
				}
				index++;
			}
			if (cells.Length == 0)
			{
				throw new InvalidDataException("Ambiguous PVF dungeon difficulty slots");
			}
			rows.Add(cells);
		}
		return rows;
	}

	private static int? Size(IReadOnlyDictionary<string, List<object[]>> fields)
	{
		if (fields == null || !fields.TryGetValue(SizeTag, out List<object[]> values) || values == null || values.Count == 0)
		{
			return null;
		}
		int? size = null;
		foreach (object[] row in values)
		{
			if (row == null || row.Length != 1 || !(row[0] is int value))
			{
				throw new InvalidDataException("Ambiguous PVF story difficulty size");
			}
			if (size.HasValue && size.Value != value)
			{
				throw new InvalidDataException("Ambiguous PVF story difficulty size");
			}
			size = value;
		}
		return size;
	}

	private static int? Size(JsonElement fields)
	{
		if (fields.ValueKind != JsonValueKind.Object || !fields.TryGetProperty(SizeTag, out JsonElement size))
		{
			return null;
		}
		if (size.ValueKind != JsonValueKind.Array || size.GetArrayLength() == 0)
		{
			throw new InvalidDataException("Ambiguous PVF story difficulty size");
		}
		int? value = null;
		foreach (JsonElement row in size.EnumerateArray())
		{
			if (row.ValueKind != JsonValueKind.Array || row.GetArrayLength() != 1)
			{
				throw new InvalidDataException("Ambiguous PVF story difficulty size");
			}
			if (row[0].ValueKind != JsonValueKind.Number || !row[0].TryGetInt32(out int slotCount))
			{
				throw new InvalidDataException("Ambiguous PVF story difficulty size");
			}
			if (value.HasValue && value.Value != slotCount)
			{
				throw new InvalidDataException("Ambiguous PVF story difficulty size");
			}
			value = slotCount;
		}
		return value;
	}
}
