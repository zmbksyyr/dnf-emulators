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

	private readonly Dictionary<uint, uint> registrationAliases = new();

	private readonly Dictionary<(string Type, int Rarity), uint> limits = new Dictionary<(string, int), uint>();

	private readonly uint maximum;

	private static readonly Lazy<PvfEquipmentArmory> Fixture = new Lazy<PvfEquipmentArmory>(delegate
	{
		using Stream stream = PvfAuditFixtures.Open("equipment-armory.json");
		return new PvfEquipmentArmory(stream);
	});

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
		// Original 56.2.17 journal: void soul/soul/multiitem list is normal/Black Fang pairs.
		if (dictionary.TryGetValue("void soul", out JsonElement voidSoul))
		{
			HashSet<uint> normalItems = new();
			foreach (JsonElement soul in voidSoul.GetProperty("children").EnumerateArray().Where(n => n.GetProperty("name").GetString() == "soul"))
			foreach (JsonElement row in soul.GetProperty("children").EnumerateArray().Where(n => n.GetProperty("name").GetString() == "multiitem list"))
			{
				JsonElement pairs = row.GetProperty("values");
				if (pairs.GetArrayLength() % 2 != 0) throw new InvalidDataException("Incomplete journal registration pair");
				for (int i = 0; i < pairs.GetArrayLength(); i += 2)
				{
					uint normal = pairs[i].GetUInt32(), alias = pairs[i + 1].GetUInt32();
					if (normal == 0 || alias == 0 || normal == alias || !equipment.Contains(normal) || equipment.Contains(alias) || !normalItems.Add(normal) || !registrationAliases.TryAdd(alias, normal))
						throw new InvalidDataException("Ambiguous journal registration pair");
				}
			}
		}
		maximum = dictionary["max equipment count"].GetProperty("values")[0].GetUInt32();
		JsonElement property = dictionary["max equipment count by equipment type"].GetProperty("values");
		for (int num = 0; num < property.GetArrayLength(); num += 3)
		{
			limits.Add((property[num].GetString(), property[num + 1].GetInt32()), property[num + 2].GetUInt32());
		}
	}

	public ArmoryAddition? Registration(PvfContentRecord source, Func<uint, PvfContentRecord?> resolve)
	{
		uint id = checked((uint)source.Id);
		uint target = registrationAliases.GetValueOrDefault(id, id);
		PvfContentRecord canonical = source;
		if (target != id)
		{
			canonical = resolve(target) ?? throw new InvalidDataException("Missing journal registration target");
			PvfEquipmentRules.Rule from = PvfEquipmentRules.Read(source), to = PvfEquipmentRules.Read(canonical);
			if (canonical.Id != target || from == null || to == null || from.Type != to.Type || from.MinimumLevel != to.MinimumLevel || Rarity(source) != Rarity(canonical))
				throw new InvalidDataException("Mismatched journal registration pair");
		}
		uint cap = Maximum(canonical);
		return cap == 0 ? null : new ArmoryAddition(target, 1, cap);
	}

	public bool Contains(uint item)
	{
		return equipment.Contains(item);
	}

	public PvfEquipment115.Material[]? TransformCost(PvfContentRecord item, int materialGroup)
	{
		PvfEquipmentRules.Rule rule = PvfEquipmentRules.Read(item);
		if ((object)rule == null || !Contains(checked((uint)item.Id)))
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
			at++;
			int int2 = values[at++].GetInt32();
			PvfEquipment115.Material[] item2 = (from i in Enumerable.Range(0, int2)
				select new PvfEquipment115.Material(values[at + i * 2].GetUInt32(), values[at + i * 2 + 1].GetUInt32())).ToArray();
			at += int2 * 2;
			if (@int == rule.MinimumLevel && text2 == text)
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
	{
		checked
		{
			if (Contains((uint)source.Id))
			{
				PvfEquipmentRules.Rule rule = PvfEquipmentRules.Read(source);
				if ((object)rule != null)
				{
					return limits.GetValueOrDefault((rule.Type, (int)PvfNpcShopCatalog.Scalar(source, "[rarity]")), maximum);
				}
			}
			return 0u;
		}
	}
}
