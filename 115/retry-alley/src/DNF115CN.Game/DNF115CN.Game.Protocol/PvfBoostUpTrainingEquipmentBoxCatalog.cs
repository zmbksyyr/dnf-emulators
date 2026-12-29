using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfBoostUpTrainingEquipmentBoxCatalog
{
	public sealed record Equipment(string Type, uint Item, uint Card);

	public sealed record Selection(Equipment[] Items, PvfContentRewardRecipe.EquipmentContext Context);

	private readonly Dictionary<int, int[]> combinations = new Dictionary<int, int[]>();

	private readonly Dictionary<int, (int Group, int Rarity, int Column, (string Type, uint Item)[] Items)> equipment = new Dictionary<int, (int, int, int, (string, uint)[])>();

	private readonly Dictionary<int, (string Type, uint Item)[]> cards = new Dictionary<int, (string, uint)[]>();

	private readonly Dictionary<int, int> emblemCounts = new Dictionary<int, int>();

	public PvfBoostUpTrainingEquipmentBoxCatalog(IReadOnlyList<PvfToken> tokens)
	{
		PvfToken[] array = Block(tokens, "group combination");
		if (array.Length % 4 != 0 || array.Any((PvfToken t) => !t.IsInteger || t.Bits < 0))
		{
			throw new InvalidDataException("Invalid training box combination");
		}
		foreach (PvfToken[] item2 in array.Chunk(4))
		{
			if (!combinations.TryAdd(item2[0].Bits, (from t in item2.Skip(1)
				select t.Bits).ToArray()))
			{
				throw new InvalidDataException("Duplicate training box key");
			}
		}
		foreach (PvfToken[] item3 in Groups(Block(tokens, "equipment group")))
		{
			int key = Scalar(item3, "key");
			PvfToken[] array2 = Values(item3, "random option group");
			if (array2.Length != 3 || !array2[0].IsInteger || array2[1].Kind != 6 || !array2[2].IsInteger)
			{
				throw new InvalidDataException("Invalid training box random-option group");
			}
			int item = array2[1].Text switch
			{
				"epic" => 4, 
				"legendary" => 6, 
				"unique" => 3, 
				"rare" => 2, 
				_ => throw new InvalidDataException("Unknown training box rarity"), 
			};
			if (!equipment.TryAdd(key, (array2[0].Bits, item, array2[2].Bits, Pairs(Block(item3, "list")))))
			{
				throw new InvalidDataException("Duplicate training box equipment group");
			}
		}
		foreach (PvfToken[] item4 in Groups(Block(tokens, "monster card group")))
		{
			if (!cards.TryAdd(Scalar(item4, "key"), Pairs(Block(item4, "list"))))
			{
				throw new InvalidDataException("Duplicate training box enchantment group");
			}
		}
		foreach (PvfToken[] item5 in Groups(Block(tokens, "emblem group")))
		{
			if (!emblemCounts.TryAdd(Scalar(item5, "key"), Block(item5, "list").Length))
			{
				throw new InvalidDataException("Duplicate training box emblem group");
			}
		}
	}

	public Selection Resolve(int key)
	{
		if (!combinations.TryGetValue(key, out int[] value) || !equipment.TryGetValue(value[0], out (int, int, int, (string, uint)[]) value2) || !emblemCounts.TryGetValue(value[1], out var value3) || !cards.TryGetValue(value[2], out (string Type, uint Item)[] enchants))
		{
			throw new InvalidDataException("Missing training one-shot box group");
		}
		if (value3 != 0)
		{
			throw new InvalidDataException("Training box contains an unverified emblem socket layout");
		}
		Equipment[] items = value2.Item4.Select(((string Type, uint Item) i) => new Equipment(i.Type, i.Item, enchants.SingleOrDefault(((string Type, uint Item) c) => c.Type == i.Type).Item)).ToArray();
		if (items.Length != 11 || items.Select((Equipment i) => i.Type).Distinct().Count() != 11 || enchants.Any(((string Type, uint Item) c) => items.All((Equipment i) => i.Type != c.Type)))
		{
			throw new InvalidDataException("Incomplete training support equipment set");
		}
		return new Selection(items, new PvfContentRewardRecipe.EquipmentContext(value2.Item1, value2.Item2, value2.Item3, new int[7], 0, 0));
	}

	private static bool Tag(PvfToken t, string name)
	{
		if (t.Kind == 3)
		{
			return t.Text == "[" + name + "]";
		}
		return false;
	}

	private static PvfToken[] Values(IReadOnlyList<PvfToken> tokens, string name)
	{
		int[] array = (from i in Enumerable.Range(0, tokens.Count)
			where Tag(tokens[i], name)
			select i).ToArray();
		if (array.Length != 1)
		{
			throw new InvalidDataException("Missing or duplicate training box field " + name);
		}
		return tokens.Skip(array[0] + 1).TakeWhile((PvfToken t) => t.Kind != 3).ToArray();
	}

	private static int Scalar(IReadOnlyList<PvfToken> tokens, string name)
	{
		PvfToken[] array = Values(tokens, name);
		if (array.Length != 1 || !array[0].IsInteger)
		{
			throw new InvalidDataException("Invalid training box scalar");
		}
		return array[0].Bits;
	}

	private static PvfToken[] Block(IReadOnlyList<PvfToken> tokens, string name)
	{
		int num = -1;
		int num2 = -1;
		for (int i = 0; i < tokens.Count; i++)
		{
			if (Tag(tokens[i], name))
			{
				if (num >= 0)
				{
					throw new InvalidDataException("Duplicate training box block " + name);
				}
				num = i;
			}
			if (Tag(tokens[i], "/" + name))
			{
				if (num < 0 || num2 >= 0)
				{
					throw new InvalidDataException("Invalid training box boundary " + name);
				}
				num2 = i;
			}
		}
		if (num2 <= num || num < 0)
		{
			throw new InvalidDataException("Missing training box block " + name);
		}
		return tokens.Skip(num + 1).Take(num2 - num - 1).ToArray();
	}

	private static IEnumerable<PvfToken[]> Groups(IReadOnlyList<PvfToken> tokens)
	{
		int num = 0;
		while (num < tokens.Count)
		{
			if (!Tag(tokens[num], "group"))
			{
				throw new InvalidDataException("Unexpected training box group field");
			}
			int end;
			for (end = num + 1; end < tokens.Count && !Tag(tokens[end], "/group"); end++)
			{
				if (Tag(tokens[end], "group"))
				{
					throw new InvalidDataException("Nested training box group");
				}
			}
			if (end == tokens.Count)
			{
				throw new InvalidDataException("Unclosed training box group");
			}
			yield return tokens.Skip(num + 1).Take(end - num - 1).ToArray();
			num = end + 1;
		}
	}

	private static (string Type, uint Item)[] Pairs(IReadOnlyList<PvfToken> tokens)
	{
		if (tokens.Count % 2 != 0)
		{
			throw new InvalidDataException("Incomplete training box equipment pairs");
		}
		return tokens.Chunk(2).Select(delegate(PvfToken[] r)
		{
			if (r[0].Kind == 6)
			{
				string text = r[0].Text;
				if (text != null && r[1].IsInteger && r[1].Bits >= 0)
				{
					return (type: text, (uint)r[1].Bits);
				}
			}
			throw new InvalidDataException("Invalid training box equipment pair");
		}).ToArray();
	}
}
