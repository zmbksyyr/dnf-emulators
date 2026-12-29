using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class PvfForgingCatalog
{
	public sealed record Level(float[] StatColumns, int SuccessWeight, float MaterialWeight);

	public sealed record Material(uint Item, int BaseCount);

	public sealed record UpgradeQuote(uint Item, uint Count, int SuccessWeight);

	public const string Script = "etc/upgrade_separate.etc";

	public Level[] Levels { get; }

	public int Maximum => Levels.Length;

	public IReadOnlyDictionary<int, Material> GradeMaterials { get; }

	public IReadOnlyDictionary<int, Material> ModernMaterials { get; }

	public float[] RarityWeights { get; }

	public float[] ModernRarityWeights { get; }

	public UpgradeQuote Quote(PvfContentRecord target, int level)
	{
		RequireWeapon(target, level);
		if (level == Maximum)
		{
			throw new InvalidDataException("Forging is already at maximum");
		}
		int minimumLevel = PvfEquipmentRules.Read(target).MinimumLevel;
		int @int = PvfUpgradeTicket.Values(target, "[rarity]").Single().GetInt32();
		int int2 = PvfUpgradeTicket.Values(target, "[grade]").Single().GetInt32();
		IReadOnlyDictionary<int, Material> readOnlyDictionary = ((minimumLevel >= 96) ? ModernMaterials : GradeMaterials);
		float[] array = ((minimumLevel >= 96) ? ModernRarityWeights : RarityWeights);
		if (@int < 0 || @int >= array.Length || !readOnlyDictionary.TryGetValue((minimumLevel >= 96) ? minimumLevel : int2, out var value))
		{
			throw new InvalidDataException("Missing current forging material rule");
		}
		uint val = checked((uint)((array[@int] * Levels[level].MaterialWeight + 1E-07f) * (float)value.BaseCount));
		return new UpgradeQuote(value.Item, Math.Max(1u, val), Levels[level].SuccessWeight);
	}

	public PvfForgingCatalog(JsonElement source)
	{
		JsonElement property = source.GetProperty("scripts").GetProperty("etc/upgrade_separate.etc").GetProperty("tokens");
		Dictionary<string, JsonElement[]> fields = new Dictionary<string, JsonElement[]>();
		for (int i = 0; i < property.GetArrayLength(); i++)
		{
			if (property[i][0].GetInt32() == 3)
			{
				string text = property[i][1].GetString();
				List<JsonElement> list = new List<JsonElement>();
				while (i + 1 < property.GetArrayLength() && property[i + 1][0].GetInt32() != 3)
				{
					list.Add(property[++i][1]);
				}
				if (!text.StartsWith("[/") && !fields.TryAdd(text, list.ToArray()))
				{
					throw new InvalidDataException("Duplicate forging field " + text);
				}
			}
		}
		JsonElement[] array = Required("[separate upgrade max]");
		int value = default(int);
		bool flag = array.Length != 1 || !array[0].TryGetInt32(out value);
		if (!flag)
		{
			flag = ((value < 1 || value > 127) ? true : false);
		}
		if (flag)
		{
			throw new InvalidDataException("Invalid forging maximum");
		}
		JsonElement[] table = Required("[table]");
		if (table.Length != value * 6)
		{
			throw new InvalidDataException("Expected six CN115 forging columns per level");
		}
		Levels = Enumerable.Range(0, value).Select(delegate(int num)
		{
			Span<JsonElement> span = table.AsSpan(num * 6, 6);
			bool flag2 = !span[4].TryGetInt32(out var value2);
			if (!flag2)
			{
				bool flag3 = ((value2 < 0 || value2 > 10000) ? true : false);
				flag2 = flag3;
			}
			if (flag2)
			{
				throw new InvalidDataException("Invalid forging success weight");
			}
			Level level = new Level(new float[4]
			{
				span[0].GetSingle(),
				span[1].GetSingle(),
				span[2].GetSingle(),
				span[3].GetSingle()
			}, value2, span[5].GetSingle());
			if (level.StatColumns.Append(level.MaterialWeight).Any((float n) => !float.IsFinite(n) || n < 0f))
			{
				throw new InvalidDataException("Invalid forging level value");
			}
			return level;
		}).ToArray();
		GradeMaterials = Materials("[item weights by grade]");
		ModernMaterials = Materials("[item weights by grade 100lv]");
		RarityWeights = Weights("[item weights by rarity]");
		ModernRarityWeights = Weights("[item weights by rarity 100lv]");
		Dictionary<int, Material> Materials(string tag)
		{
			JsonElement[] array2 = Required(tag);
			if (array2.Length % 3 != 0)
			{
				throw new InvalidDataException("Invalid forging materials");
			}
			Dictionary<int, Material> dictionary = new Dictionary<int, Material>();
			for (int j = 0; j < array2.Length; j += 3)
			{
				int @int = array2[j].GetInt32();
				int int2 = array2[j + 2].GetInt32();
				uint uInt = array2[j + 1].GetUInt32();
				bool flag2 = @int < 1;
				if (!flag2)
				{
					bool flag3 = ((uInt > int.MaxValue || uInt == 0) ? true : false);
					flag2 = flag3;
				}
				if (flag2 || int2 < 1 || !dictionary.TryAdd(@int, new Material(uInt, int2)))
				{
					throw new InvalidDataException("Invalid forging material row");
				}
			}
			return dictionary;
		}
		JsonElement[] Required(string tag)
		{
			if (!fields.TryGetValue(tag, out JsonElement[] value2) || value2.Length == 0)
			{
				throw new InvalidDataException("Missing forging field " + tag);
			}
			return value2;
		}
		float[] Weights(string tag)
		{
			float[] array2 = (from v in Required(tag)
				select v.GetSingle()).ToArray();
			if (array2.Any((float v) => !float.IsFinite(v) || v < 0f))
			{
				throw new InvalidDataException("Invalid forging rarity weight");
			}
			return array2;
		}
	}

	public void RequireWeapon(PvfContentRecord item, int level)
	{
		if (level < 0 || level > Maximum || !AllowsWeapon(item))
		{
			throw new InvalidDataException("Forging requires a weapon and a level within the current PVF maximum");
		}
	}

	public static bool AllowsWeapon(PvfContentRecord item)
	{
		if (PvfEquipmentRules.Read(item)?.Type == "[weapon]")
		{
			if (item.Sections.TryGetProperty("[impossible contents]", out var value))
			{
				return !value.EnumerateArray().SelectMany((JsonElement g) => g.EnumerateArray()).Any((JsonElement v) => v.ValueKind == JsonValueKind.String && v.GetString() == "separate upgrade");
			}
			return true;
		}
		return false;
	}
}
