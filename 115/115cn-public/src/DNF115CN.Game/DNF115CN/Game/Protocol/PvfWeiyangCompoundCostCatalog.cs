using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace DNF115CN.Game.Protocol;

public sealed class PvfWeiyangCompoundCostCatalog
{
	public enum CostMode : byte
	{
		OnlyMaterial,
		MaterialsAndGold
	}

	public sealed record Cost(uint Item, int Count);

	private readonly Dictionary<(bool Real, string Rarity, CostMode Mode), Cost[]> _costs = new Dictionary<(bool, string, CostMode), Cost[]>();

	public int RuleCount => _costs.Count / 2;

	public uint[] Materials => (from c in _costs.Values.SelectMany((Cost[] v) => v)
		select c.Item into i
		where i != 0
		select i).Distinct().Order().ToArray();

	public PvfWeiyangCompoundCostCatalog(PvfWeiyangCatalog catalog)
		: this(catalog.Rule("miangdevilpalacecompounddata.etc").GetProperty("tokens"))
	{
	}

	public PvfWeiyangCompoundCostCatalog(JsonElement tokens)
	{
		JsonElement[] rows = tokens.EnumerateArray().ToArray();
		int[] array = (from i in Enumerable.Range(0, rows.Length)
			where Tag(i, "[compound cost info]")
			select i).ToArray();
		if (array.Length != 1)
		{
			throw Bad("Expected one compound cost section");
		}
		int cursor = array[0] + 1;
		while (!Tag(cursor, "[/compound cost info]"))
		{
			Expect("[cost info]");
			Expect("[odd type]");
			string text = Text(6);
			bool flag;
			if (!(text == "odd real"))
			{
				if (!(text == "odd virtual"))
				{
					throw Bad("Unknown odd kind");
				}
				flag = false;
			}
			else
			{
				flag = true;
			}
			bool item = flag;
			Expect("[rarity]");
			string text2 = Text(6);
			switch (text2)
			{
			case "rare":
			case "unique":
			case "legendary":
			case "epic":
				flag = true;
				break;
			default:
				flag = false;
				break;
			}
			if (!flag)
			{
				throw Bad("Unknown rarity");
			}
			HashSet<CostMode> hashSet = new HashSet<CostMode>();
			while (!Tag(cursor, "[/cost info]"))
			{
				string text3 = Text(3);
				CostMode costMode;
				if (!(text3 == "[only material]"))
				{
					if (!(text3 == "[materials]"))
					{
						throw Bad("Unknown cost mode");
					}
					costMode = CostMode.MaterialsAndGold;
				}
				else
				{
					costMode = CostMode.OnlyMaterial;
				}
				CostMode costMode2 = costMode;
				if (!hashSet.Add(costMode2))
				{
					throw Bad("Repeated cost mode");
				}
				string tag = "[/" + text3.Substring(1);
				List<Cost> list = new List<Cost>();
				while (!Tag(cursor, tag))
				{
					int num = Number();
					int num2 = Number();
					if (num < 0 || num2 < 0)
					{
						throw Bad("Negative cost");
					}
					list.Add(new Cost((uint)num, num2));
					int Number()
					{
						if (cursor >= rows.Length || rows[cursor][0].GetInt32() != 0 || !rows[cursor++][1].TryGetInt32(out var value))
						{
							throw Bad("Expected integer token");
						}
						return value;
					}
				}
				cursor++;
				if (list.Count == 0 || !_costs.TryAdd((item, text2, costMode2), list.ToArray()))
				{
					throw Bad("Missing or repeated cost rule");
				}
			}
			cursor++;
			if (hashSet.Count != 2)
			{
				throw Bad("Incomplete cost modes");
			}
			void Expect(string text4)
			{
				if (Text(3) != text4)
				{
					throw Bad("Expected " + text4);
				}
			}
		}
		if (_costs.Count == 0)
		{
			throw Bad("Empty compound cost section");
		}
		bool Tag(int i, string text4)
		{
			if (i < rows.Length && rows[i][0].GetInt32() == 3)
			{
				return rows[i][1].GetString() == text4;
			}
			return false;
		}
		string Text(int kind)
		{
			if (cursor >= rows.Length || rows[cursor][0].GetInt32() != kind)
			{
				throw Bad("Expected text token");
			}
			return rows[cursor++][1].GetString() ?? throw Bad("Null token");
		}
	}

	public Cost[] Quote(bool real, string firstRarity, string secondRarity, CostMode mode)
	{
		if (mode > CostMode.MaterialsAndGold)
		{
			throw Bad("Unknown cost mode");
		}
		List<Cost> list = new List<Cost>();
		string[] array = new string[2] { firstRarity, secondRarity };
		foreach (string item in array)
		{
			if (!_costs.TryGetValue((real, item, mode), out Cost[] value))
			{
				throw Bad("Unquoted input rarity");
			}
			Cost[] array2 = value;
			foreach (Cost cost in array2)
			{
				int num = list.FindIndex((Cost c) => c.Item == cost.Item);
				if (num < 0)
				{
					list.Add(cost);
					continue;
				}
				list[num] = cost with
				{
					Count = checked(list[num].Count + cost.Count)
				};
			}
		}
		return list.ToArray();
	}

	private static InvalidDataException Bad(string message)
	{
		return new InvalidDataException("Weiyang compound costs: " + message);
	}
}
