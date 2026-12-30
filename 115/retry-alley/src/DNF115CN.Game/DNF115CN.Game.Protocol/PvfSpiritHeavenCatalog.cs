using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfSpiritHeavenCatalog
{
	public sealed record Cell(int X, int Y, int Map, int Doors);

	public sealed record Reward(int Item, int Count, int Weight);

	public const string Path = "etc/dungeonetc/bossrushdungeoninfo.etc";

	public const string DungeonPath = "dungeon/boss_rush/boss_rush.dgn";

	public int Dungeon { get; }

	public int Level { get; }

	public int BasisLevel { get; }

	public int Seconds { get; }

	public int BossCount { get; }

	public int NamedCount { get; }

	public int[] Monsters { get; }

	public int[] SoulPoints { get; }

	public int[] RankThresholds { get; }

	public int[] PassiveNormal { get; }

	public int[] PassiveHard { get; }

	public Cell[] Cells { get; }

	public int[] Start { get; }

	public int[] Boss { get; }

	public int[] Difficulties { get; }

	public int[] Worlds { get; }

	public FrozenDictionary<int, Reward[]> NormalRewards { get; }

	public FrozenDictionary<int, Reward[]> HardRewards { get; }

	public string[] SourcePaths { get; }

	public string Fingerprint { get; }

	public PvfSpiritHeavenCatalog(Func<string, IReadOnlyList<PvfToken>> read, Func<string, int, string> resolve, IReadOnlyDictionary<int, string> dungeons, IReadOnlyDictionary<int, string> worlds, string pvfFingerprint)
	{
		PvfSpiritHeavenCatalog pvfSpiritHeavenCatalog = this;
		SortedDictionary<string, IReadOnlyList<PvfToken>> sources = new SortedDictionary<string, IReadOnlyList<PvfToken>>(StringComparer.Ordinal);
		Dungeon = dungeons.Single<KeyValuePair<int, string>>((KeyValuePair<int, string> p) => p.Value.Replace('\\', '/').Equals("dungeon/boss_rush/boss_rush.dgn", StringComparison.OrdinalIgnoreCase)).Key;
		IReadOnlyList<PvfToken> rules = Read("etc/dungeonetc/bossrushdungeoninfo.etc");
		IReadOnlyList<PvfToken> dgn = Read(resolve("dungeon", Dungeon));
		if (PvfSpecialFields.Text(dgn, "dungeon type") != "boss rush dungeon" || PvfSpecialFields.Integer(dgn, "limit party count") != 1 || !new string[3] { "no fatigue", "disable exp", "disable drop item" }.All((string k) => dgn.Any((PvfToken t) => t.Kind == 3 && t.Label == k)))
		{
			throw Bad("mode policy");
		}
		Level = PvfSpecialFields.Integer(dgn, "minimum required level");
		BasisLevel = PvfSpecialFields.Integer(dgn, "basis level");
		int[] array = PvfSpecialFields.Integers(dgn, "dungeon timeout");
		bool flag = array.Length != 2 || array[0] <= 0 || array[1] != 1;
		if (!flag)
		{
			int level = Level;
			flag = ((level < 1 || level > 255) ? true : false);
		}
		bool flag2 = flag;
		if (!flag2)
		{
			int level = BasisLevel;
			flag2 = ((level < 1 || level > 255) ? true : false);
		}
		if (flag2)
		{
			throw Bad("level/time");
		}
		Seconds = array[0];
		Difficulties = (from v in PvfSpecialFields.Integers(dgn, "difficulty level").Select((int v, int i) => (v: v, i: i))
			where v.v != 0
			select v.i).ToArray();
		if (!Difficulties.SequenceEqual(new int[2] { 0, 1 }))
		{
			throw Bad("reward difficulty binding");
		}
		Monsters = PvfSpecialFields.Integers(rules, "boss list");
		BossCount = PvfSpecialFields.Integer(rules, "boss type count");
		NamedCount = PvfSpecialFields.Integer(rules, "named type count");
		SoulPoints = PvfSpecialFields.Integers(rules, "soul point");
		RankThresholds = PvfSpecialFields.Integers(rules, "rank info");
		PassiveNormal = PvfSpecialFields.Integers(rules, "passive list");
		PassiveHard = PvfSpecialFields.Integers(rules, "passive list hard");
		if (Monsters.Length != 24 || Monsters.Distinct().Count() != 24 || Monsters.Any((int m) => m <= 1) || BossCount < 0 || NamedCount < 0 || BossCount + NamedCount > Monsters.Length || SoulPoints.Length != 3 || SoulPoints.Any((int n) => n <= 0) || RankThresholds.Length != 4 || RankThresholds.Any((int n) => n <= 0) || !RankThresholds.SequenceEqual(RankThresholds.Distinct().Order()) || PassiveNormal.Length != 2 || PassiveHard.Length != 2)
		{
			throw Bad("encounter/score");
		}
		int[] monsters = Monsters;
		foreach (int arg in monsters)
		{
			Read(resolve("monster", arg));
		}
		foreach (int item in PassiveNormal.Concat(PassiveHard).Distinct())
		{
			Read(resolve("passiveobject", item));
		}
		int[] array2 = PvfSpecialFields.Integers(dgn, "size");
		Start = PvfSpecialFields.Integers(dgn, "start map");
		Boss = PvfSpecialFields.Integers(dgn, "boss map");
		string[] array3 = (from l in PvfSpecialFields.Text(dgn, "greed").Split('\n')
			where !string.IsNullOrWhiteSpace(l)
			select l.Trim()).ToArray();
		if (!array2.SequenceEqual(new int[2] { 5, 5 }) || Start.Length != 2 || Boss.Length != 2 || array3.Length != 5 || array3.Any((string l) => l.Length != 10 || l.Any((char c) => (c < 'A' || c > 'P') ? true : false)))
		{
			throw Bad("grid");
		}
		IReadOnlyList<PvfToken> readOnlyList = PvfSpecialFields.Field(dgn, "map specification");
		List<Cell> list = new List<Cell>();
		if (readOnlyList.Count != 100)
		{
			throw Bad("map count");
		}
		foreach (PvfToken[] item2 in readOnlyList.Chunk(4))
		{
			if (item2[0].Text != "map" || item2.Skip(1).Any((PvfToken t) => !t.IsInteger))
			{
				throw Bad("map row");
			}
			int bits = item2[1].Bits;
			int bits2 = item2[2].Bits;
			int bits3 = item2[3].Bits;
			flag2 = ((bits < 0 || bits > 4) ? true : false);
			flag = flag2;
			if (!flag)
			{
				bool flag3 = ((bits2 < 0 || bits2 > 4) ? true : false);
				flag = flag3;
			}
			if (flag || bits3 <= 0 || array3[bits2][2 * bits] != array3[bits2][2 * bits + 1])
			{
				throw Bad("map coordinate");
			}
			Read(resolve("map", bits3));
			list.Add(new Cell(bits, bits2, bits3, array3[bits2][bits * 2] - 65));
		}
		Cells = list.ToArray();
		if (Cells.Select((Cell c) => (X: c.X, Y: c.Y)).Distinct().Count() != 25 || Cells.Select((Cell c) => c.Map).Distinct().Count() != 25 || !Cells.Any((Cell c) => c.X == pvfSpiritHeavenCatalog.Start[0] && c.Y == pvfSpiritHeavenCatalog.Start[1]) || Cells.Any((Cell c) => c.X == pvfSpiritHeavenCatalog.Boss[0] && c.Y == pvfSpiritHeavenCatalog.Boss[1]))
		{
			throw Bad("start/off-grid boss");
		}
		NormalRewards = Rewards("rank reward");
		HardRewards = Rewards("rank reward hard");
		foreach (int item3 in (from r in NormalRewards.Values.Concat<Reward[]>(HardRewards.Values).SelectMany((Reward[] r) => r)
			select r.Item).Distinct())
		{
			Read(resolve("stackable", item3));
		}
		Worlds = (from p in worlds
			where PvfSpecialFields.Integers(read(p.Value), "dungeon").Contains(pvfSpiritHeavenCatalog.Dungeon)
			select p.Key).Order().ToArray();
		if (Worlds.Length == 0)
		{
			throw Bad("world registration");
		}
		monsters = Worlds;
		foreach (int key in monsters)
		{
			Read(worlds[key]);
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
			if (!sources.TryGetValue(path, out IReadOnlyList<PvfToken> value))
			{
				return sources[path] = read(path);
			}
			return value;
		}
		FrozenDictionary<int, Reward[]> Rewards(string name)
		{
			int[] array4 = PvfSpecialFields.Integers(rules, name);
			if (array4.Length == 0 || array4.Length % 4 != 0)
			{
				throw Bad("reward rows");
			}
			FrozenDictionary<int, Reward[]> frozenDictionary = (from r in array4.Chunk(4)
				group r by r[0]).ToFrozenDictionary((IGrouping<int, int[]> g) => g.Key, (IGrouping<int, int[]> g) => g.Select((int[] r) => new Reward(r[1], r[2], r[3])).ToArray());
			if (!frozenDictionary.Keys.Order().SequenceEqual(Enumerable.Range(1, pvfSpiritHeavenCatalog.RankThresholds.Length)) || frozenDictionary.Values.Any((Reward[] pool) => pool.Any((Reward r) => r.Item <= 0 || r.Count <= 0 || r.Weight <= 0) || ((IEnumerable<Reward>)pool).Sum((Func<Reward, long>)((Reward r) => r.Weight)) != 10000))
			{
				throw Bad("reward rank/weights");
			}
			return frozenDictionary;
		}
	}

	public int Rank(int score)
	{
		if (score < 0)
		{
			throw new ArgumentOutOfRangeException("score");
		}
		return RankThresholds.Count((int t) => score >= t);
	}

	private static InvalidDataException Bad(string reason)
	{
		return new InvalidDataException("Invalid current Spirit Heaven " + reason);
	}
}
