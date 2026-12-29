using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfGriefCatalog
{
	public sealed record Reward(int Slot, int Item, int Weight, int Count);

	public sealed record Ticket(int Item, int Count, int Mode);

	public sealed record Floor(int Number, int Dungeon, int Map, int Level, int BasisLevel, int AntiEvil, Ticket[] Tickets, string RewardTable);

	public const string Path = "etc/towerofgrief.etc";

	public const string RewardsPath = "etc/itemdropinfo_togclearreward.etc";

	public int Level { get; }

	public int EnterableCount { get; }

	public int AccountEnterableMax { get; }

	public int? BasicEnterableCount { get; }

	public int[][] AdventureGroupAdd { get; }

	public FrozenDictionary<int, Floor> Floors { get; }

	public FrozenDictionary<string, Reward[]> Rewards { get; }

	public int[] Worlds { get; }

	public string[] SourcePaths { get; }

	public string Fingerprint { get; }

	public PvfGriefCatalog(Func<string, IReadOnlyList<PvfToken>> read, Func<string, int, string> resolve, IReadOnlyDictionary<int, string> registeredMaps, IReadOnlyDictionary<int, string> worlds, string pvfFingerprint)
	{
		SortedDictionary<string, IReadOnlyList<PvfToken>> sources = new SortedDictionary<string, IReadOnlyList<PvfToken>>(StringComparer.Ordinal);
		IReadOnlyList<PvfToken> tokens = Read("etc/towerofgrief.etc");
		IReadOnlyList<PvfToken> tokens2 = Read("etc/itemdropinfo_togclearreward.etc");
		Level = PvfSpecialFields.Integer(tokens, "min level");
		EnterableCount = PvfSpecialFields.Integer(tokens, "enterable count");
		AccountEnterableMax = PvfSpecialFields.Integer(tokens, "account enterable max count");
		BasicEnterableCount = PvfSpecialFields.OptionalInteger(tokens, "basic enterable count");
		AdventureGroupAdd = Rows(tokens, "adventure group add enterable count", 3);
		int[][] array = Rows(tokens, "each layer matching dungeon", 3);
		int num = PvfSpecialFields.Integer(tokens, "top layer");
		bool flag = num != 100 || !array.Select((int[] r) => r[0]).SequenceEqual(Enumerable.Range(1, num)) || array.Any((int[] r) => r[1] <= 0 || r[2] != -1);
		int key;
		if (!flag)
		{
			key = Level;
			flag = ((key <= 0 || key > 115) ? true : false);
		}
		if (flag || EnterableCount <= 0 || AccountEnterableMax <= 0 || AdventureGroupAdd.Any((int[] r) => r[0] <= 0 || r[1] < r[0] || r[2] <= 0))
		{
			throw Bad("floor/count rules");
		}
		Dictionary<int, int> dictionary = Rows(tokens, "each layer dungeon anti evil value", 2).ToDictionary((int[] r) => r[0], (int[] r) => r[1]);
		Dictionary<string, Reward[]> dictionary2 = new Dictionary<string, Reward[]>();
		int result = default(int);
		foreach (IReadOnlyList<PvfToken> item in PvfSpecialFields.Blocks(tokens2, "table"))
		{
			if (item.Count >= 5)
			{
				string text = item[0].Text;
				if (text != null && text.Length > 0 && (item.Count - 1) % 4 == 0)
				{
					List<Reward> list = new List<Reward>();
					foreach (PvfToken[] item2 in item.Skip(1).Chunk(4))
					{
						string text2 = item2[0].Text;
						flag = text2 == null || !text2.StartsWith("card ", StringComparison.Ordinal) || !int.TryParse(text2.AsSpan(5), out result);
						if (!flag)
						{
							bool flag2 = ((result < 1 || result > 10) ? true : false);
							flag = flag2;
						}
						if (flag || item2.Skip(1).Any((PvfToken t) => !t.IsInteger || t.Bits <= 0))
						{
							throw Bad("reward slot");
						}
						Read(resolve("stackable", item2[1].Bits));
						list.Add(new Reward(result, item2[1].Bits, item2[2].Bits, item2[3].Bits));
					}
					if ((from r in list
						group r by r.Slot).Any((IGrouping<int, Reward> g) => ((IEnumerable<Reward>)g).Sum((Func<Reward, long>)((Reward r) => r.Weight)) > 10000))
					{
						throw Bad("reward weights");
					}
					dictionary2.Add(text, list.ToArray());
					continue;
				}
			}
			throw Bad("reward table");
		}
		Rewards = dictionary2.ToFrozenDictionary(StringComparer.Ordinal);
		Dictionary<int, string> dictionary3 = new Dictionary<int, string>();
		IReadOnlyList<PvfToken> readOnlyList = PvfSpecialFields.Field(tokens, "each layer dungeon clear reward");
		if (readOnlyList.Count == 0 || readOnlyList.Count % 3 != 0)
		{
			throw Bad("reward ranges");
		}
		foreach (PvfToken[] item3 in readOnlyList.Chunk(3))
		{
			if (item3[0].IsInteger && item3[1].IsInteger && item3[0].Bits >= 1 && item3[1].Bits <= num && item3[1].Bits >= item3[0].Bits)
			{
				string text3 = item3[2].Text;
				if (text3 != null && dictionary2.ContainsKey(text3))
				{
					for (int num2 = item3[0].Bits; num2 <= item3[1].Bits; num2++)
					{
						dictionary3.Add(num2, text3);
					}
					continue;
				}
			}
			throw Bad("reward range");
		}
		Dictionary<int, int> dictionary4 = new Dictionary<int, int>();
		foreach (KeyValuePair<int, string> item4 in registeredMaps.Where<KeyValuePair<int, string>>((KeyValuePair<int, string> p) => p.Value.Replace('\\', '/').Contains("towerofgrief_", StringComparison.OrdinalIgnoreCase)))
		{
			item4.Deconstruct(out key, out var _);
			int num3 = key;
			IReadOnlyList<PvfToken> tokens3 = Read(resolve("map", num3));
			int[] dungeon = PvfSpecialFields.Integers(tokens3, "dungeon");
			if (dungeon.Length != 1 || !array.Any((int[] r) => r[1] == dungeon[0]))
			{
				throw Bad("reverse map binding");
			}
			dictionary4.Add(dungeon[0], num3);
		}
		Dictionary<int, Floor> dictionary5 = new Dictionary<int, Floor>();
		int[][] array2 = array;
		foreach (int[] obj in array2)
		{
			int num4 = obj[0];
			int num5 = obj[1];
			IReadOnlyList<PvfToken> readOnlyList2 = Read(resolve("dungeon", num5));
			if (!dictionary4.TryGetValue(num5, out var value2) || !dictionary.TryGetValue(num4, out var value3) || !dictionary3.TryGetValue(num4, out var value4) || !readOnlyList2.Any((PvfToken t) => t.Kind == 3 && t.Label == "tower of grief") || !readOnlyList2.Any((PvfToken t) => t.Kind == 3 && t.Label == "no fatigue") || PvfSpecialFields.Integer(readOnlyList2, "limit party count") != 1 || PvfSpecialFields.Integer(readOnlyList2, "coin limit") != 0 || !PvfSpecialFields.Integers(readOnlyList2, "size").SequenceEqual(new int[2] { 1, 1 }) || PvfSpecialFields.Text(readOnlyList2, "greed") != "BB" || !PvfSpecialFields.Integers(readOnlyList2, "start map").SequenceEqual(new int[2] { 0, 0 }) || !PvfSpecialFields.Integers(readOnlyList2, "boss map").SequenceEqual(new int[2] { 0, 0 }))
			{
				throw Bad("registered floor");
			}
			Ticket[] array3 = (from r in Rows(readOnlyList2, "required item", 3)
				select new Ticket(r[0], r[1], r[2])).ToArray();
			Ticket[] array4 = array3;
			foreach (Ticket ticket in array4)
			{
				Read(resolve("stackable", ticket.Item));
			}
			dictionary5.Add(num4, new Floor(num4, num5, value2, PvfSpecialFields.Integer(readOnlyList2, "minimum required level"), PvfSpecialFields.Integer(readOnlyList2, "basis level"), value3, array3, value4));
		}
		if (dictionary5.Count != num || dictionary4.Count != num || dictionary3.Count != num)
		{
			throw Bad("incomplete floors");
		}
		Floors = dictionary5.ToFrozenDictionary();
		HashSet<int> ids = dictionary5.Values.Select((Floor f) => f.Dungeon).ToHashSet();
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
			if (!sources.TryGetValue(path, out IReadOnlyList<PvfToken> value5))
			{
				return sources[path] = read(path);
			}
			return value5;
		}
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
		return new InvalidDataException("Invalid current Grief " + field);
	}
}
