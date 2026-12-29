using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfAvatarRecastCatalog
{
	public sealed record Target(uint Item, int Weight);

	public sealed record Part(string Job, string Type, int Grade, uint CloneItem, Target[] Alternatives);

	private readonly PvfContentStore items;

	private readonly PvfAvatarAbilityCatalog abilities;

	public IReadOnlyDictionary<string, IReadOnlyDictionary<string, Part>> Jobs { get; }

	public IReadOnlyList<(string Job, string Type, uint Item)> MissingAlternatives { get; }

	public PvfAvatarRecastCatalog(PvfGameContent content)
	{
		items = content.Items;
		abilities = new PvfAvatarAbilityCatalog(content.Documents.Tokens("skill/abilitydatas.dat"));
		Dictionary<string, IReadOnlyDictionary<string, Part>> dictionary = new Dictionary<string, IReadOnlyDictionary<string, Part>>();
		List<(string, string, uint)> list = new List<(string, string, uint)>();
		foreach (string value in PvfTokens.List(content.Source.Read("etc/conversionavatar.etc")).Values)
		{
			JsonElement jsonElement = PvfDocuments.Sections(content.Documents.Tokens("etc/" + value));
			string text = jsonElement.GetProperty("[character type]")[0][0].GetString();
			int @int = jsonElement.GetProperty("[grade]")[0][0].GetInt32();
			if (@int != 3)
			{
				throw new InvalidDataException("Unestablished conversion avatar grade");
			}
			Dictionary<string, Part> dictionary2 = new Dictionary<string, Part>();
			foreach (JsonProperty item in from p in jsonElement.EnumerateObject()
				where p.Name.EndsWith(" avatar]", StringComparison.Ordinal)
				select p)
			{
				if (item.Value.GetArrayLength() != 1)
				{
					throw new InvalidDataException("Repeated recast part");
				}
				uint[] array = (from v in item.Value[0].EnumerateArray()
					select v.GetUInt32()).ToArray();
				if (array.Length < 3 || array.Length % 2 != 1)
				{
					throw new InvalidDataException("Invalid recast output list");
				}
				PvfContentRecord pvfContentRecord = items.FindEquipment(array[0]) ?? throw new InvalidDataException("Missing recast preview");
				PvfEquipmentRules.Rule rule = PvfEquipmentRules.Read(pvfContentRecord) ?? throw new InvalidDataException("Invalid recast preview");
				if (!rule.Type.EndsWith(" avatar]", StringComparison.Ordinal) || !rule.Jobs.Contains(text) || Number(pvfContentRecord, "[grade]") != @int || !Clone(pvfContentRecord))
				{
					throw new InvalidDataException("Invalid recast clone");
				}
				List<Target> list2 = new List<Target>();
				for (int num = 1; num < array.Length; num += 2)
				{
					PvfContentRecord pvfContentRecord2 = items.FindEquipment(array[num]);
					if ((object)pvfContentRecord2 == null)
					{
						list.Add((text, rule.Type, array[num]));
						continue;
					}
					PvfEquipmentRules.Rule rule2 = PvfEquipmentRules.Read(pvfContentRecord2) ?? throw new InvalidDataException("Invalid recast alternative");
					bool flag = rule2.Type != rule.Type || !rule2.Jobs.Contains(text) || Number(pvfContentRecord2, "[grade]") != @int || Clone(pvfContentRecord2);
					if (!flag)
					{
						uint num2 = array[num + 1];
						bool flag2 = ((num2 > int.MaxValue || num2 == 0) ? true : false);
						flag = flag2;
					}
					if (flag)
					{
						throw new InvalidDataException("Recast target differs in job/part/grade");
					}
					list2.Add(new Target(array[num], checked((int)array[num + 1])));
				}
				if (((IEnumerable<Target>)list2).Sum((Func<Target, long>)((Target t) => t.Weight)) > int.MaxValue)
				{
					throw new InvalidDataException("Recast weight overflow");
				}
				dictionary2.Add(rule.Type, new Part(text, rule.Type, @int, array[0], list2.ToArray()));
			}
			if (dictionary2.Count == 0 || !dictionary.TryAdd(text, dictionary2))
			{
				throw new InvalidDataException("Missing/duplicate recast profession");
			}
		}
		Jobs = dictionary;
		MissingAlternatives = list.AsReadOnly();
	}

	public bool Allows(Part part, ushort option)
	{
		if (option <= 255)
		{
			return part.Alternatives.Select((Target t) => t.Item).Prepend(part.CloneItem).All((uint id) => PvfAvatarOptions.Allows(items.FindEquipment(id), (byte)option, abilities, part.Job));
		}
		return false;
	}

	public static int Number(PvfContentRecord source, string field)
	{
		if (!source.Sections.TryGetProperty(field, out var value) || value.GetArrayLength() != 1 || value[0].GetArrayLength() != 1)
		{
			throw new InvalidDataException("Invalid avatar " + field);
		}
		return value[0][0].GetInt32();
	}

	private static bool Clone(PvfContentRecord source)
	{
		return PvfUpgradeTicket.Values(source, "[item category]").Any((JsonElement v) => v.GetString() == "clear avatar");
	}
}
