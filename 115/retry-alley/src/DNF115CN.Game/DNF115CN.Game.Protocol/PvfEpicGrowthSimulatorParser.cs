using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public static class PvfEpicGrowthSimulatorParser
{
	public const string Directory = "live/event/chn/2022/1027_epicgrowthsimulator";

	public static PvfEpicGrowthSimulator Parse(Func<string, IReadOnlyList<PvfToken>> read, Func<string, string?> title)
	{
		IReadOnlyList<PvfToken> readOnlyList = read("common.cos");
		PvfToken[] array = Values(readOnlyList, "mail info");
		object obj;
		if (array.Length != 0)
		{
			string text = array[0].Text;
			if (text != null && text.Length > 0)
			{
				obj = title(text.Trim()) ?? "";
				goto IL_0058;
			}
		}
		obj = "";
		goto IL_0058;
		IL_0058:
		string mailTitle = (string)obj;
		int num = Integer(readOnlyList, "minimum clear time");
		int[] array2 = Integers(readOnlyList, "fatigue buff duration");
		int num2 = Integer(readOnlyList, "all buff duration");
		if (num <= 0 || array2 == null || array2.Length != 2 || array2[0] <= 0 || array2[1] < 0 || num2 <= 0)
		{
			throw new InvalidDataException("2662 needs clear time and buff durations");
		}
		List<PvfEpicGrowthSimulator.BookReward> list = new List<PvfEpicGrowthSimulator.BookReward>();
		foreach (int[] item4 in Rows(Integers(readOnlyList, "book reward"), 10))
		{
			int num3 = item4[0];
			if ((num3 < 0 || num3 >= 12) ? true : false)
			{
				throw new InvalidDataException("2662 book rewards need sets 0..11");
			}
			for (int i = 0; i < 3; i++)
			{
				int num4 = item4[1 + i * 3];
				int num5 = item4[2 + i * 3];
				int num6 = item4[3 + i * 3];
				if (PvfEpicGrowthSimulator.Rank(num4) < 1 || num5 <= 0 || num6 <= 0)
				{
					throw new InvalidDataException("Invalid 2662 book reward");
				}
				list.Add(new PvfEpicGrowthSimulator.BookReward(item4[0], i, num4, (uint)num5, (uint)num6));
			}
		}
		PvfEpicGrowthSimulator.ShopRow[] shop = Rows(Integers(readOnlyList, "shop info"), 6).Select(delegate(int[] r)
		{
			int num12 = r[0];
			int num13;
			if (num12 >= 1 && num12 <= 10)
			{
				num12 = r[1];
				if (num12 >= 0 && num12 <= 4 && r[2] > 0)
				{
					num13 = ((r[3] > 0) ? 1 : 0);
					goto IL_0028;
				}
			}
			num13 = 0;
			goto IL_0028;
			IL_0028:
			bool flag = (byte)num13 != 0;
			if (flag)
			{
				num12 = r[4];
				bool flag2 = (uint)(num12 - 1) <= 1u;
				flag = flag2;
			}
			if (!flag || r[5] <= 0)
			{
				throw new InvalidDataException("Invalid 2662 shop row");
			}
			return new PvfEpicGrowthSimulator.ShopRow(r[0], r[1], r[2], r[3], r[4], (uint)r[5]);
		}).ToArray();
		int num7 = Find(readOnlyList, "oath box info");
		int[] oathBoxItems = ((num7 < 0) ? Array.Empty<int>() : Integers(readOnlyList, "select items", num7));
		List<int> list2 = new List<int>();
		int num8 = Find(readOnlyList, "grade list");
		int num9 = num8 + 1;
		while (num8 >= 0 && num9 + 5 < readOnlyList.Count && readOnlyList[num9].Label == null)
		{
			list2.AddRange(new global::_003C_003Ez__ReadOnlyArray<int>(new int[2]
			{
				Integer(readOnlyList, num9, "grade"),
				Integer(readOnlyList, num9 + 1, "grade points")
			}));
			num9 += 6;
		}
		if (list2.Count == 0)
		{
			throw new InvalidDataException("2662 needs a grade list");
		}
		List<PvfEpicGrowthSimulator.Item> items = new List<PvfEpicGrowthSimulator.Item>();
		foreach (IReadOnlyList<PvfToken> item5 in Blocks(read("iteminfo.cos"), "item info"))
		{
			string text2 = Text(item5, "type") ?? "";
			items.Add(new PvfEpicGrowthSimulator.Item(Integer(item5, "index"), (uint)Integer(item5, "real index"), Integer(item5, "part set index"), Integer(item5, "set point"), Integer(item5, "rarity"), text2 == "equ"));
		}
		if (items.Count != 0 && items.Select((PvfEpicGrowthSimulator.Item item2) => item2.Index).Distinct().Count() == items.Count)
		{
			PvfEpicGrowthSimulator.Item item = items.FirstOrDefault((PvfEpicGrowthSimulator.Item item2) => item2.Index == 1);
			if ((object)item != null && item.Stone && item.Set == -1)
			{
				IReadOnlyList<PvfToken> tokens = read("dungeoninfo.cos");
				int num10 = Find(tokens, "dungeon info");
				int[] dropItems = ((num10 < 0) ? Array.Empty<int>() : Integers(tokens, "drop item", num10));
				PvfEpicGrowthSimulator.Difficulty[] array3 = (from d in Blocks(tokens, "level info").Select(delegate(IReadOnlyList<PvfToken> level)
					{
						int num12 = Find(level, "drop");
						PvfEpicGrowthSimulator.Weighted[] drops = (from r in Rows((num12 < 0) ? Array.Empty<int>() : Integers(level, "drop", num12), 3)
							select new PvfEpicGrowthSimulator.Weighted(r[0], r[1], r[2])).ToArray();
						List<PvfEpicGrowthSimulator.Weighted> list4 = new List<PvfEpicGrowthSimulator.Weighted>();
						(string, int)[] array6 = new(string, int)[4]
						{
							("unique", 3),
							("legendary", 6),
							("epic", 4),
							("primeval", 8)
						};
						for (int num13 = 0; num13 < array6.Length; num13++)
						{
							(string, int) tuple = array6[num13];
							string item2 = tuple.Item1;
							int item3 = tuple.Item2;
							int num14 = Integer(level, item2);
							if (num14 > 0)
							{
								list4.Add(new PvfEpicGrowthSimulator.Weighted(item3, num14));
							}
						}
						PvfEpicGrowthSimulator.Weighted[] setWeights = (from r in Rows(Integers(level, "part set drop rate"), 2)
							select new PvfEpicGrowthSimulator.Weighted(r[0], r[1])).ToArray();
						return new PvfEpicGrowthSimulator.Difficulty(Integer(level, "level"), Integer(level, "setpoint"), Integer(level, "clear exp"), drops, list4.ToArray(), setWeights);
					})
					orderby d.Level
					select d).ToArray();
				if (array3.Length == 0 || array3[0].SetPoint != 0 || array3.Any((PvfEpicGrowthSimulator.Difficulty d) => d.Drops.Length == 0 || d.ClearExp < 0 || d.Drops.Any(delegate(PvfEpicGrowthSimulator.Weighted x)
				{
					int key = x.Key;
					return (key != 0 && key != 3 && key != 5) || 1 == 0 || x.Weight < 0;
				}) || (d.Drops.Any((PvfEpicGrowthSimulator.Weighted x) => x.Key == 5) && (d.Rarities.Length == 0 || d.SetWeights.Length == 0))))
				{
					throw new InvalidDataException("2662 difficulties need drops, rarity and set weights");
				}
				if (dropItems.Length == 0 || dropItems.Any(delegate(int num12)
				{
					PvfEpicGrowthSimulator.Item item2 = items.FirstOrDefault((PvfEpicGrowthSimulator.Item x) => x.Index == num12);
					return (object)item2 == null || !item2.Stone || item2.Set < 0;
				}))
				{
					throw new InvalidDataException("2662 drop items need set stones");
				}
				IReadOnlyList<PvfToken> readOnlyList2 = read("option.cos");
				List<PvfEpicGrowthSimulator.Oath> list3 = new List<PvfEpicGrowthSimulator.Oath>();
				num8 = Find(readOnlyList2, "fog oath");
				int num11 = num8 + 1;
				while (num8 >= 0 && num11 + 9 < readOnlyList2.Count && readOnlyList2[num11].Label == null)
				{
					list3.Add(new PvfEpicGrowthSimulator.Oath(Integer(readOnlyList2, num11, "oath level"), Integer(readOnlyList2, num11 + 1, "oath exp"), Integer(readOnlyList2, num11 + 4, "oath points")));
					num11 += 10;
				}
				if (list3.Count != 0 && !list3.Select((PvfEpicGrowthSimulator.Oath o, int num12) => o.Level == num12 + 1 && o.Exp >= 0).Contains(value: false))
				{
					if (list3[list3.Count - 1].Exp == 0 && !list3.SkipLast(1).Any((PvfEpicGrowthSimulator.Oath o) => o.Exp == 0))
					{
						IReadOnlyList<PvfToken> tokens2 = read("synthesisinfo.cos");
						PvfEpicGrowthSimulator.SynthesisRate[] synthesisRates = (from r in Rows(Integers(tokens2, "synthesis rate"), 4)
							select new PvfEpicGrowthSimulator.SynthesisRate(r[0], r[1], r[2], r[3])).ToArray();
						PvfEpicGrowthSimulator.SynthesisCost[] synthesisCosts = Blocks(tokens2, "info").Select(delegate(IReadOnlyList<PvfToken> block)
						{
							PvfToken[] array6 = Values(block, "condition");
							int[] array7 = Integers(block, "cost");
							int num12 = ((array6.Length == 2) ? Rarity(array6[0].Text) : (-1));
							if (num12 <= 0 || !array6[1].IsInteger || array7 == null || array7.Length != 2 || array7[1] <= 0)
							{
								throw new InvalidDataException("Invalid 2662 synthesis cost");
							}
							return new PvfEpicGrowthSimulator.SynthesisCost(num12, array6[1].Bits, array7[1]);
						}).ToArray();
						PvfEpicGrowthSimulator.Weighted[] disjointValues = (from r in Rows(Integers(tokens2, "disjoint value"), 3)
							select new PvfEpicGrowthSimulator.Weighted(r[0], r[2])).ToArray();
						int[] synthesisItems = Integers(tokens2, "synthesis item");
						IReadOnlyList<PvfToken> tokens3 = read("treasureboxinfo.cos");
						int[] array4 = Integers(tokens3, "bonus reward");
						PvfEpicGrowthSimulator.Box box = new PvfEpicGrowthSimulator.Box(Integer(tokens3, "treasure box max count"), Integer(tokens3, "epic box base rate"), Integer(tokens3, "epic box clear bonus"), Integer(tokens3, "primeval box base rate"), Integer(tokens3, "primeval box fail bonus"), (array4 != null && array4.Length == 3 && array4[0] > 0 && array4[1] > 0 && array4[2] > 0) ? new PvfEpicGrowthSimulator.Weighted(array4[0], array4[1], array4[2]) : null, (from r in Rows(Integers(tokens3, "epic box reward"), 2)
							select new PvfEpicGrowthSimulator.Weighted(r[0], r[1])).ToArray(), (from r in Rows(Integers(tokens3, "primeval box reward"), 2)
							select new PvfEpicGrowthSimulator.Weighted(r[0], r[1])).ToArray());
						if (box.MaximumCount <= 0 || box.EpicRewards.Length == 0 || box.PrimevalRewards.Length == 0 || box.EpicRewards.Concat(box.PrimevalRewards).Any((PvfEpicGrowthSimulator.Weighted r) => !dropItems.Contains(r.Key) || r.Weight <= 0))
						{
							throw new InvalidDataException("2662 treasure boxes need drop-item rewards");
						}
						PvfEpicGrowthSimulator.Mission[] array5 = (from block in Blocks(read("mission.cos"), "mission")
							select new PvfEpicGrowthSimulator.Mission(Integer(block, "id"), Integer(block, "is daily reset") != 0, Integer(block, "hidden") != 0, Text(block, "type") ?? "", Integer(block, "value"), Text(block, "reward type") ?? "", Integer(block, "reward count"), (uint)Integer(block, "real item index"), Integer(block, "param"), Integers(block, "select items"))).ToArray();
						if (array5.Select((PvfEpicGrowthSimulator.Mission m, int num12) => m.Id == num12 && m.Value > 0).Contains(value: false))
						{
							throw new InvalidDataException("2662 missions must be numbered 0..N-1 with positive goals");
						}
						return new PvfEpicGrowthSimulator("live/event/chn/2022/1027_epicgrowthsimulator", mailTitle, num, new PvfEpicGrowthSimulator.Buff(array2[0], array2[1]), num2, Integer(readOnlyList, "restrict level"), Math.Max(0, Integer(readOnlyList, "book packaging reward count")), Integer(readOnlyList, "total book reward"), list.ToArray(), shop, oathBoxItems, list2.ToArray(), items.ToArray(), array3, dropItems, list3.ToArray(), Integer(readOnlyList2, "fog oath mission exp"), synthesisRates, synthesisCosts, disjointValues, synthesisItems, box, array5);
					}
				}
				throw new InvalidDataException("2662 fog oath levels must be 1..N ending at 0 exp");
			}
		}
		throw new InvalidDataException("2662 items need distinct indices and the generic stone");
	}

	private static int Rarity(string? name)
	{
		return name?.Trim() switch
		{
			"rare" => 2, 
			"unique" => 3, 
			"legendary" => 6, 
			"epic" => 4, 
			"primeval" => 8, 
			_ => -1, 
		};
	}

	private static IEnumerable<int[]> Rows(int[] values, int width)
	{
		if (values.Length % width != 0)
		{
			throw new InvalidDataException($"2662 table rows need {width} values");
		}
		return values.Chunk(width);
	}

	private static List<IReadOnlyList<PvfToken>> Blocks(IReadOnlyList<PvfToken> tokens, string name)
	{
		List<IReadOnlyList<PvfToken>> list = new List<IReadOnlyList<PvfToken>>();
		for (int i = 0; i < tokens.Count; i++)
		{
			if (!(tokens[i].Label != name))
			{
				int j;
				for (j = i + 1; j < tokens.Count && tokens[j].Label != "/" + name; j++)
				{
				}
				if (j == tokens.Count)
				{
					throw new InvalidDataException("Unterminated 2662 [" + name + "]");
				}
				list.Add(tokens.Skip(i + 1).Take(j - i - 1).ToArray());
				i = j;
			}
		}
		return list;
	}

	private static int Find(IReadOnlyList<PvfToken> tokens, string label, int from = 0)
	{
		for (int i = from; i < tokens.Count; i++)
		{
			if (tokens[i].Label == label)
			{
				return i;
			}
		}
		return -1;
	}

	private static PvfToken[] Values(IReadOnlyList<PvfToken> tokens, string label, int from = 0)
	{
		int num = Find(tokens, label, from);
		List<PvfToken> list = new List<PvfToken>();
		int num2 = num + 1;
		while (num >= 0 && num2 < tokens.Count && tokens[num2].Label == null)
		{
			list.Add(tokens[num2]);
			num2++;
		}
		return list.ToArray();
	}

	private static int[] Integers(IReadOnlyList<PvfToken> tokens, string label, int from = 0)
	{
		return Values(tokens, label, from).Select(delegate(PvfToken v)
		{
			if (!v.IsInteger)
			{
				throw new InvalidDataException("2662 [" + label + "] needs integers");
			}
			return v.Bits;
		}).ToArray();
	}

	private static string? Text(IReadOnlyList<PvfToken> tokens, string label)
	{
		PvfToken[] array = Values(tokens, label);
		if (array != null && array.Length >= 1)
		{
			PvfToken pvfToken = array[0];
			return pvfToken.Text?.Trim();
		}
		return null;
	}

	private static int Integer(IReadOnlyList<PvfToken> tokens, string label)
	{
		int num = Find(tokens, label);
		if (num < 0)
		{
			return 0;
		}
		return Integer(tokens, num + 1, label);
	}

	private static int Integer(IReadOnlyList<PvfToken> tokens, int at, string what)
	{
		if (at >= tokens.Count)
		{
			throw new InvalidDataException("Missing 2662 " + what);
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
		throw new InvalidDataException("Invalid 2662 " + what);
	}
}
