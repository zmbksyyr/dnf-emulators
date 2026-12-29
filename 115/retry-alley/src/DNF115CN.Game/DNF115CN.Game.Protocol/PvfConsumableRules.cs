using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public static class PvfConsumableRules
{
	public sealed record PackageItem(uint Item, uint Count);

	public sealed record Recovery(bool Percent, int Amount, int Duration, string Target);

	public sealed record StatusRecovery(string Status, int Level, string Target);

	public sealed record Rule(uint Item, string Type, int MinimumLevel, uint? StackLimit, int CooldownMilliseconds, int? CooldownGroup, DateTime? ExpirationLocal, string[] Jobs, PackageItem[] Package, Recovery? Hp, Recovery? Mp, string[] UnhandledSections)
	{
		public StatusRecovery? Cure { get; init; }

		public Recovery? Sanity { get; init; }

		public int[] Dungeons { get; init; } = Array.Empty<int>();
	}

	private static readonly HashSet<string> DescriptiveSections = new HashSet<string>(StringComparer.Ordinal)
	{
		"[name]", "[explain]", "[flavor text]", "[grade]", "[rarity]", "[usable job]", "[attach type]", "[minimum level]", "[weight]", "[icon]",
		"[field image]", "[stackable type]", "[move wav]", "[cool time]", "[cooltime group]", "[stack limit]", "[expiration date]", "[hp recovery]", "[mp recovery]", "[package data]",
		"[additional effect ani]", "[cerashop detail info template]", "[show special package open popup]", "[creation rate]", "[price]", "[value]", "[active status recovery]", "[sanity recovery]", "[action usable dungeon]", "[trade limit]",
		"[trade only auction]", "[fatiguetime monthly delete]", "[item group name]", "[inventory quick slot group]"
	};

	public static Rule Read(PvfContentRecord source, bool permanentItems = false)
	{
		JsonElement sections = source.Sections;
		PvfStackableInventoryRules.Rule rule = PvfStackableInventoryRules.Read(source);
		int num = Number(sections, "[minimum level]", 0);
		int num2 = Number(sections, "[cool time]", 0);
		if (num < 0 || num2 < 0)
		{
			throw new InvalidDataException("Negative item rule");
		}
		JsonElement[] array = Values(sections, "[package data]");
		if (array.Length % 2 != 0)
		{
			throw new InvalidDataException("Unpaired package item/count");
		}
		List<PackageItem> list = new List<PackageItem>();
		uint value = default(uint);
		for (int i = 0; i < array.Length; i += 2)
		{
			bool flag = array[i].ValueKind != JsonValueKind.Number || !array[i].TryGetUInt32(out value);
			if (!flag)
			{
				bool flag2 = ((value == 0 || value == uint.MaxValue) ? true : false);
				flag = flag2;
			}
			if (flag || array[i + 1].ValueKind != JsonValueKind.Number || !array[i + 1].TryGetUInt32(out var value2) || value2 == 0)
			{
				throw new InvalidDataException("Invalid package item/count");
			}
			list.Add(new PackageItem(value, value2));
		}
		JsonElement[] source2 = Values(sections, "[usable job]", identical: true);
		if (source2.Any((JsonElement j) => j.ValueKind != JsonValueKind.String))
		{
			throw new InvalidDataException("Invalid job list");
		}
		Recovery recovery = ReadRecovery(sections, "[hp recovery]");
		Recovery recovery2 = ReadRecovery(sections, "[mp recovery]");
		bool recoveryPrice = rule.Type == "[waste]" && ((object)recovery != null || (object)recovery2 != null) && RecoveryPurchasePrice(source);
		bool recoveryMedalPrice = rule.Type == "[waste]" && (recovery is not null || recovery2 is not null) && RecoveryMedalPrice(source);
        // Historical creation stamps on these two recovery rows are provenance, not use or deletion dates.
        // Keep unrecognised stamps and other sections visible to the normal fail-closed rule checks.
        string creation = (rule.Item, source.Path) switch
        {
            (10089814, "stackable/10089001/10089814.stk") => "2013-11-11 00:00:00",
            (10092766, "stackable/10092001/10092766.stk") => "2014-03-07 08:00:00",
            _ => null
        };
        bool knownCreation = creation != null && sections.TryGetProperty("[create date]", out var stamps) &&
            stamps.ValueKind == JsonValueKind.Array && stamps.GetArrayLength() == 1 && stamps[0].ValueKind == JsonValueKind.Array &&
            stamps[0].GetArrayLength() == 1 && stamps[0][0].ValueKind == JsonValueKind.String && stamps[0][0].GetString() == creation;
		bool emptyDungeonLimit = sections.TryGetProperty("[stackable dungeon limit]", out var value3) && Values(sections, "[stackable dungeon limit]").Length == 0;
		return new Rule(rule.Item, rule.Type, num, rule.StackLimit, num2, sections.TryGetProperty("[cooltime group]", out value3) ? new int?(Number(sections, "[cooltime group]", 0)) : ((int?)null), rule.ExpirationLocal, source2.Select((JsonElement j) => j.GetString()).ToArray(), list.ToArray(), recovery, recovery2, (from p in sections.EnumerateObject()
			select p.Name).Where(delegate(string n)
		{
			bool flag3 = !DescriptiveSections.Contains(n) && !(knownCreation && n == "[create date]") && !((n == "[need material]") & recoveryPrice) && !((n == "[medal]") & recoveryMedalPrice) && !((n == "[stackable dungeon limit]") & emptyDungeonLimit);
			if (flag3)
			{
				bool flag4 = permanentItems;
				if (flag4)
				{
					bool flag5;
					switch (n)
					{
					case "[usable period]":
					case "[daily delete item]":
					case "[weekly delete item]":
						flag5 = true;
						break;
					default:
						flag5 = false;
						break;
					}
					flag4 = flag5;
				}
				flag3 = !flag4;
			}
			return flag3;
		}).ToArray())
		{
			Cure = ReadStatusRecovery(source),
			Sanity = ReadRecovery(sections, "[sanity recovery]"),
			Dungeons = ReadDungeons(sections)
		};
	}

	// Maximum level is a use-time eligibility bound, not descriptive metadata.
	// Callers may admit the tag only after enforcing this result themselves.
	public static int? MaximumLevel(PvfContentRecord source)
	{
		if (!source.Sections.TryGetProperty("[maximum level]", out _)) return null;
		JsonElement[] values = Values(source.Sections, "[maximum level]", identical: true);
		if (values.Length != 1 || values[0].ValueKind != JsonValueKind.Number
			|| !values[0].TryGetInt32(out int maximum) || maximum < 0
			|| maximum < Number(source.Sections, "[minimum level]", 0))
			throw new InvalidDataException("Invalid consumable maximum level");
		return maximum;
	}

	// [SERVER_POLICY] The exact pinned Oran strawberry script declares medal10 with
	// purchase/value metadata. It adds no use effect. Scope excludes other scripts
	// and any altered field, while recovery, cooldown and inventory rules stay active.
	private static bool RecoveryMedalPrice(PvfContentRecord source)
	{
		if (source.Id != 1055 || source.Path != "stackable/food_orstraw.stk"
			|| !source.Sha256.Equals("dff18985c352000d2ef4545ad9f6622d430eed767d27419b0cde57d80c17aef0", StringComparison.OrdinalIgnoreCase)) return false;
		JsonElement[] values = Values(source.Sections, "[medal]");
		return values.Length == 1 && values[0].ValueKind == JsonValueKind.Number
			&& values[0].TryGetInt32(out int medal) && medal == 10;
	}

	private static bool RecoveryPurchasePrice(PvfContentRecord source)
	{
		if (!source.Sections.TryGetProperty("[need material]", out var _))
		{
			return false;
		}
		uint[] array = PvfNpcShopCatalog.FindRootIntegers(source, "[need material]");
		if (array == null || array.Length == 0 || array.Length % 2 != 0 || array.Chunk(2).Any(delegate(uint[] p)
		{
			uint num = p[0];
			bool flag = ((num == 0 || num == uint.MaxValue) ? true : false);
			return flag || p[0] == source.Id || p[1] == 0;
		}) || (from p in array.Chunk(2)
			select p[0]).Distinct().Count() != array.Length / 2)
		{
			throw new InvalidDataException("Invalid recovery-item purchase price");
		}
		return true;
	}

	private static int[] ReadDungeons(JsonElement fields)
	{
		JsonElement[] source = Values(fields, "[action usable dungeon]");
		if (source.Any((JsonElement v) => v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out var value) || value <= 0))
		{
			throw new InvalidDataException("Invalid consumable dungeon restriction");
		}
		return source.Select((JsonElement v) => v.GetInt32()).Distinct().ToArray();
	}

	// [SERVER_POLICY] Preserve the exact pinned mutant strawberry bleeding/-1/myself
	// status recovery descriptor. Minus one means no status-level cap here. This
	// enables its native use result and never admits arbitrary negative levels.
	private static bool PinnedUnboundedStatusRecovery(PvfContentRecord source, JsonElement[] values, int level)
		=> source.Id == 1089 && source.Path == "stackable/strawberry_mutant.stk"
			&& source.Sha256.Equals("5020baa14713fa2f0420321c203fc610fdc9f6157a3f7343c5ff0f7c5b0690ac", StringComparison.OrdinalIgnoreCase)
			&& level == -1 && values.Length == 3 && values[0].GetString() == "bleeding"
			&& values[2].ValueKind == JsonValueKind.String && values[2].GetString() == "myself";

	private static StatusRecovery? ReadStatusRecovery(PvfContentRecord source)
	{
		JsonElement[] array = Values(source.Sections, "[active status recovery]");
		if (array.Length == 0)
		{
			return null;
		}
		if (array.Length != 3 || array[0].ValueKind != JsonValueKind.String || array[1].ValueKind != JsonValueKind.Number || !array[1].TryGetInt32(out var value) || (value < 0 && !PinnedUnboundedStatusRecovery(source, array, value)) || array[2].ValueKind != JsonValueKind.String)
		{
			throw new InvalidDataException("Invalid status recovery rule");
		}
		return new StatusRecovery(array[0].GetString(), value, array[2].GetString());
	}

	private static Recovery? ReadRecovery(JsonElement fields, string tag)
	{
		JsonElement[] array = Values(fields, tag);
		if (array.Length == 0)
		{
			return null;
		}
		bool flag = array.Length != 4 || array[0].ValueKind != JsonValueKind.String;
		if (!flag)
		{
			string text = array[0].GetString();
			bool flag2 = ((text == "%" || text == "+") ? true : false);
			flag = !flag2;
		}
		if (flag || array[1].ValueKind != JsonValueKind.Number || !array[1].TryGetInt32(out var value) || value < 0 || (array[0].GetString() == "%" && value > 100) || array[2].ValueKind != JsonValueKind.Number || !array[2].TryGetInt32(out var value2) || value2 < 0 || array[3].ValueKind != JsonValueKind.String)
		{
			throw new InvalidDataException("Unverified recovery syntax: " + tag);
		}
		return new Recovery(array[0].GetString() == "%", value, value2, array[3].GetString());
	}

	private static int Number(JsonElement fields, string name, int fallback)
	{
		JsonElement[] array = Values(fields, name, identical: true);
		if (array.Length == 0)
		{
			return fallback;
		}
		if (array.Length != 1 || array[0].ValueKind != JsonValueKind.Number || !array[0].TryGetInt32(out var value))
		{
			throw new InvalidDataException("Invalid numeric rule: " + name);
		}
		return value;
	}

	private static JsonElement[] Values(JsonElement fields, string name, bool identical = false)
	{
		if (!fields.TryGetProperty(name, out var groups))
		{
			return Array.Empty<JsonElement>();
		}
		if (groups.ValueKind != JsonValueKind.Array || groups.GetArrayLength() == 0 || groups[0].ValueKind != JsonValueKind.Array || (identical ? groups.EnumerateArray().Any((JsonElement g) => !JsonElement.DeepEquals(g, groups[0])) : (groups.GetArrayLength() != 1)))
		{
			throw new InvalidDataException("Ambiguous repeated item section: " + name);
		}
		return groups[0].EnumerateArray().ToArray();
	}
}
