using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace DNF115CN.Game.Protocol;

public sealed class PvfDisjointCatalog
{
	public sealed record RewardRow(uint[] Candidates, double[] Constants);

	public sealed record LevelGroup(int Lower, int Upper, double CubeDivisor, double[] CubeMultipliers, RewardRow[] Additional, RewardRow[] Souls)
	{
		public RewardRow[]? ExtraSouls { get; init; }

		public RewardRow[]? BanTradableSouls { get; set; }
	}

	public sealed record FixedReward(uint Item, uint Count);

	public sealed record WeightedReward(int Item, int Weight, uint Count);

	public IReadOnlyList<LevelGroup> Groups { get; }

	public IReadOnlyDictionary<uint, FixedReward[]> Independent { get; }

	public IReadOnlyDictionary<uint, FixedReward[]> Fusion { get; }

	public IReadOnlyDictionary<uint, FixedReward[]> Events { get; }

	public IReadOnlyDictionary<uint, WeightedReward[]> Registration { get; }

	public PvfDisjointCatalog(JsonElement tokens)
	{
		List<LevelGroup> list = new List<LevelGroup>();
		Dictionary<string, List<JsonElement>> dictionary = null;
		string text = null;
		bool flag = false;
		foreach (JsonElement item2 in tokens.EnumerateArray())
		{
			List<JsonElement> value;
			if (item2[0].GetInt32() == 3)
			{
				text = item2[1].GetString();
				if (text == "[disjoint lv group]")
				{
					flag = true;
				}
				else if (text == "[/disjoint lv group]")
				{
					if (dictionary != null)
					{
						throw new InvalidDataException("Unclosed disjoint group");
					}
					flag = false;
				}
				else if (flag && text == "[group]")
				{
					if (dictionary != null)
					{
						throw new InvalidDataException("Nested disjoint group");
					}
					dictionary = new Dictionary<string, List<JsonElement>>();
				}
				else if (flag && text == "[/group]")
				{
					if (dictionary == null)
					{
						throw new InvalidDataException("Missing disjoint group");
					}
					list.Add(ReadGroup(dictionary));
					dictionary = null;
				}
				if (dictionary != null && text != null && !text.StartsWith("[/", StringComparison.Ordinal) && !dictionary.TryAdd(text, new List<JsonElement>()))
				{
					throw new InvalidDataException("Duplicate disjoint section");
				}
			}
			else if (flag && dictionary != null && text != null && dictionary.TryGetValue(text, out value))
			{
				int @int = item2[0].GetInt32();
				bool flag2 = ((@int == 0 || @int == 2) ? true : false);
				if (!flag2 || item2[1].ValueKind != JsonValueKind.Number)
				{
					throw new InvalidDataException("Non-numeric disjoint group value");
				}
				value.Add(item2[1].Clone());
			}
		}
		if (flag || dictionary != null || list.Count == 0)
		{
			throw new InvalidDataException("Incomplete disjoint groups");
		}
		Groups = list;
		Fusion = Cn110DisjointExtensions.ReadFusion(tokens);
		JsonElement[] tokens2 = tokens.EnumerateArray().ToArray();
		Dictionary<uint, FixedReward[]> dictionary2 = new Dictionary<uint, FixedReward[]>();
		Dictionary<uint, WeightedReward[]> dictionary3 = new Dictionary<uint, WeightedReward[]>();
		foreach (JsonElement[] item3 in Blocks(tokens2, "[independent result]"))
		{
			foreach (JsonElement[] item4 in Blocks(item3, "[particular item]"))
			{
				int[] array = Blocks(item4, "[input index]").SelectMany(Numbers).ToArray();
				int[] outputs = Blocks(item4, "[output index]").SelectMany(Numbers).ToArray();
				if (outputs.Length == 0 || outputs.Length % 3 != 0 || Enumerable.Range(0, outputs.Length / 3).Any((int i) => outputs[i * 3] <= 0 || outputs[i * 3 + 1] != 1000 || outputs[i * 3 + 2] <= 0))
				{
					continue;
				}
				FixedReward[] array2 = (from i in Enumerable.Range(0, outputs.Length / 3)
					select new FixedReward((uint)outputs[i * 3], (uint)outputs[i * 3 + 2])).ToArray();
				int[] array3 = array;
				foreach (int num in array3)
				{
					if (num <= 0 || (dictionary2.TryGetValue((uint)num, out var value2) && !value2.SequenceEqual(array2)))
					{
						throw new InvalidDataException("Conflicting independent disjoint rewards");
					}
					dictionary2[(uint)num] = array2;
				}
			}
		}
		foreach (JsonElement[] item5 in Blocks(tokens2, "[equipment journal registration with specificitem]"))
		{
			JsonElement[][] array4 = Blocks(item5, "[input index]").ToArray();
			JsonElement[][] array5 = Blocks(item5, "[output index]").ToArray();
			if (array4.Length != array5.Length)
			{
				throw new InvalidDataException("Incomplete armory registration reward");
			}
			for (int num2 = 0; num2 < array4.Length; num2++)
			{
				int[] row = Numbers(array5[num2]);
				if (row.Length == 0 || row.Length % 3 != 0)
				{
					throw new InvalidDataException("Invalid armory registration reward");
				}
				WeightedReward[] array6 = (from j in Enumerable.Range(0, row.Length / 3)
					select new WeightedReward(row[j * 3], row[j * 3 + 1], checked((uint)row[j * 3 + 2]))).ToArray();
				if (array6.Any((WeightedReward r) =>
				{
					int item = r.Item;
					bool flag3 = ((item < -1 || item == 0) ? true : false);
					return flag3 || r.Weight <= 0 || r.Count == 0;
				}))
				{
					throw new InvalidDataException("Invalid armory registration weights");
				}
				array6.Sum((WeightedReward r) => r.Weight);
				int[] array3 = Numbers(array4[num2]);
				foreach (int num3 in array3)
				{
					if (num3 <= 0 || !dictionary3.TryAdd((uint)num3, array6))
					{
						throw new InvalidDataException("Duplicate armory registration input");
					}
				}
			}
		}
		Dictionary<uint, List<FixedReward>> dictionary4 = new Dictionary<uint, List<FixedReward>>();
		foreach (JsonElement[] item6 in Blocks(tokens2, "[event result]"))
		{
			int[] array7 = Numbers(item6);
			if (array7.Length % 3 != 0 || array7.Any((int v) => v <= 0))
			{
				throw new InvalidDataException("Invalid event disjoint rewards");
			}
			for (int num4 = 0; num4 < array7.Length; num4 += 3)
			{
				uint key = (uint)array7[num4];
				if (!dictionary4.TryGetValue(key, out var value3))
				{
					dictionary4.Add(key, value3 = new List<FixedReward>());
				}
				value3.Add(new FixedReward((uint)array7[num4 + 1], (uint)array7[num4 + 2]));
			}
		}
		Events = dictionary4.ToDictionary((KeyValuePair<uint, List<FixedReward>> x) => x.Key, (KeyValuePair<uint, List<FixedReward>> x) => x.Value.ToArray());
		Independent = dictionary2;
		Registration = dictionary3;
	}

