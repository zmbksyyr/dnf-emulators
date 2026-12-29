using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class PvfAvatarChangeCatalog
{
	private readonly Dictionary<int, Dictionary<string, JsonElement[]>> groups = new Dictionary<int, Dictionary<string, JsonElement[]>>();

	private readonly PvfContentStore equipment;

	public PvfAvatarChangeCatalog(string path, PvfContentStore equipment)
		: this(PvfCatalogInput.Read(path), equipment)
	{
	}

	public PvfAvatarChangeCatalog(JsonElement source, PvfContentStore equipment)
	{
		this.equipment = equipment;
		Dictionary<string, List<JsonElement>> dictionary = null;
		string text = null;
		foreach (JsonElement item in source.GetProperty("tokens").EnumerateArray())
		{
			if (item[0].GetInt32() == 3)
			{
				text = item[1].GetString();
				if (text == "[group]")
				{
					dictionary = new Dictionary<string, List<JsonElement>>();
				}
				else if (text == "[/group]")
				{
					Dictionary<string, JsonElement[]> dictionary2 = dictionary.ToDictionary((KeyValuePair<string, List<JsonElement>> p) => p.Key, (KeyValuePair<string, List<JsonElement>> p) => p.Value.ToArray());
					groups.Add(dictionary2["[group index]"].Single().GetInt32(), dictionary2);
					dictionary = null;
				}
				else if (!text.StartsWith("[/"))
				{
					dictionary.Add(text, new List<JsonElement>());
				}
			}
			else if (dictionary != null && text != null)
			{
				dictionary[text].Add(item[1].Clone());
			}
		}
		if (dictionary != null || groups.Count == 0)
		{
			throw new InvalidDataException("Incomplete avatar change PVF");
		}
	}

	public uint Replacement(PvfContentRecord ticket, PvfContentRecord target)
	{
		JsonElement[] array = ReadActionType(ticket);
		if (array.Length == 0 || array[0].ValueKind != JsonValueKind.String || array[0].GetString() != "[change avatar]")
		{
			throw new InvalidDataException("Missing deterministic avatar conversion rule");
		}
		if (array.Length > 1 && (array.Length - 1) % 4 == 0)
		{
			uint? inlineMatch = null;
			for (int i = 1; i < array.Length; i += 4)
			{
				if (array[i].ValueKind != JsonValueKind.Number || array[i + 1].ValueKind != JsonValueKind.Number
					|| !array[i].TryGetUInt32(out uint srcId) || !array[i + 1].TryGetUInt32(out uint dstId))
				{
					throw new InvalidDataException("Malformed inline avatar conversion rule");
				}
				if (srcId == target.Id)
				{
					if (inlineMatch.HasValue && inlineMatch.Value != dstId)
					{
						throw new InvalidDataException("Ambiguous inline avatar conversion target");
					}
					inlineMatch = dstId;
				}
			}
			if (inlineMatch.HasValue)
			{
				return inlineMatch.Value;
			}
			throw new InvalidDataException("Avatar is outside the inline conversion list");
		}
		if (array.Length == 1 && ticket.Sections.TryGetProperty("[action type etc reference]", out var _))
		{
			int? intData = ReadFirstInt(ticket, "[int data]");
			if (intData is 9996 or 9997 or 9998 or 10000)
			{
				JsonElement[] array3 = PvfUpgradeTicket.Values(ticket, "[group]");
				if (array3 != null && array3.Length == 1 && groups.TryGetValue(array3[0].GetInt32(), out Dictionary<string, JsonElement[]> value2))
				{
					PvfEquipmentRules.Rule rule = PvfEquipmentRules.Read(target) ?? throw new InvalidDataException("Invalid avatar target");
					int @int = value2["[group condition]"].Single().GetInt32();
					int int2 = PvfUpgradeTicket.Values(target, "[rarity]").Single().GetInt32();
					bool flag = PvfUpgradeTicket.Values(target, "[item category]").Any((JsonElement v) => v.GetString() == "clear avatar");
					JsonElement[] array4 = PvfUpgradeTicket.Values(target, "[avatar func filter]");
					bool flag2 = ((@int < 0 || @int > 3) ? true : false);
					bool flag3 = flag2 || int2 != ((@int < 2) ? 2 : 3);
					if (!flag3)
					{
						bool flag4 = flag;
						bool flag5 = ((@int == 1 || @int == 3) ? true : false);
						flag3 = flag4 != flag5;
					}
					if (flag3 || !value2["[equipment type]"].Any((JsonElement v) => v.GetString() == rule.Type) || (value2.TryGetValue("[avatar func filter]", out var value3) && array4.Length == 1 && value3.Single().GetInt32() != -1 && array4[0].GetInt32() == value3.Single().GetInt32()))
					{
						throw new InvalidDataException("Avatar is outside the PVF conversion group");
					}
					uint[] array5 = value2["[change list]"].Select((JsonElement v) => v.GetUInt32()).Where((uint id) =>
					{
						PvfContentRecord pvfContentRecord = equipment.FindEquipment(id);
						PvfEquipmentRules.Rule rule2 = (((object)pvfContentRecord == null) ? null : PvfEquipmentRules.Read(pvfContentRecord));
						return (object)rule2 != null && rule2.Type == rule.Type && rule2.Jobs.Intersect(rule.Jobs).Any();
					}).ToArray();
					if (array5.Length != 1)
					{
						throw new InvalidDataException("Ambiguous avatar conversion target");
					}
					return array5[0];
				}
			}
		}
		throw new InvalidDataException("Missing deterministic avatar conversion rule");
	}

	private static int? ReadFirstInt(PvfContentRecord ticket, string tag)
	{
		if (!ticket.Sections.TryGetProperty(tag, out JsonElement groups) || groups.ValueKind != JsonValueKind.Array)
		{
			return null;
		}
		List<JsonElement> nonEmpty = new List<JsonElement>();
		foreach (JsonElement group in groups.EnumerateArray())
		{
			if (group.ValueKind == JsonValueKind.Array && group.GetArrayLength() > 0)
			{
				nonEmpty.Add(group);
			}
		}
		if (nonEmpty.Count != 1)
		{
			return null;
		}
		JsonElement first = nonEmpty[0][0];
		return first.ValueKind == JsonValueKind.Number && first.TryGetInt32(out int value) ? value : null;
	}

	private static JsonElement[] ReadActionType(PvfContentRecord ticket)
	{
		if (!ticket.Sections.TryGetProperty("[action type]", out JsonElement groups) || groups.ValueKind != JsonValueKind.Array || groups.GetArrayLength() == 0)
		{
			return System.Array.Empty<JsonElement>();
		}
		if (groups.GetArrayLength() == 1 && groups[0].ValueKind == JsonValueKind.Array)
		{
			return groups[0].EnumerateArray().ToArray();
		}
		// Some CN115 tickets duplicate an identical single-token ['[change avatar]'] section.
		JsonElement[]? first = null;
		foreach (JsonElement group in groups.EnumerateArray())
		{
			if (group.ValueKind != JsonValueKind.Array)
			{
				throw new InvalidDataException("Ambiguous ticket field [action type]");
			}
			JsonElement[] items = group.EnumerateArray().ToArray();
			if (items.Length == 0)
			{
				continue;
			}
			if (first == null)
			{
				first = items;
			}
			else if (items.Length != first.Length || !items.Select(e => e.GetRawText()).SequenceEqual(first.Select(e => e.GetRawText())))
			{
				throw new InvalidDataException("Ambiguous ticket field [action type]");
			}
		}
		return first ?? System.Array.Empty<JsonElement>();
	}
}
