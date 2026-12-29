using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public static class PvfActivityEventScriptParser
{
	public static PvfAttendanceDailyScript Attendance(IReadOnlyList<PvfToken> tokens, Func<string, string?> findString)
	{
		string edition = Text(tokens, "db table name") ?? throw new InvalidDataException("Attendance script has no [db table name]");
		List<PvfAttendanceDailyScript.Day> list = new List<PvfAttendanceDailyScript.Day>();
		int? num = null;
		List<ActivityRewardItem> list2 = new List<ActivityRewardItem>();
		bool special = false;
		for (int i = 0; i < tokens.Count; i++)
		{
			switch (tokens[i].Label)
			{
			case "reward info":
				num = null;
				list2.Clear();
				special = false;
				break;
			case "day":
				num = Integer(tokens, i + 1, "day");
				break;
			case "special reward":
				special = true;
				break;
			case "reward items":
			{
				for (int j = i + 1; j < tokens.Count && tokens[j].Label == null; j += 2)
				{
					list2.Add(Reward(tokens, j));
				}
				break;
			}
			case "/reward info":
				if (num.HasValue)
				{
					int valueOrDefault = num.GetValueOrDefault();
					if (valueOrDefault >= 0 && list2.Count != 0)
					{
						list.Add(new PvfAttendanceDailyScript.Day(valueOrDefault, list2.ToArray(), special));
						break;
					}
				}
				throw new InvalidDataException("Attendance reward row lacks a day or items");
			}
		}
		int count = list.Count;
		bool flag = ((count > 28 || count == 0) ? true : false);
		if (flag || !list.Select((PvfAttendanceDailyScript.Day d) => d.Index).Order().SequenceEqual(Enumerable.Range(0, list.Count)))
		{
			throw new InvalidDataException("Attendance days must be 0..N-1 within the client's 28 slots");
		}
		string arg = Text(tokens, "reward mail title") ?? "";
		return new PvfAttendanceDailyScript(edition, Integer(tokens, "allow accumulate attendance") != 0, Integer(tokens, "level limit"), findString(arg) ?? "", Integer(tokens, "first login open popup") != 0, list.OrderBy((PvfAttendanceDailyScript.Day d) => d.Index).ToArray());
	}

	public static PvfHoneyTimeScript HoneyTime(IReadOnlyList<PvfToken> tokens)
	{
		int num = Find(tokens, "control panel");
		if (num >= 0 && num + 1 < tokens.Count)
		{
			string text = tokens[num + 1].Text;
			if (text != null && text.Length > 0)
			{
				string edition = text;
				PvfHoneyTimeScript.Tier[][] array = new PvfHoneyTimeScript.Tier[2][];
				for (int i = 0; i < tokens.Count; i++)
				{
					if (tokens[i].Label != "daily reward info")
					{
						continue;
					}
					int num2 = -1;
					PvfHoneyTimeScript.Tier[] array2 = null;
					for (int j = i + 1; j < tokens.Count && tokens[j].Label != "/daily reward info"; j++)
					{
						if (tokens[j].Label == "week type")
						{
							num2 = WeekType(tokens[j + 1].Text);
						}
						if (tokens[j].Label == "reward items")
						{
							array2 = Tiers(tokens, j + 1, 6);
						}
					}
					if (num2 < 0 || array2 == null || array[num2] != null)
					{
						throw new InvalidDataException("Honey time daily rows need one weekday and one weekend tier list");
					}
					array[num2] = array2;
				}
				if (array.Any((PvfHoneyTimeScript.Tier[] d) => d == null))
				{
					throw new InvalidDataException("Honey time script lacks weekday or weekend tiers");
				}
				uint[] array3 = new uint[2];
				int num3 = Find(tokens, "daily accumulated time");
				int num4 = num3 + 1;
				while (num3 >= 0 && num4 + 1 < tokens.Count && tokens[num4].Label == null)
				{
					array3[WeekType(tokens[num4].Text)] = checked((uint)Integer(tokens, num4 + 1, "daily accumulated time"));
					num4 += 2;
				}
				if (array3.Any((uint l) => l == 0))
				{
					throw new InvalidDataException("Honey time script lacks daily accumulated time");
				}
				int num5 = Find(tokens, "period reward item");
				return new PvfHoneyTimeScript(edition, Word(tokens, "daily reward autoget") == "true", array, array3, (num5 < 0) ? Array.Empty<PvfHoneyTimeScript.Tier>() : Tiers(tokens, num5 + 1, 5));
			}
		}
		throw new InvalidDataException("Honey time script has no [control panel] name");
	}

	public static PvfPeriodConnectionScript PeriodConnection(IReadOnlyList<PvfToken> tokens, Func<string, string?> findString)
	{
		string edition = Text(tokens, "db table name") ?? throw new InvalidDataException("Weekly sign-in script has no [db table name]");
		List<PvfPeriodConnectionScript.Week> list = new List<PvfPeriodConnectionScript.Week>();
		int num = Find(tokens, "keeping connection info as period");
		int num2 = num + 1;
		while (num >= 0 && num2 + 5 < tokens.Count && tokens[num2].Label == null)
		{
			int num3 = Integer(tokens, num2, "week");
			int num4 = Integer(tokens, num2 + 1, "week seconds");
			if (num3 != list.Count + 1 || num4 <= 0)
			{
				throw new InvalidDataException("Weekly sign-in weeks must be numbered 1..N with positive seconds");
			}
			list.Add(new PvfPeriodConnectionScript.Week(num3, (uint)num4, Reward(tokens, num2 + 2), findString(tokens[num2 + 4].Text ?? "") ?? ""));
			num2 += 6;
		}
		List<PvfPeriodConnectionScript.Accumulated> list2 = new List<PvfPeriodConnectionScript.Accumulated>();
		num = Find(tokens, "accu reward info");
		int num5 = num + 1;
		while (num >= 0 && num5 + 4 < tokens.Count && tokens[num5].Label == null)
		{
			int num6 = Integer(tokens, num5, "accumulated count");
			int num7;
			if (list2.Count != 0)
			{
				num7 = list2[list2.Count - 1].Count;
			}
			else
			{
				num7 = 0;
			}
			if (num6 <= num7)
			{
				throw new InvalidDataException("Accumulated sign-in counts must increase");
			}
			list2.Add(new PvfPeriodConnectionScript.Accumulated(num6, Reward(tokens, num5 + 1), findString(tokens[num5 + 3].Text ?? "") ?? ""));
			num5 += 5;
		}
		int count = list.Count;
		bool flag = ((count > 31 || count == 0) ? true : false);
		if (flag || list2.Count > 31 || list2.Any((PvfPeriodConnectionScript.Accumulated r) => r.Count > 31))
		{
			throw new InvalidDataException("Weekly sign-in rows must fit the client's 32-bit week and reward masks");
		}
		return new PvfPeriodConnectionScript(edition, list.ToArray(), list2.ToArray(), Integer(tokens, "click button on accu reward") != 0, (uint)Math.Max(0, Integer(tokens, "add sec on proper dungeon clear")), Integer(tokens, "level limit"));
	}

	private static PvfHoneyTimeScript.Tier[] Tiers(IReadOnlyList<PvfToken> tokens, int start, int width)
	{
		List<PvfHoneyTimeScript.Tier> list = new List<PvfHoneyTimeScript.Tier>();
		for (int i = start; i + width - 1 < tokens.Count && tokens[i].Label == null; i += width)
		{
			int num = Integer(tokens, i + 3, "tier duration");
			if (num <= 0)
			{
				throw new InvalidDataException("Honey time tiers need positive durations");
			}
			list.Add(new PvfHoneyTimeScript.Tier(list.Count + 1, Reward(tokens, i + 1), (uint)num));
		}
		return list.ToArray();
	}

	private static ActivityRewardItem Reward(IReadOnlyList<PvfToken> tokens, int at)
	{
		int num = Integer(tokens, at, "reward item");
		int num2 = Integer(tokens, at + 1, "reward count");
		if (num <= 0 || num2 <= 0)
		{
			throw new InvalidDataException("Activity reward rows need a positive item and count");
		}
		return new ActivityRewardItem((uint)num, (uint)num2);
	}

	private static int WeekType(string? text)
	{
		string text2 = text?.Trim().ToLowerInvariant();
		if (!(text2 == "weekday"))
		{
			if (text2 == "weekend")
			{
				return 1;
			}
			throw new InvalidDataException("Unknown honey time week type '" + text + "'");
		}
		return 0;
	}

	private static int Find(IReadOnlyList<PvfToken> tokens, string label)
	{
		for (int i = 0; i < tokens.Count; i++)
		{
			if (tokens[i].Label == label)
			{
				return i;
			}
		}
		return -1;
	}

	private static string? Text(IReadOnlyList<PvfToken> tokens, string label)
	{
		int num = Find(tokens, label);
		if (num < 0 || num + 1 >= tokens.Count || tokens[num + 1].Label != null)
		{
			return null;
		}
		return tokens[num + 1].Text?.Trim();
	}

	private static string? Word(IReadOnlyList<PvfToken> tokens, string label)
	{
		return Text(tokens, label)?.ToLowerInvariant();
	}

	private static int Integer(IReadOnlyList<PvfToken> tokens, string label)
	{
		int num = Find(tokens, label);
		if (num >= 0)
		{
			return Integer(tokens, num + 1, label);
		}
		return 0;
	}

	private static int Integer(IReadOnlyList<PvfToken> tokens, int at, string what)
	{
		if (at >= tokens.Count)
		{
			throw new InvalidDataException("Missing " + what + " value");
		}
		PvfToken pvfToken = tokens[at];
		if (pvfToken.IsInteger)
		{
			return pvfToken.Bits;
		}
		string text = pvfToken.Text;
		if (text != null && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result))
		{
			return result;
		}
		throw new InvalidDataException("Invalid " + what + " value");
	}
}
