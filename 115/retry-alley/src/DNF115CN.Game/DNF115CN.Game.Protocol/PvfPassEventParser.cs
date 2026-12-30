using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public static class PvfPassEventParser
{
	public static PvfPassEvent Pass(int eventId, string path, PvfCtpTable table, string? titleLabel, Func<int, string, string?> find)
	{
		PvfPassEvent.Mission[] missions = table.Root("[mission]").Select(delegate(PvfCtpTable.Record row)
		{
			PvfCtpTable.Value[] values2 = row.Values;
			bool flag3 = values2.Length != 11 || values2[0].Integer <= 0 || values2[0].Integer > 65535 || values2[1].Integer <= 0 || values2[2].Integer <= 0 || values2[5].Integer < -1;
			if (!flag3)
			{
				int integer = values2[9].Integer;
				bool flag4 = (uint)integer <= 1u;
				flag3 = !flag4;
			}
			if (flag3)
			{
				throw new InvalidDataException("Pass missions need id, goal, exp, type, title and the weekly flag");
			}
			return new PvfPassEvent.Mission(values2[0].Integer, values2[1].Integer, values2[2].Integer, values2[3].Integer, Text(values2[4].Text ?? ""), values2[9].Integer == 1, (uint)Math.Max(values2[5].Integer, 0));
		}).ToArray();
		if (missions.Length == 0 || missions.Select((PvfPassEvent.Mission m) => m.Id).Distinct().Count() != missions.Length)
		{
			throw new InvalidDataException("Pass missions need distinct IDs");
		}
		int[] array = Ints("[daily mission]");
		int[] array2 = OptionalInts("[repeat mission]");
		int[] seasonMissions = OptionalInts("[season mission]");
		if (array.Length == 0 || array.Length % 4 != 0 || array2.Length % 8 != 0 || seasonMissions.Length != 0 && seasonMissions.Length != PassStateFrame.SeasonSlots || array.Concat(array2).Concat(seasonMissions).Any((int id) => id != 0 && missions.All((PvfPassEvent.Mission m) => m.Id != id)))
		{
			throw new InvalidDataException("Pass schedule needs whole days and weeks of known missions");
		}
		if (array.Chunk(4).Any((int[] day) => day.Count((int id) => id != 0) > 4) || array2.Chunk(8).Any((int[] week) => week.Count((int id) => id != 0) > 8))
		{
			throw new InvalidDataException("Pass schedule exceeds the client rows");
		}
		int[] array3 = Ints("[weekly gainable exp]");
		if (array3.Length % 2 != 0 || array3.Chunk(2).Select((int[] pair, int week) => pair[0] == week && pair[1] > 0).Contains(value: false))
		{
			throw new InvalidDataException("Pass weekly caps need consecutive weeks");
		}
		int[] array4 = Ints("[exp table]");
		if (array4.Length < 4 || array4.Length % 2 != 0 || array4.Chunk(2).Select((int[] pair, int i) => pair[0] == i + 1 && pair[1] >= 0).Contains(value: false) || array4[^1] != 0 || array4.Chunk(2).SkipLast(1).Any((int[] pair) => pair[1] <= 0))
		{
			throw new InvalidDataException("Pass exp table needs consecutive levels ending at 0");
		}
		if (array4.Length / 2 > 64)
		{
			throw new InvalidDataException("Pass levels exceed the 64-bit claim masks (N2998)");
		}
		List<PvfPassEvent.Reward> list = new List<PvfPassEvent.Reward>();
		foreach (PvfCtpTable.Record item in table.Root("[level reward]"))
		{
			int[] array5 = item.Values.Select((PvfCtpTable.Value x) => x.Integer).ToArray();
			int num = array5.Length;
			bool flag = ((num == 4 || num == 7) ? true : false);
			if (!flag || array5[0] < 1 || array5[0] > array4.Length / 2)
			{
				throw new InvalidDataException("Invalid pass level reward row");
			}
			for (int num2 = 1; num2 + 2 < array5.Length; num2 += 3)
			{
				flag = array5[num2] <= 0 || array5[num2 + 1] <= 0;
				if (!flag)
				{
					num = array5[num2 + 2];
					bool flag2 = (uint)num <= 1u;
					flag = !flag2;
				}
				if (flag)
				{
					throw new InvalidDataException("Invalid pass reward entry");
				}
				list.Add(new PvfPassEvent.Reward(array5[0], array5[num2 + 2], (uint)array5[num2], (uint)array5[num2 + 1]));
			}
		}
		if ((from r in list
			group r by (Level: r.Level, Tier: r.Tier)).Any((IGrouping<(int Level, int Tier), PvfPassEvent.Reward> g) => g.Count() > 1))
		{
			throw new InvalidDataException("Duplicate pass reward");
		}
		IReadOnlyList<PvfCtpTable.Record> readOnlyList = table.Root("[event period]");
		if (readOnlyList != null && readOnlyList.Count == 1)
		{
			PvfCtpTable.Record record = readOnlyList[0];
			if (record.Values.Length == 2)
			{
				PvfCtpTable.Value[] values = record.Values;
				DateTimeOffset seasonEnd = Date(values[1]);
				DateTimeOffset dateTimeOffset = seasonEnd.AddDays(-(array.Length / 4));
				if (dateTimeOffset < Date(values[0]))
				{
					throw new InvalidDataException("Pass schedule exceeds its event period");
				}
				int[] array6 = Ints("[certificate index]");
				if (array6 != null && array6.Length == 1)
				{
					int num3 = array6[0];
					if (num3 > 0)
					{
						uint certificate = (uint)num3;
						readOnlyList = table.Root("[postal]");
						string[] array7;
						if (readOnlyList != null && readOnlyList.Count == 1)
						{
							PvfCtpTable.Record record2 = readOnlyList[0];
							array7 = record2.Values.Select((PvfCtpTable.Value v) => Text(v.Text ?? "")).ToArray();
						}
						else
						{
							array7 = Array.Empty<string>();
						}
						string[] source = array7;
						return new PvfPassEvent(eventId, $"{path}@{dateTimeOffset:yyyy-MM-dd}", dateTimeOffset, seasonEnd, missions, array, array2, seasonMissions, (from pair in array3.Chunk(2)
							select pair[1]).ToArray(), (from pair in array4.Chunk(2)
							select pair[1]).ToArray(), list.ToArray(), certificate, Text(titleLabel ?? ""), source.ElementAtOrDefault(0) ?? "", source.ElementAtOrDefault(2) ?? "");
					}
				}
				throw new InvalidDataException("Pass needs a certificate");
			}
		}
		throw new InvalidDataException("Pass needs one event period");
		static DateTimeOffset Date(PvfCtpTable.Value value)
		{
			string text = value.Text;
			if (text == null || !DateTime.TryParseExact(text, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var result))
			{
				throw new InvalidDataException("Invalid pass event period");
			}
			return new DateTimeOffset(result, TimeSpan.FromHours(8));
		}
		int[] Ints(string key)
		{
			IReadOnlyList<PvfCtpTable.Record> readOnlyList2 = table.Root(key);
			if (readOnlyList2 == null || readOnlyList2.Count != 1)
			{
				throw new InvalidDataException("Pass table needs one " + key);
			}
			PvfCtpTable.Record record3 = readOnlyList2[0];
			return record3.Values.Select((PvfCtpTable.Value v) => v.Integer).ToArray();
		}
		int[] OptionalInts(string key)
		{
			IReadOnlyList<PvfCtpTable.Record> readOnlyList2 = table.Root(key);
			if (readOnlyList2.Count == 0)
			{
				return Array.Empty<int>();
			}
			if (readOnlyList2.Count != 1)
			{
				throw new InvalidDataException("Pass table needs at most one " + key);
			}
			return readOnlyList2[0].Values.Select((PvfCtpTable.Value v) => v.Integer).ToArray();
		}
		string Text(string label)
		{
			string[] array8 = label.Split(':', 2);
			if (array8 != null && array8.Length == 2)
			{
				string s = array8[0];
				string arg = array8[1];
				if (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result))
				{
					return find(result, arg) ?? "";
				}
			}
			return "";
		}
	}

	public static IReadOnlyDictionary<int, string> System(PvfCtpTable table)
	{
		return (from row in table.Root("[pass]")
			where row.Values.Length >= 2
			select row).ToDictionary((PvfCtpTable.Record row) => row.Values[0].Integer, (PvfCtpTable.Record row) => row.Values[1].Text ?? "");
	}
}
