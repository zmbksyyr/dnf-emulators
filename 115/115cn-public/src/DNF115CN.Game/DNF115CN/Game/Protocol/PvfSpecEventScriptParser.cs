using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public static class PvfSpecEventScriptParser
{
	private static readonly HashSet<string> RaidKinds = new HashSet<string>(StringComparer.Ordinal) { "michaela all difficulty clear spec", "defiance of afterglow clear spec", "michaela normal or hard clear spec", "michaela hard clear spec" };

	public static PvfSpecEventScript SpecEvent(int eventId, PvfSpecWindow window, IReadOnlyList<PvfToken> tokens, Func<string, string?> findString)
	{
		string edition = Text(tokens, "db table name") ?? throw new InvalidDataException("Spec event script has no [db table name]");
		int num = Find(tokens, "spec id bounds");
		int lower = ((num >= 0) ? Integer(tokens, num + 1, "spec id bound") : 0);
		int upper = ((num >= 0) ? Integer(tokens, num + 2, "spec id bound") : 254);
		(DateTime?, DateTime?) tuple = Period(tokens, "event period", "/event period");
		DateTime? item = tuple.Item1;
		DateTime? item2 = tuple.Item2;
		List<PvfSpec> list = new List<PvfSpec>();
		for (int i = 0; i < tokens.Count; i++)
		{
			if (!(tokens[i].Label != "spec"))
			{
				int num2 = Close(tokens, i, "/spec");
				list.Add(Spec(tokens, i + 1, num2, findString));
				i = num2;
			}
		}
		return Script(eventId, window, edition, Integer(tokens, "level limit"), findString(Text(tokens, "reward mail info") ?? "") ?? "", item, item2, list, lower, upper);
	}

	public static PvfSpecEventScript Light(int eventId, string edition, IReadOnlyList<PvfToken> tokens, Func<string, string?> findString)
	{
		string title = findString(Text(tokens, "reward mail info") ?? "") ?? "";
		List<PvfSpec> list = new List<PvfSpec>();
		for (int i = 0; i < tokens.Count; i++)
		{
			if (tokens[i].Label != "spec info")
			{
				continue;
			}
			int num = Close(tokens, i, "/spec info");
			int num2 = -1;
			int goal = 0;
			bool character = false;
			PvfSpecReset reset = PvfSpecReset.None;
			string mission = "";
			List<int[]> list2 = new List<int[]>();
			ActivityRewardItem activityRewardItem = null;
			for (int j = i + 1; j < num; j++)
			{
				switch (tokens[j].Label)
				{
				case "id":
					num2 = Integer(tokens, j + 1, "spec id");
					break;
				case "account spec":
					character = false;
					break;
				case "character spec":
					character = true;
					break;
				case "daily reset spec":
					reset = PvfSpecReset.Daily;
					break;
				case "weekly reset spec":
					reset = PvfSpecReset.Weekly;
					break;
				case "type":
					mission = Word(tokens, j + 1);
					break;
				case "condition":
					list2.Add(Condition(tokens, j, "/condition"));
					break;
				case "goal":
					goal = Integer(tokens, j + 1, "spec goal");
					break;
				case "reward":
					activityRewardItem = Reward(tokens, j + 1);
					break;
				}
			}
			if ((object)activityRewardItem == null)
			{
				throw new InvalidDataException($"Light spec {num2} has no reward");
			}
			list.Add(Row(num2, character, reset, 4, mission, list2, goal, 1, 0, new ActivityRewardItem[1] { activityRewardItem }, 0, 0u, title, null, null, -1));
			i = num;
		}
		return Script(eventId, PvfSpecWindow.Light, edition, 0, title, null, null, list, 0, 254);
	}

	public static PvfWanderingBandTown Town(int eventId, string edition, PvfCtpTable table, Func<int, string, string?> findString)
	{
		PvfCtpTable.Record[] array = (from v in table.Root("[village]")
			orderby table.Child(v, "[no]").Values.Single().Integer
			select v).ToArray();
		if (array.Length != 4 || !array.Select((PvfCtpTable.Record v) => table.Child(v, "[no]").Values.Single().Integer).SequenceEqual(Enumerable.Range(0, 4)))
		{
			throw new InvalidDataException("Town board needs villages 0..3 (client state keeps four counters)");
		}
		PvfCtpTable.Record record = table.Single("[sub block]");
		if (table.Child(record, "[no]").Values.Single().Integer != 4)
		{
			throw new InvalidDataException("Town sub row must be village 4");
		}
		string text = table.Root("[mail info]").SingleOrDefault()?.Values.FirstOrDefault()?.Text;
		string text2;
		if (text != null)
		{
			string[] array2 = text.Split(':', 2);
			if (array2 != null && array2.Length == 2)
			{
				string s = array2[0];
				string arg = array2[1];
				if (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result))
				{
					text2 = findString(result, arg) ?? "";
					goto IL_012b;
				}
			}
		}
		text2 = "";
		goto IL_012b;
		IL_012b:
		string mailTitle = text2;
		PvfWanderingBandTown.Block[][] array3 = array.Select(Blocks).ToArray();
		bool flag = array3.Any((PvfWanderingBandTown.Block[] r) =>
		{
			int num2 = r.Length;
			return (num2 > 255 || num2 == 0) ? true : false;
		});
		if (!flag)
		{
			int num = Blocks(record).Length;
			bool flag2 = ((num > 255 || num == 0) ? true : false);
			flag = flag2;
		}
		if (flag)
		{
			throw new InvalidDataException("Town rows need 1..255 blocks");
		}
		return new PvfWanderingBandTown(eventId, edition, mailTitle, array3, Blocks(record));
		PvfWanderingBandTown.Block[] Blocks(PvfCtpTable.Record row)
		{
			return table.Children(row, "[block info]").Select((PvfCtpTable.Record block) =>
			{
				int integer = table.Child(block, "[energy]").Values.Single().Integer;
				PvfCtpTable.Value[] values = table.Child(block, "[reward]").Values;
				if (integer <= 0 || values.Length != 2 || values[0].Integer <= 0 || values[1].Integer <= 0)
				{
					throw new InvalidDataException("Town blocks need positive energy and one reward row");
				}
				return new PvfWanderingBandTown.Block((uint)integer, new ActivityRewardItem((uint)values[0].Integer, (uint)values[1].Integer));
			}).ToArray();
		}
	}

	private static PvfSpec Spec(IReadOnlyList<PvfToken> tokens, int start, int end, Func<string, string?> findString)
	{
		int num = -1;
		int goal = 0;
		int loops = 1;
		int dailyLimit = 0;
		int num2 = 0;
		int weekday = 4;
		int exclusive = -1;
		bool character = false;
		PvfSpecReset reset = PvfSpecReset.None;
		string mission = "";
		string title = "";
		List<int[]> list = new List<int[]>();
		List<ActivityRewardItem> list2 = new List<ActivityRewardItem>();
		uint points = 0u;
		DateTime? dateTime = null;
		DateTime? until = null;
		for (int i = start; i < end; i++)
		{
			string label = tokens[i].Label;
			switch (label)
			{
			case "id":
				num = Integer(tokens, i + 1, "spec id");
				break;
			case "account spec":
				character = false;
				break;
			case "character spec":
				character = true;
				break;
			case "mission type":
				mission = Word(tokens, i + 1);
				break;
			case "condition compare":
				list.Add(Condition(tokens, i, "/condition compare"));
				break;
			case "clear quest":
				mission = "clear quest";
				list.Add(new int[1] { Integer(tokens, i + 1, "quest") });
				break;
			case "daily reset spec":
				reset = PvfSpecReset.Daily;
				break;
			case "weekly reset":
				reset = PvfSpecReset.Weekly;
				weekday = Integer(tokens, i + 1, "weekly reset day");
				break;
			case "daily limit":
				dailyLimit = Integer(tokens, i + 1, "daily limit");
				break;
			case "goal count":
				goal = Integer(tokens, i + 1, "goal count");
				break;
			case "loop count":
				loops = Integer(tokens, i + 1, "loop count");
				break;
			case "reward event id":
				num2 = Integer(tokens, i + 1, "reward event id");
				break;
			case "reward item":
				list2.Add(Reward(tokens, i + 1));
				break;
			case "mail title":
				title = String(tokens, i + 1, findString);
				break;
			case "can not count if other spec completed":
				exclusive = Integer(tokens, i + 1, "exclusive spec");
				break;
			case "custom time string":
				(dateTime, until) = Period(tokens, i, "/custom time string");
				break;
			default:
				if (RaidKinds.Contains(label))
				{
					mission = label;
				}
				break;
			case null:
				break;
			}
		}
		if (num2 != 0)
		{
			if (list2.Count != 1 || list2[0].Item != 123456789)
			{
				throw new InvalidDataException($"Spec {num} point reward is not one placeholder row");
			}
			points = list2[0].Count;
			list2.Clear();
		}
		else if (list2.Count == 0)
		{
			throw new InvalidDataException($"Spec {num} has no reward");
		}
		return Row(num, character, reset, weekday, mission, list, goal, loops, dailyLimit, list2.ToArray(), num2, points, title, dateTime, until, exclusive);
	}

	private static PvfSpec Row(int id, bool character, PvfSpecReset reset, int weekday, string mission, List<int[]> conditions, int goal, int loops, int dailyLimit, ActivityRewardItem[] items, int rewardEvent, uint points, string title, DateTime? from, DateTime? until, int exclusive)
	{
		bool flag = ((id < 0 || id > 254) ? true : false);
		bool flag2 = flag;
		if (!flag2)
		{
			bool flag3 = ((goal <= 0 || goal > 32767) ? true : false);
			flag2 = flag3;
		}
		bool flag4 = flag2;
		if (!flag4)
		{
			bool flag3 = ((loops < 1 || loops > 100) ? true : false);
			flag4 = flag3;
		}
		bool flag5 = flag4;
		if (!flag5)
		{
			bool flag3 = ((weekday < 0 || weekday > 6) ? true : false);
			flag5 = flag3;
		}
		if (flag5 || mission.Length == 0)
		{
			throw new InvalidDataException($"Invalid spec row {id}");
		}
		return new PvfSpec(id, character, reset, weekday, mission, conditions.ToArray(), goal, loops, dailyLimit, items, rewardEvent, points, title, from, until, exclusive);
	}

	private static PvfSpecEventScript Script(int eventId, PvfSpecWindow window, string edition, int levelLimit, string title, DateTime? from, DateTime? until, List<PvfSpec> specs, int lower, int upper)
	{
		bool flag = specs.Count == 0 || specs.Select((PvfSpec s) => s.Id).Distinct().Count() != specs.Count || specs.Any((PvfSpec s) => s.Id < lower || s.Id > upper);
		if (!flag)
		{
			int length = edition.Length;
			bool flag2 = ((length > 128 || length == 0) ? true : false);
			flag = flag2;
		}
		if (flag)
		{
			throw new InvalidDataException($"Spec event {eventId} needs unique spec ids within its bounds");
		}
		return new PvfSpecEventScript(eventId, window, edition, levelLimit, title, from, until, specs.OrderBy((PvfSpec s) => s.Id).ToArray());
	}

	private static int[] Condition(IReadOnlyList<PvfToken> tokens, int at, string close)
	{
		List<int> list = new List<int>();
		for (int i = at + 1; i < tokens.Count && tokens[i].Label != close; i++)
		{
			if (tokens[i].Label != null)
			{
				throw new InvalidDataException("Unclosed spec condition");
			}
			if (tokens[i].IsInteger)
			{
				list.Add(tokens[i].Bits);
			}
			else if (tokens[i].Text?.Trim() != "==")
			{
				throw new InvalidDataException("Unsupported spec condition operator '" + tokens[i].Text + "'");
			}
		}
		if (list.Count == 0)
		{
			throw new InvalidDataException("Empty spec condition");
		}
		return list.ToArray();
	}

	private static (DateTime?, DateTime?) Period(IReadOnlyList<PvfToken> tokens, string open, string close)
	{
		return Period(tokens, Find(tokens, open), close);
	}

	private static (DateTime?, DateTime?) Period(IReadOnlyList<PvfToken> tokens, int at, string close)
	{
		if (at < 0)
		{
			return (null, null);
		}
		if (at + 3 >= tokens.Count || tokens[at + 3].Label != close)
		{
			throw new InvalidDataException("Malformed spec time block before [" + close + "]");
		}
		return (Time(tokens[at + 1].Text), Time(tokens[at + 2].Text));
	}

	private static DateTime Time(string? text)
	{
		if (!DateTime.TryParseExact(text?.Trim(), "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var result))
		{
			throw new InvalidDataException("Invalid spec event time '" + text + "'");
		}
		return result;
	}

	private static ActivityRewardItem Reward(IReadOnlyList<PvfToken> tokens, int at)
	{
		int num = Integer(tokens, at, "reward item");
		int num2 = Integer(tokens, at + 1, "reward count");
		if (num <= 0 || num2 <= 0)
		{
			throw new InvalidDataException("Spec reward rows need a positive item and count");
		}
		return new ActivityRewardItem((uint)num, (uint)num2);
	}

	private static string String(IReadOnlyList<PvfToken> tokens, int at, Func<string, string?> findString)
	{
		string arg = ((at >= tokens.Count || tokens[at].Label != null) ? "" : (tokens[at].Text?.Trim() ?? ""));
		return findString(arg) ?? "";
	}

	private static int Close(IReadOnlyList<PvfToken> tokens, int open, string close)
	{
		for (int i = open + 1; i < tokens.Count; i++)
		{
			if (tokens[i].Label == close)
			{
				return i;
			}
		}
		throw new InvalidDataException("Unclosed spec block, expected [" + close + "]");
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

	private static string Word(IReadOnlyList<PvfToken> tokens, int at)
	{
		if (at < tokens.Count && tokens[at].Label == null)
		{
			string text = tokens[at].Text;
			if (text != null)
			{
				return text.Trim().ToLowerInvariant();
			}
		}
		throw new InvalidDataException("Spec mission type has no text");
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
