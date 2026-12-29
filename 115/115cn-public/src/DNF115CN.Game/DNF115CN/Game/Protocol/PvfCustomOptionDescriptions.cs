using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public static class PvfCustomOptionDescriptions
{
	private static readonly ConcurrentDictionary<string, Lazy<IReadOnlyDictionary<int, string>>> Cache = new ConcurrentDictionary<string, Lazy<IReadOnlyDictionary<int, string>>>();

	public static string Label(ushort id)
	{
		PvfGameContent content = PvfGameContent.Current;
		if (content == null)
		{
			return id.ToString();
		}
		return Cache.GetOrAdd(content.Source.Fingerprint, (string _) => new Lazy<IReadOnlyDictionary<int, string>>(() => Read(content))).Value.GetValueOrDefault(id, id.ToString());
	}

	private static IReadOnlyDictionary<int, string> Read(PvfGameContent content)
	{
		Dictionary<int, string> dictionary = new Dictionary<int, string>();
		PvfStringTable pvfStringTable = new PvfStringTable(content.Documents);
		foreach (KeyValuePair<int, string> item in PvfTokens.List(content.Source.Read("etc/newrandomoption/newrandomoption.lst")))
		{
			item.Deconstruct(out var i, out var value);
			int key = i;
			string text = value.Replace('\\', '/').ToLowerInvariant();
			if (!content.Source.Contains(text))
			{
				text = "etc/newrandomoption/" + text;
			}
			if (!content.Source.Contains(text))
			{
				continue;
			}
			JsonElement jsonElement = PvfDocuments.Sections(content.Documents.Tokens(text));
			string[] array = new string[2] { "[basic explain]", "[detail explain]" };
			for (i = 0; i < array.Length; i++)
			{
				string propertyName = array[i];
				if (jsonElement.TryGetProperty(propertyName, out var value2))
				{
					string text2 = string.Join("\n", from jsonElement2 in value2.EnumerateArray().SelectMany((JsonElement row) => row.EnumerateArray())
						where jsonElement2.ValueKind == JsonValueKind.String
						select jsonElement2.GetString());
					if (!string.IsNullOrWhiteSpace(text2))
					{
						dictionary[key] = pvfStringTable.Expand(text2).Replace("\\n", "\n").Replace("%%", "%");
						break;
					}
				}
			}
		}
		return dictionary;
	}
}