	internal static int[] Numbers(IEnumerable<JsonElement> tokens)
	{
		return tokens.Select((JsonElement t) =>
		{
			if (t[0].GetInt32() != 0)
			{
				throw new InvalidDataException("Non-integer disjoint reward");
			}
			return t[1].GetInt32();
		}).ToArray();
	}

	internal static IEnumerable<JsonElement[]> Blocks(JsonElement[] tokens, string opening)
	{
		string closing = "[/" + opening.Substring(1);
		for (int i = 0; i < tokens.Length; i++)
		{
			if (tokens[i][0].GetInt32() != 3 || tokens[i][1].GetString() != opening)
			{
				continue;
			}
			int num = i + 1;
			i = num;
			int num2 = num;
			int num3 = 1;
			for (; i < tokens.Length; i++)
			{
				if (tokens[i][0].GetInt32() == 3)
				{
					string? text = tokens[i][1].GetString();
					if (text == opening)
					{
						num3++;
					}
					if (text == closing && --num3 == 0)
					{
						break;
					}
				}
			}
			if (i == tokens.Length)
			{
				throw new InvalidDataException("Unclosed " + opening);
			}
			yield return tokens[num2..i];
		}
	}

	private static LevelGroup ReadGroup(Dictionary<string, List<JsonElement>> sections)
	{
		double[] array = Values("[group]");
		double[] array2 = Values("[cube creation const]");
		if (array.Length != 2 || array.Any((double v) => v < 0.0 || v > 2147483647.0 || v != Math.Truncate(v)) || array[0] >= array[1] || array2.Length < 2 || array2[0] <= 0.0 || array2.Any((double v) => !double.IsFinite(v) || v < 0.0))
		{
			throw new InvalidDataException("Invalid disjoint group bounds or cube constants");
		}
		bool extra = sections.ContainsKey("[additional result sub expand]");
        if (extra != sections.ContainsKey("[additional result sub expand const]"))
            throw new InvalidDataException("Incomplete additional disjoint pool");
        return new LevelGroup((int)array[0], (int)array[1], array2[0], array2[1..], Rows(Values("[additional result]"), Values("[additional result const]"), array2.Length - 1), Rows(Values("[additional result expand]"), Values("[additional result expand const]"), array2.Length - 1))
		{
			ExtraSouls = extra ? Rows(Values("[additional result sub expand]"), Values("[additional result sub expand const]"), array2.Length - 1) : null,
            BanTradableSouls = (sections.ContainsKey("[additional result expand by ban tradable option]") ? Rows(Values("[additional result expand by ban tradable option]"), Values("[additional result expand const]"), array2.Length - 1) : null)
		};
		double[] Values(string name)
		{
			if (!sections.TryGetValue(name, out List<JsonElement> value))
			{
				throw new InvalidDataException("Missing " + name);
			}
			return value.Select((JsonElement v) => v.GetDouble()).ToArray();
		}
	}

