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
		JsonElement[] array = InventoryType(source);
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

    public const string GuildMaterialTypePolicy = "local-cn562170-guild-material-final-quest-r1";

    private static JsonElement[] InventoryType(PvfContentRecord source)
    {
        if (source.Id == Cn115EventJewelry.Box)
            return Cn115EventJewelry.SelectionType(source);
        // [SERVER_POLICY] Only this pinned definition declares material 0 then quest 0.
        // Preserve the final declared quest category. Other conflicts remain rejected.
        if (source.Id == 490011648 && source.Path == "stackable/490011001/chn_490011648.stk"
            && source.Sections.TryGetProperty("[stackable type]", out var groups)
            && groups.ValueKind == JsonValueKind.Array && groups.GetArrayLength() == 2)
        {
            var first = groups[0];
            var last = groups[1];
            if (first.ValueKind == JsonValueKind.Array && last.ValueKind == JsonValueKind.Array
                && first.GetArrayLength() == 2 && last.GetArrayLength() == 2
                && first[0].ValueKind == JsonValueKind.String && first[0].GetString() == "[material]"
                && last[0].ValueKind == JsonValueKind.String && last[0].GetString() == "[quest]"
                && first[1].ValueKind == JsonValueKind.Number && first[1].TryGetInt32(out int a) && a == 0
                && last[1].ValueKind == JsonValueKind.Number && last[1].TryGetInt32(out int b) && b == 0)
                return last.EnumerateArray().ToArray();
        }
        return Values(source.Sections, "[stackable type]");
    }

	private static JsonElement[] Values(JsonElement fields, string name)
	{
		if (!fields.TryGetProperty(name, out var groups))
		{
			return Array.Empty<JsonElement>();
		}
		if (groups.ValueKind != JsonValueKind.Array || groups.GetArrayLength() == 0 || groups[0].ValueKind != JsonValueKind.Array || groups.EnumerateArray().Any((JsonElement g) => !JsonElement.DeepEquals(g, groups[0])))
		{
			throw new InvalidDataException("Ambiguous inventory section: " + name);
		}
		return groups[0].EnumerateArray().ToArray();
	}
}
