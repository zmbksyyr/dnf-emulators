using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfDungeonPotionCatalog
{
	public string Fingerprint { get; }

	public FrozenSet<uint> Items { get; }

	public FrozenSet<uint> ExcludedRecoveryItems { get; }

	public FrozenDictionary<int, int> Dungeons { get; }

	public FrozenDictionary<int, int> Raids { get; }

	public PvfDungeonPotionCatalog(IReadOnlyList<PvfToken> source)
	{
		Fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(source))).ToLowerInvariant();
		Items = ItemsOf(Values("potion list"));
		ExcludedRecoveryItems = ItemsOf(Values("exclude recovery potion list", optional: true));
		Dungeons = Limits(Values("dungeon list"));
		Raids = Limits(Values("raid list", optional: true));
		static FrozenSet<uint> ItemsOf(int[] rows)
		{
			if (rows.Any((int i) => i <= 0))
			{
				throw new InvalidDataException("Invalid limited potion identity");
			}
			return rows.Select((int i) => checked((uint)i)).ToFrozenSet();
		}
		static FrozenDictionary<int, int> Limits(int[] rows)
		{
			if (rows.Length % 2 != 0)
			{
				throw new InvalidDataException("Truncated potion limit table");
			}
			Dictionary<int, int> dictionary = new Dictionary<int, int>();
			foreach (int[] item in rows.Chunk(2))
			{
				if (item[0] <= 0 || item[1] < 0 || (dictionary.TryGetValue(item[0], out var value) && value != item[1]))
				{
					throw new InvalidDataException("Invalid or conflicting potion limit");
				}
				dictionary[item[0]] = item[1];
			}
			return dictionary.ToFrozenDictionary();
		}
		int[] Values(string label, bool optional = false)
		{
			PvfSection[] array = (from s in PvfTokens.Sections(source, quotedLabels: false)
				where s.Name == label && s.Values.Count != 0
				select s).ToArray();
			if ((array.Length == 0) & optional)
			{
				return Array.Empty<int>();
			}
			if (array.Length != 1 || array[0].Values.Any((PvfToken t) => !t.IsInteger))
			{
				throw new InvalidDataException("Invalid potion catalog [" + label + "]");
			}
			return array[0].Values.Select((PvfToken t) => t.Bits).ToArray();
		}
	}

	public int Limit(int dungeon)
	{
		if (!Dungeons.TryGetValue(dungeon, out var value))
		{
			throw new InvalidDataException($"Missing current potion limit for dungeon {dungeon}");
		}
		return value;
	}
}
