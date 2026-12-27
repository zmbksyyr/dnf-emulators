using System;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public static class PvfEquipmentRules
{
	public sealed record Rule(string Type, int MinimumLevel, string[] Jobs, int? Durability, int EquippedLevelCorrection = 0);

	public static Rule? Read(PvfContentRecord item)
	{
		JsonElement? jsonElement = First(item.Sections, "[equipment type]");
		JsonElement? jsonElement2 = First(item.Sections, "[usable job]");
		int? num = Number(First(item.Sections, "[minimum level]"));
		if (!num.HasValue && !item.Sections.TryGetProperty("[minimum level]", out var value) && jsonElement.HasValue)
		{
			JsonElement valueOrDefault = jsonElement.GetValueOrDefault();
			if (valueOrDefault.GetArrayLength() > 0 && valueOrDefault[0].ValueKind == JsonValueKind.String)
			{
				num = 0;
			}
		}
		int? durability = Number(First(item.Sections, "[durability]"));
		int? num2 = Number(First(item.Sections, "[correction equipped level]"));
		if (item.Sections.TryGetProperty("[correction equipped level]", out value) && !num2.HasValue)
		{
			return null;
		}
		if (!jsonElement.HasValue || jsonElement.Value.GetArrayLength() < 1 || jsonElement.Value[0].ValueKind != JsonValueKind.String)
		{
			return null;
		}
		string[] jobs;
		if (jsonElement2.HasValue)
		{
			JsonElement valueOrDefault3 = jsonElement2.GetValueOrDefault();
			if (valueOrDefault3.GetArrayLength() == 0 || valueOrDefault3.EnumerateArray().Any((JsonElement v) => v.ValueKind != JsonValueKind.String))
			{
				return null;
			}
			jobs = (from v in valueOrDefault3.EnumerateArray()
				select v.GetString()!).ToArray();
		}
		else if (!item.Sections.TryGetProperty("[usable job]", out value))
		{
			jobs = ["[all]"];
		}
		else
		{
			return null;
		}
		if (!num.HasValue || num.GetValueOrDefault() < 0 || (durability.HasValue && durability.GetValueOrDefault() < 0) || (item.Sections.TryGetProperty("[durability]", out value) && !durability.HasValue))
		{
			return null;
		}
		return new Rule(jsonElement.Value[0].GetString()!, num.Value, jobs, durability, num2.GetValueOrDefault());
		static JsonElement? First(JsonElement sections, string label)
		{
			if (sections.ValueKind != JsonValueKind.Object || !sections.TryGetProperty(label, out var groups) || groups.ValueKind != JsonValueKind.Array || groups.GetArrayLength() == 0 || groups.EnumerateArray().Any((JsonElement g) => g.ValueKind != JsonValueKind.Array))
			{
				return null;
			}
			for (int i = groups.GetArrayLength() - 1; i >= 0; i--)
			{
				if (groups[i].GetArrayLength() > 0)
				{
					return groups[i];
				}
			}
			return groups[groups.GetArrayLength() - 1];
		}
		static int? Number(JsonElement? rows)
		{
			if (rows.HasValue)
			{
				JsonElement valueOrDefault4 = rows.GetValueOrDefault();
				if (valueOrDefault4.GetArrayLength() == 1 && valueOrDefault4[0].ValueKind == JsonValueKind.Number && valueOrDefault4[0].TryGetInt32(out var value2))
				{
					return value2;
				}
			}
			return null;
		}
	}

	public static bool MeetsBaseRequirements(Rule rule, int level, string pvfJob, string slotType)
	{
		if (level >= Math.Max(0L, (long)rule.MinimumLevel + (long)rule.EquippedLevelCorrection) && rule.Type == slotType)
		{
			if (!rule.Jobs.Contains("[all]"))
			{
				return rule.Jobs.Contains(pvfJob);
			}
			return true;
		}
		return false;
	}
}
