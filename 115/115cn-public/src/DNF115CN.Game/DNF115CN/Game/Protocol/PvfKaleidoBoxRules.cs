using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class EquipmentQualityException(ushort reason, string message) : InvalidOperationException(message)
{
	public ushort Reason { get; } = reason;
}

public static class PvfKaleidoBoxRules
{
	public sealed record BoxRule(uint Item, int MinPercent, int MaxPercent, bool IsGold, bool IsMythology, bool IsStandard);

	public static BoxRule? TryReadBox(PvfContentRecord source)
	{
		PvfStackableInventoryRules.Rule stackRule;
		try
		{
			stackRule = PvfStackableInventoryRules.Read(source);
		}
		catch (InvalidDataException)
		{
			return null;
		}
		string stype = stackRule.Type;
		JsonElement[] action = PvfEnchantmentRules.Values(source.Sections, "[action type]");
		string? actionName = action.Length > 0 && action[0].ValueKind == JsonValueKind.String ? action[0].GetString() : null;

		if (actionName == "[fixed probability kaleido]")
		{
			int min = action.Length >= 2 && action[1].ValueKind == JsonValueKind.Number && action[1].TryGetInt32(out int parsedMin) ? parsedMin : 80;
			int max = action.Length >= 3 && action[2].ValueKind == JsonValueKind.Number && action[2].TryGetInt32(out int parsedMax) ? parsedMax : 100;
			min = Math.Clamp(min, 0, 100);
			max = Math.Clamp(max, min, 100);
			return new BoxRule(stackRule.Item, min, max, stype == "[gold kaleido]", false, false);
		}
		if (stype == "[gold kaleido]")
		{
			return new BoxRule(stackRule.Item, 100, 100, true, false, false);
		}
		if (actionName == "[mythology kaleido]")
		{
			return new BoxRule(stackRule.Item, 0, 100, false, true, false);
		}
		if (stackRule.Item is 15 or 897 || actionName == "[kaleido]")
		{
			return new BoxRule(stackRule.Item, 0, 100, false, false, true);
		}
		return null;
	}

	public static bool IsEligibleTarget(PvfContentRecord target)
	{
		PvfEquipmentRules.Rule? rule = PvfEquipmentRules.Read(target);
		if (rule == null)
		{
			return false;
		}
		if (rule.Type is "[title name]" or "[creature]" or "[skin]" or "[oath]" or "[odd]" ||
			rule.Type.EndsWith(" avatar]", StringComparison.Ordinal))
		{
			return false;
		}
		if (PvfEnchantmentRules.Values(target.Sections, "[impossible contents]").Any((JsonElement v) =>
			v.ValueKind == JsonValueKind.String &&
			v.GetString() is string token &&
			(token.Contains("kaleido", StringComparison.OrdinalIgnoreCase) ||
			 token.Equals("reset item attr", StringComparison.OrdinalIgnoreCase))))
		{
			return false;
		}
		return true;
	}

	public static void RequireAllowed(PvfContentRecord box, BoxRule boxRule, PvfContentRecord target, CharacterRecord character, string? jobToken, bool permanentItems)
	{
		PvfConsumableRules.Rule consumable = PvfConsumableRules.Read(box, permanentItems);
		string? resolvedJob = PvfEnchantmentRules.ResolveJobToken(character.Job, jobToken);
		if (character.Level < consumable.MinimumLevel ||
			(consumable.Jobs.Length != 0 && !consumable.Jobs.Contains("[all]") && (resolvedJob == null || !consumable.Jobs.Contains(resolvedJob))))
		{
			throw new EquipmentQualityException(EquipmentQualityCn115.ErrorGeneral, "Character does not meet kaleido box requirements");
		}
		JsonElement[] allowedJobs = PvfEnchantmentRules.Values(box.Sections, "[possible job and grow type]");
		if (allowedJobs.Length >= 2 && !PvfEnchantmentRules.MatchesJobAndGrow(allowedJobs, character, jobToken))
		{
			throw new EquipmentQualityException(EquipmentQualityCn115.ErrorGeneral, "Character profession does not match kaleido box");
		}
		if (!IsEligibleTarget(target))
		{
			throw new EquipmentQualityException(EquipmentQualityCn115.ErrorInvalidTarget, "Target equipment cannot adjust quality");
		}
		PvfEquipmentRules.Rule targetRule = PvfEquipmentRules.Read(target)!;
		JsonElement[] usableEquipTypes = PvfEnchantmentRules.Values(box.Sections, "[usable equip type]");
		if (usableEquipTypes.Length != 0 &&
			!usableEquipTypes.Any((JsonElement t) => t.ValueKind == JsonValueKind.String && t.GetString() == targetRule.Type))
		{
			throw new EquipmentQualityException(EquipmentQualityCn115.ErrorInvalidTarget, $"Kaleido box {box.Id} does not support equipment type {targetRule.Type}");
		}
		CheckLevelRange(box, "[check usable itemlevel]", targetRule.MinimumLevel);
		CheckLevelRange(box, "[mod attr available level]", targetRule.MinimumLevel);
		JsonElement[] targetRarity = PvfEnchantmentRules.Values(target.Sections, "[rarity]");
		if (targetRarity.Length == 1 && targetRarity[0].ValueKind == JsonValueKind.Number && targetRarity[0].TryGetInt32(out int rarityId))
		{
			if (boxRule.IsMythology && rarityId != 7)
			{
				throw new EquipmentQualityException(EquipmentQualityCn115.ErrorInvalidTarget, "Mythology kaleido box requires mythology equipment");
			}
			if (PvfEnchantmentRules.Values(box.Sections, "[unused rarity]").Any((JsonElement r) => PvfEnchantmentRules.MatchesRarity(r, rarityId)) ||
				PvfEnchantmentRules.Values(box.Sections, "[unable use rarity]").Any((JsonElement r) => PvfEnchantmentRules.MatchesRarity(r, rarityId)))
			{
				throw new EquipmentQualityException(EquipmentQualityCn115.ErrorInvalidTarget, $"Kaleido box {box.Id} forbids rarity {rarityId}");
			}
		}
	}

	private static void CheckLevelRange(PvfContentRecord box, string tag, int targetLevel)
	{
		JsonElement[] limits = PvfEnchantmentRules.Values(box.Sections, tag);
		if (limits.Length == 0)
		{
			return;
		}
		if (limits.Length != 2 ||
			limits[0].ValueKind != JsonValueKind.Number || !limits[0].TryGetInt32(out int minLevel) ||
			limits[1].ValueKind != JsonValueKind.Number || !limits[1].TryGetInt32(out int maxLevel))
		{
			throw new EquipmentQualityException(EquipmentQualityCn115.ErrorGeneral, $"Invalid kaleido level range {tag}");
		}
		if (targetLevel < minLevel || targetLevel > maxLevel)
		{
			throw new EquipmentQualityException(EquipmentQualityCn115.ErrorInvalidTarget, $"Equipment level {targetLevel} outside kaleido box range [{minLevel},{maxLevel}]");
		}
	}
}
