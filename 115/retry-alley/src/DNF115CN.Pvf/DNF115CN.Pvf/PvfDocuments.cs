using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DNF115CN.Pvf;

public sealed class PvfDocuments(PvfContentSource source)
{
	private readonly ConcurrentDictionary<string, IReadOnlyDictionary<int, string>> indexes = new ConcurrentDictionary<string, IReadOnlyDictionary<int, string>>();

	public PvfContentSource Source => source;

	// Only game consumers opt in. A normal PvfDocuments still exposes the raw list files.
	public static PvfDocuments ForGameplay(PvfContentSource source)
	{
		var documents = new PvfDocuments(source);
		if (source.Fingerprint == PvfCirculationSupplement.Fingerprint)
		{
			var dungeons = new Dictionary<int, string>(documents.Index("dungeon"));
			var maps = new Dictionary<int, string>(documents.Index("map"));
			PvfCirculationSupplement.Add(source, dungeons, maps);
			PvfAncientSupplement.Add(source, dungeons, maps);
			PvfEvildomSupplement.Add(source, dungeons, maps);
			documents.indexes["dungeon"] = dungeons;
			documents.indexes["map"] = maps;
		}
		return documents;
	}

	public static object Value(PvfToken token)
	{
		switch (token.Kind)
		{
		case 2:
			return token.Single;
		case 3:
		case 6:
		case 8:
		case 10:
			return token.Text;
		default:
			return token.Bits;
		}
	}

	public JsonElement Tokens(string path)
	{
		return JsonSerializer.SerializeToElement(from t in source.Read(path)
			select new object[2]
			{
				t.Kind,
				Value(t)
			});
	}

	public JsonElement Script(string path)
	{
		JsonElement jsonElement = Tokens(path);
		return JsonSerializer.SerializeToElement(new
		{
			path = path,
			tokens = jsonElement,
			tokenSha256 = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(jsonElement))),
			sha256 = source.ScriptSha256(path),
			fingerprint = source.Fingerprint
		});
	}

	public JsonElement Scripts(IEnumerable<string> paths)
	{
		return JsonSerializer.SerializeToElement(new
		{
			scripts = paths.Distinct().ToDictionary((string p) => p, Script)
		});
	}

	public IReadOnlyDictionary<int, string> Index(string kind)
	{
		return indexes.GetOrAdd(kind, (string k) => PvfTokens.List(source.Read("list/" + k + ".lst")));
	}

	public string Resolve(string kind, string relative)
	{
		relative = relative.Replace('\\', '/').Trim('/').ToLowerInvariant();
		return Encoding.UTF8.GetString(source.Derived("resolve-v1:" + kind + ":" + relative, delegate
		{
			if (source.Contains(relative))
			{
				return Encoding.UTF8.GetBytes(relative);
			}
			string text = ((kind == "quest") ? "n_quest" : kind) + "/" + relative;
			if (source.Contains(text))
			{
				return Encoding.UTF8.GetBytes(text);
			}
			throw new FileNotFoundException("PVF " + kind + " list references missing script " + relative);
		}, (byte[] bytes) => bytes.Length != 0));
	}

	public static JsonElement Sections(JsonElement tokens)
	{
		Dictionary<string, List<List<JsonElement>>> dictionary = new Dictionary<string, List<List<JsonElement>>>();
		List<JsonElement> list = null;
		foreach (JsonElement item in tokens.EnumerateArray())
		{
			if (item[0].GetInt32() == 3)
			{
				string text = item[1].GetString();
				list = null;
				if (!text.StartsWith("[/", StringComparison.Ordinal))
				{
					if (!dictionary.TryGetValue(text, out var value))
					{
						dictionary.Add(text, value = new List<List<JsonElement>>());
					}
					value.Add(list = new List<JsonElement>());
				}
			}
			else
			{
				list?.Add(item[1]);
			}
		}
		return JsonSerializer.SerializeToElement(dictionary);
	}
}
