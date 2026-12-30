using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class PvfMagicSealCatalog
{
	public sealed record Rule(int Rarity, int Level, uint Cost, int[] Pools);

	private readonly Dictionary<uint, Rule> items = new Dictionary<uint, Rule>();

	private readonly Dictionary<int, int[][]> quantities = new Dictionary<int, int[][]>();

	private readonly Dictionary<int, int[][]> groups = new Dictionary<int, int[][]>();

	private readonly Dictionary<int, (byte Type, int[][] Levels)> options = new Dictionary<int, (byte, int[][])>();

	private readonly Func<uint, Rule?>? runtimeRule;

	public PvfMagicSealCatalog(string path)
		: this(PvfCatalogInput.Read(path))
	{
	}

	public PvfMagicSealCatalog(JsonElement source)
	{
		JsonElement jsonElement = source;
		foreach (JsonProperty item in jsonElement.GetProperty("quantity").EnumerateObject())
		{
			quantities.Add(int.Parse(item.Name), Rows(item.Value));
		}
		foreach (JsonProperty item2 in jsonElement.GetProperty("groups").EnumerateObject())
		{
			groups.Add(int.Parse(item2.Name), Rows(item2.Value));
		}
		foreach (JsonProperty item3 in jsonElement.GetProperty("options").EnumerateObject())
		{
			options.Add(int.Parse(item3.Name), (item3.Value.GetProperty("type").GetByte(), Rows(item3.Value.GetProperty("levels"))));
		}
		foreach (JsonProperty item4 in jsonElement.GetProperty("items").EnumerateObject())
		{
			items.Add(uint.Parse(item4.Name), new Rule(item4.Value[0].GetInt32(), item4.Value[1].GetInt32(), item4.Value[2].GetUInt32(), (from v in item4.Value[3].EnumerateArray()
				select v.GetInt32()).ToArray()));
		}
		foreach (Rule value in items.Values)
		{
			if (!quantities.ContainsKey(value.Rarity) || value.Pools.Length != 3 || value.Pools.Any((int g) => !groups.ContainsKey(g)))
			{
				throw new InvalidDataException("Incomplete magic-seal item rule");
			}
		}
		foreach (int[] item5 in quantities.Values.SelectMany((int[][] r) => r))
		{
			bool flag = item5.Length != 2;
			if (!flag)
			{
				int num = item5[0];
				bool flag2 = ((num < 1 || num > 3) ? true : false);
				flag = flag2;
			}
			if (flag || item5[1] <= 0)
			{
				throw new InvalidDataException("Invalid option quantity");
			}
		}
		foreach (int[] item6 in groups.Values.SelectMany((int[][] r) => r))
		{
			if (item6.Length != 2 || item6[1] <= 0 || !options.ContainsKey(item6[0]))
			{
				throw new InvalidDataException("Invalid option pool");
			}
		}
		foreach (var value2 in options.Values)
		{
			if (value2.Type == 0 || value2.Levels.Length == 0 || value2.Levels.Any(delegate(int[] r)
			{
				bool flag3 = r.Length != 3;
				if (!flag3)
				{
					int num2 = r[1];
					bool flag4 = ((num2 < 0 || num2 > 255) ? true : false);
					flag3 = flag4;
				}
				bool flag5 = flag3;
				if (!flag5)
				{
					int num2 = r[2];
					bool flag4 = ((num2 < 0 || num2 > 255) ? true : false);
					flag5 = flag4;
				}
				return flag5;
			}))
			{
				throw new InvalidDataException("Invalid option definition");
			}
		}
		static int[][] Rows(JsonElement rows)
		{
			return (from r in rows.EnumerateArray()
				select (from v in r.EnumerateArray()
					select v.GetInt32()).ToArray()).ToArray();
		}
	}

	public PvfMagicSealCatalog(PvfGameContent content)
		: this(content.MagicSeals)
	{
		runtimeRule = content.MagicSealRule;
	}

	public Rule? Find(uint item)
	{
		if (runtimeRule != null)
		{
			return runtimeRule(item);
		}
		return items.GetValueOrDefault(item);
	}

	public MagicSealCn115.Option[] Roll(Rule rule, Random random)
	{
		int num = Pick(quantities[rule.Rarity]);
		List<MagicSealCn115.Option> result = new List<MagicSealCn115.Option>();
		for (int i = 0; i < num; i++)
		{
			int[][] rows = groups[rule.Pools[i]].Where((int[] r) => result.All((MagicSealCn115.Option o) => o.Type != options[r[0]].Type)).ToArray();
			(byte, int[][]) tuple = options[Pick(rows)];
			int[] array = (from r in tuple.Item2
				where r[0] <= rule.Level
				orderby r[0]
				select r).LastOrDefault() ?? throw new InvalidDataException("Missing magic-seal level values");
			result.Add(checked(new MagicSealCn115.Option(tuple.Item1, (byte)array[1], (byte)array[2])));
		}
		return result.ToArray();
		int Pick(int[][] array2)
		{
			int num2 = array2.Sum((int[] r) => r[1]);
			if (num2 <= 0)
			{
				throw new InvalidDataException("Empty magic-seal pool");
			}
			int num3 = random.Next(num2);
			foreach (int[] array3 in array2)
			{
				if (num3 < array3[1])
				{
					return array3[0];
				}
				num3 -= array3[1];
			}
			throw new InvalidOperationException();
		}
	}
}
