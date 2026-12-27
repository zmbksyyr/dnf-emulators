using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfDungeonIncountCatalog
{
	public sealed record Entry(int[] Dungeons, int DailyLimit, int WeeklyLimit, int ResetDay)
	{
		public bool IsWeekly => WeeklyLimit > 0;
		public int ActiveLimit => IsWeekly ? WeeklyLimit : DailyLimit;
	}

	public const string Path = PvfSingleDungeonCatalog.Path;

	public int DefaultWeeklyResetDay { get; }

	public IReadOnlyList<Entry> Entries { get; }

	public IReadOnlyDictionary<int, Entry> ByDungeon { get; }

	public PvfDungeonIncountCatalog(IReadOnlyList<PvfToken> tokens)
	{
		int weeklyResetDay = 4;
		foreach (IReadOnlyList<PvfToken> resetContainer in PvfSpecialFields.Blocks(tokens, "dungeon incount reset info"))
		{
			foreach (IReadOnlyList<PvfToken> block in PvfSpecialFields.Blocks(resetContainer, "reset info"))
			{
				int[] row = block.Where(t => t.IsInteger).Select(t => t.Bits).ToArray();
				if (row.Length >= 2 && row[0] == 1 && row[1] is >= 0 and <= 6)
				{
					weeklyResetDay = row[1];
				}
			}
		}
		DefaultWeeklyResetDay = weeklyResetDay;

		Dictionary<int, int> specialResetDays = new();
		foreach (IReadOnlyList<PvfToken> block in PvfSpecialFields.Blocks(tokens, "special weekly reset day"))
		{
			int[] specialRow = block.Where(t => t.IsInteger).Select(t => t.Bits).ToArray();
			if (specialRow.Length % 2 != 0)
			{
				throw new InvalidDataException("Invalid [special weekly reset day] pair list");
			}
			for (int i = 0; i < specialRow.Length; i += 2)
			{
				int dgn = specialRow[i];
				int day = specialRow[i + 1];
				if (dgn > 0 && day is >= 0 and <= 6)
				{
					specialResetDays[dgn] = day;
				}
			}
		}

		int[] raw = PvfSpecialFields.Integers(tokens, "dungeon incount info");
		List<Entry> entries = new();
		Dictionary<int, Entry> byDungeon = new();
		int cursor = 0;
		while (cursor < raw.Length)
		{
			if (cursor + 2 >= raw.Length)
			{
				throw new InvalidDataException("Truncated [dungeon incount info] entry header");
			}
			_ = raw[cursor++]; // reset kind flag (0)
			int count = raw[cursor++];
			if (count <= 0 || cursor + count + 3 > raw.Length)
			{
				throw new InvalidDataException($"Invalid [dungeon incount info] dungeon count {count} at offset {cursor}");
			}
			int[] dungeons = new int[count];
			for (int i = 0; i < count; i++)
			{
				int dgn = raw[cursor++];
				if (dgn <= 0)
				{
					throw new InvalidDataException($"Invalid [dungeon incount info] dungeon index {dgn}");
				}
				dungeons[i] = dgn;
			}
			int dailyLimit = raw[cursor++];
			_ = raw[cursor++]; // flag2 (0/1)
			int weeklyLimit = raw[cursor++];
			int resetDay = weeklyResetDay;
			foreach (int dgn in dungeons)
			{
				if (specialResetDays.TryGetValue(dgn, out int customDay))
				{
					resetDay = customDay;
					break;
				}
			}
			Entry entry = new(dungeons, dailyLimit, weeklyLimit, resetDay);
			entries.Add(entry);
			foreach (int dgn in dungeons)
			{
				byDungeon[dgn] = entry;
			}
		}

		Entries = entries.ToArray();
		ByDungeon = byDungeon.ToFrozenDictionary();
	}

	public Entry? Find(int dungeon) => ByDungeon.GetValueOrDefault(dungeon);

	public static string Period(Entry entry, DateTimeOffset now, TimeSpan offset, TimeSpan reset)
	{
		if (reset < TimeSpan.Zero || reset >= TimeSpan.FromDays(1))
		{
			throw new ArgumentOutOfRangeException(nameof(reset));
		}
		DateTime shifted = now.ToOffset(offset).DateTime - reset;
		if (!entry.IsWeekly)
		{
			return shifted.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
		}
		int back = ((int)shifted.DayOfWeek - entry.ResetDay + 7) % 7;
		return shifted.Date.AddDays(-back).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
	}
}
