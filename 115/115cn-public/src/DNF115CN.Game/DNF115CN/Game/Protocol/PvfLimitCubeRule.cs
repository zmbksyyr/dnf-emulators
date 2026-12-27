using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public static class PvfLimitCubeRule
{
	public sealed record ItemCost(uint ItemId, uint Count);

	public sealed record ResultEntry(uint ItemId, uint Count, int Weight);

	public sealed record BonusEntry(uint TriggerResultItemId, uint BonusItemId, uint BonusCount);

	public sealed record HiddenItem(int Rate, uint ItemId);

	public sealed record ConditionGroup(
		IReadOnlyDictionary<uint, uint> InputItems,
		IReadOnlyList<ItemCost> MaterialCosts,
		IReadOnlyList<ResultEntry> Results,
		IReadOnlyList<ResultEntry> SealedResults,
		IReadOnlyDictionary<uint, BonusEntry> Bonuses);

	public sealed record Rule(
		uint CubeItemId,
		int MinimumLevel,
		int CooldownMilliseconds,
		int? CooldownGroup,
		DateTime? ExpirationLocal,
		bool UsableExpired,
		string[] Jobs,
		string[] UsablePlaces,
		IReadOnlyList<ConditionGroup> Conditions,
		HiddenItem? Hidden)
	{
		public ConditionGroup? FindCondition(uint inputItemId)
		{
			foreach (ConditionGroup condition in Conditions)
			{
				if (condition.InputItems.ContainsKey(inputItemId))
				{
					return condition;
				}
			}
			return null;
		}
	}

	private static readonly HashSet<string> SupportedSections = new HashSet<string>(StringComparer.Ordinal)
	{
		"[action type]", "[string data]", "[action usable place]",
		"[upgrade limit cube info]", "[A condition item]", "[B condition item]", "[result item]",
		"[transformation hidden item]", "[icon marks]", "[impossible contents]",
		"[condition vector info]", "[condition]", "[condition input item]", "[condition result item]",
		"[condition result bonus]", "[condition seal result item]", "[condition material item]",
		"[need material]", "[usable expired item]", "[item category]",
		"[cera item changer custom window]", "[use transformation gauge]", "[use ticket gauge]",
		"[max gauge]", "[transformation output]", "[transformation exist noti]",
		"[Inven Tab]", "[item info to show together]", "[transformation confirm info]"
	};

	public static Rule Read(PvfContentRecord script, bool permanentItems = false)
	{
		if (script.Id <= 0 || script.Id >= uint.MaxValue)
		{
			throw new InvalidDataException("Invalid limited-cube item identity");
		}
		PvfConsumableRules.Rule baseRule = PvfConsumableRules.Read(script, permanentItems);
		if (baseRule.Type != "[upgrade limit cube]")
		{
			throw new InvalidDataException("Item is not a limited cube");
		}
		if (script.Sections.TryGetProperty("[action type]", out JsonElement actionTypeGroups))
		{
			bool hasLimitedCubeAction = actionTypeGroups.EnumerateArray()
				.SelectMany((JsonElement g) => g.EnumerateArray())
				.Any((JsonElement v) => v.ValueKind == JsonValueKind.String && v.GetString() == "[limited cube]");
			if (!hasLimitedCubeAction)
			{
				throw new InvalidDataException("Limited cube has unsupported [action type]");
			}
		}
		if (baseRule.UnhandledSections.Any((string s) => !SupportedSections.Contains(s)))
		{
			throw new InvalidDataException("Limited cube has an unsupported PVF section");
		}
		bool usableExpired = false;
		if (script.Sections.TryGetProperty("[usable expired item]", out JsonElement expiredGroups))
		{
			if (expiredGroups.GetArrayLength() == 0 || expiredGroups.EnumerateArray().Any((JsonElement g) => g.GetArrayLength() != 0))
			{
				throw new InvalidDataException("Invalid [usable expired item] section");
			}
			usableExpired = true;
		}
		string[] usablePlaces = ReadStrings(script.Sections, "[action usable place]");
		HiddenItem? hidden = ReadHiddenItem(script.Sections);
		IReadOnlyList<ConditionGroup> conditions;
		bool hasSchema1 = script.Sections.TryGetProperty("[upgrade limit cube info]", out _);
		bool hasSchema2 = script.Sections.TryGetProperty("[condition vector info]", out _);
		if (hasSchema1 && hasSchema2)
		{
			throw new InvalidDataException("Limited cube cannot define both upgrade limit cube info and condition vector info");
		}
		if (hasSchema1)
		{
			conditions = new ConditionGroup[1] { ReadSchema1Condition(script.Sections) };
		}
		else if (hasSchema2)
		{
			conditions = ReadSchema2Conditions(script);
		}
		else
		{
			throw new InvalidDataException("Limited cube is missing condition/result rules");
		}
		return new Rule(
			(uint)script.Id,
			baseRule.MinimumLevel,
			baseRule.CooldownMilliseconds,
			baseRule.CooldownGroup,
			baseRule.ExpirationLocal,
			usableExpired,
			baseRule.Jobs,
			usablePlaces,
			conditions,
			hidden);
	}

	private static ConditionGroup ReadSchema1Condition(JsonElement sections)
	{
		JsonElement[] aValues = SingleSectionValues(sections, "[A condition item]", required: true);
		JsonElement[] bValues = SingleSectionValues(sections, "[B condition item]", required: false);
		JsonElement[] resultValues = SingleSectionValues(sections, "[result item]", required: true);
		Dictionary<uint, uint> inputs = ParseInputPairs(aValues, "[A condition item]");
		List<ItemCost> materials = ParseMaterialPairs(bValues, "[B condition item]");
		List<ResultEntry> results = ParseResultTriples(resultValues, "[result item]");
		return new ConditionGroup(inputs, materials, results, Array.Empty<ResultEntry>(), new Dictionary<uint, BonusEntry>());
	}

	private static IReadOnlyList<ConditionGroup> ReadSchema2Conditions(PvfContentRecord script)
	{
		List<ConditionGroup> conditions = new List<ConditionGroup>();
		if (script.Tokens.ValueKind == JsonValueKind.Array && script.Tokens.GetArrayLength() > 0)
		{
			bool inConditionVector = false;
			bool inCondition = false;
			string? currentTag = null;
			List<JsonElement>? inputTokens = null;
			List<JsonElement>? materialTokens = null;
			List<JsonElement>? resultTokens = null;
			List<JsonElement>? sealResultTokens = null;
			List<JsonElement>? bonusTokens = null;
			foreach (JsonElement token in script.Tokens.EnumerateArray())
			{
				if (token.ValueKind != JsonValueKind.Array || token.GetArrayLength() != 2)
				{
					throw new InvalidDataException("Malformed PVF token stream");
				}
				int kind = token[0].GetInt32();
				if (kind == 3)
				{
					string? label = token[1].GetString();
					if (label == null)
					{
						continue;
					}
					if (label == "[condition vector info]")
					{
						inConditionVector = true;
					}
					else if (label == "[/condition vector info]")
					{
						if (inCondition)
						{
							throw new InvalidDataException("Unclosed [condition] block in limited cube");
						}
						inConditionVector = false;
					}
					else if (inConditionVector)
					{
						if (label == "[condition]")
						{
							if (inCondition)
							{
								throw new InvalidDataException("Nested [condition] block in limited cube");
							}
							inCondition = true;
							currentTag = null;
							inputTokens = new List<JsonElement>();
							materialTokens = new List<JsonElement>();
							resultTokens = new List<JsonElement>();
							sealResultTokens = new List<JsonElement>();
							bonusTokens = new List<JsonElement>();
						}
						else if (label == "[/condition]")
						{
							if (!inCondition)
							{
								throw new InvalidDataException("Unexpected [/condition] block in limited cube");
							}
							conditions.Add(BuildSchema2Condition(
								inputTokens!,
								materialTokens!,
								resultTokens!,
								sealResultTokens!,
								bonusTokens!));
							inCondition = false;
							currentTag = null;
							inputTokens = null;
							materialTokens = null;
							resultTokens = null;
							sealResultTokens = null;
							bonusTokens = null;
						}
						else if (inCondition)
						{
							currentTag = label.StartsWith("[/", StringComparison.Ordinal) ? null : label;
						}
					}
				}
				else if (inCondition && currentTag != null)
				{
					switch (currentTag)
					{
					case "[condition input item]":
						inputTokens!.Add(token[1]);
						break;
					case "[condition material item]":
						materialTokens!.Add(token[1]);
						break;
					case "[condition result item]":
						resultTokens!.Add(token[1]);
						break;
					case "[condition seal result item]":
						sealResultTokens!.Add(token[1]);
						break;
					case "[condition result bonus]":
						bonusTokens!.Add(token[1]);
						break;
					default:
						throw new InvalidDataException("Unsupported limited-cube condition section " + currentTag);
					}
				}
			}
			if (inCondition || inConditionVector)
			{
				throw new InvalidDataException("Unclosed [condition vector info] in limited cube");
			}
		}
		else
		{
			JsonElement[] inputValues = SingleSectionValues(script.Sections, "[condition input item]", required: true);
			JsonElement[] materialValues = SingleSectionValues(script.Sections, "[condition material item]", required: false);
			JsonElement[] resultValues = SingleSectionValues(script.Sections, "[condition result item]", required: true);
			JsonElement[] sealValues = SingleSectionValues(script.Sections, "[condition seal result item]", required: false);
			JsonElement[] bonusValues = SingleSectionValues(script.Sections, "[condition result bonus]", required: false);
			conditions.Add(BuildSchema2Condition(inputValues, materialValues, resultValues, sealValues, bonusValues));
		}
		if (conditions.Count == 0)
		{
			throw new InvalidDataException("Limited cube [condition vector info] has no conditions");
		}
		HashSet<uint> seenInputs = new HashSet<uint>();
		foreach (ConditionGroup condition in conditions)
		{
			foreach (uint itemId in condition.InputItems.Keys)
			{
				if (!seenInputs.Add(itemId))
				{
					throw new InvalidDataException($"Duplicate limited-cube condition input item={itemId}");
				}
			}
		}
		return conditions;
	}

	private static ConditionGroup BuildSchema2Condition(
		IReadOnlyList<JsonElement> inputTokens,
		IReadOnlyList<JsonElement> materialTokens,
		IReadOnlyList<JsonElement> resultTokens,
		IReadOnlyList<JsonElement> sealResultTokens,
		IReadOnlyList<JsonElement> bonusTokens)
	{
		Dictionary<uint, uint> inputs = ParseInputPairs(inputTokens, "[condition input item]");
		List<ItemCost> materials = ParseMaterialPairs(materialTokens, "[condition material item]");
		List<ResultEntry> results = ParseResultTriples(resultTokens, "[condition result item]");
		List<ResultEntry> sealedResults = sealResultTokens.Count == 0
			? new List<ResultEntry>()
			: ParseResultTriples(sealResultTokens, "[condition seal result item]");
		Dictionary<uint, BonusEntry> bonuses = ParseBonusTriples(bonusTokens, "[condition result bonus]");
		return new ConditionGroup(inputs, materials, results, sealedResults, bonuses);
	}

	private static Dictionary<uint, uint> ParseInputPairs(IReadOnlyList<JsonElement> values, string tag)
	{
		if (values.Count == 0 || values.Count % 2 != 0)
		{
			throw new InvalidDataException("Invalid limited-cube input section " + tag);
		}
		Dictionary<uint, uint> result = new Dictionary<uint, uint>(values.Count / 2);
		for (int i = 0; i < values.Count; i += 2)
		{
			if (!TryReadPositiveUInt32(values[i], out uint itemId) || !TryReadPositiveUInt32(values[i + 1], out uint count))
			{
				throw new InvalidDataException("Invalid limited-cube input item entry in " + tag);
			}
			if (!result.TryAdd(itemId, count))
			{
				throw new InvalidDataException($"Duplicate limited-cube input item={itemId} in {tag}");
			}
		}
		return result;
	}

	private static List<ItemCost> ParseMaterialPairs(IReadOnlyList<JsonElement> values, string tag)
	{
		if (values.Count % 2 != 0)
		{
			throw new InvalidDataException("Invalid limited-cube material section " + tag);
		}
		List<ItemCost> result = new List<ItemCost>(values.Count / 2);
		for (int i = 0; i < values.Count; i += 2)
		{
			if (!TryReadNonNegativeUInt32(values[i], out uint itemId) || !TryReadNonNegativeUInt32(values[i + 1], out uint count))
			{
				throw new InvalidDataException("Invalid limited-cube material entry in " + tag);
			}
			if (itemId == 0 && count == 0)
			{
				continue;
			}
			if (itemId == 0 || itemId > int.MaxValue || count == 0)
			{
				throw new InvalidDataException("Malformed limited-cube material cost in " + tag);
			}
			result.Add(new ItemCost(itemId, count));
		}
		return result;
	}

	private static List<ResultEntry> ParseResultTriples(IReadOnlyList<JsonElement> values, string tag)
	{
		if (values.Count == 0 || values.Count % 3 != 0)
		{
			throw new InvalidDataException("Invalid limited-cube result section " + tag);
		}
		List<ResultEntry> result = new List<ResultEntry>(values.Count / 3);
		for (int i = 0; i < values.Count; i += 3)
		{
			if (!TryReadPositiveUInt32(values[i], out uint itemId)
				|| !TryReadPositiveUInt32(values[i + 1], out uint count)
				|| values[i + 2].ValueKind != JsonValueKind.Number
				|| !values[i + 2].TryGetInt32(out int weight)
				|| weight <= 0)
			{
				throw new InvalidDataException("Invalid limited-cube result entry in " + tag);
			}
			result.Add(new ResultEntry(itemId, count, weight));
		}
		return result;
	}

	private static Dictionary<uint, BonusEntry> ParseBonusTriples(IReadOnlyList<JsonElement> values, string tag)
	{
		if (values.Count % 3 != 0)
		{
			throw new InvalidDataException("Invalid limited-cube bonus section " + tag);
		}
		Dictionary<uint, BonusEntry> result = new Dictionary<uint, BonusEntry>(values.Count / 3);
		for (int i = 0; i < values.Count; i += 3)
		{
			if (!TryReadNonNegativeUInt32(values[i], out uint triggerItemId)
				|| !TryReadNonNegativeUInt32(values[i + 1], out uint bonusItemId)
				|| !TryReadNonNegativeUInt32(values[i + 2], out uint bonusCount))
			{
				throw new InvalidDataException("Invalid limited-cube bonus entry in " + tag);
			}
			if (triggerItemId == 0 && bonusItemId == 0 && bonusCount == 0)
			{
				continue;
			}
			if (triggerItemId == 0 || triggerItemId > int.MaxValue || bonusItemId == 0 || bonusItemId > int.MaxValue || bonusCount == 0)
			{
				throw new InvalidDataException("Malformed limited-cube bonus triple in " + tag);
			}
			if (!result.TryAdd(triggerItemId, new BonusEntry(triggerItemId, bonusItemId, bonusCount)))
			{
				throw new InvalidDataException($"Duplicate limited-cube bonus trigger item={triggerItemId}");
			}
		}
		return result;
	}

	private static HiddenItem? ReadHiddenItem(JsonElement sections)
	{
		JsonElement[] values = SingleSectionValues(sections, "[transformation hidden item]", required: false);
		if (values.Length == 0)
		{
			return null;
		}
		if (values.Length != 2
			|| values[0].ValueKind != JsonValueKind.Number
			|| !values[0].TryGetInt32(out int rate)
			|| rate < 0
			|| rate > 1000000
			|| !TryReadNonNegativeUInt32(values[1], out uint itemId))
		{
			throw new InvalidDataException("Invalid [transformation hidden item] section");
		}
		if (rate == 0 || itemId == 0)
		{
			return null;
		}
		if (itemId > int.MaxValue)
		{
			throw new InvalidDataException("Invalid hidden item ID");
		}
		return new HiddenItem(rate, itemId);
	}

	private static JsonElement[] SingleSectionValues(JsonElement sections, string tag, bool required)
	{
		if (!sections.TryGetProperty(tag, out JsonElement groups))
		{
			if (required)
			{
				throw new InvalidDataException("Missing limited-cube section " + tag);
			}
			return Array.Empty<JsonElement>();
		}
		if (groups.ValueKind != JsonValueKind.Array || groups.GetArrayLength() != 1 || groups[0].ValueKind != JsonValueKind.Array)
		{
			throw new InvalidDataException("Ambiguous limited-cube section " + tag);
		}
		return groups[0].EnumerateArray().ToArray();
	}

	private static string[] ReadStrings(JsonElement sections, string tag)
	{
		if (!sections.TryGetProperty(tag, out JsonElement groups))
		{
			return Array.Empty<string>();
		}
		List<string> list = new List<string>();
		foreach (JsonElement group in groups.EnumerateArray())
		{
			foreach (JsonElement value in group.EnumerateArray())
			{
				if (value.ValueKind != JsonValueKind.String)
				{
					throw new InvalidDataException("Invalid string token in " + tag);
				}
				string? text = value.GetString();
				if (!string.IsNullOrEmpty(text))
				{
					list.Add(text);
				}
			}
		}
		return list.ToArray();
	}

	private static bool TryReadNonNegativeUInt32(JsonElement element, out uint value)
	{
		value = 0;
		return element.ValueKind == JsonValueKind.Number && element.TryGetUInt32(out value);
	}

	private static bool TryReadPositiveUInt32(JsonElement element, out uint value)
	{
		value = 0;
		return element.ValueKind == JsonValueKind.Number && element.TryGetUInt32(out value) && value > 0 && value <= int.MaxValue;
	}
}
