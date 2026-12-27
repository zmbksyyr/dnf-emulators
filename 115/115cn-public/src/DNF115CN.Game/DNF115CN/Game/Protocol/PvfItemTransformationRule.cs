#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public static class PvfItemTransformationRule
{
	public const string ItemChangeAction = "[item change]";

	public const string ItemChangeSelectionAction = "[item change selection]";

	public enum TransformationKind : byte
	{
		Random = 0,
		Selection = 1,
		DifferentMapping = 2,
		Choice = 3
	}

	public sealed record OutputEntry(uint ItemId, int Weight, uint Count = 1);

	public sealed record MaterialCost(uint ItemId, uint Count);

	public sealed record HiddenItem(int Rate, uint ItemId);

	public sealed record Group(
		int GroupId,
		IReadOnlySet<uint> Inputs,
		IReadOnlyList<OutputEntry> WeightedOutputs,
		IReadOnlyList<uint> SelectionOutputs,
		IReadOnlyDictionary<uint, uint> DifferentOutputs);

	public sealed record Rule(
		uint TicketItemId,
		string StackableType,
		bool ConsumeTicket,
		TransformationKind Kind,
		int? ActionMode,
		int MinimumLevel,
		int CooldownMilliseconds,
		int? CooldownGroup,
		DateTime? ExpirationLocal,
		string[] Jobs,
		string[] UsablePlaces,
		string[] Restrictions,
		bool ExceptInputItem,
		bool MaintainSocketStat,
		bool BeadOptionCopy,
		bool DisjointCopy,
		bool TradeLimitSub,
		bool ResealResultNotiAlways,
		bool MaxRandomOptionEnchant,
		IReadOnlyList<MaterialCost> UseMaterials,
		HiddenItem? Hidden,
		IReadOnlyDictionary<int, Group> Groups,
		IReadOnlySet<uint> ChoiceInputs,
		IReadOnlyList<uint> ChoiceOutputs)
	{
		public Group? FindGroupForInput(uint inputItemId)
		{
			foreach (Group group in Groups.Values)
			{
				if (group.Inputs.Contains(inputItemId))
				{
					return group;
				}
			}
			return null;
		}

		public bool AllowsTownUse()
		{
			if (UsablePlaces.Length == 0)
			{
				return true;
			}
			return UsablePlaces.Any((string p) => p is "[village]" or "[seria room]");
		}

		public bool HasRestriction(string restriction)
		{
			return Restrictions.Any((string r) => string.Equals(r, restriction, StringComparison.Ordinal));
		}
	}

	private static readonly HashSet<string> SupportedStackableTypes = new HashSet<string>(StringComparer.Ordinal)
	{
		"[waste]",
		"[etc]",
		"[unlimited waste]",
		"[booster selection]"
	};

	// Complete whitelist verified across all 1,275 [item change] + 40 [item change selection] PVF items.
	// Note: [need material] is NPC shop purchase pricing metadata; [need material items] is the use-time cost.
	private static readonly HashSet<string> SupportedSections = new HashSet<string>(StringComparer.Ordinal)
	{
		"[action type]",
		"[action usable place]",
		"[ban continuous transform]",
		"[bidding start price]",
		"[cera item changer custom window]",
		"[choice transformation equip type]",
		"[choice transformation input]",
		"[choice transformation output]",
		"[detail explain for stackable]",
		"[different transformation output]",
		"[dont draw trade limit icon mark]",
		"[except input item]",
		"[for ozma equip change]",
		"[for raid equip transform]",
		"[hide booster info]",
		"[icon marks]",
		"[impossible contents]",
		"[item category]",
		"[item reseal result noti always]",
		"[maintain socket stat]",
		"[max gauge]",
		"[max random option enchant]",
		"[mileage item version]",
		"[need material]",
		"[need material items]",
		"[purchase limit]",
		"[string data]",
		"[transform restriction]",
		"[transformation background image index]",
		"[transformation bead option copy]",
		"[transformation confirm info]",
		"[transformation disjoint copy]",
		"[transformation exist noti]",
		"[transformation guide string]",
		"[transformation hidden item]",
		"[transformation input]",
		"[transformation item trade limit sub]",
		"[transformation output]",
		"[transformation restrict properties group]",
		"[transformation safety confirm]",
		"[transformation selection output]",
		"[transformation visible effect ani indexes]",
		"[usable period]",
		"[use ticket gauge]",
		"[use transformation gauge]"
	};

	public static Rule Read(PvfContentRecord script, bool permanentItems = false)
	{
		if (script.Id <= 0 || script.Id >= uint.MaxValue)
		{
			throw new InvalidDataException("Invalid item-transformation ticket identity");
		}
		PvfConsumableRules.Rule baseRule = PvfConsumableRules.Read(script, permanentItems);
		if (!SupportedStackableTypes.Contains(baseRule.Type))
		{
			throw new InvalidDataException($"Unsupported item-transformation stackable type {baseRule.Type}");
		}
		if (baseRule.UnhandledSections.Any((string s) => !SupportedSections.Contains(s)))
		{
			string first = baseRule.UnhandledSections.First((string s) => !SupportedSections.Contains(s));
			throw new InvalidDataException("Item-transformation ticket has an unsupported PVF section: " + first);
		}

		(string actionName, int? actionMode) = ReadActionType(script.Sections);
		string[] usablePlaces = ReadStrings(script.Sections, "[action usable place]");
		string[] restrictions = ReadStrings(script.Sections, "[transform restriction]");
		List<MaterialCost> useMaterials = ReadUseMaterials(script.Sections);
		HiddenItem? hidden = ReadHiddenItem(script.Sections);

		Dictionary<int, HashSet<uint>> inputGroups = new Dictionary<int, HashSet<uint>>();
		Dictionary<int, List<OutputEntry>> weightedGroups = new Dictionary<int, List<OutputEntry>>();
		Dictionary<int, List<uint>> selectionGroups = new Dictionary<int, List<uint>>();
		Dictionary<int, Dictionary<uint, uint>> differentGroups = new Dictionary<int, Dictionary<uint, uint>>();
		HashSet<uint> choiceInputs = new HashSet<uint>();
		List<uint> choiceOutputs = new List<uint>();

		ParseTransformationBlocks(
			script,
			inputGroups,
			weightedGroups,
			selectionGroups,
			differentGroups,
			choiceInputs,
			choiceOutputs);

		TransformationKind kind;
		if (actionName == ItemChangeSelectionAction)
		{
			if (inputGroups.Count == 0 || selectionGroups.Count == 0)
			{
				throw new InvalidDataException("Selection item-transformation ticket is missing input/selection-output groups");
			}
			kind = TransformationKind.Selection;
		}
		else if (choiceInputs.Count > 0 || choiceOutputs.Count > 0)
		{
			if (choiceInputs.Count == 0 || choiceOutputs.Count == 0)
			{
				throw new InvalidDataException("Choice item-transformation ticket is missing choice input or output list");
			}
			kind = TransformationKind.Choice;
		}
		else if (differentGroups.Count > 0)
		{
			if (inputGroups.Count == 0)
			{
				throw new InvalidDataException("Different-mapping item-transformation ticket is missing input groups");
			}
			kind = TransformationKind.DifferentMapping;
		}
		else if (inputGroups.Count > 0 && weightedGroups.Count > 0)
		{
			kind = TransformationKind.Random;
		}
		else
		{
			throw new InvalidDataException("Item-transformation ticket is missing transformation input/output tables");
		}

		Dictionary<int, Group> groups = new Dictionary<int, Group>(inputGroups.Count);
		foreach (KeyValuePair<int, HashSet<uint>> kv in inputGroups)
		{
			int groupId = kv.Key;
			IReadOnlyList<OutputEntry> weighted = weightedGroups.TryGetValue(groupId, out List<OutputEntry>? w)
				? w
				: Array.Empty<OutputEntry>();
			IReadOnlyList<uint> selection = selectionGroups.TryGetValue(groupId, out List<uint>? s)
				? s
				: Array.Empty<uint>();
			IReadOnlyDictionary<uint, uint> different = differentGroups.TryGetValue(groupId, out Dictionary<uint, uint>? d)
				? d
				: new Dictionary<uint, uint>();

			bool hasOutputs = kind switch
			{
				TransformationKind.Random => weighted.Count > 0,
				TransformationKind.Selection => selection.Count > 0,
				TransformationKind.DifferentMapping => different.Count > 0,
				_ => true
			};
			if (!hasOutputs)
			{
				throw new InvalidDataException($"Item-transformation ticket={script.Id} group={groupId} has no outputs");
			}
			groups.Add(groupId, new Group(groupId, kv.Value, weighted, selection, different));
		}

		bool consumeTicket = !string.Equals(baseRule.Type, "[unlimited waste]", StringComparison.Ordinal);

		return new Rule(
			(uint)script.Id,
			baseRule.Type,
			consumeTicket,
			kind,
			actionMode,
			baseRule.MinimumLevel,
			baseRule.CooldownMilliseconds,
			baseRule.CooldownGroup,
			baseRule.ExpirationLocal,
			baseRule.Jobs,
			usablePlaces,
			restrictions,
			ExceptInputItem: script.Sections.TryGetProperty("[except input item]", out _),
			MaintainSocketStat: script.Sections.TryGetProperty("[maintain socket stat]", out _),
			BeadOptionCopy: script.Sections.TryGetProperty("[transformation bead option copy]", out _),
			DisjointCopy: script.Sections.TryGetProperty("[transformation disjoint copy]", out _),
			TradeLimitSub: script.Sections.TryGetProperty("[transformation item trade limit sub]", out _),
			ResealResultNotiAlways: script.Sections.TryGetProperty("[item reseal result noti always]", out _),
			MaxRandomOptionEnchant: script.Sections.TryGetProperty("[max random option enchant]", out _),
			UseMaterials: useMaterials,
			Hidden: hidden,
			Groups: groups,
			ChoiceInputs: choiceInputs,
			ChoiceOutputs: choiceOutputs);
	}

	private static (string ActionName, int? Mode) ReadActionType(JsonElement sections)
	{
		if (!sections.TryGetProperty("[action type]", out JsonElement groups)
			|| groups.ValueKind != JsonValueKind.Array
			|| groups.GetArrayLength() != 1
			|| groups[0].ValueKind != JsonValueKind.Array
			|| groups[0].GetArrayLength() == 0
			|| groups[0][0].ValueKind != JsonValueKind.String)
		{
			throw new InvalidDataException("Missing or malformed [action type] on item-transformation ticket");
		}
		string? actionName = groups[0][0].GetString();
		if (actionName is not (ItemChangeAction or ItemChangeSelectionAction))
		{
			throw new InvalidDataException($"Unsupported item-transformation [action type] {actionName}");
		}
		int? mode = null;
		if (groups[0].GetArrayLength() >= 2)
		{
			if (groups[0][1].ValueKind != JsonValueKind.Number || !groups[0][1].TryGetInt32(out int parsedMode))
			{
				throw new InvalidDataException("Malformed [action type] mode parameter");
			}
			mode = parsedMode;
		}
		return (actionName, mode);
	}

	private static void ParseTransformationBlocks(
		PvfContentRecord script,
		Dictionary<int, HashSet<uint>> inputGroups,
		Dictionary<int, List<OutputEntry>> weightedGroups,
		Dictionary<int, List<uint>> selectionGroups,
		Dictionary<int, Dictionary<uint, uint>> differentGroups,
		HashSet<uint> choiceInputs,
		List<uint> choiceOutputs)
	{
		if (script.Tokens.ValueKind == JsonValueKind.Array && script.Tokens.GetArrayLength() > 0)
		{
			// Walk raw tokens so nested [transformation output] inside [use transformation gauge]
			// (full-gauge pity tables) do not collide with normal group output tables.
			bool inGauge = false;
			string? currentTag = null;
			List<JsonElement> values = new List<JsonElement>();

			foreach (JsonElement token in script.Tokens.EnumerateArray())
			{
				if (token.ValueKind != JsonValueKind.Array || token.GetArrayLength() != 2)
				{
					throw new InvalidDataException("Malformed PVF token stream");
				}
				int kind = token[0].GetInt32();
				if (kind == 3)
				{
					if (currentTag != null)
					{
						if (!inGauge)
						{
							ConsumeBlock(currentTag, values, inputGroups, weightedGroups, selectionGroups, differentGroups, choiceInputs, choiceOutputs);
						}
						currentTag = null;
						values.Clear();
					}
					string? label = token[1].GetString();
					if (label == null)
					{
						continue;
					}
					if (label == "[use transformation gauge]")
					{
						inGauge = true;
					}
					else if (label == "[/use transformation gauge]")
					{
						inGauge = false;
					}
					else if (!label.StartsWith("[/", StringComparison.Ordinal))
					{
						currentTag = label;
					}
				}
				else if (currentTag != null && !inGauge)
				{
					values.Add(token[1]);
				}
			}

			if (currentTag != null && !inGauge)
			{
				ConsumeBlock(currentTag, values, inputGroups, weightedGroups, selectionGroups, differentGroups, choiceInputs, choiceOutputs);
			}
			return;
		}

		// Fallback for synthetic/test PvfContentRecord fixtures without a token stream.
		ConsumeSectionGroups(script.Sections, "[transformation input]", (List<JsonElement> v) =>
			ConsumeBlock("[transformation input]", v, inputGroups, weightedGroups, selectionGroups, differentGroups, choiceInputs, choiceOutputs));
		ConsumeSectionGroups(script.Sections, "[transformation output]", (List<JsonElement> v) =>
			ConsumeBlock("[transformation output]", v, inputGroups, weightedGroups, selectionGroups, differentGroups, choiceInputs, choiceOutputs));
		ConsumeSectionGroups(script.Sections, "[different transformation output]", (List<JsonElement> v) =>
			ConsumeBlock("[different transformation output]", v, inputGroups, weightedGroups, selectionGroups, differentGroups, choiceInputs, choiceOutputs));
		ConsumeSectionGroups(script.Sections, "[transformation selection output]", (List<JsonElement> v) =>
			ConsumeBlock("[transformation selection output]", v, inputGroups, weightedGroups, selectionGroups, differentGroups, choiceInputs, choiceOutputs));
		ConsumeSectionGroups(script.Sections, "[choice transformation input]", (List<JsonElement> v) =>
			ConsumeBlock("[choice transformation input]", v, inputGroups, weightedGroups, selectionGroups, differentGroups, choiceInputs, choiceOutputs));
		ConsumeSectionGroups(script.Sections, "[choice transformation output]", (List<JsonElement> v) =>
			ConsumeBlock("[choice transformation output]", v, inputGroups, weightedGroups, selectionGroups, differentGroups, choiceInputs, choiceOutputs));
	}

	private static void ConsumeSectionGroups(JsonElement sections, string tag, Action<List<JsonElement>> handler)
	{
		if (sections.ValueKind != JsonValueKind.Object
			|| !sections.TryGetProperty(tag, out JsonElement groups)
			|| groups.ValueKind != JsonValueKind.Array)
		{
			return;
		}
		foreach (JsonElement group in groups.EnumerateArray())
		{
			if (group.ValueKind != JsonValueKind.Array)
			{
				continue;
			}
			handler(group.EnumerateArray().ToList());
		}
	}

	private static void ConsumeBlock(
		string tag,
		IReadOnlyList<JsonElement> values,
		Dictionary<int, HashSet<uint>> inputGroups,
		Dictionary<int, List<OutputEntry>> weightedGroups,
		Dictionary<int, List<uint>> selectionGroups,
		Dictionary<int, Dictionary<uint, uint>> differentGroups,
		HashSet<uint> choiceInputs,
		List<uint> choiceOutputs)
	{
		if (values.Count == 0)
		{
			return;
		}
		switch (tag)
		{
		case "[transformation input]":
		{
			if (values.Count < 2 || !TryReadInt32(values[0], out int groupId))
			{
				throw new InvalidDataException("Malformed [transformation input] block");
			}
			if (!inputGroups.TryGetValue(groupId, out HashSet<uint>? set))
			{
				set = new HashSet<uint>();
				inputGroups.Add(groupId, set);
			}
			for (int i = 1; i < values.Count; i++)
			{
				if (!TryReadPositiveUInt32(values[i], out uint itemId))
				{
					throw new InvalidDataException("Malformed item ID in [transformation input]");
				}
				set.Add(itemId);
			}
			break;
		}
		case "[transformation output]":
		{
			if (!TryReadInt32(values[0], out int groupId))
			{
				throw new InvalidDataException("Malformed group ID in [transformation output]");
			}
			if (!weightedGroups.TryGetValue(groupId, out List<OutputEntry>? list))
			{
				list = new List<OutputEntry>();
				weightedGroups.Add(groupId, list);
			}
			// Special 4-token form [groupId, itemId, weight, count] (e.g. 10425765 <黑牙太初变换书>提取装置)
			if (values.Count == 4)
			{
				if (!TryReadPositiveUInt32(values[1], out uint itemId)
					|| !TryReadNonNegativeInt32(values[2], out int weight)
					|| !TryReadPositiveUInt32(values[3], out uint count))
				{
					throw new InvalidDataException("Malformed 4-element [transformation output] entry");
				}
				if (weight > 0)
				{
					list.Add(new OutputEntry(itemId, weight, count));
				}
				break;
			}
			if (values.Count < 3 || (values.Count - 1) % 2 != 0)
			{
				throw new InvalidDataException("Malformed [transformation output] pair count");
			}
			for (int i = 1; i < values.Count; i += 2)
			{
				if (!TryReadPositiveUInt32(values[i], out uint itemId)
					|| !TryReadNonNegativeInt32(values[i + 1], out int weight))
				{
					throw new InvalidDataException("Malformed entry in [transformation output]");
				}
				if (weight > 0)
				{
					list.Add(new OutputEntry(itemId, weight, 1u));
				}
			}
			break;
		}
		case "[different transformation output]":
		{
			if (values.Count < 3 || (values.Count - 1) % 2 != 0 || !TryReadInt32(values[0], out int groupId))
			{
				throw new InvalidDataException("Malformed [different transformation output] block");
			}
			if (!differentGroups.TryGetValue(groupId, out Dictionary<uint, uint>? map))
			{
				map = new Dictionary<uint, uint>();
				differentGroups.Add(groupId, map);
			}
			for (int i = 1; i < values.Count; i += 2)
			{
				if (!TryReadPositiveUInt32(values[i], out uint inputId)
					|| !TryReadPositiveUInt32(values[i + 1], out uint outputId))
				{
					throw new InvalidDataException("Malformed pair in [different transformation output]");
				}
				map[inputId] = outputId;
			}
			break;
		}
		case "[transformation selection output]":
		{
			if (values.Count < 2 || !TryReadInt32(values[0], out int groupId))
			{
				throw new InvalidDataException("Malformed [transformation selection output] block");
			}
			if (!selectionGroups.TryGetValue(groupId, out List<uint>? list))
			{
				list = new List<uint>();
				selectionGroups.Add(groupId, list);
			}
			for (int i = 1; i < values.Count; i++)
			{
				if (!TryReadPositiveUInt32(values[i], out uint itemId))
				{
					throw new InvalidDataException("Malformed item ID in [transformation selection output]");
				}
				list.Add(itemId);
			}
			break;
		}
		case "[choice transformation input]":
		{
			for (int i = 0; i < values.Count; i++)
			{
				if (!TryReadPositiveUInt32(values[i], out uint itemId))
				{
					throw new InvalidDataException("Malformed item ID in [choice transformation input]");
				}
				choiceInputs.Add(itemId);
			}
			break;
		}
		case "[choice transformation output]":
		{
			for (int i = 0; i < values.Count; i++)
			{
				if (!TryReadPositiveUInt32(values[i], out uint itemId))
				{
					throw new InvalidDataException("Malformed item ID in [choice transformation output]");
				}
				choiceOutputs.Add(itemId);
			}
			break;
		}
		}
	}

	private static List<MaterialCost> ReadUseMaterials(JsonElement sections)
	{
		List<MaterialCost> costs = new List<MaterialCost>();
		if (sections.ValueKind != JsonValueKind.Object
			|| !sections.TryGetProperty("[need material items]", out JsonElement groups)
			|| groups.ValueKind != JsonValueKind.Array)
		{
			return costs;
		}
		foreach (JsonElement group in groups.EnumerateArray())
		{
			if (group.ValueKind != JsonValueKind.Array)
			{
				throw new InvalidDataException("Malformed [need material items] section");
			}
			JsonElement[] values = group.EnumerateArray().ToArray();
			if (values.Length % 2 != 0)
			{
				throw new InvalidDataException("Unpaired [need material items] entries");
			}
			for (int i = 0; i < values.Length; i += 2)
			{
				if (!TryReadNonNegativeUInt32(values[i], out uint itemId)
					|| !TryReadNonNegativeUInt32(values[i + 1], out uint count))
				{
					throw new InvalidDataException("Malformed [need material items] pair");
				}
				if (count == 0)
				{
					continue;
				}
				if (itemId > int.MaxValue)
				{
					throw new InvalidDataException("Invalid [need material items] item ID");
				}
				costs.Add(new MaterialCost(itemId, count));
			}
		}
		return costs;
	}

	private static HiddenItem? ReadHiddenItem(JsonElement sections)
	{
		if (sections.ValueKind != JsonValueKind.Object
			|| !sections.TryGetProperty("[transformation hidden item]", out JsonElement groups)
			|| groups.ValueKind != JsonValueKind.Array
			|| groups.GetArrayLength() == 0)
		{
			return null;
		}
		JsonElement last = groups[groups.GetArrayLength() - 1];
		if (last.ValueKind != JsonValueKind.Array || last.GetArrayLength() == 0)
		{
			return null;
		}
		if (last.GetArrayLength() != 2
			|| !TryReadNonNegativeInt32(last[0], out int rate)
			|| rate > 1000000
			|| !TryReadNonNegativeUInt32(last[1], out uint itemId))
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

	private static string[] ReadStrings(JsonElement sections, string tag)
	{
		if (sections.ValueKind != JsonValueKind.Object
			|| !sections.TryGetProperty(tag, out JsonElement groups)
			|| groups.ValueKind != JsonValueKind.Array)
		{
			return Array.Empty<string>();
		}
		List<string> result = new List<string>();
		foreach (JsonElement group in groups.EnumerateArray())
		{
			if (group.ValueKind != JsonValueKind.Array)
			{
				continue;
			}
			foreach (JsonElement value in group.EnumerateArray())
			{
				if (value.ValueKind != JsonValueKind.String)
				{
					throw new InvalidDataException("Invalid string token in " + tag);
				}
				string? text = value.GetString();
				if (!string.IsNullOrEmpty(text))
				{
					result.Add(text);
				}
			}
		}
		return result.Distinct(StringComparer.Ordinal).ToArray();
	}

	private static bool TryReadInt32(JsonElement element, out int value)
	{
		value = 0;
		return element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out value);
	}

	private static bool TryReadNonNegativeInt32(JsonElement element, out int value)
	{
		value = 0;
		return element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out value) && value >= 0;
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
