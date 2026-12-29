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
		byte value = default(byte);
		bool flag = array3.Length != 4 || !array3[0].TryGetByte(out value);
		if (!flag)
		{
			bool flag2 = ((value > 31) ? true : false);
			flag = flag2;
		}
		int value2 = default(int);
		bool flag3 = flag || !array3[1].TryGetInt32(out value2);
		if (!flag3)
		{
			bool flag2 = ((value2 < 0 || value2 > 100) ? true : false);
			flag3 = flag2;
		}
		if (flag3 || array3[2].GetString() != "fixed" || array3[3].GetInt32() != -1)
		{
			throw new InvalidDataException("Unsupported upgrade ticket rule");
		}
		JsonElement[] array4 = Values(script, "[check usable itemlevel]");
		int num = array4.Length;
		if ((num != 0 && num != 2) || 1 == 0)
		{
			throw new InvalidDataException("Invalid ticket equipment level range");
		}
		return new PvfUpgradeTicket((array.Length == 0) ? ((byte)1) : ((byte)0), value, value2, (array4.Length != 0) ? array4[0].GetInt32() : 0, (array4.Length == 0) ? int.MaxValue : array4[1].GetInt32());
	}

	public void RequireTarget(PvfContentRecord ticket, PvfContentRecord target)
	{
		PvfEquipmentRules.Rule equipment = PvfEquipmentRules.Read(target) ?? throw new InvalidDataException("Invalid equipment definition");
		if (!Types.Contains(equipment.Type) || equipment.MinimumLevel < MinimumEquipment || equipment.MinimumLevel > MaximumEquipment)
		{
			throw new InvalidDataException("Ticket equipment type or level restriction");
		}
		JsonElement[] array = Values(ticket, "[reinforcement usable item list]");
		if (array.Length != 0 && !array.Any((JsonElement v) => v.GetInt64() == target.Id))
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
		if (source.Any((JsonElement v) => v.GetInt32() == rarity))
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

	// The pinned PVF contains both weapon and [weapon] in this field.
	// Only the established equipment types may match either spelling.
	private static bool MatchesEquipmentPart(JsonElement value, string equipmentType)
	{
		if (value.ValueKind != JsonValueKind.String || !Types.Contains(equipmentType)) return false;
		string? part = value.GetString();
		return part == equipmentType || "[" + part + "]" == equipmentType;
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
