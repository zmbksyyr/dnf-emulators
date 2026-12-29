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
		// This pass voucher has its own PVF signature. 9996 is not a wildcard for other conversion tickets.
		bool passClone = ticket.Id == 490720223;
		JsonElement[] array = PvfUpgradeTicket.Values(ticket, "[action type]");
		if (array.Length == 1 && !(array[0].GetString() != "[change avatar]") && ticket.Sections.TryGetProperty("[action type etc reference]", out var _))
		{
			JsonElement[] array2 = PvfUpgradeTicket.Values(ticket, "[int data]");
			if (array2 != null && array2.Length == 1 && array2[0].GetInt32() == (passClone ? 9996 : 10000))
			{
				JsonElement[] array3 = PvfUpgradeTicket.Values(ticket, "[group]");
				if (array3 != null && array3.Length == 1 && groups.TryGetValue(array3[0].GetInt32(), out Dictionary<string, JsonElement[]> value2))
				{
					PvfEquipmentRules.Rule rule = PvfEquipmentRules.Read(target) ?? throw new InvalidDataException("Invalid avatar target");
					int @int = value2["[group condition]"].Single().GetInt32();
					if (passClone && (array3[0].GetInt32() != 1 || @int != 0 ||
						PvfAvatarRecastCatalog.Number(target, "[grade]") != 3 ||
						!value2.TryGetValue("[avatar func filter]", out var filter) || filter.Length != 1 || filter[0].GetInt32() != 0))
						throw new InvalidDataException("Expected a group-1 rare avatar");
					int int2 = PvfAvatarRecastCatalog.Number(target, "[rarity]");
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
					uint[] array5 = value2["[change list]"].Select((JsonElement v) => v.GetUInt32()).Where(delegate(uint id)
					{
						PvfContentRecord pvfContentRecord = equipment.FindEquipment(id);
						PvfEquipmentRules.Rule rule2 = (((object)pvfContentRecord == null) ? null : PvfEquipmentRules.Read(pvfContentRecord));
						return (object)rule2 != null && rule2.Type == rule.Type && rule2.Jobs.Intersect(rule.Jobs).Any();
					}).ToArray();
					if (array5.Length != 1)
					{
						throw new InvalidDataException("Ambiguous avatar conversion target");
					}
					if (passClone)
					{
						PvfContentRecord clone = equipment.FindEquipment(array5[0]) ?? throw new InvalidDataException("Missing clone PVF");
						if (array4.Length > 1 || array5[0] == target.Id || PvfAvatarRecastCatalog.Number(clone, "[grade]") != 3 ||
							PvfAvatarRecastCatalog.Number(clone, "[rarity]") != 2 ||
							!PvfUpgradeTicket.Values(clone, "[item category]").Any(v => v.GetString() == "clear avatar"))
							throw new InvalidDataException("Invalid rare clone conversion");
					}
					return array5[0];
				}
			}
		}
		throw new InvalidDataException("Missing deterministic avatar conversion rule");
	}
}
