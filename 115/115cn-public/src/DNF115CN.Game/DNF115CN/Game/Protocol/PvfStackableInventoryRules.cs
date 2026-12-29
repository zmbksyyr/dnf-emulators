using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public static class PvfStackableInventoryRules
{
	public sealed record Rule(uint Item, string Type, uint? StackLimit, DateTime? ExpirationLocal, int[] TypeParameters, bool MonthlyDeletion = false, bool AccountCommon = false, bool AccountInventory = false);

	public static Rule Read(PvfContentRecord source)
	{
		JsonElement[] array = Values(source.Sections, "[stackable type]");
		if (source.Id <= 0 || source.Id >= uint.MaxValue || array.Length < 2 || array[0].ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(array[0].GetString()) || array.Skip(1).Any((JsonElement v) => v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out var _)))
		{
			throw new InvalidDataException("Invalid stackable identity");
		}
		JsonElement[] array2 = Values(source.Sections, "[stack limit]");
		uint? stackLimit = null;
		if (array2.Length != 0)
		{
			if (array2.Length != 1 || array2[0].ValueKind != JsonValueKind.Number || !array2[0].TryGetUInt32(out var value))
			{
				throw new InvalidDataException("Invalid stack limit");
			}
			stackLimit = ((value == 0) ? ((uint?)null) : new uint?(value));
		}
		JsonElement[] array3 = Values(source.Sections, "[expiration date]");
		DateTime? expirationLocal = null;
		if (array3.Length != 0)
		{
			if (array3.Length != 1 || array3[0].ValueKind != JsonValueKind.String || !DateTime.TryParseExact(array3[0].GetString(), "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var result))
			{
				throw new InvalidDataException("Invalid item expiration");
			}
			expirationLocal = DateTime.SpecifyKind(result, DateTimeKind.Unspecified);
		}
		JsonElement value2;
		return new Rule((uint)source.Id, array[0].GetString(), stackLimit, expirationLocal, (from v in array.Skip(1)
			select v.GetInt32()).ToArray(), source.Sections.TryGetProperty("[fatiguetime monthly delete]", out value2), source.Sections.TryGetProperty("[stack in account common item inventory]", out value2), Values(source.Sections, "[stack in account inventory]").Any((JsonElement v) => v.ValueKind == JsonValueKind.Number && v.GetInt32() != 0));
	}

	private static JsonElement[] Values(JsonElement fields, string name)
	{
		if (!fields.TryGetProperty(name, out var groups))
		{
			return Array.Empty<JsonElement>();
		}
		if (groups.ValueKind != JsonValueKind.Array || groups.GetArrayLength() == 0)
		{
			throw new InvalidDataException("Ambiguous inventory section: " + name);
		}
		for (int i = groups.GetArrayLength() - 1; i >= 0; i--)
		{
			if (groups[i].ValueKind == JsonValueKind.Array && groups[i].GetArrayLength() > 0)
			{
				return groups[i].EnumerateArray().ToArray();
			}
		}
		if (groups[groups.GetArrayLength() - 1].ValueKind != JsonValueKind.Array)
		{
			throw new InvalidDataException("Ambiguous inventory section: " + name);
		}
		return Array.Empty<JsonElement>();
	}
}
