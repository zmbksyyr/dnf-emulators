using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed record PvfUpgradeTicket(byte Mode, byte Level, int Percent, int MinimumEquipment, int MaximumEquipment)
{
	private static readonly HashSet<string> Types = new HashSet<string>
	{
		"[weapon]", "[coat]", "[pants]", "[shoulder]", "[waist]", "[shoes]", "[amulet]", "[wrist]", "[ring]", "[support]",
		"[magic stone]", "[earring]"
	};

	public static PvfUpgradeTicket Read(PvfContentRecord script)
	{
		JsonElement[] array = Values(script, "[equipment reinforcement ticket]");
		JsonElement[] array2 = Values(script, "[equipment amplify reinforcement ticket]");
		if (array.Length == 0 == (array2.Length == 0))
		{
			throw new InvalidDataException("Not a unique upgrade ticket");
		}
		JsonElement[] array3 = ((array.Length != 0) ? array : array2);
		byte value = default;
		bool flag = array3.Length != 4 || array3[0].ValueKind != JsonValueKind.Number || !array3[0].TryGetByte(out value);
		if (!flag)
		{
			bool flag2 = ((value > 31 || value == 0) ? true : false);
			flag = flag2;
		}
		int value2 = default;
		bool flag3 = flag || array3[1].ValueKind != JsonValueKind.Number || !array3[1].TryGetInt32(out value2);
		if (!flag3)
		{
			bool flag2 = ((value2 < 0 || value2 > 100) ? true : false);
			flag3 = flag2;
		}
		if (flag3 || array3[2].ValueKind != JsonValueKind.String || array3[2].GetString() != "fixed" || array3[3].ValueKind != JsonValueKind.Number || !array3[3].TryGetInt32(out int tail) || tail != -1)
		{
			throw new InvalidDataException("Unsupported upgrade ticket rule");
		}
		int minimumEquipment = 0;
		int maximumEquipment = int.MaxValue;
		ApplyLevelRange(Values(script, "[check usable itemlevel]"), ref minimumEquipment, ref maximumEquipment);
		ApplyLevelRange(Values(script, "[mod attr available level]"), ref minimumEquipment, ref maximumEquipment);
		return new PvfUpgradeTicket((array.Length == 0) ? ((byte)1) : ((byte)0), value, value2, minimumEquipment, maximumEquipment);
	}

	public void RequireTarget(PvfContentRecord ticket, PvfContentRecord target)
	{
		PvfEquipmentRules.Rule equipment = PvfEquipmentRules.Read(target) ?? throw new InvalidDataException("Invalid equipment definition");
		int minimumEquipment = MinimumEquipment;
		int maximumEquipment = MaximumEquipment;
		ApplyLevelRange(Values(ticket, "[mod attr available level]"), ref minimumEquipment, ref maximumEquipment);
		if (!Types.Contains(equipment.Type) || equipment.MinimumLevel < minimumEquipment || equipment.MinimumLevel > maximumEquipment)
		{
			throw new InvalidDataException("Ticket equipment type or level restriction");
		}
		JsonElement[] array = Values(ticket, "[reinforcement usable item list]");
		if (array.Length != 0 && !array.Any((JsonElement v) => v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long allowedId) && allowedId == target.Id))
		{
			throw new InvalidDataException("Ticket requires specific equipment");
		}
		JsonElement[] array2 = Values(ticket, "[possible equipment part]");
		if (array2.Length != 0 && !array2.Any((JsonElement v) => MatchesEquipmentPart(v, equipment.Type)))
		{
			throw new InvalidDataException("Ticket equipment part restriction");
		}
		JsonElement[] source = Values(ticket, "[unused rarity]");
		JsonElement value = Values(target, "[rarity]").Single();
		int rarity = value.GetInt32();
		if (source.Any((JsonElement v) => PvfEnchantmentRules.MatchesRarity(v, rarity)))
		{
			throw new InvalidDataException("Ticket excludes this rarity");
		}
		string[] array3 = new string[3] { "[impossible upgrade]", "[impossible reinforce]", "[impossible amplification]" };
		foreach (string text in array3)
		{
			if (target.Sections.TryGetProperty(text, out value) && (Mode == 1 || text != "[impossible amplification]"))
			{
				throw new InvalidDataException("Equipment forbids this upgrade");
			}
		}
	}

	private static void ApplyLevelRange(JsonElement[] range, ref int minimumEquipment, ref int maximumEquipment)
	{
		if (range.Length == 0)
		{
			return;
		}
		if (range.Length != 2
			|| range[0].ValueKind != JsonValueKind.Number || !range[0].TryGetInt32(out int min)
			|| range[1].ValueKind != JsonValueKind.Number || !range[1].TryGetInt32(out int max)
			|| min < 0 || max < min)
		{
			throw new InvalidDataException("Invalid ticket equipment level range");
		}
		minimumEquipment = Math.Max(minimumEquipment, min);
		maximumEquipment = Math.Min(maximumEquipment, max);
	}

	private static bool MatchesEquipmentPart(JsonElement value, string equipmentType)
	{
		if (value.ValueKind != JsonValueKind.String)
		{
			return false;
		}
		string? raw = value.GetString();
		if (string.IsNullOrWhiteSpace(raw))
		{
			return false;
		}
		string part = raw.Trim();
		if (part.Equals(equipmentType, StringComparison.OrdinalIgnoreCase))
		{
			return true;
		}
		string normalized = part.StartsWith('[') && part.EndsWith(']') ? part : "[" + part + "]";
		return normalized.Equals(equipmentType, StringComparison.OrdinalIgnoreCase);
	}

	public static JsonElement[] AllValues(PvfContentRecord script, string tag)
	{
		if (!script.Sections.TryGetProperty(tag, out var value))
		{
			return Array.Empty<JsonElement>();
		}
		if (value.ValueKind != JsonValueKind.Array)
		{
			throw new InvalidDataException("Ambiguous ticket field " + tag);
		}
		List<JsonElement> list = new List<JsonElement>();
		foreach (JsonElement group in value.EnumerateArray())
		{
			if (group.ValueKind != JsonValueKind.Array)
			{
				throw new InvalidDataException("Ambiguous ticket field " + tag);
			}
			foreach (JsonElement element in group.EnumerateArray())
			{
				list.Add(element);
			}
		}
		return list.ToArray();
	}

	public static JsonElement[] Values(PvfContentRecord script, string tag)
	{
		if (!script.Sections.TryGetProperty(tag, out var value))
		{
			return Array.Empty<JsonElement>();
		}
		if (value.GetArrayLength() != 1)
		{
			throw new InvalidDataException("Ambiguous ticket field " + tag);
		}
		return value[0].EnumerateArray().ToArray();
	}
}
