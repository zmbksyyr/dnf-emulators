using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public static class PvfPortableForging
{
	public const string Action = "[portable genuine damage upgrade upgrede]";

	private static readonly HashSet<string> Metadata = new HashSet<string>
	{
		"[action type]", "[check usable itemlevel]", "[action usable place]", "[icon marks]", "[item category]", "[need material]", "[purchase limit]", "[fatiguetime monthly delete]", "[impossible contents]", "[possible job and grow type]",
		"[reinforcement usable item list]", "[mileage item version]", "[unused rarity]"
	};

	public static PvfConsumableRules.Rule Require(PvfContentRecord source, PvfContentRecord target, byte level, CharacterRecord character, string job, bool permanent)
	{
		JsonElement[] array = PvfUpgradeTicket.Values(source, "[action type]");
		
		int num = array.Length;
		bool flag = ((num == 1 || num == 3) ? true : false);
		if (!flag || array[0].GetString() != "[portable genuine damage upgrade upgrede]" || (array.Length == 3 && (array[1].GetInt32() < 0 || array[2].GetInt32() < array[1].GetInt32() || level < array[1].GetInt32() || level > array[2].GetInt32())))
		{
			throw new InvalidDataException("Unsupported portable forging action or level");
		}
		return RequireEligibility(source, target, character, job, permanent, false);
    }

    public static PvfConsumableRules.Rule RequireEligibility(PvfContentRecord source, PvfContentRecord target,
        CharacterRecord character, string job, bool permanent, bool ticket)
    {
        var rule = PvfConsumableRules.Read(source, permanent);
        int num;
        bool flag;
        if (character.Level < rule.MinimumLevel || (rule.Jobs.Length != 0 && !rule.Jobs.Contains("[all]") && !rule.Jobs.Contains(job)) || rule.UnhandledSections.Any((string s) => !Metadata.Contains(s) && !(ticket && Cn110ForgingTicket.SupportsMetadata(source, s)) && !PvfPortableAmplification.SupportsMetadata(source, s, permanent)) || rule.Package.Length != 0 || (object)rule.Hp != null || (object)rule.Mp != null || (object)rule.Cure != null || (object)rule.Sanity != null)
		{
			throw new InvalidDataException("Portable forging eligibility is not satisfied");
		}
		var places = PvfUpgradeTicket.Values(source, "[action usable place]");
        if (!(ticket && places.Length == 0) && !places.Any((JsonElement v) =>
		{
			string text = v.GetString();
			return (text == "[village]" || text == "[seria room]") ? true : false;
		}))
		{
			throw new InvalidDataException("Portable forging requires town");
		}
		JsonElement[] array2 = PvfUpgradeTicket.Values(source, "[check usable itemlevel]");
		int minimumLevel = PvfEquipmentRules.Read(target).MinimumLevel;
		num = array2.Length;
		flag = ((num == 0 || num == 2) ? true : false);
		if (!flag || (array2.Length == 2 && (array2[0].GetInt32() < 0 || array2[1].GetInt32() < array2[0].GetInt32() || minimumLevel < array2[0].GetInt32() || minimumLevel > array2[1].GetInt32())))
		{
			throw new InvalidDataException("Portable forging equipment-level restriction");
		}
		JsonElement[] array3 = PvfUpgradeTicket.Values(source, "[reinforcement usable item list]");
		if (array3.Length != 0 && !array3.Any((JsonElement v) => v.GetInt64() == target.Id))
		{
			throw new InvalidDataException("Portable forging equipment restriction");
		}
		JsonElement[] array4 = PvfUpgradeTicket.Values(source, "[possible job and grow type]");
		if (array4.Length % 2 != 0 || (array4.Length != 0 && !array4.Chunk(2).Any((JsonElement[] p) => p[0].ValueKind == JsonValueKind.String && p[0].GetString() == job && p[1].ValueKind == JsonValueKind.Number && p[1].TryGetInt32(out int grow) && (grow < 0 || grow == character.Growth))))
		{
			throw new InvalidDataException("Portable forging profession restriction");
		}
		JsonElement[] unusedRarities = PvfUpgradeTicket.Values(source, "[unused rarity]");
		if (unusedRarities.Length != 0)
		{
			JsonElement[] targetRarity = PvfUpgradeTicket.Values(target, "[rarity]");
			if (targetRarity.Length == 1 && targetRarity[0].ValueKind == JsonValueKind.Number && targetRarity[0].TryGetInt32(out int rarityId))
			{
				if (unusedRarities.Any((JsonElement v) => PvfEnchantmentRules.MatchesRarity(v, rarityId)))
				{
					throw new InvalidDataException("Portable forging rarity restriction");
				}
			}
		}
		return rule;
	}
}
