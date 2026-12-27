using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class PvfAmplificationCatalog
{
	public sealed record Book(uint Item, string Kind, string Option, uint Count, int? Limit);

	public sealed record RandomLevel(byte Level, int Weight);

	public const string Invest = "[invest option]";

	public const string Reinvest = "[reinvest option]";

	public const string RandomInvest = "[random invest upgrade option]";

	public const string MultiRandomInvest = "[multi item random invest upgrade option]";

	private readonly Dictionary<(uint, string), Book> books = new Dictionary<(uint, string), Book>();

	private readonly Dictionary<int, string> optionNames = new Dictionary<int, string>();

	private readonly Dictionary<string, double> rarityWeights = new Dictionary<string, double>();

	private readonly Dictionary<string, double> baseValues = new Dictionary<string, double>();

	public static readonly string[] RarityNames = new string[9] { "common", "uncommon", "rare", "unique", "epic", "chronicle", "legendary", "mythology", "primeval" };

	private static readonly string[] AmplifiableTypes = new string[12]
	{
		"[weapon]", "[coat]", "[pants]", "[shoulder]", "[waist]", "[shoes]", "[amulet]", "[wrist]", "[ring]", "[support]",
		"[magic stone]", "[earring]"
	};

	public int MinimumEquipmentLevel { get; private set; }

	public IReadOnlyCollection<Book> Books => books.Values;

	public IReadOnlyList<(byte Option, string Name)> SelectableOptions
	{
		get
		{
			List<(byte, string)> list = new List<(byte, string)>();
			list.AddRange(from pair in optionNames.Where((KeyValuePair<int, string> pair) =>
				{
					int key = pair.Key;
					return key > 0 && key < 256 && baseValues.ContainsKey(pair.Value);
				})
				orderby pair.Key
				select ((byte)pair.Key, Value: pair.Value));
			return new _003C_003Ez__ReadOnlyList<(byte, string)>(list);
		}
	}

	public Book? Find(uint item, string kind)
	{
		return books.GetValueOrDefault((item, kind));
	}

	public Book? Find(uint item)
	{
		Book book = null;
		string[] array = new string[4] { "[invest option]", "[reinvest option]", "[random invest upgrade option]", "[multi item random invest upgrade option]" };
		foreach (string item2 in array)
		{
			Book valueOrDefault = books.GetValueOrDefault((item, item2));
			if ((object)valueOrDefault != null)
			{
				if ((object)book != null)
				{
					throw new InvalidDataException($"Book {item} is registered for several operations");
				}
				book = valueOrDefault;
			}
		}
		return book;
	}

	public static IReadOnlyList<RandomLevel> RandomLevels(PvfContentRecord source)
	{
		if (!source.Sections.TryGetProperty("[amplification random value]", out var value) || value.ValueKind != JsonValueKind.Array || value.GetArrayLength() == 0)
		{
			return Array.Empty<RandomLevel>();
		}
		JsonElement[] array = value[0].EnumerateArray().ToArray();
		if (array.Length == 0 || array.Length % 2 != 0)
		{
			throw new InvalidDataException("Amplification random value is not level/weight pairs");
		}
		List<RandomLevel> list = new List<RandomLevel>(array.Length / 2);
		int value2 = default;
		int value3 = default;
		for (int i = 0; i < array.Length; i += 2)
		{
			bool flag = array[i].ValueKind != JsonValueKind.Number || !array[i].TryGetInt32(out value2) || array[i + 1].ValueKind != JsonValueKind.Number || !array[i + 1].TryGetInt32(out value3);
			if (!flag)
			{
				bool flag2 = ((value2 < 0 || value2 > 31) ? true : false);
				flag = flag2;
			}
			if (flag || value3 <= 0)
			{
				throw new InvalidDataException("Invalid amplification random value row");
			}
			list.Add(new RandomLevel((byte)value2, value3));
		}
		return list;
	}

	public static byte Roll(IReadOnlyList<RandomLevel> levels, Random random)
	{
		if (levels.Count == 0)
		{
			throw new InvalidDataException("This book has no amplification distribution");
		}
		long maxValue = ((IEnumerable<RandomLevel>)levels).Sum((Func<RandomLevel, long>)((RandomLevel l) => l.Weight));
		long num = random.NextInt64(maxValue);
		foreach (RandomLevel level in levels)
		{
			if (num < level.Weight)
			{
				return level.Level;
			}
			num -= level.Weight;
		}
		return levels[levels.Count - 1].Level;
	}

	public PvfAmplificationCatalog(string path)
		: this(PvfCatalogInput.Read(path))
	{
	}

	public PvfAmplificationCatalog(JsonElement source)
	{
		JsonElement property = source.GetProperty("scripts").GetProperty("etc/amplifyitem.etc").GetProperty("tokens");
		for (int i = 0; i < property.GetArrayLength(); i++)
		{
			if (property[i][0].GetInt32() != 3)
			{
				continue;
			}
			string text = property[i][1].GetString();
			List<JsonElement> list = new List<JsonElement>();
			while (i + 1 < property.GetArrayLength() && property[i + 1][0].GetInt32() != 3)
			{
				list.Add(property[++i][1]);
			}
			bool flag;
			switch (text)
			{
			case "[option mapping table]":
			{
				RequireWidth(list, 2);
				for (int l = 0; l < list.Count; l += 2)
				{
					optionNames[list[l + 1].GetInt32()] = list[l].GetString();
				}
				continue;
			}
			case "[equip level const]":
				MinimumEquipmentLevel = list.Single().GetInt32();
				continue;
			case "[rarity weight]":
			{
				RequireWidth(list, 2);
				for (int k = 0; k < list.Count; k += 2)
				{
					rarityWeights.Add(list[k].GetString(), list[k + 1].GetDouble());
				}
				continue;
			}
			case "[option data]":
			{
				RequireWidth(list, 3);
				for (int j = 0; j < list.Count; j += 3)
				{
					baseValues.Add(list[j].GetString(), list[j + 2].GetDouble());
				}
				continue;
			}
			case "[purify material]":
			case "[purify only material]":
			case "[purify only cera material]":
			case "[gold purify material]":
				flag = true;
				break;
			default:
				flag = false;
				break;
			}
			if (flag)
			{
				if (list.Count != 2)
				{
					throw new InvalidDataException("Invalid purify material");
				}
				Add(new Book(list[0].GetUInt32(), text, "", list[1].GetUInt32(), null));
				continue;
			}
			switch (text)
			{
			case "[invest option]":
			case "[reinvest option]":
			case "[random invest upgrade option]":
			case "[multi item random invest upgrade option]":
				flag = true;
				break;
			default:
				flag = false;
				break;
			}
			if (flag)
			{
				int num = ((text == "[reinvest option]") ? 4 : 3);
				RequireWidth(list, num);
				for (int m = 0; m < list.Count; m += num)
				{
					Add(new Book(list[m + 1].GetUInt32(), text, list[m].GetString(), list[m + 2].GetUInt32(), (num == 4) ? new int?(list[m + 3].GetInt32()) : ((int?)null)));
				}
			}
		}
		if (MinimumEquipmentLevel <= 0 || baseValues.Count != 4 || rarityWeights.Count == 0 || books.Count == 0 || optionNames.Count == 0 || !optionNames.Values.Any(baseValues.ContainsKey))
		{
			throw new InvalidDataException("Incomplete amplification catalog");
		}
	}

	private void Add(Book book)
	{
		uint item = book.Item;
		bool flag = ((item == 0 || item == uint.MaxValue) ? true : false);
		if (flag || book.Count == 0 || (books.TryGetValue((book.Item, book.Kind), out Book value) && value != book))
		{
			throw new InvalidDataException("Invalid or conflicting amplification book");
		}
		books[(book.Item, book.Kind)] = book;
	}

	private static void RequireWidth(List<JsonElement> values, int width)
	{
		if (values.Count == 0 || values.Count % width != 0)
		{
			throw new InvalidDataException("Incomplete amplification rows");
		}
	}

	public string Option(byte option)
	{
		if (!optionNames.TryGetValue(option, out string value) || !baseValues.ContainsKey(value))
		{
			throw new InvalidDataException($"Invalid amplification option {option}");
		}
		return value;
	}

	public bool IsSelectableOption(byte option)
	{
		if (optionNames.TryGetValue(option, out string value))
		{
			return baseValues.ContainsKey(value);
		}
		return false;
	}

	public string RequireAmplifiable(PvfContentRecord script, byte option)
	{
		if (!IsSelectableOption(option))
		{
			throw new InvalidDataException($"Amplification option {option} is not one of the four assignable attributes");
		}
		PvfEquipmentRules.Rule rule = PvfEquipmentRules.Read(script) ?? throw new InvalidDataException("Missing target equipment rules");
		int @int = PvfEnchantmentRules.Values(script.Sections, "[rarity]").Single().GetInt32();
		if (rule.MinimumLevel < MinimumEquipmentLevel || @int < 2 || @int >= RarityNames.Length || !AmplifiableTypes.Contains(rule.Type))
		{
			throw new InvalidDataException("Equipment cannot receive amplification");
		}
		return RarityNames[@int];
	}

	public ushort InitialValue(byte option, string rarity)
	{
		if (!rarityWeights.TryGetValue(rarity, out var value))
		{
			throw new InvalidDataException("Unknown amplification rarity");
		}
		double num = baseValues[Option(option)] * value;
		if (!double.IsFinite(num) || num <= 0.0 || num > 65535.0)
		{
			throw new InvalidDataException("Invalid amplification value");
		}
		return (ushort)num;
	}
}
