using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace DNF115CN.Game.Protocol;

public sealed class PvfWeiyangCompoundOutcomeCatalog
{
	public sealed record Odd(uint Item, string Trade, int Options, PvfWeiyangOddCatalog.Mount[] Mounts);

	public sealed record VirtualStrategy(int Weight, string Options, string Grade);

	private readonly Dictionary<(bool Real, string Kind, string A, string B), int[]> rates = new Dictionary<(bool, string, string, string), int[]>();

	public IReadOnlyList<Odd> Real { get; }

	public IReadOnlyList<Odd> Virtual { get; }

	public IReadOnlyList<VirtualStrategy> VirtualStrategies { get; }

	public PvfWeiyangCompoundOutcomeCatalog(PvfWeiyangCatalog catalog)
		: this(catalog.Rule("miangdevilpalacecompounddata.etc").GetProperty("tokens"))
	{
	}

	public PvfWeiyangCompoundOutcomeCatalog(JsonElement tokens)
	{
		JsonElement[] rows = tokens.EnumerateArray().ToArray();
		JsonElement[] rows2 = Section(rows, "odd real compound rate info");
		JsonElement[] rows3 = Section(rows, "odd virtual compound rate info");
		ReadRates(rows2, real: true);
		ReadRates(rows3, real: false);
		Real = ReadOdds(Section(rows2, "real odd list"), real: true);
		Virtual = ReadOdds(Section(rows3, "virtual odd list"), real: false);
		JsonElement[] array = Section(rows3, "virtual compound rate");
		if (array.Length == 0 || array.Length % 3 != 0)
		{
			throw Bad("Invalid virtual strategy triples");
		}
		VirtualStrategies = (from r in array.Chunk(3)
			select new VirtualStrategy(Number(r[0]), Text(r[1], 6), Text(r[2], 6))).ToArray();
		if (VirtualStrategies.Any(delegate(VirtualStrategy r)
		{
			bool flag = r.Weight < 0;
			if (!flag)
			{
				bool flag2;
				switch (r.Options)
				{
				case "shuffle_2pick":
				case "divide_pick":
				case "random_1pick":
					flag2 = true;
					break;
				default:
					flag2 = false;
					break;
				}
				flag = !flag2;
			}
			bool flag3 = flag;
			if (!flag3)
			{
				bool flag2;
				switch (r.Grade)
				{
				case "pick_grade":
				case "pick_grade_m":
				case "pick_grade_p":
				case "random_grade":
				case "random_grade_m":
					flag2 = true;
					break;
				default:
					flag2 = false;
					break;
				}
				flag3 = !flag2;
			}
			return flag3;
		}))
		{
			throw Bad("Unknown virtual strategy");
		}
		if (((IEnumerable<VirtualStrategy>)VirtualStrategies).Sum((Func<VirtualStrategy, long>)((VirtualStrategy r) => r.Weight)) <= 0)
		{
			throw Bad("Empty virtual weights");
		}
	}

	public int[] Rates(bool real, string kind, string a, string b)
	{
		(bool, string, string, string) key = ((StringComparer.Ordinal.Compare(a, b) <= 0) ? (real, kind, a, b) : (real, kind, b, a));
		if (!rates.TryGetValue(key, out int[] value))
		{
			throw Bad("Missing " + kind + " pair: " + a + "/" + b);
		}
		return value.ToArray();
	}

	public static int Pick(string rule, IReadOnlyList<int> weights, Func<string, IReadOnlyList<int>, int>? choose = null)
	{
		int[] array = (from i in Enumerable.Range(0, weights.Count)
			where weights[i] > 0
			select i).ToArray();
		if (weights.Any((int w) => w < 0) || array.Length == 0)
		{
			throw Bad("Invalid vector: " + rule);
		}
		if (array.Length == 1)
		{
			return array[0];
		}
		if (choose == null)
		{
			throw new InvalidDataException("Unresolved Weiyang generation rule: " + rule);
		}
		int num = choose(rule, weights.ToArray());
		if (!array.Contains(num))
		{
			throw Bad("Selection outside positive PVF candidates: " + rule);
		}
		return num;
	}

