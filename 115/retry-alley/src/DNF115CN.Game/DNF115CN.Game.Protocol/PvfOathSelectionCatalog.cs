using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfOathSelectionCatalog
{
	public const string Path = "etc/115lvability2/oathsystemscript.cos";

	private readonly Dictionary<uint, uint[]> choices = new Dictionary<uint, uint[]>();

	public IReadOnlyCollection<uint> Items => choices.Keys;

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
			if (!PvfDocuments.Sections(JsonSerializer.SerializeToElement(subArray)).TryGetProperty("[item index]", out var value))
			{
				continue;
			}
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
			foreach (JsonElement item in value[0].EnumerateArray())
			{
				choices.Add(item.GetUInt32(), list.Order().ToArray());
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

	public uint[] Options(uint item) => choices.TryGetValue(item, out var nodes) ? nodes.ToArray() : Array.Empty<uint>();

	public bool Allows(uint item, uint choice)
	{
		if (choices.TryGetValue(item, out uint[] value))
		{
			return value.Contains(choice);
		}
		return false;
	}

	public uint Default(uint item)
	{
		if (!choices.TryGetValue(item, out uint[] value))
		{
			return 0u;
		}
		return value[0];
	}
}
