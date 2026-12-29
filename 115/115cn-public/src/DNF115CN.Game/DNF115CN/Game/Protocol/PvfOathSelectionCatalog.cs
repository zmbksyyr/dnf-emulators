using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfOathSelectionCatalog
{
	public sealed record OathGroup(int GroupIndex, int OathIndex, IReadOnlyList<uint> Items, IReadOnlyList<uint> Choices);

	public const string Path = "etc/115lvability2/oathsystemscript.cos";

	private readonly Dictionary<uint, uint[]> choices = new Dictionary<uint, uint[]>();

	private readonly Dictionary<uint, OathGroup> groupByItem = new Dictionary<uint, OathGroup>();

	private readonly List<OathGroup> groups = new List<OathGroup>();

	public IReadOnlyCollection<uint> Items => choices.Keys;

	public IReadOnlyList<OathGroup> Groups => groups;

	public PvfOathSelectionCatalog(PvfContentSource source)
	{
		JsonElement[] array = new PvfDocuments(source).Tokens("etc/115lvability2/oathsystemscript.cos").EnumerateArray().ToArray();
		for (int i = 0; i < array.Length; i++)
		{
			if (!Tag(array[i], "[group]"))
			{
				continue;
			}
			int num = Array.FindIndex(array, i + 1, (JsonElement t) => Tag(t, "[/group]"));
			if (num < 0)
			{
				throw new InvalidDataException("Unclosed oath group");
			}
			JsonElement[] subArray = array[i..num];
			i = num;
			int firstInfo = Array.FindIndex(subArray, (JsonElement t) => Tag(t, "[oath info]"));
			JsonElement[] headerTokens = firstInfo >= 0 ? subArray[..firstInfo] : subArray;
			JsonElement headerSections = PvfDocuments.Sections(JsonSerializer.SerializeToElement(headerTokens));
			if (!headerSections.TryGetProperty("[item index]", out var value))
			{
				continue;
			}
			int groupIndex = headerSections.TryGetProperty("[index]", out var groupIdxElement) && groupIdxElement.GetArrayLength() > 0 && groupIdxElement[0].GetArrayLength() > 0
				? groupIdxElement[0][0].GetInt32()
				: groups.Count;
			int oathIndex = headerSections.TryGetProperty("[oath index]", out var oathIdxElement) && oathIdxElement.GetArrayLength() > 0 && oathIdxElement[0].GetArrayLength() > 0
				? oathIdxElement[0][0].GetInt32()
				: 0;
			List<uint> list = new List<uint>();
			for (int num2 = 0; num2 < subArray.Length; num2++)
			{
				if (Tag(subArray[num2], "[oath info]"))
				{
					int num3 = Array.FindIndex(subArray, num2 + 1, (JsonElement t) => Tag(t, "[/oath info]"));
					if (num3 < 0)
					{
						throw new InvalidDataException("Unclosed oath node");
					}
					JsonElement jsonElement = PvfDocuments.Sections(JsonSerializer.SerializeToElement(subArray[num2..num3]));
					num2 = num3;
					if (jsonElement.GetProperty("[type]")[0][0].GetString() == "big")
					{
						list.Add(jsonElement.GetProperty("[index]")[0][0].GetUInt32());
					}
				}
			}
			if (list.Count == 0 || list.Any((uint v) => v == 0) || list.Distinct().Count() != list.Count)
			{
				throw new InvalidDataException("Invalid oath choices");
			}
			uint[] orderedChoices = list.Order().ToArray();
			uint[] itemIds = value[0].EnumerateArray().Select((JsonElement item) => item.GetUInt32()).ToArray();
			OathGroup group = new OathGroup(groupIndex, oathIndex, itemIds, orderedChoices);
			groups.Add(group);
			foreach (uint itemId in itemIds)
			{
				choices.Add(itemId, orderedChoices);
				groupByItem.Add(itemId, group);
			}
			static bool Tag(JsonElement t, string text)
			{
				if (t[0].GetInt32() == 3)
				{
					return t[1].GetString() == text;
				}
				return false;
			}
		}
		if (choices.Count == 0)
		{
			throw new InvalidDataException("No current oath choices");
		}
	}

	public bool Allows(uint item, uint choice)
	{
		if (choices.TryGetValue(item, out uint[]? value))
		{
			return value.Contains(choice);
		}
		return false;
	}

	public uint Default(uint item)
	{
		if (!choices.TryGetValue(item, out uint[]? value))
		{
			return 0u;
		}
		return value[0];
	}

	public IReadOnlyList<uint> Choices(uint item)
	{
		return choices.TryGetValue(item, out uint[]? value) ? value : Array.Empty<uint>();
	}

	public bool TryGetGroup(uint itemId, out int groupIndex, out IReadOnlyList<uint> groupItems)
	{
		if (groupByItem.TryGetValue(itemId, out OathGroup? group))
		{
			groupIndex = group.GroupIndex;
			groupItems = group.Items;
			return true;
		}
		groupIndex = -1;
		groupItems = Array.Empty<uint>();
		return false;
	}

	public bool TryGetGroup(uint itemId, out OathGroup? group)
	{
		return groupByItem.TryGetValue(itemId, out group);
	}

	public bool TryGetOathIndex(uint itemId, out int oathIndex)
	{
		if (groupByItem.TryGetValue(itemId, out OathGroup? group))
		{
			oathIndex = group.OathIndex;
			return true;
		}
		oathIndex = 0;
		return false;
	}

	public bool SameGroup(uint firstItemId, uint secondItemId)
	{
		return groupByItem.TryGetValue(firstItemId, out OathGroup? first)
			&& groupByItem.TryGetValue(secondItemId, out OathGroup? second)
			&& ReferenceEquals(first, second);
	}
}
