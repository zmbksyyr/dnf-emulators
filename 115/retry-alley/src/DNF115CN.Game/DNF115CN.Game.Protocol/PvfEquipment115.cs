using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace DNF115CN.Game.Protocol;

public sealed class PvfEquipment115
{
	public sealed record SetPoint(int Set, int Points);

	public sealed record Material(uint Item, uint Count);

	public sealed record AwakeningQuote(int Maximum, int Rate, Material[] Materials, Material[] Refund, uint[] Upgrades);

	private readonly JsonElement root;

	private readonly Dictionary<(uint Item, int Awakening), List<SetPoint>> points = new Dictionary<(uint, int), List<SetPoint>>();

	private static readonly Lazy<PvfEquipment115> Fixture = new Lazy<PvfEquipment115>(delegate
	{
		using Stream stream = PvfAuditFixtures.Open("equipment-115.json");
		return new PvfEquipment115(stream);
	});

	public static PvfEquipment115 Default
	{
		get
		{
			PvfGameContent current = PvfGameContent.Current;
			if (current == null)
			{
				return Fixture.Value;
			}
			return current.GetPvfEquipment115();
		}
	}

	public PvfEquipment115(Stream stream)
	{
		using JsonDocument jsonDocument = JsonDocument.Parse(stream);
		root = jsonDocument.RootElement.Clone();
		foreach (JsonProperty item in root.GetProperty("points").EnumerateObject())
		{
			string[] array = item.Name.Split(':');
			(uint, int) key = (uint.Parse(array[0]), int.Parse(array[1]));
			if (!points.TryGetValue(key, out List<SetPoint> value))
			{
				points.Add(key, value = new List<SetPoint>());
			}
			value.Add(new SetPoint(int.Parse(array[2]), item.Value.GetInt32()));
		}
	}

	public SetPoint[] Points(uint item, int awakening)
	{
		if (!points.TryGetValue((item, awakening), out List<SetPoint> value))
		{
			return Array.Empty<SetPoint>();
		}
		return value.ToArray();
	}

	public AwakeningQuote? Quote(uint item, int awakening, int materialGroup)
	{
		foreach (JsonElement item2 in root.GetProperty("awakeningRules").EnumerateArray())
		{
			JsonElement property = item2.GetProperty("children").EnumerateArray().ToArray()
				.Single((JsonElement n) => n.GetProperty("name").GetString() == "condition")
				.GetProperty("values");
			AwakeningQuote awakeningQuote = Quote(item, property[0].GetInt32(), property[1].GetString(), property[2].GetInt32(), awakening, materialGroup);
			if ((object)awakeningQuote != null)
			{
				return awakeningQuote;
			}
		}
		return null;
	}

	public JsonElement? SetEffect(int set, int stage)
	{
		string propertyName = $"etc/115lvability/equipmentsetpointtable/{set}/{stage}.etc";
		if (!root.GetProperty("setTables").TryGetProperty(propertyName, out var value))
		{
			return null;
		}
		return value.Clone();
	}

	public AwakeningQuote? Quote(uint item, int level, string rarity, int category, int awakening, int materialGroup)
	{
		int @int = root.GetProperty("awakeningMaximum").GetInt32();
		if (awakening < 0 || awakening > @int)
		{
			return null;
		}
		foreach (JsonElement item2 in root.GetProperty("awakeningRules").EnumerateArray())
		{
			JsonElement property = Child(item2, "condition").GetProperty("values");
			if (property[0].GetInt32() != level || property[1].GetString() != rarity || property[2].GetInt32() != category)
			{
				continue;
			}
			uint[] array = Numbers(Child(item2, "upgrade result"));
			uint[] array2 = null;
			int num2;
			for (int i = 0; i < array.Length; i += num2)
			{
				uint num = array[i++];
				num2 = checked((int)array[i++]);
				if (num2 > array.Length - i)
				{
					throw new InvalidDataException("Invalid awakening upgrade table");
				}
				if (num == item)
				{
					array2 = array[i..(i + num2)];
				}
			}
			if (array2 != null)
			{
				JsonElement node = Child(item2, "need materials").GetProperty("children").EnumerateArray().SingleOrDefault((JsonElement n) => n.GetProperty("name").GetString() == "group" && n.GetProperty("values")[0].GetInt32() == materialGroup);
				if (node.ValueKind == JsonValueKind.Undefined)
				{
					return null;
				}
				uint[] subArray = Numbers(node)[1..];
				uint[] rates = Numbers(Child(item2, "rates"));
				int num3 = Enumerable.Range(0, rates.Length / 2).Single((int num4) => rates[num4 * 2] == awakening);
				return new AwakeningQuote(@int, checked((int)rates[num3 * 2 + 1]), Cost(subArray, awakening), Cost(Numbers(Child(item2, "refund materials")), awakening), array2);
			}
		}
		return null;
		static JsonElement Child(JsonElement jsonElement, string name)
		{
			return jsonElement.GetProperty("children").EnumerateArray().Single((JsonElement n) => n.GetProperty("name").GetString() == name);
		}
		static Material[] Cost(uint[] numbers, int wanted)
		{
			int num4 = 0;
			while (num4 < numbers.Length)
			{
				uint num5 = numbers[num4++];
				int num6 = checked((int)numbers[num4++]);
				if (num6 > (numbers.Length - num4) / 2)
				{
					throw new InvalidDataException("Invalid awakening materials");
				}
				Material[] array3 = new Material[num6];
				for (int j = 0; j < num6; j++)
				{
					array3[j] = new Material(numbers[num4 + j * 2], numbers[num4 + j * 2 + 1]);
				}
				num4 += num6 * 2;
				if (num5 == wanted)
				{
					return array3;
				}
			}
			throw new InvalidDataException("Missing awakening material level");
		}
		static uint[] Numbers(JsonElement jsonElement)
		{
			return (from n in jsonElement.GetProperty("values").EnumerateArray()
				select n.GetUInt32()).ToArray();
		}
	}
}
