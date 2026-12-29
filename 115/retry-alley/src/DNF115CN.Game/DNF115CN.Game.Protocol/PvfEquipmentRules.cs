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
			if (valueOrDefault.GetArrayLength() > 0)
			{
				value = valueOrDefault[0];
				if (value.ValueKind == JsonValueKind.String)
				{
					value = valueOrDefault[0];
					if (value.GetString().StartsWith("[artifact ", StringComparison.Ordinal))
					{
						num = 0;
					}
				else if (value.GetString().EndsWith(" avatar]", StringComparison.Ordinal) && !HasLevelConstraint(item.Sections))
					{
						num = 0;
					}
					else if (value.GetString() == "[title name]" && !HasLevelConstraint(item.Sections))
					{
						// 称号（equipment/character/common/title/*.equ）没有 [minimum level]，
						// 不按 0 处理会被判为无效装备，进而落到 Stackable 抛 Missing item。
						num = 0;
					}
				}
			}
		}
		int? durability = Number(First(item.Sections, "[durability]"));
		int? num2 = Number(First(item.Sections, "[correction equipped level]"));
		if (item.Sections.TryGetProperty("[correction equipped level]", out value) && !num2.HasValue)
		{
			return null;
		}
		JsonElement valueOrDefault2 = default(JsonElement);
		JsonElement valueOrDefault3 = default(JsonElement);
		int num3;
		if (jsonElement.HasValue)
		{
			valueOrDefault2 = jsonElement.GetValueOrDefault();
			if (valueOrDefault2.GetArrayLength() >= 1)
			{
				value = valueOrDefault2[0];
				if (value.ValueKind == JsonValueKind.String && jsonElement2.HasValue)
				{
					valueOrDefault3 = jsonElement2.GetValueOrDefault();
					if (valueOrDefault3.GetArrayLength() != 0)
					{
						num3 = (valueOrDefault3.EnumerateArray().Any((JsonElement v) => v.ValueKind != JsonValueKind.String) ? 1 : 0);
						goto IL_017d;
					}
				}
			}
		}
		num3 = 1;
		goto IL_017d;
		IL_017d:
		bool flag = (byte)num3 != 0;
		if (!flag)
		{
			bool flag2 = ((!num.HasValue || num.GetValueOrDefault() < 0) ? true : false);
			flag = flag2;
		}
		if (flag || (durability.HasValue && durability.GetValueOrDefault() < 0) || (item.Sections.TryGetProperty("[durability]", out value) && !durability.HasValue))
		{
			return null;
		}
		return new Rule(valueOrDefault2[0].GetString(), num.Value, (from v in valueOrDefault3.EnumerateArray()
			select v.GetString()).ToArray(), durability, num2.GetValueOrDefault());
		static JsonElement? First(JsonElement sections, string label)
		{
			if (sections.ValueKind != JsonValueKind.Object || !sections.TryGetProperty(label, out var groups) || groups.ValueKind != JsonValueKind.Array || groups.GetArrayLength() == 0 || groups.EnumerateArray().Any((JsonElement g) => g.ValueKind != JsonValueKind.Array))
			{
				return null;
			}
			if (groups.EnumerateArray().Any((JsonElement g) => g.GetRawText() != groups[0].GetRawText()))
			{
				return null;
			}
			return groups[0];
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
		static bool HasLevelConstraint(JsonElement sections)
		{
			return sections.EnumerateObject().Any(delegate(JsonProperty property)
			{
				if (!property.Name.Contains("level", StringComparison.OrdinalIgnoreCase))
				{
					return false;
				}
				return property.Name != "[level linear ability]"
					&& property.Name != "[level section ability]"
					&& property.Name != "[skill levelup]"
					&& property.Name != "[skill levelup group]";
			});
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


