using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed record PvfFatigueRecovery(PvfConsumableRules.Rule Use, ushort Amount, int DailyUses, int MaximumLevel, bool Reusable, bool Town, bool Dungeon, bool AssaultRestricted, (string Job, int Growth)[] Jobs)
{
	public const uint Action = Cn110ItemBulk.FatigueAction;

	private static readonly HashSet<string> Metadata = new HashSet<string>
	{
		"[action type]", "[action usable place]", "[use action packet]", "[total usable count]", "[maximum level]", "[possible job and grow type]", "[cooltime maintenance]", "[impossible contents]", "[usable period]", "[daily delete item]",
		"[weekly delete item]", "[icon marks]", "[item category]", "[need material]", "[purchase limit]", "[mileage item version]", "[hide booster info]", "[expert type]", "[able expire by em]", "[seria welcome]",
		"[possible events]", "[event id]", "[attr]"
	};

	public static PvfFatigueRecovery Read(PvfContentRecord item, bool permanent)
	{
		PvfConsumableRules.Rule rule = PvfConsumableRules.Read(item, permanent);
		JsonElement[] array = PvfUpgradeTicket.Values(item, "[action type]");
		JsonElement[] placeElements = PvfUpgradeTicket.Values(item, "[action usable place]");
		if (placeElements.Any((JsonElement v) => v.ValueKind != JsonValueKind.String))
		{
			throw new InvalidDataException("Unsupported fatigue item rules");
		}
		string[] array2 = (from v in placeElements
			select v.GetString()!).ToArray();
		int num = Number("[maximum level]", 0);
		int dailyUses = Number("[total usable count]", 0);
		JsonElement[] array3 = PvfUpgradeTicket.Values(item, "[possible job and grow type]");
		string type = rule.Type;
		bool flag = ((type == "[expert town potion]" || type == "[unlimited waste]") ? true : false);
		ushort value = default;
		bool flag2 = !flag || array.Length != 2 || array[0].ValueKind != JsonValueKind.String || array[0].GetString() != "[add fatigue]" || array[1].ValueKind != JsonValueKind.Number || !array[1].TryGetUInt16(out value);
		if (!flag2)
		{
			bool flag3 = ((value > 156 || value == 0) ? true : false);
			flag2 = flag3;
		}
		if (flag2 || Number("[use action packet]", 0) != 1 || (num != 0 && num < rule.MinimumLevel) || array3.Length % 2 != 0 || array2.Any((string p) =>
		{
			bool flag4;
			switch (p)
			{
			case "[village]":
			case "[seria room]":
			case "[dungeon]":
			case "[dont use assult]":
				flag4 = true;
				break;
			default:
				flag4 = false;
				break;
			}
			return !flag4;
		}) || rule.UnhandledSections.Any((string t) => !Metadata.Contains(t)) || rule.Package.Length != 0 || (object)rule.Hp != null || (object)rule.Mp != null || (object)rule.Cure != null || (object)rule.Sanity != null || rule.Dungeons.Length != 0)
		{
			throw new InvalidDataException("Unsupported fatigue item rules");
		}
		(string, int)[] jobs = array3.Chunk(2).Select((JsonElement[] p) =>
		{
			int value2 = default;
			bool flag4 = p[0].ValueKind != JsonValueKind.String || p[1].ValueKind != JsonValueKind.Number || !p[1].TryGetInt32(out value2);
			if (!flag4)
			{
				bool flag5 = ((value2 < 0 || value2 > 5) ? true : false);
				flag4 = flag5;
			}
			if (flag4)
			{
				throw new InvalidDataException("Invalid fatigue job/growth rule");
			}
			return (p[0].GetString()!, grow: value2);
		}).ToArray();
		return new PvfFatigueRecovery(rule, value, dailyUses, (num == 0) ? int.MaxValue : num, rule.Type == "[unlimited waste]", array2.Length == 0 || array2.Contains("[village]") || array2.Contains("[seria room]"), array2.Contains("[dungeon]"), array2.Contains("[dont use assult]"), jobs);
		int Number(string tag, int fallback)
		{
			JsonElement[] array4 = PvfUpgradeTicket.Values(item, tag);
			if (array4.Length == 0)
			{
				return fallback;
			}
			if (array4.Length != 1 || array4[0].ValueKind != JsonValueKind.Number || !array4[0].TryGetInt32(out var value2) || value2 < 0)
			{
				throw new InvalidDataException("Invalid fatigue rule " + tag);
			}
			return value2;
		}
	}
}