	private void ReadRates(JsonElement[] rows, bool real)
	{
		for (int i = 0; i < rows.Length; i++)
		{
			if (!Tag(rows[i], "[rate info]"))
			{
				continue;
			}
			int num = Array.FindIndex(rows, i + 1, (JsonElement r) => Tag(r, "[/rate info]"));
			if (num < 0)
			{
				throw Bad("Unclosed rate info");
			}
			int index = i + 1;
			Expect(rows, ref index, "[compound type]");
			string text = Text(rows[index++], 6);
			bool flag = ((text == "rarity" || text == "trade") ? true : false);
			if (!flag || (!real && text != "trade"))
			{
				throw Bad("Unknown rate kind");
			}
			while (index < num)
			{
				Expect(rows, ref index, "[key]");
				string text2 = Text(rows[index++], 6);
				string text3 = Text(rows[index++], 6);
				Expect(rows, ref index, "[result rate]");
				List<int> list = new List<int>();
				while (index < num && !Tag(rows[index], "[/result rate]"))
				{
					list.Add(Number(rows[index++]));
				}
				Expect(rows, ref index, "[/result rate]");
				Expect(rows, ref index, "[/key]");
				string[] array = ((!(text == "rarity")) ? new string[3] { "trade", "seal", "unseal" } : new string[4] { "rare", "unique", "legendary", "epic" });
				if (list.Count != array.Length || !array.Contains(text2) || !array.Contains(text3) || list.Any((int w) => w < 0) || ((IEnumerable<int>)list).Sum((Func<int, long>)((int w) => w)) <= 0)
				{
					throw Bad("Invalid result vector");
				}
				(bool, string, string, string) key = ((StringComparer.Ordinal.Compare(text2, text3) <= 0) ? (real, text, text2, text3) : (real, text, text3, text2));
				if (!rates.TryAdd(key, list.ToArray()))
				{
					throw Bad("Duplicate pair vector");
				}
			}
			i = num;
		}
		string[] array2 = new string[3] { "trade", "seal", "unseal" };
		string[] array3 = array2;
		foreach (string a in array3)
		{
			string[] array4 = array2;
			foreach (string b in array4)
			{
				Rates(real, "trade", a, b);
			}
		}
		if (!real)
		{
			return;
		}
		array3 = new string[4] { "rare", "unique", "legendary", "epic" };
		foreach (string a2 in array3)
		{
			string[] array4 = new string[4] { "rare", "unique", "legendary", "epic" };
			foreach (string b2 in array4)
			{
				Rates(real: true, "rarity", a2, b2);
			}
		}
	}

	private static Odd[] ReadOdds(JsonElement[] rows, bool real)
	{
		List<Odd> list = new List<Odd>();
		int num = 0;
		while (num < rows.Length)
		{
			if (rows.Length - num < 3)
			{
				throw Bad("Truncated odd output row");
			}
			int item = Number(rows[num++]);
			string trade = Text(rows[num++], 6);
			int num2 = Number(rows[num++]);
			List<PvfWeiyangOddCatalog.Mount> list2 = new List<PvfWeiyangOddCatalog.Mount>();
			if (real)
			{
				list2.Add(PvfWeiyangOddCatalog.Mount.Real);
			}
			else
			{
				while (num < rows.Length && rows[num][0].GetInt32() == 6)
				{
					list2.Add(PvfWeiyangOddCatalog.Mounting(Text(rows[num++], 6)) ?? throw Bad("Unknown virtual mount"));
				}
			}
			bool flag = item <= 0;
			if (!flag)
			{
				bool flag2;
				switch (trade)
				{
				case "trade":
				case "seal":
				case "unseal":
					flag2 = true;
					break;
				default:
					flag2 = false;
					break;
				}
				flag = !flag2;
			}
			bool flag3 = flag;
			if (!flag3)
			{
				bool flag2 = ((num2 < 1 || num2 > 4) ? true : false);
				flag3 = flag2;
			}
			if (flag3 || list2.Count != (real ? 1 : num2) || (!real && list2.Contains(PvfWeiyangOddCatalog.Mount.Real)) || list.Any((Odd r) => r.Item == (uint)item && r.Trade == trade))
			{
				throw Bad("Invalid odd output row");
			}
			list.Add(new Odd((uint)item, trade, num2, list2.ToArray()));
		}
		if (list.Count == 0)
		{
			throw Bad("Empty output list");
		}
		return list.ToArray();
	}

	private static JsonElement[] Section(JsonElement[] rows, string name)
	{
		int[] array = (from i in Enumerable.Range(0, rows.Length)
			where Tag(rows[i], "[" + name + "]")
			select i).ToArray();
		if (array.Length != 1)
		{
			throw Bad("Missing or duplicate " + name);
		}
		int num = Array.FindIndex(rows, array[0] + 1, (JsonElement r) => Tag(r, "[/" + name + "]"));
		if (num <= array[0])
		{
			throw Bad("Unclosed " + name);
		}
		return rows[(array[0] + 1)..num];
	}

	private static bool Tag(JsonElement row, string text)
	{
		if (row[0].GetInt32() == 3)
		{
			return row[1].GetString() == text;
		}
		return false;
	}

	private static int Number(JsonElement row)
	{
		if (row[0].GetInt32() != 0)
		{
			throw Bad("Expected integer");
		}
		return row[1].GetInt32();
	}

	private static string Text(JsonElement row, int kind)
	{
		if (row[0].GetInt32() != kind)
		{
			throw Bad("Expected text");
		}
		return row[1].GetString() ?? throw Bad("Null text");
	}

	private static void Expect(JsonElement[] rows, ref int index, string name)
	{
		if (index >= rows.Length || !Tag(rows[index++], name))
		{
			throw Bad("Expected " + name);
		}
	}

	private static InvalidDataException Bad(string text)
	{
		return new InvalidDataException("Weiyang compound outputs: " + text);
	}
}
