using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfDazzlementCatalog
{
	public sealed record Reward(int Item, int Weight, int Count);

	public sealed record Pool(int Count, Reward[] Items);

	public sealed record Variant(int Dungeon, int Type, int Weight, int Level, int BasisLevel, int[] Maps);

	public const string Path = "etc/towerofdazzlement.etc";

	public int MaxLayer { get; }

	public int BaseDungeon { get; }

	public int Material { get; }

	public int KeyItem { get; }

	public int[][] MaterialCounts { get; }

	public int[][] Slots { get; }

	public FrozenDictionary<int, Pool> Pools { get; }

	public FrozenDictionary<int, int> EquipmentRarities { get; }

	public FrozenDictionary<int, Variant> Variants { get; }

	public int[] Worlds { get; }

	public string[] SourcePaths { get; }

	public string Fingerprint { get; }

	public PvfDazzlementCatalog(Func<string, IReadOnlyList<PvfToken>> read, Func<string, int, string> resolve, IReadOnlyDictionary<int, string> registeredMaps, IReadOnlyDictionary<int, string> worlds, Func<int, string> itemPath, string pvfFingerprint)
	{
		PvfDazzlementCatalog pvfDazzlementCatalog = this;
		SortedDictionary<string, IReadOnlyList<PvfToken>> sources = new SortedDictionary<string, IReadOnlyList<PvfToken>>(StringComparer.Ordinal);
		IReadOnlyList<PvfToken> tokens = Read("etc/towerofdazzlement.etc");
		MaxLayer = PvfSpecialFields.Integer(tokens, "max layer");
		BaseDungeon = PvfSpecialFields.Integer(tokens, "base layer dungeon index");
		Material = PvfSpecialFields.Integer(tokens, "basic reward item index");
		KeyItem = PvfSpecialFields.Integer(tokens, "open slot key item index");
		Slots = Rows(tokens, "open reward slot", 2);
		MaterialCounts = Rows(tokens, "basic reward drop count", 2);
		if (MaxLayer != 7 || BaseDungeon <= 0 || Material <= 0 || KeyItem <= 0 || Material == KeyItem || !Slots.Select((int[] r) => r[1]).SequenceEqual(new int[3] { 1, 2, 3 }) || !Slots.Select((int[] r) => r[0]).SequenceEqual(Slots.Select((int[] r) => r[0]).Distinct().Order()) || Slots.Any((int[] r) => r[0] < 1 || r[0] > pvfDazzlementCatalog.MaxLayer) || MaterialCounts.Any((int[] r) => r.Any((int n) => n <= 0)))
		{
			throw Bad("weekly rules");
		}
		Read(itemPath(Material));
		Read(itemPath(KeyItem));
		Dictionary<int, Pool> pools = new Dictionary<int, Pool>();
		Dictionary<int, int> dictionary = new Dictionary<int, int>();
		int key;
		foreach (IReadOnlyList<PvfToken> item in PvfSpecialFields.Blocks(tokens, "drop list"))
		{
			bool flag = item.Count < 5 || (item.Count - 2) % 3 != 0 || item.Any((PvfToken t) => !t.IsInteger) || item[0].Bits < 0;
			if (!flag)
			{
				key = item[1].Bits;
				bool flag2 = ((key < 1 || key > 3) ? true : false);
				flag = flag2;
			}
			if (flag)
			{
				throw Bad("drop list");
			}
			Reward[] array = (from r in item.Skip(2).Chunk(3)
				select new Reward(r[0].Bits, r[1].Bits, r[2].Bits)).ToArray();
			if (array.Any((Reward r) => r.Item <= 0 || r.Weight <= 0 || r.Count <= 0) || ((IEnumerable<Reward>)array).Sum((Func<Reward, long>)((Reward r) => r.Weight)) > int.MaxValue)
			{
				throw Bad("reward weights");
			}
			Reward[] array2 = array;
			for (key = 0; key < array2.Length; key++)
			{
				Reward reward = array2[key];
				string text = itemPath(reward.Item);
				IReadOnlyList<PvfToken> tokens2 = Read(text);
				if (text.Replace('\\', '/').StartsWith("equipment/", StringComparison.OrdinalIgnoreCase))
				{
					dictionary[reward.Item] = PvfSpecialFields.Integer(tokens2, "rarity");
				}
			}
			pools.Add(item[0].Bits, new Pool(item[1].Bits, array));
		}
		Pools = pools.ToFrozenDictionary();
		EquipmentRarities = dictionary.ToFrozenDictionary();
		int[][] array3 = Rows(tokens, "dungeon list", 3);
		if (array3.Any((int[] r) => r[0] <= 0 || r[2] <= 0 || !pools.ContainsKey(r[1])) || ((IEnumerable<int[]>)array3).Sum((Func<int[], long>)((int[] r) => r[2])) > int.MaxValue)
		{
			throw Bad("dungeon weights");
		}
		HashSet<int> ids = array3.Select((int[] r) => r[0]).ToHashSet();
		Dictionary<int, List<(int, string)>> dictionary2 = new Dictionary<int, List<(int, string)>>();
		foreach (KeyValuePair<int, string> item2 in registeredMaps.Where<KeyValuePair<int, string>>((KeyValuePair<int, string> p) => p.Value.Replace('\\', '/').Contains("towerofdazzlement/", StringComparison.OrdinalIgnoreCase)))
		{
			item2.Deconstruct(out key, out var _);
			int num = key;
			IReadOnlyList<PvfToken> tokens3 = Read(resolve("map", num));
			int[] array4 = PvfSpecialFields.Integers(tokens3, "dungeon");
			if (array4.Length != 1 || !ids.Contains(array4[0]))
			{
				throw Bad("reverse map binding");
			}
			if (!dictionary2.TryGetValue(array4[0], out var value2))
			{
				dictionary2.Add(array4[0], value2 = new List<(int, string)>());
			}
			value2.Add((num, PvfSpecialFields.Text(tokens3, "greed")));
		}
		Dictionary<int, Variant> dictionary3 = new Dictionary<int, Variant>();
		int[][] array5 = array3;
		key = 0;
		while (key < array5.Length)
		{
			int[] array6 = array5[key];
			IReadOnlyList<PvfToken> readOnlyList = Read(resolve("dungeon", array6[0]));
			int[] array7 = PvfSpecialFields.Integers(readOnlyList, "size");
			bool flag = !dictionary2.TryGetValue(array6[0], out var value3);
			bool flag2;
			if (!flag)
			{
				if (array7 != null && array7.Length == 2)
				{
					int num2 = array7[0];
					if ((uint)(num2 - 1) <= 1u && array7[1] == 1)
					{
						flag2 = true;
						goto IL_062d;
					}
				}
				flag2 = false;
				goto IL_062d;
			}
			goto IL_0634;
			IL_0634:
			if (flag || value3.Count != array7[0] || PvfSpecialFields.Text(readOnlyList, "dungeon type") != "tower of dazzlement" || !readOnlyList.Any((PvfToken t) => t.Kind == 3 && t.Label == "no fatigue") || PvfSpecialFields.Integer(readOnlyList, "limit party count") != 1 || PvfSpecialFields.Integer(readOnlyList, "enter without fatigue") != 1 || !PvfSpecialFields.Integers(readOnlyList, "start map").SequenceEqual(new int[2] { 0, 0 }) || !PvfSpecialFields.Integers(readOnlyList, "boss map").SequenceEqual(new int[2]
			{
				array7[0] - 1,
				0
			}) || PvfSpecialFields.Text(readOnlyList, "greed") != ((array7[0] == 1) ? "BB" : "BBEE"))
			{
				throw Bad("registered maze");
			}
			int[] maps = ((array7[0] == 1) ? new int[1] { value3.Single<(int, string)>(((int Id, string Grid) r) => r.Grid == "BB BB").Item1 } : new int[2]
			{
				value3.Single<(int, string)>(((int Id, string Grid) r) => r.Grid == "BB BB").Item1,
				value3.Single<(int, string)>(((int Id, string Grid) r) => r.Grid == "EE EE").Item1
			});
			// 段校验通过：该副本的 PVF [dungeon type] 就是 tower of dazzlement，登记给塔类额度旁路。
			Cn115TowerEntryAllowance.Register(array6[0], PvfSpecialFields.Text(readOnlyList, "dungeon type"));
			dictionary3.Add(array6[0], new Variant(array6[0], array6[1], array6[2], PvfSpecialFields.Integer(readOnlyList, "minimum required level"), PvfSpecialFields.Integer(readOnlyList, "basis level"), maps));
			key++;
			continue;
			IL_062d:
			flag = !flag2;
			goto IL_0634;
		}
		if (!dictionary3.ContainsKey(BaseDungeon) || dictionary3.Values.Any((Variant v) => v.Level <= 0 || v.BasisLevel <= 0))
		{
			throw Bad("base dungeon");
		}
		Variants = dictionary3.ToFrozenDictionary();
		Worlds = (from p in worlds
			where PvfSpecialFields.Integers(read(p.Value), "dungeon").Any(ids.Contains)
			select p.Key).Order().ToArray();
		if (Worlds.Length == 0)
		{
			throw Bad("world registration");
		}
		int[] worlds2 = Worlds;
		foreach (int key2 in worlds2)
		{
			Read(worlds[key2]);
		}
		if (pvfFingerprint.Length != 64 || !pvfFingerprint.All(Uri.IsHexDigit))
		{
			throw Bad("PVF fingerprint");
		}
		SourcePaths = sources.Keys.ToArray();
		Fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
		{
			pvfFingerprint = pvfFingerprint,
			sources = Enumerable.Select(sources, (KeyValuePair<string, IReadOnlyList<PvfToken>> p) => new
			{
				path = p.Key,
				tokens = p.Value.Select((PvfToken t) => new { t.Kind, t.Bits, t.Text })
			})
		}))).ToLowerInvariant();
		IReadOnlyList<PvfToken> Read(string path)
		{
			if (!sources.TryGetValue(path, out IReadOnlyList<PvfToken> value4))
			{
				return sources[path] = read(path);
			}
			return value4;
		}
	}

	public int OpenSlots(int cleared)
	{
		return (from r in Slots
			where r[0] <= cleared
			select r[1]).DefaultIfEmpty().Max();
	}

	private static int[][] Rows(IReadOnlyList<PvfToken> tokens, string field, int size)
	{
		int[] array = PvfSpecialFields.Integers(tokens, field);
		if (array.Length == 0 || array.Length % size != 0)
		{
			throw Bad(field);
		}
		return array.Chunk(size).ToArray();
	}

	private static InvalidDataException Bad(string field)
	{
		return new InvalidDataException("Invalid current Dazzlement " + field);
	}
}
