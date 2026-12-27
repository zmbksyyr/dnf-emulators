using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class PvfOptionSystemsCatalog
{
	public sealed record Stone(uint Item, ulong Experience, uint[] MaterialCounts);

	public const string GrowthPath = "etc/newrandomoption/newrandomoptiongrowthsystem.cos";

	public const string LevelPath = "etc/newrandomoption/randomoptionleveldesign.etc";

	public const string CollectionPath = "etc/newrandomoption/newrandomoptionmodifycollection.etc";

	private readonly uint[][] levelCosts;

	private readonly Dictionary<int, ulong> limits;

	private readonly Dictionary<(int Level, string Type), ulong> equipmentLimits = new Dictionary<(int, string), ulong>();

	private readonly Dictionary<int, (int Level, ulong Experience)[]> levels = new Dictionary<int, (int, ulong)[]>();

	private readonly Dictionary<(int Kind, int Level), uint> fame = new Dictionary<(int, int), uint>();

	private static readonly Lazy<PvfOptionSystemsCatalog> Fixture = new Lazy<PvfOptionSystemsCatalog>(() =>
	{
		using Stream utf8Json = PvfAuditFixtures.Open("option-systems.json");
		using JsonDocument jsonDocument = JsonDocument.Parse(utf8Json);
		return new PvfOptionSystemsCatalog(jsonDocument.RootElement);
	}, System.Threading.LazyThreadSafetyMode.PublicationOnly);

	public Stone[] Stones { get; }

	public uint[] GrowthMaterials { get; }

	public uint[] TransferTickets { get; }

	public uint[] LevelTickets { get; }

	public PvfOptionCollectionCatalog Collection { get; }

	public IReadOnlyDictionary<uint, uint> TransferCosts { get; }

	public static PvfOptionSystemsCatalog Default => PvfGameContent.Current?.GetPvfOptionSystems() ?? Fixture.Value;

	internal static IEnumerable<(string Tag, JsonElement[] Tokens)> Blocks(JsonElement tokens)
	{
		for (int i = 0; i < tokens.GetArrayLength(); i++)
		{
			if (tokens[i][0].GetInt32() == 3)
			{
				string item = tokens[i][1].GetString();
				List<JsonElement> list = new List<JsonElement>();
				while (i + 1 < tokens.GetArrayLength() && tokens[i + 1][0].GetInt32() != 3)
				{
					int num = i + 1;
					i = num;
					list.Add(tokens[num].Clone());
				}
				yield return (Tag: item, Tokens: list.ToArray());
			}
		}
	}

	private static uint[] Numbers(JsonElement[] tokens)
	{
		if (tokens.Any((JsonElement t) => t[0].GetInt32() != 0))
		{
			throw new InvalidDataException("Expected PVF unsigned integers");
		}
		return tokens.Select((JsonElement t) => t[1].GetUInt32()).ToArray();
	}

	internal static JsonElement Script(JsonElement source, string path)
	{
		return source.GetProperty("scripts").GetProperty(path).GetProperty("tokens");
	}

	public PvfOptionSystemsCatalog(JsonElement source)
	{
		Collection = new PvfOptionCollectionCatalog(Script(source, "etc/newrandomoption/newrandomoptionmodifycollection.etc"));
		(string Tag, JsonElement[] Tokens)[] growth = Blocks(Script(source, "etc/newrandomoption/newrandomoptiongrowthsystem.cos")).ToArray();
		TransferTickets = Field("[transmit item list]");
		LevelTickets = Field("[exp transfer item list]");
		uint[] array = Field("[transmit required materials]");
		if (array.Length % 3 != 0)
		{
			throw new InvalidDataException("Invalid transfer cost rows");
		}
		TransferCosts = (from r in array.Chunk(3)
			where r[0] == 0
			select r).ToDictionary((uint[] r) => r[1], (uint[] r) => r[2]);
		uint[] array2 = Field("[exp transfer required materials]");
		if (array2.Length % 5 != 0)
		{
			throw new InvalidDataException("Invalid level transfer cost rows");
		}
		levelCosts = array2.Chunk(5).ToArray();
		List<Stone> list = new List<Stone>();
		uint? num = null;
		ulong num2 = 0uL;
		uint[] array3 = null;
		bool flag = false;
		(string, JsonElement[])[] array4 = growth;
		for (int num3 = 0; num3 < array4.Length; num3++)
		{
			var (text, tokens) = array4[num3];
			if (text == "[new growth required materials]")
			{
				flag = true;
			}
			if (text == "[/new growth required materials]")
			{
				flag = false;
			}
			if (!flag)
			{
				continue;
			}
			if (text == "[stone]")
			{
				num = null;
				num2 = 0uL;
				array3 = null;
			}
			if (text == "[index]")
			{
				num = Numbers(tokens).Single();
			}
			if (text == "[exp]")
			{
				num2 = Numbers(tokens).Single();
			}
			if (text == "[material count]")
			{
				array3 = Numbers(tokens);
			}
			if (text == "[/stone]")
			{
				bool flag2 = ((!num.HasValue || num.GetValueOrDefault() == 0) ? true : false);
				if (flag2 || num2 == 0L || array3 == null)
				{
					throw new InvalidDataException("Incomplete growth stone");
				}
				list.Add(new Stone(num.Value, num2, array3));
			}
		}
		Stones = list.ToArray();
		GrowthMaterials = Field("[default material]");
		if (Stones.Length != 4 || Stones.Select((Stone s) => s.Item).Distinct().Count() != 4 || Stones.Any((Stone s) => s.MaterialCounts.Length != GrowthMaterials.Length))
		{
			throw new InvalidDataException("Invalid native four-stone catalog");
		}
		(string, JsonElement[])[] source2 = Blocks(Script(source, "etc/newrandomoption/randomoptionleveldesign.etc")).ToArray();
		uint[] array5 = Numbers(source2.Single(((string Tag, JsonElement[] Tokens) b) => b.Tag == "[random option limit exp]").Item2);
		if (array5.Length % 2 != 0)
		{
			throw new InvalidDataException("Invalid growth limits");
		}
		limits = array5.Chunk(2).ToDictionary((Func<uint[], int>)((uint[] r) => checked((int)r[0])), (Func<uint[], ulong>)((uint[] r) => r[1]));
		foreach (var item4 in source2.Where(((string Tag, JsonElement[] Tokens) b) => b.Tag == "[equip random option limit exp]"))
		{
			JsonElement[] item = item4.Item2;
			if (item.Length % 3 != 0)
			{
				throw new InvalidDataException("Invalid equipment growth limit");
			}
			for (int num4 = 0; num4 < item.Length; num4 += 3)
			{
				equipmentLimits.Add((item[num4][1].GetInt32(), "[" + item[num4 + 1][1].GetString() + "]"), item[num4 + 2][1].GetUInt64());
			}
		}
		foreach (var item5 in source2.Where(((string Tag, JsonElement[] Tokens) b) => b.Tag == "[random option level design info]"))
		{
			JsonElement[] item2 = item5.Item2;
			List<(int, ulong)> list2 = new List<(int, ulong)>();
			int @int = item2[0][1].GetInt32();
			int int2;
			ulong num6;
			for (int num5 = 1; num5 < item2.Length; list2.Add((int2, num6)))
			{
				int2 = item2[num5++][1].GetInt32();
				if (item2[num5][0].GetInt32() == 0)
				{
					num6 = item2[num5++][1].GetUInt64();
				}
				else
				{
					if (item2[num5][0].GetInt32() != 9 || num5 + 1 >= item2.Length || item2[num5 + 1][0].GetInt32() != 9)
					{
						throw new InvalidDataException("Invalid 64-bit growth threshold");
					}
					num6 = ((ulong)(uint)item2[num5][1].GetInt32() << 32) | (uint)item2[num5 + 1][1].GetInt32();
					num5 += 2;
				}
				if (list2.Count <= 0)
				{
					continue;
				}
				if (int2 > list2[list2.Count - 1].Item1)
				{
					if (num6 > list2[list2.Count - 1].Item2)
					{
						continue;
					}
				}
				throw new InvalidDataException("Non-increasing growth thresholds");
			}
			levels.Add(@int, list2.ToArray());
		}
		foreach (var item6 in from b in Blocks(Script(source, "etc/famevalueinfo.etc"))
			where b.Tag == "[random option fame value]"
			select b)
		{
			JsonElement[] item3 = item6.Tokens;
			if (item3.Length % 2 != 1)
			{
				throw new InvalidDataException("Invalid growth fame table");
			}
			int int3 = item3[0][1].GetInt32();
			for (int num7 = 1; num7 < item3.Length; num7 += 2)
			{
				fame.Add((int3, item3[num7][1].GetInt32()), item3[num7 + 1][1].GetUInt32());
			}
		}
		uint[] Field(string tag)
		{
			return Numbers(growth.Single(((string Tag, JsonElement[] Tokens) b) => b.Tag == tag).Tokens);
		}
	}

	public ulong Limit(PvfContentRecord equipment, bool hasOptions)
	{
		PvfEquipmentRules.Rule rule = PvfEquipmentRules.Read(equipment);
		bool flag = !hasOptions || (object)rule == null;
		if (!flag)
		{
			int minimumLevel = rule.MinimumLevel;
			bool flag2 = ((minimumLevel == 105 || minimumLevel == 110) ? true : false);
			flag = !flag2;
		}
		if (flag || !Enumerable.Range(12, 14).Where((int n) =>
		{
			bool flag3 = ((n == 13 || n == 24) ? true : false);
			return !flag3;
		}).Any((int n) => Cn115EquipmentSlots.Type((short)n) == rule.Type))
		{
			return 0uL;
		}
		return equipmentLimits.GetValueOrDefault((rule.MinimumLevel, rule.Type), limits.GetValueOrDefault((rule.MinimumLevel == 110) ? 110 : 0));
	}

	public int Level(int equipmentLevel, ulong experience)
	{
		return levels[(equipmentLevel == 110) ? 110 : 0].LastOrDefault(((int Level, ulong Experience) r) => r.Experience <= experience).Level;
	}

	public ulong ExperienceAtLevel(int equipmentLevel, int level)
	{
		return levels[(equipmentLevel == 110) ? 110 : 0].Single(((int Level, ulong Experience) r) => r.Level == level).Experience;
	}

	public uint Fame(int equipmentLevel, ulong experience)
	{
		int kind = equipmentLevel == 110 ? 110 : 0;
		// Some resource sets omit one curve. Only its optional fame bonus is absent.
		return levels.ContainsKey(kind) ? fame.GetValueOrDefault((kind, Level(equipmentLevel, experience))) : 0;
	}

	public IReadOnlyDictionary<uint, uint> LevelTransferCosts(int sourceLevel, int targetLevel)
	{
		uint[][] array = levelCosts.Where((uint[] r) => r[0] == 0 && r[1] == sourceLevel && r[2] == targetLevel).ToArray();
		if (array.Length == 0)
		{
			array = levelCosts.Where((uint[] r) => r[0] == 0 && r[1] == 0 && r[2] == 0).ToArray();
		}
		if (array.Length == 0)
		{
			throw new InvalidDataException("Missing level-transfer costs");
		}
		return array.ToDictionary((uint[] r) => r[3], (uint[] r) => r[4]);
	}

	public (ulong Experience, Dictionary<uint, uint> Costs) GrowthQuote(IReadOnlyList<int> counts)
	{
		if (counts.Count != 4 || counts.Any((int c) => c < 0) || counts.All((int c) => c == 0))
		{
			throw new InvalidDataException("Invalid growth quantities");
		}
		ulong num = 0uL;
		Dictionary<uint, uint> costs = new Dictionary<uint, uint>();
		for (int num2 = 0; num2 < 4; num2++)
		{
			checked
			{
				uint num3 = (uint)counts[num2];
				num += Stones[num2].Experience * num3;
				Add(Stones[num2].Item, num3);
				for (int num4 = 0; num4 < GrowthMaterials.Length; num4 = unchecked(num4 + 1))
				{
					Add(GrowthMaterials[num4], Stones[num2].MaterialCounts[num4] * num3);
				}
			}
		}
		return (Experience: num, Costs: costs);
		void Add(uint id, uint quantity)
		{
			costs[id] = checked(costs.GetValueOrDefault(id) + quantity);
		}
	}
}