	private static RewardRow[] Rows(double[] items, double[] constants, int count)
	{
		RewardRow[] array = new RewardRow[count];
		int num = 0;
		int num2 = 0;
		for (int i = 0; i < count; i++)
		{
			if (num >= items.Length)
			{
				throw new InvalidDataException("Missing disjoint rarity row");
			}
			double num3 = items[num++];
			if (num3 < 0.0 || num3 != Math.Truncate(num3) || num3 > (double)(items.Length - num))
			{
				throw new InvalidDataException("Invalid disjoint candidate count");
			}
			double[] subArray = items[num..(num + (int)num3)];
			num += (int)num3;
			if (subArray.Any((double v) => v <= 0.0 || v > 4294967295.0 || v != Math.Truncate(v)))
			{
				throw new InvalidDataException("Invalid disjoint candidate item");
			}
			int num4 = ((num3 == 0.0) ? 1 : 3);
			if (num2 + num4 > constants.Length)
			{
				throw new InvalidDataException("Missing disjoint constants");
			}
			double[] subArray2 = constants[num2..(num2 + num4)];
			num2 += num4;
			if (subArray2.Any((double v) => !double.IsFinite(v) || v < 0.0) || ((num3 == 0.0) ? (subArray2[0] != 0.0) : (subArray2[0] <= 0.0)))
			{
				throw new InvalidDataException("Invalid disjoint constants");
			}
			array[i] = new RewardRow(subArray.Select((double v) => (uint)v).ToArray(), subArray2);
		}
		if (num != items.Length || num2 != constants.Length)
		{
			throw new InvalidDataException("Unconsumed disjoint row data");
		}
		return array;
	}
}
