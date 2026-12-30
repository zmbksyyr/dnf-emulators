using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfOculusCatalog
{
	public sealed record Monster(int Id, int NativeIcon);

	public sealed record PlanRow(int Floor, int Stairs, int Seekers, int Imposters, int Kaiju, int Soryun);

	public sealed record Map(PvfSeonDungeon.Cell Cell, int MapId, int Doors, int Floor, PvfSeonDungeon.Cell[] Warps);

	public sealed record Mode(int Id, int Dungeon, string Path, int Level, int BasisLevel, byte Difficulty, int CoinLimit, int Seconds, int Fatigue, int Boss, int MinimumMembers, int DailyLimit, int WeeklyLimit, int WeeklyBossLimit, int RequiredQuest, int CounterDungeon, PvfSeonDungeon.Area Recruiting, PvfSeonDungeon.Area Waiting, PvfSeonDungeon.Cell[] Entrances, PvfSeonDungeon.Cell BossCell, Map[] Maps, Monster[] Seekers, Monster[] Imposters, Monster[] Kaiju, int[] Soryun, PlanRow[][] Plans, IReadOnlyDictionary<int, int> CoinBonuses, IReadOnlyDictionary<int, int> TimeBonuses, int ShopNpc, int ShopMonster);

	public sealed record Extended(int[] Bosses, int[] Named, PvfSeonDungeon.Cell[] BossCells, PvfSeonDungeon.Cell[] NamedCells, int[][] BossOrders, int[][] NamedOrders, PvfSeonDungeon.Cell Stair, int Soryun, int TownStair);

	public const string Path = "etc/semiraid/theoculus/theoculus.etc";

	public FrozenDictionary<int, Mode> Modes { get; }

	public Extended Abyss { get; }

	public PvfDungeonSpecialRewardCatalog Rewards { get; }

	public string Fingerprint { get; }

	public int EnterMilliseconds { get; }

	public int MovieSeconds { get; }

	public int DisconnectSeconds { get; }

	public int RetryItem { get; }

	public int[] ImposterBuffs { get; }

	public int[] AttackBonuses { get; }

	public int[] ExtraAttackBonuses { get; }

	public PvfOculusCatalog(Func<string, IReadOnlyList<PvfToken>> read, Func<string, int, string> resolve)
	{
		SortedDictionary<string, IReadOnlyList<PvfToken>> inputs = new SortedDictionary<string, IReadOnlyList<PvfToken>>(StringComparer.Ordinal);
		IReadOnlyList<PvfToken> tokens = Read("etc/semiraid/theoculus/theoculus.etc");
		EnterMilliseconds = N(tokens, "enter time");
		MovieSeconds = N(tokens, "movie time");
		DisconnectSeconds = N(tokens, "disconnect wait time");
		RetryItem = N(tokens, "disconnect retry item");
		ImposterBuffs = PvfSpecialFields.Integers(tokens, "imposters buff");
		AttackBonuses = PvfSpecialFields.Integers(tokens, "attack bonus damage rate");
		ExtraAttackBonuses = PvfSpecialFields.Integers(tokens, "extra attack bonus damage rate");
		if (EnterMilliseconds <= 0 || MovieSeconds <= 0 || DisconnectSeconds <= 0 || RetryItem <= 0 || ImposterBuffs.Concat(AttackBonuses).Concat(ExtraAttackBonuses).Any((int n) => n < 0))
		{
			throw Bad("lifecycle/buffs");
		}
		IReadOnlyList<PvfToken> readOnlyList = Read("etc/dungeonspecialreward.etc");
		Rewards = new PvfDungeonSpecialRewardCatalog(readOnlyList);
		Dictionary<int, int> shares = Rows(readOnlyList, "dungeon special reward count share", 2).ToDictionary((int[] r) => r[0], (int[] r) => r[1]);
		Dictionary<int, Mode> dictionary = new Dictionary<int, Mode>();
		foreach (int[] item5 in from r in Rows(tokens, "dungeon index", 2)
			where r[1] > 0
			select r)
		{
			int id = item5[0];
			int num = item5[1];
			string path = resolve("dungeon", num);
			PvfToken[] tokens2 = Read(path).ToArray();
			PvfSeonDungeon.Cell[] entrances = (from r in Rows(tokens2, "start map", 2)
				select new PvfSeonDungeon.Cell(r[0], r[1])).ToArray();
			PvfAdventureBuilder.Maze maze = PvfAdventureBuilder.MazeOf(tokens2, quest: true, PvfAdventureBuilder.Warps(tokens2), 0);
			Dictionary<PvfSeonDungeon.Cell, PvfAdventureBuilder.Cell> dictionary2 = maze.Cells.ToDictionary((PvfAdventureBuilder.Cell c) => new PvfSeonDungeon.Cell(c.X, c.Y));
			Dictionary<PvfSeonDungeon.Cell, int> floors = new Dictionary<PvfSeonDungeon.Cell, int>();
			for (int num2 = 0; num2 < entrances.Length; num2++)
			{
				Queue<PvfSeonDungeon.Cell> queue = new Queue<PvfSeonDungeon.Cell>();
				queue.Enqueue(entrances[num2]);
				if (!dictionary2.ContainsKey(entrances[num2]) || floors.ContainsKey(entrances[num2]))
				{
					throw Bad("floor entrances");
				}
				floors.Add(entrances[num2], num2);
				PvfSeonDungeon.Cell result;
				while (queue.TryDequeue(out result))
				{
					(int, int, int, int)[] array = new(int, int, int, int)[4]
					{
						(1, 0, 1, 4),
						(-1, 0, 4, 1),
						(0, -1, 2, 8),
						(0, 1, 8, 2)
					};
					for (int num3 = 0; num3 < array.Length; num3++)
					{
						(int, int, int, int) tuple = array[num3];
						int item = tuple.Item1;
						int item2 = tuple.Item2;
						int item3 = tuple.Item3;
						int item4 = tuple.Item4;
						PvfSeonDungeon.Cell cell = new PvfSeonDungeon.Cell(result.X + item, result.Y + item2);
						if (!dictionary2.TryGetValue(cell, out var value) || (dictionary2[result].Doors & item3) == 0 || (value.Doors & item4) == 0)
						{
							continue;
						}
						if (floors.TryGetValue(cell, out var value2))
						{
							if (value2 != num2)
							{
								throw Bad("overlapping floors");
							}
						}
						else
						{
							floors.Add(cell, num2);
							queue.Enqueue(cell);
						}
					}
				}
			}
			foreach (var (key, cell4) in dictionary2.Where((KeyValuePair<PvfSeonDungeon.Cell, PvfAdventureBuilder.Cell> p) => !floors.ContainsKey(p.Key)))
			{
				if (cell4.Doors != 0 || cell4.Warps.Length != 0)
				{
					throw Bad("unassigned reachable floor map");
				}
				floors.Add(key, -1);
			}
			if (maze.Cells.Any((PvfAdventureBuilder.Cell c) => c.Layers.Length != 0))
			{
				throw Bad("layered floor map");
			}
			PlanRow[][] array2 = (PlanRow[][])((id == 3) ? ((Array)Array.Empty<PlanRow[]>()) : ((Array)Plans(tokens, id)));
			Mode mode = new Mode(id, num, path, N(tokens2, "minimum required level"), N(tokens2, "basis level"), checked((byte)N(tokens2, "designate dungeon difficulty")), N(tokens2, "coin limit"), Get("play time", id), Get("need fatigue", id), Get("boss", id), Get("limit minimum member count", id), Get("limit daily enter count", id), Get("limit weekly enter count", id), Get("limit weekly boss reward count", id), Get("quest clear condition", id), Counter(num), Town("recruiting area", id), Town("waiting area", id), entrances, new PvfSeonDungeon.Cell(maze.Boss.Item1, maze.Boss.Item2), maze.Cells.Select((PvfAdventureBuilder.Cell c) => new Map(new PvfSeonDungeon.Cell(c.X, c.Y), c.Map, c.Doors, floors[new PvfSeonDungeon.Cell(c.X, c.Y)], c.Warps.Select((int[] w) => new PvfSeonDungeon.Cell(w[0], w[1])).ToArray())).ToArray(), Pool("grim seeker", id), Pool("imposters", id), Pool("kaiju", id), (from r in Rows(tokens, "soryun", 2)
				where r[0] == id
				select r[1]).ToArray(), array2, Bonus("kill coin limit bonus", id), Bonus("kill timeover bonus", id), Get("shop npc index", id), Get("shop open monster index", id));
			bool flag = mode.Level <= 0 || mode.BasisLevel <= 0 || mode.CoinLimit < 0 || mode.Seconds <= 0 || mode.Fatigue < 0 || mode.Boss <= 0;
			if (!flag)
			{
				int num3 = mode.MinimumMembers;
				bool flag2 = ((num3 < 1 || num3 > 4) ? true : false);
				flag = flag2;
			}
			if (flag || new int[3] { mode.DailyLimit, mode.WeeklyLimit, mode.WeeklyBossLimit }.Any((int n) => n < -1) || mode.Seekers.Concat(mode.Imposters).Concat(mode.Kaiju).Any((Monster m) => m.Id <= 0 || m.NativeIcon < 0) || mode.CoinBonuses.Concat(mode.TimeBonuses).Any((KeyValuePair<int, int> p) => p.Key <= 0 || p.Value < 0))
			{
				throw Bad("mode");
			}
			PlanRow[][] array3 = array2;
			foreach (PlanRow[] array4 in array3)
			{
				if (array4.Length != entrances.Length - 1 || !array4.Select((PlanRow p) => p.Floor).SequenceEqual(Enumerable.Range(1, array4.Length)) || array4.Sum((PlanRow p) => p.Seekers) > mode.Seekers.Length || array4.Sum((PlanRow p) => p.Imposters) > mode.Imposters.Length || array4.Sum((PlanRow p) => p.Kaiju) > mode.Kaiju.Length || (array4.Any((PlanRow p) => p.Soryun > 0) && mode.Soryun.Length == 0) || array4.Any((PlanRow p) => p.Stairs + p.Seekers + p.Imposters + p.Kaiju + p.Soryun > mode.Maps.Count((Map m) => m.Floor == p.Floor - 1 && !entrances.Contains(m.Cell))))
				{
					throw Bad("spawn plan capacity");
				}
			}
			if (!dictionary.TryAdd(id, mode))
			{
				throw Bad("duplicate mode");
			}
		}
		Abyss = new Extended(PvfSpecialFields.Integers(tokens, "extend mode boss"), PvfSpecialFields.Integers(tokens, "extend mode named"), (from r in Rows(tokens, "extend mode boss pos", 2)
			select new PvfSeonDungeon.Cell(r[0], r[1])).ToArray(), (from r in Rows(tokens, "extend mode named pos", 2)
			select new PvfSeonDungeon.Cell(r[0], r[1])).ToArray(), Array.Empty<int[]>(), Array.Empty<int[]>(), (from r in Rows(tokens, "extend stair grid pos", 2)
			select new PvfSeonDungeon.Cell(r[0], r[1])).Single(), N(tokens, "extend mad soryun index"), N(tokens, "extend town stair index"));
		Abyss = Abyss with
		{
			BossOrders = Rows(tokens, "extend mode random boss", Abyss.Bosses.Length),
			NamedOrders = Rows(tokens, "extend mode random named", Abyss.Named.Length)
		};
		(int[], PvfSeonDungeon.Cell[], int[][])[] array5 = new(int[], PvfSeonDungeon.Cell[], int[][])[2]
		{
			(Abyss.Bosses, Abyss.BossCells, Abyss.BossOrders),
			(Abyss.Named, Abyss.NamedCells, Abyss.NamedOrders)
		};
		for (int num3 = 0; num3 < array5.Length; num3++)
		{
			var (monsters, array6, source) = array5[num3];
			if (monsters.Length == 0 || monsters.Any((int m) => m <= 0) || array6.Length != monsters.Length || source.Any((int[] o) => !o.Order().SequenceEqual(Enumerable.Range(0, monsters.Length))))
			{
				throw Bad("abyss permutation");
			}
		}
		if (dictionary.Count == 0 || dictionary.Values.Select((Mode m) => m.Dungeon).Distinct().Count() != dictionary.Count || !dictionary.TryGetValue(3, out var abyss) || Abyss.BossCells.Concat(Abyss.NamedCells).Append(Abyss.Stair).Any((PvfSeonDungeon.Cell c) => !abyss.Maps.Any((Map m) => m.Cell == c && m.Floor >= 0)) || Abyss.BossCells.Concat(Abyss.NamedCells).Append(Abyss.Stair).Append(abyss.BossCell)
			.Distinct()
			.Count() != Abyss.BossCells.Length + Abyss.NamedCells.Length + 2)
		{
			throw Bad("abyss placements");
		}
		Modes = dictionary.ToFrozenDictionary();
		Fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(Enumerable.Select(inputs, (KeyValuePair<string, IReadOnlyList<PvfToken>> p) => new
		{
			path = p.Key,
			tokens = p.Value.Select((PvfToken t) => new { t.Kind, t.Bits, t.Text })
		})))).ToLowerInvariant();
		FrozenDictionary<int, int> Bonus(string name, int num4)
		{
			return (from r in Rows(tokens, name, 3)
				where r[0] == num4
				select r).ToFrozenDictionary((int[] r) => r[1], (int[] r) => r[2]);
		}
		int Counter(int dungeon)
		{
			HashSet<int> hashSet = new HashSet<int>();
			int value3;
			while (shares.TryGetValue(dungeon, out value3))
			{
				if (!hashSet.Add(dungeon) || value3 <= 0)
				{
					throw Bad("reward count cycle");
				}
				dungeon = value3;
			}
			return dungeon;
		}
		int Get(string name, int num4)
		{
			return Rows(tokens, name, 2).Single((int[] r) => r[0] == num4)[1];
		}
		Monster[] Pool(string name, int num4)
		{
			return (from r in Rows(tokens, name, 3)
				where r[0] == num4
				select new Monster(r[1], r[2])).ToArray();
		}
		IReadOnlyList<PvfToken> Read(string text)
		{
			if (!inputs.TryGetValue(text, out IReadOnlyList<PvfToken> value3))
			{
				return inputs[text] = read(text);
			}
			return value3;
		}
		PvfSeonDungeon.Area Town(string name, int num4)
		{
			int[] array7 = Rows(tokens, name, 5).Single((int[] r) => r[0] == num4);
			if (array7[1] <= 0 || array7.Skip(2).Any((int n) => n < 0))
			{
				throw Bad("area");
			}
			return new PvfSeonDungeon.Area(array7[1], array7[2], array7[3], array7[4]);
		}
	}

	private static PlanRow[][] Plans(IReadOnlyList<PvfToken> tokens, int mode)
	{
		string label = mode switch
		{
			0 => "normal", 
			2 => "guide", 
			6 => "single", 
			_ => throw Bad("spawn mode"), 
		};
		PvfToken[] array = PvfSpecialFields.Blocks(tokens, "spawn plan").Single().ToArray();
		int num = Array.FindIndex(array, (PvfToken t) => t.Kind == 3 && t.Label == label);
		if (num < 0)
		{
			throw Bad("missing spawn mode");
		}
		PlanRow[][] array2 = PvfSpecialFields.Blocks(array.Skip(num + 1).TakeWhile(delegate(PvfToken t)
		{
			bool flag = t.Kind != 3;
			if (!flag)
			{
				bool flag2;
				switch (t.Label)
				{
				case "normal":
				case "hard":
				case "guide":
				case "extend":
				case "single":
					flag2 = true;
					break;
				default:
					flag2 = false;
					break;
				}
				flag = !flag2;
			}
			return flag;
		}).ToArray(), "plan").Select(delegate(IReadOnlyList<PvfToken> p)
		{
			if (p.Count == 0 || p.Count % 6 != 0 || p.Any((PvfToken t) => !t.IsInteger || t.Bits < 0))
			{
				throw Bad("spawn row");
			}
			return (from r in p.Select((PvfToken t) => t.Bits).Chunk(6)
				select new PlanRow(r[0], r[1], r[2], r[3], r[4], r[5])).ToArray();
		}).ToArray();
		if (array2.Length == 0)
		{
			throw Bad("no spawn plans");
		}
		return array2;
	}

	private static int N(IReadOnlyList<PvfToken> tokens, string field)
	{
		return PvfSpecialFields.Integer(tokens, field);
	}

	private static int[][] Rows(IReadOnlyList<PvfToken> tokens, string name, int width)
	{
		int[] array = PvfSpecialFields.Integers(tokens, name);
		if (width <= 0 || array.Length % width != 0)
		{
			throw Bad(name);
		}
		return array.Chunk(width).ToArray();
	}

	private static InvalidDataException Bad(string field)
	{
		return new InvalidDataException("Invalid current Oculus " + field);
	}
}
