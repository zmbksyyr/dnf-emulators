using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public static class PvfEnchantmentRules
{
	public sealed record Tier(byte Index, IReadOnlyDictionary<string, JsonElement[]> Attributes);

	public sealed record Card(uint Item, string[] EquipmentTypes, IReadOnlyList<Tier> Tiers);

	private static readonly string[] CanonicalJobTokens =
	[
		"[swordman]", "[fighter]", "[gunner]", "[mage]", "[priest]", "[at gunner]", "[thief]", "[at fighter]",
		"[at mage]", "[demonic swordman]", "[creator mage]", "[at swordman]", "[knight]", "[demonic lancer]",
		"[at priest]", "[gun blader]", "[archer]", "[imperial knight]"
	];

	public static Card ReadCard(PvfContentRecord source)
	{
		string[] array = (from v in Values(source.Sections, "[string data]")
			where v.ValueKind == JsonValueKind.String
			select v.GetString()! into v
			where v.StartsWith('[') && v.EndsWith(']')
			select v).ToArray();
		bool flag = array.Length == 0;
		if (!flag)
		{
			long id = source.Id;
			bool flag2 = ((id <= 0 || id >= uint.MaxValue) ? true : false);
			flag = flag2;
		}
		if (flag)
		{
			throw new InvalidDataException("Missing enchantment targets");
		}
		List<Tier> list = new List<Tier>();
		Dictionary<string, JsonElement[]>? dictionary = null;
		byte? b = null;
		bool flag3 = false;
		bool inLegacyEnchant = false;
		Dictionary<string, JsonElement[]>? legacyAttributes = null;
		JsonElement tokens = source.Tokens;
		for (int num = 0; num < tokens.GetArrayLength(); num++)
		{
			if (tokens[num][0].GetInt32() != 3)
			{
				continue;
			}
			string? text = tokens[num][1].GetString();
			if (text == null)
			{
				continue;
			}
			if (text == "[enchant table]")
			{
				flag3 = true;
			}
			else if (text == "[/enchant table]")
			{
				flag3 = false;
			}
			else if (flag3)
			{
				if (text == "[enchant index]")
				{
					if (dictionary != null || num + 1 >= tokens.GetArrayLength() || tokens[num + 1][1].ValueKind != JsonValueKind.Number || !tokens[num + 1][1].TryGetByte(out byte tierIdx))
					{
						throw new InvalidDataException("Nested enchantment tier");
					}
					num++;
					b = tierIdx;
					dictionary = new Dictionary<string, JsonElement[]>();
				}
				else if (text == "[/enchant index]")
				{
					if (dictionary == null || !b.HasValue)
					{
						throw new InvalidDataException("Unmatched enchantment tier");
					}
					list.Add(new Tier(b.Value, dictionary));
					dictionary = null;
					b = null;
				}
				else if (!text.StartsWith("[/", StringComparison.Ordinal))
				{
					List<JsonElement> list2 = new List<JsonElement>();
					while (num + 1 < tokens.GetArrayLength() && tokens[num + 1][0].GetInt32() != 3)
					{
						list2.Add(tokens[++num][1].Clone());
					}
					if (dictionary != null)
					{
						if (dictionary.TryGetValue(text, out JsonElement[]? existing))
						{
							dictionary[text] = existing.Concat(list2).ToArray();
						}
						else
						{
							dictionary.Add(text, list2.ToArray());
						}
					}
				}
			}
			else if (text == "[enchant]")
			{
				inLegacyEnchant = true;
				legacyAttributes ??= new Dictionary<string, JsonElement[]>();
			}
			else if (text == "[/enchant]")
			{
				inLegacyEnchant = false;
			}
			else if (inLegacyEnchant && !text.StartsWith("[/", StringComparison.Ordinal))
			{
				List<JsonElement> list2 = new List<JsonElement>();
				while (num + 1 < tokens.GetArrayLength() && tokens[num + 1][0].GetInt32() != 3)
				{
					list2.Add(tokens[++num][1].Clone());
				}
				if (legacyAttributes != null)
				{
					if (legacyAttributes.TryGetValue(text, out JsonElement[]? existing))
					{
						legacyAttributes[text] = existing.Concat(list2).ToArray();
					}
					else
					{
						legacyAttributes.Add(text, list2.ToArray());
					}
				}
			}
		}
		if (list.Count == 0 && !flag3 && dictionary == null && !inLegacyEnchant && legacyAttributes is { Count: > 0 })
		{
			list.Add(new Tier(0, legacyAttributes));
		}
		if (flag3 || dictionary != null || list.Count == 0 || list.Select((Tier t) => t.Index).Distinct().Count() != list.Count)
		{
			throw new InvalidDataException("Invalid enchantment tier table");
		}
		return new Card((uint)source.Id, array, list.OrderBy((Tier t) => t.Index).ToArray());
	}

	public static bool MatchesRarity(JsonElement element, int rarityId)
	{
		if (element.ValueKind == JsonValueKind.Number)
		{
			return element.TryGetInt32(out int num) && num == rarityId;
		}
		if (element.ValueKind == JsonValueKind.String)
		{
			string? raw = element.GetString();
			if (string.IsNullOrWhiteSpace(raw))
			{
				return false;
			}
			string token = raw.Trim();
			if (token.Length >= 2 && token[0] == '[' && token[^1] == ']')
			{
				token = token[1..^1];
			}
			int? mapped = token.ToLowerInvariant() switch
			{
				"common" or "normal" => 0,
				"uncommon" => 1,
				"rare" => 2,
				"unique" => 3,
				"epic" => 4,
				"chronicle" => 5,
				"legendary" => 6,
				"myth" or "mythology" => 7,
				"primeval" => 8,
				_ => null
			};
			return mapped.HasValue && mapped.Value == rarityId;
		}
		return false;
	}

	public static string? ResolveJobToken(byte job, string? explicitJobToken = null)
	{
		if (!string.IsNullOrEmpty(explicitJobToken))
		{
			return explicitJobToken;
		}
		return job < CanonicalJobTokens.Length ? CanonicalJobTokens[job] : null;
	}

	public static bool MatchesJobAndGrow(JsonElement[] allowedJobs, CharacterRecord character, string? jobToken = null)
	{
		if (allowedJobs.Length < 2)
		{
			return true;
		}
		string? resolvedToken = ResolveJobToken(character.Job, jobToken);
		for (int i = 0; i + 1 < allowedJobs.Length; i += 2)
		{
			if (allowedJobs[i + 1].ValueKind != JsonValueKind.Number || !allowedJobs[i + 1].TryGetInt32(out int grow))
			{
				continue;
			}
			if (grow >= 0 && grow != character.Growth)
			{
				continue;
			}
			JsonElement jobEl = allowedJobs[i];
			if (jobEl.ValueKind == JsonValueKind.Number && jobEl.TryGetInt32(out int jobId) && jobId == character.Job)
			{
				return true;
			}
			if (jobEl.ValueKind == JsonValueKind.String)
			{
				string? token = jobEl.GetString();
				if (token == "[all]" || (resolvedToken != null && string.Equals(token, resolvedToken, StringComparison.OrdinalIgnoreCase)))
				{
					return true;
				}
			}
		}
		return false;
	}

	public static bool Allows(PvfContentRecord bead, Card card, PvfContentRecord target, PvfContentRecord? cardRecord = null, CharacterRecord? character = null, string? jobToken = null)
	{
		JsonElement[] array = Values(target.Sections, "[equipment type]");
		if (array.Length == 0 || array[0].ValueKind != JsonValueKind.String || !card.EquipmentTypes.Contains(array[0].GetString()))
		{
			return false;
		}
		if (Values(target.Sections, "[impossible contents]").Any((JsonElement v) => v.ValueKind == JsonValueKind.String && v.GetString() is "enchant upgrade" or "enchant" or "[enchant]"))
		{
			return false;
		}
		JsonElement[] targetRarity = Values(target.Sections, "[rarity]");
		if (targetRarity.Length == 1 && targetRarity[0].ValueKind == JsonValueKind.Number && targetRarity[0].TryGetInt32(out int rarityVal))
		{
			if (cardRecord != null && Values(cardRecord.Sections, "[unable use rarity]").Any((JsonElement r) => MatchesRarity(r, rarityVal)))
			{
				return false;
			}
			if (bead != cardRecord && Values(bead.Sections, "[unable use rarity]").Any((JsonElement r) => MatchesRarity(r, rarityVal)))
			{
				return false;
			}
		}
		if (character != null)
		{
			JsonElement[] beadAllowedJobs = Values(bead.Sections, "[possible job and grow type]");
			if (beadAllowedJobs.Length >= 2 && !MatchesJobAndGrow(beadAllowedJobs, character, jobToken))
			{
				return false;
			}
			if (cardRecord != null && cardRecord != bead)
			{
				JsonElement[] cardAllowedJobs = Values(cardRecord.Sections, "[possible job and grow type]");
				if (cardAllowedJobs.Length >= 2 && !MatchesJobAndGrow(cardAllowedJobs, character, jobToken))
				{
					return false;
				}
			}
		}
		JsonElement[] array2 = Values(bead.Sections, "[bead limited usable item]");
		if (array2.Length != 0 && !array2.Any((JsonElement id) => id.ValueKind == JsonValueKind.Number && id.TryGetInt64(out long targetId) && targetId == target.Id))
		{
			return false;
		}
		JsonElement[] array3 = Values(bead.Sections, "[check usable itemlevel]");
		if (array3.Length != 0)
		{
			if (array3.Length != 2 || array3[0].ValueKind != JsonValueKind.Number || !array3[0].TryGetInt32(out int minLimit) || array3[1].ValueKind != JsonValueKind.Number || !array3[1].TryGetInt32(out int maxLimit))
			{
				throw new InvalidDataException("Invalid enchantment level limits");
			}
			JsonElement[] minLevel = Values(target.Sections, "[minimum level]");
			if (minLevel.Length != 1 || minLevel[0].ValueKind != JsonValueKind.Number || !minLevel[0].TryGetInt32(out int level))
			{
				return false;
			}
			if (level < minLimit || level > maxLimit)
			{
				return false;
			}
		}
		return true;
	}

	public static JsonElement[] Values(JsonElement sections, string tag)
	{
		if (!sections.TryGetProperty(tag, out var groups))
		{
			return Array.Empty<JsonElement>();
		}
		if (groups.ValueKind != JsonValueKind.Array || groups.GetArrayLength() == 0 || groups[0].ValueKind != JsonValueKind.Array || groups.EnumerateArray().Any((JsonElement g) => !JsonElement.DeepEquals(g, groups[0])))
		{
			throw new InvalidDataException("Ambiguous enhancement section " + tag);
		}
		return groups[0].EnumerateArray().ToArray();
	}
}
