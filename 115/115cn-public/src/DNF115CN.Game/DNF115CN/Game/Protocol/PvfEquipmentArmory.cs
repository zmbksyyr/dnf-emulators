using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class PvfEquipmentArmory
{
	private readonly HashSet<uint> equipment;

	private readonly HashSet<uint> holyEnabled = new();
	internal bool HasHolySets { get; }

	private readonly Dictionary<(string Type, int Rarity), uint> limits = new Dictionary<(string, int), uint>();

	private readonly uint maximum;

	private static readonly Lazy<PvfEquipmentArmory> Fixture = new Lazy<PvfEquipmentArmory>(() =>
	{
		using Stream stream = PvfAuditFixtures.Open("equipment-armory.json");
		return new PvfEquipmentArmory(stream);
	}, System.Threading.LazyThreadSafetyMode.PublicationOnly);

	public static PvfEquipmentArmory Default
	{
		get
		{
			PvfGameContent current = PvfGameContent.Current;
			if (current == null)
			{
				return Fixture.Value;
			}
			return current.GetPvfEquipmentArmory();
		}
	}

	public IReadOnlyList<ArmoryItemRecord> Initial { get; }

	public JsonElement Rules { get; }

	public PvfEquipmentArmory(Stream stream)
	{
		using JsonDocument jsonDocument = JsonDocument.Parse(stream);
		Rules = jsonDocument.RootElement.Clone();
		Initial = Array.AsReadOnly((from n in Rules.GetProperty("initial").EnumerateArray()
			select new ArmoryItemRecord(n.GetProperty("item").GetUInt32(), n.GetProperty("quantity").GetUInt32())).ToArray());
		equipment = (from n in Rules.GetProperty("categories").EnumerateObject().SelectMany((JsonProperty p) => p.Value.EnumerateArray())
			select n.GetUInt32()).Concat(Initial.Select((ArmoryItemRecord n) => n.Item)).ToHashSet();
		Dictionary<string, JsonElement> dictionary = Rules.GetProperty("journal").EnumerateArray().ToDictionary((JsonElement n) => n.GetProperty("name").GetString());
		HasHolySets = ReadHolySets(dictionary);
		maximum = dictionary["max equipment count"].GetProperty("values")[0].GetUInt32();
		JsonElement property = dictionary["max equipment count by equipment type"].GetProperty("values");
		for (int num = 0; num < property.GetArrayLength(); num += 3)
		{
			limits.Add((property[num].GetString(), property[num + 1].GetInt32()), property[num + 2].GetUInt32());
		}
	}

	public bool Contains(uint item)
	{
		return equipment.Contains(item);
	}

	// The enable list also contains accessories and loose pieces. It is not
	// the list of permanent grants, nor a general journal creation category.
	private bool ReadHolySets(Dictionary<string, JsonElement> journal)
	{
		if (!journal.TryGetValue("holy equipment select", out var selection) ||
			!journal.TryGetValue("holy equipment enable check", out var enabled)) return false;
		var seen = new HashSet<int>();
		foreach (var row in selection.GetProperty("children").EnumerateArray())
		{
			var parts = row.GetProperty("children").EnumerateArray().ToArray();
			var sets = parts.Where(p => p.GetProperty("name").GetString() == "partset")
				.SelectMany(p => p.GetProperty("values").EnumerateArray()).ToArray();
			if (sets.Length != 1 || !sets[0].TryGetInt32(out int set) || !seen.Add(set) ||
				Cn115HolyEquipmentCatalog.BaseItems(set) is not { } expected ||
				!expected.Order().SequenceEqual(ListItems(parts).Order())) return false;
		}
		if (seen.Count != Cn115HolyEquipmentCatalog.SetIndices.Count) return false;
		foreach (var row in enabled.GetProperty("children").EnumerateArray())
			holyEnabled.UnionWith(ListItems(row.GetProperty("children").EnumerateArray()));
		return holyEnabled.Count != 0;

		static IEnumerable<uint> ListItems(IEnumerable<JsonElement> parts) =>
			parts.Where(p => p.GetProperty("name").GetString() == "list")
				.SelectMany(p => p.GetProperty("values").EnumerateArray()).Select(v => v.GetUInt32());
	}

	internal bool IsHolyEnabled(uint id) => holyEnabled.Contains(id);

	internal bool IsAscended(PvfContentRecord item) =>
		IsHolyEnabled(checked((uint)item.Id)) && !Cn115HolyEquipmentCatalog.IsBaseItem((uint)item.Id) &&
		PvfEquipmentRules.Read(item) is { MinimumLevel: 115, Type: "[coat]" or "[shoulder]" or "[pants]" or "[shoes]" or "[waist]" }
		&& Rarity(item) == "epic";

	public PvfEquipment115.Material[]? TransformCost(PvfContentRecord item, int materialGroup)
	{
		PvfEquipmentRules.Rule rule = PvfEquipmentRules.Read(item);
		if ((object)rule == null || (!Contains(checked((uint)item.Id)) && !IsAscended(item)))
		{
			return null;
		}
		string text = Rarity(item);
		string text2;
		switch (rule.Type)
		{
		case "[primer]":
		case "[oath]":
			text2 = "need primer materials";
			break;
		case "[amalgamation stone]":
			text2 = "need amalgamation materials";
			break;
		default:
			text2 = "need materials";
			break;
		}
		string name = text2;
		foreach (JsonElement item2 in Rules.GetProperty("transform").EnumerateArray().Single((JsonElement n) => n.GetProperty("name").GetString() == name)
			.GetProperty("children")
			.EnumerateArray())
		{
			Dictionary<string, JsonElement> dictionary = item2.GetProperty("children").EnumerateArray().ToDictionary((JsonElement n) => n.GetProperty("name").GetString());
			JsonElement property = dictionary["condition"].GetProperty("values");
			if (property[0].GetInt32() != rule.MinimumLevel || property[1].GetString() != text)
			{
				continue;
			}
			foreach (JsonElement item3 in dictionary["cost"].GetProperty("children").EnumerateArray())
			{
				JsonElement values = item3.GetProperty("values");
				if (values[0].GetInt32() == materialGroup)
				{
					if (values.GetArrayLength() % 2 != 1)
					{
						throw new InvalidDataException("Invalid equipment transform cost");
					}
					return (from i in Enumerable.Range(0, values.GetArrayLength() / 2)
						select new PvfEquipment115.Material(values[1 + i * 2].GetUInt32(), values[2 + i * 2].GetUInt32())).ToArray();
				}
			}
		}
		return null;
	}

	public static string? Rarity(PvfContentRecord item)
	{
		return PvfNpcShopCatalog.Scalar(item, "[rarity]") switch
		{
			2u => "rare", 
			3u => "unique", 
			6u => "legendary", 
			4u => "epic", 
			8u => "primeval", 
			_ => null, 
		};
	}

	public PvfEquipment115.Material[]? TransformRefund(PvfContentRecord item)
	{
		PvfEquipmentRules.Rule rule = PvfEquipmentRules.Read(item);
		string text = Rarity(item);
		if ((object)rule == null || text == null)
		{
			return null;
		}
		JsonElement values = Rules.GetProperty("transform").EnumerateArray().Single((JsonElement n) => n.GetProperty("name").GetString() == "refund materials")
			.GetProperty("values");
		List<PvfEquipment115.Material[]> matches = new List<PvfEquipment115.Material[]>();
		int at = 0;
		while (at < values.GetArrayLength())
		{
			int @int = values[at++].GetInt32();
			string text2 = values[at++].GetString();
			int mode = values[at++].GetInt32();
			int int2 = values[at++].GetInt32();
			PvfEquipment115.Material[] item2 = (from i in Enumerable.Range(0, int2)
				select new PvfEquipment115.Material(values[at + i * 2].GetUInt32(), values[at + i * 2 + 1].GetUInt32())).ToArray();
			at += int2 * 2;
			if (@int == rule.MinimumLevel && text2 == text && (text != "primeval" || mode == 1))
			{
				matches.Add(item2);
			}
		}
		if (matches.Count <= 0 || !matches.All((PvfEquipment115.Material[] m) => m.SequenceEqual(matches[0])))
		{
			return null;
		}
		return matches[0];
	}

	public PvfEquipment115.Material[]? CreationCost(uint item, int materialGroup)
	{
		if (Cn115HolyEquipmentCatalog.IsBaseItem(item)) return null;
		foreach (JsonElement item2 in Rules.GetProperty("journal").EnumerateArray().Single((JsonElement n) => n.GetProperty("name").GetString() == "create cost")
			.GetProperty("children")
			.EnumerateArray())
		{
			Dictionary<string, JsonElement> dictionary = item2.GetProperty("children").EnumerateArray().ToDictionary((JsonElement n) => n.GetProperty("name").GetString());
			if (!dictionary["item index"].GetProperty("values").EnumerateArray().Any((JsonElement n) => n.GetUInt32() == item))
			{
				continue;
			}
			foreach (JsonElement item3 in dictionary["costs"].GetProperty("children").EnumerateArray())
			{
				JsonElement values = item3.GetProperty("values");
				if (values[0].GetInt32() == materialGroup)
				{
					if (values.GetArrayLength() % 2 != 1)
					{
						throw new InvalidDataException("Invalid PVF creation cost");
					}
					return (from i in Enumerable.Range(0, values.GetArrayLength() / 2)
						select new PvfEquipment115.Material(values[1 + i * 2].GetUInt32(), values[2 + i * 2].GetUInt32())).ToArray();
				}
			}
		}
		return null;
	}

	public uint Maximum(PvfContentRecord source)
		=> Contains(checked((uint)source.Id)) ? StockLimit(source) : 0;

	// C2260 can return ascended armor which has no ordinary category entry.
	// Keep Maximum/Contains unchanged for extraction, creation and disassembly.
	internal uint TransformMaximum(PvfContentRecord source)
		=> Contains(checked((uint)source.Id)) || IsAscended(source) ? StockLimit(source) : 0;

	internal uint StockLimit(PvfContentRecord source)
	{
		var rule = PvfEquipmentRules.Read(source);
		return rule == null ? 0 : limits.GetValueOrDefault((rule.Type, checked((int)PvfNpcShopCatalog.Scalar(source, "[rarity]"))), maximum);
	}
}
