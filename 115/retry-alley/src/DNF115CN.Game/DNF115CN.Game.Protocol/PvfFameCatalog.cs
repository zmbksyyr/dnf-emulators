using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class PvfFameCatalog
{
	private readonly Dictionary<(string Type, uint Grade), uint> _values = new Dictionary<(string, uint), uint>();

	private readonly Dictionary<int, int> _forging = new Dictionary<int, int>();

	private readonly List<(int Minimum, int Maximum, Dictionary<int, int> Levels)> _forgingConditions = new List<(int, int, Dictionary<int, int>)>();

	public PvfFameCatalog(string path)
		: this(PvfCatalogInput.Read(path))
	{
	}

	public PvfFameCatalog(JsonElement source)
	{
		JsonElement property = source.GetProperty("scripts").GetProperty("etc/famevalueinfo.etc").GetProperty("tokens");
		string text = null;
		bool flag = false;
		for (int i = 0; i < property.GetArrayLength(); i++)
		{
			if (property[i][0].GetInt32() != 3)
			{
				continue;
			}
			string text2 = property[i][1].GetString();
			if (text2 == "[info]")
			{
				flag = true;
				text = null;
			}
			else if (text2 == "[/info]")
			{
				flag = false;
				text = null;
			}
			else if (flag && text2 == "[type]")
			{
				text = property[++i][1].GetString();
			}
			else
			{
				if (!flag || !(text2 == "[table]") || text == null)
				{
					continue;
				}
				for (i++; i < property.GetArrayLength() && property[i][0].GetInt32() != 3; i += 2)
				{
					if (i + 1 >= property.GetArrayLength() || property[i + 1][0].GetInt32() == 3)
					{
						throw new InvalidDataException("Incomplete fame table pair");
					}
					(string, uint) key = (text, property[i][1].GetUInt32());
					uint uInt = property[i + 1][1].GetUInt32();
					if (_values.TryGetValue(key, out var value) && value != uInt)
					{
						throw new InvalidDataException("Conflicting fame table entry");
					}
					_values[key] = uInt;
				}
				i--;
			}
		}
		ReadForging(property);
        nodes=Steps(property,"big node by oath point");
        remainder=Steps(property,"remaining oath point");
	}

    private readonly (uint Point,uint Fame)[] nodes,remainder;

    // [SERVER_POLICY] Spend points on the highest reachable node of the equipped oath.
    // Read each table once; never add intermediate node rewards or item reinforcement.
    public uint OathFame(uint points)
    {
        if(points==0)return 0;
        var selected=nodes.LastOrDefault(r=>r.Point<=points);
        uint left=points-selected.Point;
        return checked(selected.Fame+remainder.LastOrDefault(r=>r.Point<=left).Fame);
    }

    private static (uint Point,uint Fame)[] Steps(JsonElement tokens,string name)
    {
        var pairs=new List<(uint Point,uint Fame)>();bool found=false;
        for(int i=0;i<tokens.GetArrayLength();i++)
        {
            if(tokens[i][0].GetInt32()!=3 || tokens[i][1].GetString()!="["+name+"]")continue;
            if(found)throw new InvalidDataException("Duplicate "+name);
            found=true;
            for(i++;i<tokens.GetArrayLength() && tokens[i][0].GetInt32()!=3;i+=2)
            {
                if(i+1>=tokens.GetArrayLength() || tokens[i+1][0].GetInt32()==3)throw new InvalidDataException("Incomplete "+name);
                uint threshold=tokens[i][1].GetUInt32(),value=tokens[i+1][1].GetUInt32();
                if(pairs.Count>0 && threshold<=pairs[^1].Point)throw new InvalidDataException("Unordered "+name);
                pairs.Add((threshold,value));
            }
            if(i>=tokens.GetArrayLength() || tokens[i][1].GetString()!="[/"+name+"]" || pairs.Count==0)throw new InvalidDataException("Invalid "+name);
        }
        return pairs.ToArray();
    }

	private void ReadForging(JsonElement tokens)
	{
		for (int i = 0; i < tokens.GetArrayLength(); i++)
		{
			if (tokens[i][0].GetInt32() != 3 || tokens[i][1].GetString() != "[correspond list]")
			{
				continue;
			}
			Dictionary<string, List<JsonElement[]>> dictionary = new Dictionary<string, List<JsonElement[]>>();
			bool flag = false;
			for (i++; i < tokens.GetArrayLength(); i++)
			{
				if (tokens[i][0].GetInt32() != 3)
				{
					continue;
				}
				string text = tokens[i][1].GetString();
				if (text == "[/correspond list]")
				{
					flag = true;
					break;
				}
				List<JsonElement> list = new List<JsonElement>();
				while (i + 1 < tokens.GetArrayLength() && tokens[i + 1][0].GetInt32() != 3)
				{
					list.Add(tokens[++i][1]);
				}
				if (!text.StartsWith("[/", StringComparison.Ordinal))
				{
					if (!dictionary.TryGetValue(text, out var value))
					{
						value = (dictionary[text] = new List<JsonElement[]>());
					}
					value.Add(list.ToArray());
				}
			}
			if (!flag)
			{
				throw new InvalidDataException("Unclosed fame correspondence");
			}
			if (!dictionary.TryGetValue("[type]", out var value2) || value2.Count != 1 || value2[0].Length != 1 || value2[0][0].GetString() != "separate upgrade")
			{
				continue;
			}
			if (_forging.Count != 0 || !dictionary.TryGetValue("[correspond type]", out var value3) || value3.Count != 1 || value3[0].Length != 1 || value3[0][0].GetString() != "normal upgrade" || !dictionary.TryGetValue("[formula]", out var value4) || value4.Count != 1)
			{
				throw new InvalidDataException("Invalid forging fame correspondence");
			}
			foreach (KeyValuePair<int, int> item in Pairs(value4[0]))
			{
				_forging.Add(item.Key, item.Value);
			}
			foreach (JsonElement[] item2 in dictionary.GetValueOrDefault("[level condition formula]") ?? new List<JsonElement[]>())
			{
				if (item2.Length < 4 || !item2[0].TryGetInt32(out var minimum) || !item2[1].TryGetInt32(out var maximum) || minimum < 0 || maximum < minimum || _forgingConditions.Any<(int, int, Dictionary<int, int>)>(((int Minimum, int Maximum, Dictionary<int, int> Levels) c) => minimum <= c.Maximum && maximum >= c.Minimum))
				{
					throw new InvalidDataException("Invalid or overlapping forging fame level condition");
				}
				_forgingConditions.Add((minimum, maximum, Pairs(item2[2..])));
			}
		}
		static Dictionary<int, int> Pairs(JsonElement[] values)
		{
			if (values.Length == 0 || values.Length % 2 != 0)
			{
				throw new InvalidDataException("Incomplete forging fame pair");
			}
			Dictionary<int, int> dictionary2 = new Dictionary<int, int>();
			int value6 = default(int);
			for (int j = 0; j < values.Length; j += 2)
			{
				bool flag2 = !values[j].TryGetInt32(out var value5) || !values[j + 1].TryGetInt32(out value6);
				if (!flag2)
				{
					bool flag3 = ((value5 < 1 || value5 > 255) ? true : false);
					flag2 = flag3;
				}
				bool flag4 = flag2;
				if (!flag4)
				{
					bool flag3 = ((value6 < 1 || value6 > 31) ? true : false);
					flag4 = flag3;
				}
				if (flag4 || !dictionary2.TryAdd(value5, value6))
				{
					throw new InvalidDataException("Invalid forging fame pair");
				}
			}
			return dictionary2;
		}
	}

	public int ForgingEquivalent(int equipmentLevel, int forgingLevel)
	{
		if (forgingLevel <= 0)
		{
			return 0;
		}
		foreach (var forgingCondition in _forgingConditions)
		{
			if (equipmentLevel >= forgingCondition.Minimum && equipmentLevel <= forgingCondition.Maximum)
			{
				return forgingCondition.Levels.GetValueOrDefault(forgingLevel);
			}
		}
		return _forging.GetValueOrDefault(forgingLevel);
	}

	public uint ForgingValue(Cn115UpgradeFameOptions options, int equipmentLevel, string type, int forgingLevel)
	{
		if (!(type == "[weapon]"))
		{
			return 0u;
		}
		return UpgradeValue(options, equipmentLevel, type, ForgingEquivalent(equipmentLevel, forgingLevel), amplified: false);
	}

	public static uint UpgradeValue(Cn115UpgradeFameOptions options, int level, string type, int upgrade, bool amplified)
	{
		if (!options.Enabled || upgrade <= 0)
		{
			return 0u;
		}
		if (options.UpgradeFactors.Length == 0 || options.UpgradeFactors.Length % 2 != 0)
		{
			throw new InvalidDataException("Upgrade fame factors must be (threshold, factor) pairs");
		}
		if (!options.AnchorBasis.TryGetValue(type, out var value) || value <= 0.0)
		{
			return 0u;
		}
		double levelDecay = options.LevelDecay;
		if ((levelDecay <= 0.0 || levelDecay > 1.0) ? true : false)
		{
			throw new InvalidDataException("Level decay must be in (0, 1]");
		}
		double num = options.UpgradeFactors[^1];
		for (int i = 0; i + 1 < options.UpgradeFactors.Length; i += 2)
		{
			if (!((double)upgrade > options.UpgradeFactors[i]))
			{
				num = options.UpgradeFactors[i + 1];
				break;
			}
		}
		double y = (double)(Math.Min(options.AnchorLevel, options.LevelNormalizeAbove) - Math.Min(level, options.LevelNormalizeAbove)) / 5.0;
		double num2 = value * Math.Pow(options.LevelDecay, y) * (double)upgrade * num * (amplified ? 1.0 : options.ReinforceMultiplier);
		if (!double.IsFinite(num2) || num2 <= 0.0)
		{
			return 0u;
		}
		return (uint)Math.Min(Math.Ceiling(num2), 4294967295.0);
	}

	public static uint BaseValue(PvfContentRecord item, PvfFameCatalog? catalog)
	{
		JsonElement sections = item.Sections;
		if (sections.TryGetProperty("[fame value exclusion]", out var value))
		{
			return 0u;
		}
		int num = AdditionalValue(item);
		uint num2;
		if (!sections.TryGetProperty("[fame table]", out var value2))
		{
			num2 = (sections.TryGetProperty("[fame value]", out value) ? PvfNpcShopCatalog.Scalar(item, "[fame value]") : ((!sections.TryGetProperty("[unique option fame value]", out value)) ? ((num < 0) ? AdjustedEquipmentDefault(item) : LegacyArmorDefault(item)) : PvfNpcShopCatalog.Scalar(item, "[unique option fame value]")));
		}
		else
		{
			if (value2.ValueKind != JsonValueKind.Array || value2.GetArrayLength() == 0)
			{
				throw new InvalidDataException($"Invalid fame table for {item.Id}");
			}
			(string, uint)? tuple = null;
			foreach (JsonElement item2 in value2.EnumerateArray())
			{
				if (item2.ValueKind != JsonValueKind.Array || item2.GetArrayLength() != 2 || item2[0].ValueKind != JsonValueKind.String || item2[1].ValueKind != JsonValueKind.Number || !item2[1].TryGetUInt32(out var value3))
				{
					throw new InvalidDataException($"Invalid fame table for {item.Id}");
				}
				(string, uint) tuple2 = (item2[0].GetString(), value3);
				if (tuple.HasValue)
				{
					(string, uint) valueOrDefault = tuple.GetValueOrDefault();
					(string, uint) tuple3 = valueOrDefault;
					(string, uint) tuple4 = tuple2;
					if (tuple3.Item1 != tuple4.Item1 || tuple3.Item2 != tuple4.Item2)
					{
						throw new InvalidDataException($"Conflicting fame tables for {item.Id}");
					}
				}
				tuple = tuple2;
			}
			num2 = catalog?._values.GetValueOrDefault(tuple.Value) ?? 0;
		}
		return checked((uint)Math.Max(0L, num2 + num));
	}

	private static int AdditionalValue(PvfContentRecord item)
	{
		if (!item.Sections.TryGetProperty("[add fame value]", out var value))
		{
			return 0;
		}
		if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() != 1 || value[0].ValueKind != JsonValueKind.Array || value[0].GetArrayLength() != 1 || value[0][0].ValueKind != JsonValueKind.Number || !value[0][0].TryGetInt32(out var value2))
		{
			throw new InvalidDataException($"Invalid [add fame value] for {item.Id}");
		}
		return value2;
	}

	private static uint AdjustedEquipmentDefault(PvfContentRecord item)
	{
		uint num = LegacyArmorDefault(item);
		if (num != 0)
		{
			return num;
		}
		uint num2 = PvfNpcShopCatalog.Scalar(item, "[minimum level]");
		uint num3 = PvfNpcShopCatalog.Scalar(item, "[rarity]");
		JsonElement value = default(JsonElement);
		bool flag = num2 > 255 || num3 >= 9 || !item.Sections.TryGetProperty("[equipment type]", out value) || value.GetArrayLength() != 1 || value[0].GetArrayLength() == 0;
		if (!flag)
		{
			bool flag2;
			switch (value[0][0].GetString())
			{
			case "[amulet]":
			case "[weapon]":
			case "[coat]":
			case "[ring]":
			case "[pants]":
			case "[shoes]":
			case "[waist]":
			case "[wrist]":
			case "[earring]":
			case "[support]":
			case "[shoulder]":
			case "[magic stone]":
				flag2 = true;
				break;
			default:
				flag2 = false;
				break;
			}
			flag = !flag2;
		}
		if (flag)
		{
			return 0u;
		}
		ReadOnlySpan<float> readOnlySpan = new float[9] { 0.5f, 0.55f, 0.6f, 0.65f, 1f, 0.65f, 0.72f, 1.25f, 1.25f };
		checked
		{
			return (uint)MathF.Ceiling(MathF.Ceiling(MathF.Pow(0.65f, unchecked(21 - ((int)num2 / 5 + 1))) * 464f) * readOnlySpan[(int)num3]);
		}
	}

	private static uint LegacyArmorDefault(PvfContentRecord item)
	{
		JsonElement sections = item.Sections;
		if (PvfNpcShopCatalog.Scalar(item, "[minimum level]") != 90 || PvfNpcShopCatalog.Scalar(item, "[rarity]") != 4 || PvfNpcShopCatalog.Scalar(item, "[grade]") != 96 || PvfNpcShopCatalog.Scalar(item, "[equipment damage]") != 3995 || !sections.TryGetProperty("[equipment type]", out var value) || value.GetArrayLength() != 1 || value[0].GetArrayLength() == 0)
		{
			return 0u;
		}
		int num;
		switch (value[0][0].GetString())
		{
		case "[coat]":
		case "[pants]":
		case "[waist]":
			num = 5425;
			break;
		case "[shoulder]":
			num = 6510;
			break;
		case "[shoes]":
			num = 6264;
			break;
		default:
			num = 0;
			break;
		}
		int num2 = num;
		if (num2 == 0)
		{
			return 0u;
		}
		float num3 = 1f;
		if (sections.TryGetProperty("[unique stat by condition]", out var value2))
		{
			foreach (JsonElement item2 in value2.EnumerateArray())
			{
				if (item2.GetArrayLength() == 4 && item2[1].ValueKind == JsonValueKind.String && item2[1].GetString() == "skill attack bonus rate" && item2[2].GetString() == "%")
				{
					num3 *= 1f + item2[3].GetSingle() * 0.01f;
				}
			}
		}
		float num4 = 0f;
		string[] array = new string[5] { "[fire attack]", "[water attack]", "[light attack]", "[dark attack]", "[all elemental attack]" };
		foreach (string propertyName in array)
		{
			if (sections.TryGetProperty(propertyName, out var value3) && value3.GetArrayLength() == 1 && value3[0].GetArrayLength() == 1)
			{
				num4 = Math.Max(num4, value3[0][0].GetSingle());
			}
		}
		float num5 = 1f + num4 * 0.2f * 0.01f;
		checked
		{
			int num6 = (int)(num3 * (float)PvfNpcShopCatalog.Scalar(item, "[equipment damage]") * num5);
			return (uint)Math.Max(0, unchecked(checked(num6 * 632) / num2));
		}
	}
}
