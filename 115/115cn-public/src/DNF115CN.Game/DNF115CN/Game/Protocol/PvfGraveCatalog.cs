using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfGraveCatalog
{
	public sealed record Cell(int X, int Y, int Map, int Doors);

	public sealed record Reward(int Item, int Weight, int Count);

	public sealed record Upgrade(int Floor, float Hp, float Physical, float Magical, float AttackSpeed, float MoveSpeed);

	public const string Path = "etc/dungeonetc/towerofgravedungeoninfo.etc";

	public int Dungeon { get; }

	public int Level { get; }

	public int BasisLevel { get; }

	public int Difficulty { get; }

	public int MaxStage { get; }

	public int Seconds { get; }

	public int StartStageBalance { get; }

	public int Coin { get; }

	public int CoinLimit { get; }

	public int[] Monsters { get; }

	public byte[] Ranks { get; }

	public int BonusMonster { get; }

	public int BonusProbability { get; }

	public int BonusChances { get; }

	public int BonusItemProbability { get; }

	public int[] BonusItems { get; }

	public Reward[] BonusCoins { get; }

	public Cell[] Cells { get; }

	public Upgrade[] Upgrades { get; }

	public FrozenDictionary<int, Reward[]> FloorCoins { get; }

	public FrozenDictionary<int, Reward[]> RankCoins { get; }

	public int[] Worlds { get; }

	public int EntrancePassive { get; }

	public string[] SourcePaths { get; }

	public string Fingerprint { get; }

	public PvfGraveCatalog(Func<string, IReadOnlyList<PvfToken>> read, Func<string, int, string> resolve, IReadOnlyDictionary<int, string> worlds, string pvfFingerprint)
	{
		PvfGraveCatalog pvfGraveCatalog = this;
		SortedDictionary<string, IReadOnlyList<PvfToken>> sources = new SortedDictionary<string, IReadOnlyList<PvfToken>>(StringComparer.Ordinal);
		IReadOnlyList<PvfToken> rules = Read("etc/dungeonetc/towerofgravedungeoninfo.etc");
		Dungeon = PvfSpecialFields.Integer(rules, "dungeon index");
		IReadOnlyList<PvfToken> dgn = Read(resolve("dungeon", Dungeon));
		Level = PvfSpecialFields.Integer(dgn, "minimum required level");
		BasisLevel = PvfSpecialFields.Integer(dgn, "basis level");
		Difficulty = PvfSpecialFields.Integer(dgn, "designate dungeon difficulty");
		bool flag = PvfSpecialFields.Text(dgn, "dungeon type") != "tower of grave" || PvfSpecialFields.Integer(dgn, "limit party count") != 1 || PvfSpecialFields.Integer(dgn, "coin limit") != 0 || !new string[2] { "no fatigue", "disable drop item" }.All((string k) => dgn.Any((PvfToken t) => t.Kind == 3 && t.Label == k));
		int level;
		if (!flag)
		{
			level = Level;
			flag = ((level < 1 || level > 255) ? true : false);
		}
		bool flag2 = flag;
		if (!flag2)
		{
			level = BasisLevel;
			flag2 = ((level < 1 || level > 255) ? true : false);
		}
		bool flag3 = flag2;
		if (!flag3)
		{
			level = Difficulty;
			flag3 = ((level < 0 || level > 4) ? true : false);
		}
		if (flag3)
		{
			throw Bad("mode policy");
		}
		MaxStage = PvfSpecialFields.Integer(rules, "max stage");
		Seconds = PvfSpecialFields.Integer(rules, "stage time");
		StartStageBalance = PvfSpecialFields.Integer(rules, "start stage balance value");
		Monsters = PvfSpecialFields.Integers(rules, "monster list");
		BonusMonster = PvfSpecialFields.Integer(rules, "bonus monster index");
		BonusProbability = PvfSpecialFields.Integer(rules, "bonus stage probability");
		BonusChances = PvfSpecialFields.Integer(rules, "bonus stage chance");
		IReadOnlyList<PvfToken> readOnlyList = PvfSpecialFields.Field(rules, "monster type by stage");
		flag3 = MaxStage != 100 || Seconds <= 0 || StartStageBalance <= 0 || StartStageBalance > MaxStage || Monsters.Length == 0 || Monsters.Any((int m) => m <= 1) || Monsters.Distinct().Count() != Monsters.Length || BonusMonster <= 1 || BonusProbability < 0;
		if (!flag3)
		{
			level = BonusChances;
			flag3 = ((level < 0 || level > 100) ? true : false);
		}
		if (flag3 || readOnlyList.Count == 0 || readOnlyList.Count % 2 != 0)
		{
			throw Bad("floor/monster rules");
		}
		Ranks = readOnlyList.Chunk(2).Select((PvfToken[] r, int i) =>
		{
			if (r[0].IsInteger && r[0].Bits == i + 1)
			{
				return r[1].Text switch
				{
					"normal" => (byte)0, 
					"named" => (byte)2, 
					"boss" => (byte)3, 
					_ => throw Bad("rank"), 
				};
			}
			throw Bad("rank cycle");
		}).ToArray();
		foreach (int item in Monsters.Append(BonusMonster))
		{
			Read(resolve("monster", item));
		}
		IReadOnlyList<PvfToken> readOnlyList2 = PvfSpecialFields.Field(rules, "floor monster upgrade rate");
		if (readOnlyList2.Count != MaxStage * 6)
		{
			throw Bad("upgrade count");
		}
		Upgrades = readOnlyList2.Chunk(6).Select((PvfToken[] r, int i) =>
		{
			if (!r[0].IsInteger || r[0].Bits != i || r.Skip(1).Any((PvfToken t) => t.Kind != 2 || !float.IsFinite(t.Single) || t.Single < 0f))
			{
				throw Bad("upgrade row");
			}
			return new Upgrade(i, r[1].Single, r[2].Single, r[3].Single, r[4].Single, r[5].Single);
		}).ToArray();
		int[] array = PvfSpecialFields.Integers(dgn, "size");
		int[] array2 = PvfSpecialFields.Integers(dgn, "start map");
		int[] array3 = PvfSpecialFields.Integers(dgn, "boss map");
		string[] grid = (from s in PvfSpecialFields.Text(dgn, "greed").Split('\n')
			select s.Trim() into s
			where s.Length > 0
			select s).ToArray();
		IReadOnlyList<PvfToken> readOnlyList3 = PvfSpecialFields.Field(dgn, "map specification");
		if (!array.SequenceEqual(new int[2] { 1, 12 }) || !array2.SequenceEqual(new int[2] { 0, 11 }) || !array3.SequenceEqual(new int[2] { 0, 0 }) || readOnlyList3.Count != 48 || grid.Length != 12 || grid.Any((string s) =>
		{
			bool flag4 = s.Length != 2 || s[0] != s[1];
			if (!flag4)
			{
				char c = s[0];
				bool flag5 = ((c < 'A' || c > 'P') ? true : false);
				flag4 = flag5;
			}
			return flag4;
		}))
		{
			throw Bad("maze");
		}
		Cells = (from c in readOnlyList3.Chunk(4).Select((PvfToken[] r) =>
			{
				bool flag4 = r.Skip(1).Any((PvfToken t) => !t.IsInteger) || r[1].Bits != 0;
				if (!flag4)
				{
					int bits = r[2].Bits;
					bool flag5 = ((bits < 0 || bits > 11) ? true : false);
					flag4 = flag5;
				}
				if (flag4 || r[3].Bits <= 0 || r[0].Text != ((r[2].Bits == 0) ? "boss" : "map"))
				{
					throw Bad("map row");
				}
				Read(resolve("map", r[3].Bits));
				return new Cell(0, r[2].Bits, r[3].Bits, grid[r[2].Bits][0] - 65);
			})
			orderby c.Y
			select c).ToArray();
		if (!Cells.Select((Cell c) => c.Y).SequenceEqual(Enumerable.Range(0, 12)) || Cells.Select((Cell c) => c.Map).Distinct().Count() != 12)
		{
			throw Bad("map completeness");
		}
		IReadOnlyList<PvfToken> tokens = Read(resolve("quest", 12476));
		int[] array4 = PvfSpecialFields.Integers(tokens, "int data");
		if (PvfSpecialFields.Text(tokens, "type") != "[hunt enemy]" || !array4.SequenceEqual(new int[5] { -1, -1, 109079575, 3, 1 }) || !PvfSpecialFields.Integers(tokens, "dungeon info").SequenceEqual(new int[2] { Dungeon, -1 }))
		{
			throw Bad("entrance quest");
		}
		EntrancePassive = array4[2];
		if (PvfSpecialFields.Text(Read(resolve("passiveobject", EntrancePassive)), "reward type") != "[quest item]" || !PvfSpecialFields.Integers(Read(resolve("map", Cells[11].Map)), "passive object").Chunk(4).Any((int[] r) => r.Length == 4 && r[0] == pvfGraveCatalog.EntrancePassive))
		{
			throw Bad("entrance passive");
		}
		FloorCoins = Recipes("stage reward");
		RankCoins = Recipes("rank reward");
		if (!FloorCoins.Keys.Order().SequenceEqual(Enumerable.Range(1, MaxStage)) || RankCoins.Count > 6 || RankCoins.Keys.Any((int n) => n < 1 || n > pvfGraveCatalog.MaxStage))
		{
			throw Bad("reward floors");
		}
		int[] array5 = (from r in FloorCoins.Values.Concat(RankCoins.Values).SelectMany((Reward[] r) => r)
			select r.Item).Distinct().ToArray();
		if (array5.Length != 1)
		{
			throw Bad("coin item");
		}
		Coin = array5[0];
		CoinLimit = PvfSpecialFields.Integer(rules, "reward coin limit");
		level = CoinLimit;
		if ((level <= 0 || level > 65535) ? true : false)
		{
			throw Bad("coin limit");
		}
		IReadOnlyList<PvfToken> tokens2 = PvfSpecialFields.Blocks(rules, "bonus reward").Single();
		BonusCoins = Recipe(PvfSpecialFields.Integer(tokens2, "default"));
		IReadOnlyList<PvfToken> readOnlyList4 = PvfSpecialFields.Blocks(tokens2, "probability").Single();
		if (readOnlyList4.Count < 2 || readOnlyList4.Any((PvfToken t) => !t.IsInteger || t.Bits <= 0) || BonusCoins.Any((Reward r) => r.Item != pvfGraveCatalog.Coin))
		{
			throw Bad("bonus recipe");
		}
		BonusItemProbability = readOnlyList4[0].Bits;
		BonusItems = (from t in readOnlyList4.Skip(1)
			select t.Bits).ToArray();
		foreach (int item2 in BonusItems.Append(Coin))
		{
			Read(resolve("stackable", item2));
		}
		Worlds = (from p in worlds
			where PvfSpecialFields.Integers(read(p.Value), "dungeon").Contains(pvfGraveCatalog.Dungeon)
			select p.Key).Order().ToArray();
		if (Worlds.Length == 0)
		{
			throw Bad("world registration");
		}
		int[] worlds2 = Worlds;
		foreach (int key in worlds2)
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
			sources = sources.Select((KeyValuePair<string, IReadOnlyList<PvfToken>> p) => new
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
		Reward[] Recipe(int item)
		{
			IReadOnlyList<PvfToken> tokens3 = Read(resolve("stackable", item));
			int[] array6 = PvfSpecialFields.Integers(tokens3, "etc");
			if (!PvfSpecialFields.Field(tokens3, "stackable type").Any((PvfToken t) => t.Label == "booster") || array6.Length < 4 || array6[0] != 1 || (array6.Length - 1) % 3 != 0)
			{
				throw Bad("weighted recipe");
			}
			Reward[] array7 = (from r in array6.Skip(1).Chunk(3)
				select new Reward(r[0], r[1], r[2])).ToArray();
			if (array7.Any((Reward r) =>
			{
				bool flag4 = r.Item <= 0 || r.Weight <= 0;
				if (!flag4)
				{
					int count = r.Count;
					bool flag5 = ((count <= 0 || count > 65535) ? true : false);
					flag4 = flag5;
				}
				return flag4;
			}) || ((IEnumerable<Reward>)array7).Sum((Func<Reward, long>)((Reward r) => r.Weight)) > int.MaxValue)
			{
				throw Bad("recipe row");
			}
			return array7;
		}
		FrozenDictionary<int, Reward[]> Recipes(string field)
		{
			int[] array6 = PvfSpecialFields.Integers(rules, field);
			if (array6.Length == 0 || array6.Length % 2 != 0)
			{
				throw Bad(field);
			}
			return array6.Chunk(2).ToFrozenDictionary((int[] r) => r[0], (int[] r) => Recipe(r[1]));
		}
	}

	public Cell StageCell(int stage)
	{
		if (stage != 0)
		{
			if (stage < 1 || stage > MaxStage)
			{
				throw Bad("stage");
			}
			return Cells[10 - (stage - 1) % 10];
		}
		return Cells[11];
	}

	private static InvalidDataException Bad(string reason)
	{
		return new InvalidDataException("Invalid current Grave " + reason);
	}
}
