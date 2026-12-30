using System;
using System.Buffers.Binary;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfBlackPurgatoryCatalog
{
	public sealed record EntryLimits(int[] Dungeons, int Daily, int Weekly, int ResetDay);

	public sealed record Area(int Town, int Index, int X, int Y);

	public sealed record Apc(int Rescue, int Summon, int Weight, int Uses, int CooldownMilliseconds);

	public sealed record Invasion(int Map, int Weight, int Monster, int ReplacedMonster);

	public sealed record Maze(int[] DarkMaps, int[] SelectedApcMaps, int[] FixedApcMaps, Invasion[] Invasions);

	public sealed record Mode(int Id, int Dungeon, int MinimumMembers, int Fatigue, int Seconds, int WarningSeconds, int RetryItem, int[] RetreatSeconds, int ResetSkillLimit, int ResetSkillObject, int Boss, int[] DarkMonsters, int[] Followers, int[] Chieftains, int[] NamedMonsters, int RescueTrigger, int[] SelectedApcs, Apc[] Apcs, Maze[] Mazes)
	{
		public int Level { get; init; }

		public int CoinLimit { get; init; }

		public int Difficulty { get; init; }

		public int CounterDungeon { get; init; }
	}

	public const string Path = "etc/semiraid/blackpurgatory/blackpurgatory.etc";

	public EntryLimits Entry { get; }

	public PvfDungeonSpecialRewardCatalog Rewards { get; }

	public IReadOnlySet<int> ClearTriggers { get; }

	public string[] SourcePaths { get; } = Array.Empty<string>();

	public FrozenDictionary<int, Mode> Modes { get; }

	public Area Recruiting { get; }

	public Area Waiting { get; }

	public int EnterSeconds { get; }

	public int MovieSeconds { get; }

	public int DisconnectSeconds { get; }

	public int[] AttackBonusRates { get; }

	public int[][] MonsterUpgradeRows { get; }

	public int InvasionHpDecreaseRate { get; }

	public string Fingerprint { get; }

	public PvfBlackPurgatoryCatalog(Func<string, IReadOnlyList<PvfToken>> read, Func<string, int, string> resolve)
		: this(read("etc/semiraid/blackpurgatory/blackpurgatory.etc"))
	{
		PvfBlackPurgatoryCatalog pvfBlackPurgatoryCatalog = this;
		SortedDictionary<string, IReadOnlyList<PvfToken>> inputs = new SortedDictionary<string, IReadOnlyList<PvfToken>>(StringComparer.Ordinal);
		IReadOnlyList<PvfToken> readOnlyList = Read("etc/dungeonspecialreward.etc");
		Rewards = new PvfDungeonSpecialRewardCatalog(readOnlyList);
		Dictionary<int, int> shares = Rows(readOnlyList, "dungeon special reward count share", 2).ToDictionary((int[] r) => r[0], (int[] r) => r[1]);
		HashSet<int> triggers = new HashSet<int>();
		Modes = Modes.Values.Select(delegate(Mode mode)
		{
			IReadOnlyList<PvfToken> readOnlyList2 = Read(resolve("dungeon", mode.Dungeon));
			for (int i = 0; i < mode.Mazes.Length; i++)
			{
				PvfToken[] item = PvfAdventureBuilder.LegacyBlock(readOnlyList2.ToArray(), i).Block;
				foreach (int item2 in PvfAdventureBuilder.MazeOf(item, quest: true, PvfAdventureBuilder.Warps(item), 0).Cells.SelectMany((PvfAdventureBuilder.Cell c) => new int[1] { c.Map }.Concat(c.Layers)).Distinct())
				{
					byte[][] records = PvfAdventureBuilder.ActorsOf(Read(resolve("map", item2)).ToArray(), PvfSpecialFields.Integer(readOnlyList2, "basis level"), 1, story: true).Records;
					foreach (byte[] array4 in records)
					{
						byte b = array4[13];
						if ((b != 5 && (uint)(b - 7) > 1u) || 1 == 0)
						{
							int num8 = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(array4.AsSpan(8)));
							string text = resolve("monster", num8);
							if (text.Contains("blackpurgatory/dummy_map/", StringComparison.OrdinalIgnoreCase))
							{
								IReadOnlyList<PvfToken> tokens2 = Read(text);
								if (PvfSpecialFields.OptionalInteger(tokens2, "non targeted") == 1 && PvfSpecialFields.OptionalInteger(tokens2, "hp destroy") == 0)
								{
									triggers.Add(num8);
								}
							}
						}
					}
				}
			}
			Mode result = mode with
			{
				Level = PvfSpecialFields.Integer(readOnlyList2, "minimum required level"),
				CoinLimit = PvfSpecialFields.Integer(readOnlyList2, "coin limit"),
				Difficulty = PvfSpecialFields.Integer(readOnlyList2, "designate dungeon difficulty"),
				CounterDungeon = Counter(mode.Dungeon)
			};
			int num7 = result.Level;
			bool flag3 = ((num7 < 1 || num7 > 255) ? true : false);
			bool flag4 = flag3 || result.CoinLimit < 0;
			if (!flag4)
			{
				int difficulty = result.Difficulty;
				bool flag5 = ((difficulty < 0 || difficulty > 4) ? true : false);
				flag4 = flag5;
			}
			if (flag4 || !pvfBlackPurgatoryCatalog.Rewards.Dungeons.TryGetValue(mode.Dungeon, out PvfDungeonSpecialRewardCatalog.Dungeon value2) || !value2.Enabled || value2.Limit <= 0 || !value2.Roots.Any((PvfDungeonSpecialRewardCatalog.Root r) => r.Kind == 0 && r.Difficulty == result.Difficulty && r.Subselector == 0 && r.Weight > 0))
			{
				throw Bad("dungeon/reward rules");
			}
			return result;
		}).ToFrozenDictionary((Mode m) => m.Id);
		ClearTriggers = triggers.ToFrozenSet();
		if (Modes.Values.Any((Mode m) => !triggers.Contains(m.RescueTrigger)))
		{
			throw Bad("rescue trigger attributes");
		}
		IReadOnlyList<PvfToken> tokens = Read("etc/dungeonetc/dungeonincountinfo.etc");
		int[] array = Modes.Values.Select((Mode m) => m.Dungeon).Order().ToArray();
		int[] array2 = PvfSpecialFields.Integers(tokens, "dungeon incount info");
		EntryLimits entryLimits = null;
		Dictionary<int, int> dictionary = PvfSpecialFields.Blocks(PvfSpecialFields.Blocks(tokens, "dungeon incount reset info").Single(), "reset info").Select(delegate(IReadOnlyList<PvfToken> b)
		{
			if (!b.All((PvfToken t) => t.IsInteger) || b.Count != 2)
			{
				throw Bad("reset row");
			}
			return b.Select((PvfToken t) => t.Bits).ToArray();
		}).ToDictionary((int[] r) => r[0], (int[] r) => r[1]);
		int num = 0;
		int value = default(int);
		while (num < array2.Length)
		{
			if (array2.Length - num < 6)
			{
				throw Bad("entry group header");
			}
			int num2 = array2[num++];
			int num3 = array2[num++];
			if (num3 <= 0 || num3 > array2.Length - num - 3)
			{
				throw Bad("entry group length");
			}
			int[] array3 = array2.AsSpan(num, num3).ToArray();
			num += num3;
			int num4 = array2[num++];
			int num5 = array2[num++];
			int num6 = array2[num++];
			if (array3.Any(((IEnumerable<int>)array).Contains<int>))
			{
				bool flag = (object)entryLimits != null || num2 != 0 || num5 != 0 || !array3.Order().SequenceEqual(array) || num4 <= 0 || num6 <= 0 || !dictionary.TryGetValue(1, out value);
				if (!flag)
				{
					bool flag2 = ((value < 0 || value > 6) ? true : false);
					flag = flag2;
				}
				if (flag || PvfSpecialFields.Integers(tokens, "sub incount on clear dungeon").Any(((IEnumerable<int>)array).Contains<int>))
				{
					throw Bad("entry group semantics");
				}
				entryLimits = new EntryLimits(array3, num4, num6, value);
			}
		}
		Entry = entryLimits ?? throw Bad("missing entry group");
		SourcePaths = new string[1] { "etc/semiraid/blackpurgatory/blackpurgatory.etc" }.Concat(inputs.Keys).ToArray();
		Fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
		{
			rules = Fingerprint,
			inputs = Enumerable.Select(inputs, (KeyValuePair<string, IReadOnlyList<PvfToken>> p) => new
			{
				Key = p.Key,
				tokens = p.Value.Select((PvfToken t) => new { t.Kind, t.Bits, t.Text })
			})
		}))).ToLowerInvariant();
		int Counter(int dungeon)
		{
			HashSet<int> hashSet = new HashSet<int>();
			int value2;
			while (shares.TryGetValue(dungeon, out value2))
			{
				if (value2 <= 0 || !hashSet.Add(dungeon))
				{
					throw Bad("reward counter cycle");
				}
				dungeon = value2;
			}
			return dungeon;
		}
		IReadOnlyList<PvfToken> Read(string path)
		{
			if (!inputs.TryGetValue(path, out IReadOnlyList<PvfToken> value2))
			{
				return inputs[path] = read(path);
			}
			return value2;
		}
	}

	private PvfBlackPurgatoryCatalog(IReadOnlyList<PvfToken> tokens)
	{
		IReadOnlyList<PvfToken> tokens2 = tokens;
		Recruiting = ReadArea(tokens2, "recruiting area");
		Waiting = ReadArea(tokens2, "waiting area");
		EnterSeconds = PvfSpecialFields.Integer(tokens2, "enter time");
		MovieSeconds = PvfSpecialFields.Integer(tokens2, "movie time");
		DisconnectSeconds = PvfSpecialFields.Integer(tokens2, "disconnect wait time");
		AttackBonusRates = PvfSpecialFields.Integers(tokens2, "attack bonus damage rate");
		MonsterUpgradeRows = Rows(tokens2, "monster upgrade rate", 4);
		InvasionHpDecreaseRate = PvfSpecialFields.Integer(tokens2, "break-in monster hp decrease rate");
		bool flag = EnterSeconds < 0 || MovieSeconds <= 0 || DisconnectSeconds <= 0 || AttackBonusRates.Length == 0 || AttackBonusRates.Any((int n) => n < 0) || MonsterUpgradeRows.Length == 0 || MonsterUpgradeRows.Any((int[] r) => r.Any((int n) => n < 0)) || MonsterUpgradeRows.Select((int[] r) => (r[0], r[1])).Distinct().Count() != MonsterUpgradeRows.Length;
		if (!flag)
		{
			int invasionHpDecreaseRate = InvasionHpDecreaseRate;
			flag = ((invasionHpDecreaseRate < 0 || invasionHpDecreaseRate > 100) ? true : false);
		}
		if (flag)
		{
			throw Bad("common rules");
		}
		IReadOnlyList<PvfToken> tokens3 = PvfSpecialFields.Blocks(tokens2, "maze specific info").Single();
		Dictionary<int, Mode> dictionary = new Dictionary<int, Mode>();
		int[][] array = Rows(tokens2, "dungeon index", 2);
		foreach (int[] array2 in array)
		{
			int id = array2[0];
			Apc[] apcs = (from r in Rows(tokens2, "fix map apc enter rate", 6)
				where r[0] == id
				select new Apc(r[1], r[2], r[3], r[4], r[5])).ToArray();
			int[] retreatSeconds = (from r in Rows(tokens2, "revival time", 6)
				where r[0] == id
				select r[1..]).SingleOrDefault() ?? Array.Empty<int>();
			int[] array3 = (from r in Rows(tokens2, "reset skill cool time", 3)
				where r[0] == id
				select r).SingleOrDefault();
			Mode mode = new Mode(id, array2[1], Value("limit minimum member count"), Value("need fatigue"), Value("limit play time"), Value("warning play time"), Value("disconnect retry item"), retreatSeconds, (array3 != null) ? array3[1] : 0, (array3 != null) ? array3[2] : 0, Value("boss monster index"), Monsters("dark monster index"), Monsters("follower monster index"), Monsters("chieftain monster index"), Monsters("named monster index"), Value("apc rescue trigger monster index"), Monsters("select map apc enter rate"), apcs, ReadMazes(tokens3, id));
			flag = !dictionary.TryAdd(id, mode) || mode.Dungeon <= 0;
			if (!flag)
			{
				int minimumMembers = mode.MinimumMembers;
				bool flag2 = ((minimumMembers < 1 || minimumMembers > 4) ? true : false);
				flag = flag2;
			}
			if (flag || mode.Fatigue < 0 || mode.Seconds <= 0 || mode.WarningSeconds < 0 || mode.WarningSeconds > mode.Seconds || mode.RetryItem <= 0 || mode.RetreatSeconds.Any((int s) => s < 0) || mode.ResetSkillLimit < 0 || mode.ResetSkillLimit > 0 != mode.ResetSkillObject > 0 || mode.Boss <= 0 || mode.RescueTrigger <= 0 || mode.DarkMonsters.Length == 0 || mode.Followers.Length == 0 || new int[5][] { mode.DarkMonsters, mode.Followers, mode.Chieftains, mode.NamedMonsters, mode.SelectedApcs }.Any((int[] a) => a.Any((int n) => n <= 0) || a.Distinct().Count() != a.Length) || apcs.Length == 0 || ((IEnumerable<Apc>)apcs).Sum((Func<Apc, long>)((Apc a) => a.Weight)) <= 0 || apcs.Select((Apc a) => a.Rescue).Distinct().Count() != apcs.Length || apcs.Any((Apc a) => a.Rescue <= 0 || a.Summon <= 0 || a.Weight < 0 || a.Uses <= 0 || a.CooldownMilliseconds < 0) || mode.SelectedApcs.Any((int a) => !apcs.Any((Apc p) => p.Rescue == a)) || mode.Mazes.Any((Maze m) => m.SelectedApcMaps.Length != 0 && mode.SelectedApcs.Length != 1))
			{
				throw Bad("mode");
			}
			int[] Monsters(string field)
			{
				return (from r in Rows(tokens2, field, 2)
					where r[0] == id
					select r[1]).ToArray();
			}
			int Value(string field)
			{
				return Rows(tokens2, field, 2).Single((int[] r) => r[0] == id)[1];
			}
		}
		if (dictionary.Count == 0 || dictionary.Values.Select((Mode m) => m.Dungeon).Distinct().Count() != dictionary.Count)
		{
			throw Bad("dungeons");
		}
		Modes = dictionary.ToFrozenDictionary();
		Fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(tokens2.Select((PvfToken t) => new { t.Kind, t.Bits, t.Text })))).ToLowerInvariant();
	}

	private static Maze[] ReadMazes(IReadOnlyList<PvfToken> tokens, int mode)
	{
		string name = mode switch
		{
			0 => "normal", 
			2 => "guide", 
			5 => "squad", 
			6 => "single", 
			_ => throw Bad("maze mode"), 
		};
		string[] labels = new string[4] { "normal", "guide", "squad", "single" };
		int num = Enumerable.Range(0, tokens.Count).Single((int i) => tokens[i].Kind == 3 && tokens[i].Label == name);
		Maze[] array = PvfSpecialFields.Blocks(tokens.Skip(num + 1).TakeWhile((PvfToken t) => t.Kind != 3 || !labels.Contains<string>(t.Label)).ToArray(), "maze").Select<IReadOnlyList<PvfToken>, Maze>((Func<IReadOnlyList<PvfToken>, Maze>)delegate(IReadOnlyList<PvfToken> block)
		{
			int[] array2 = Field("break-in map index");
			int[] weights = Field("break-in rate");
			int[] monsters = Field("break-in monster index");
			if (array2.Length != weights.Length || monsters.Length != 2 * array2.Length || array2.Any((int n) => n <= 0) || monsters.Any((int n) => n <= 0) || weights.Any((int n) => (n < 0 || n > 100) ? true : false) || weights.Sum() > 100)
			{
				throw Bad("invasion rows");
			}
			Maze maze = new Maze(Field("dark monster map index"), Field("select map index for apc"), Field("fix map index for apc"), array2.Select((int map, int i) => new Invasion(map, weights[i], monsters[2 * i], monsters[2 * i + 1])).ToArray());
			if (new int[3][] { maze.DarkMaps, maze.SelectedApcMaps, maze.FixedApcMaps }.Any((int[] a) => a.Any((int n) => n <= 0) || a.Distinct().Count() != a.Length) || maze.SelectedApcMaps.Intersect(maze.FixedApcMaps).Any())
			{
				throw Bad("APC map rows");
			}
			return maze;
			int[] Field(string field)
			{
				return PvfSpecialFields.Integers(block, field);
			}
		}).ToArray();
		if (array.Length == 0)
		{
			throw Bad("empty maze directory");
		}
		return array;
	}

	private static int[][] Rows(IReadOnlyList<PvfToken> tokens, string name, int width)
	{
		int[] array = PvfSpecialFields.Integers(tokens, name);
		if (array.Length % width != 0)
		{
			throw Bad(name);
		}
		return array.Chunk(width).ToArray();
	}

	private static Area ReadArea(IReadOnlyList<PvfToken> tokens, string name)
	{
		int[] array = Rows(tokens, name, 4).Single();
		if (array[0] <= 0 || !array.Skip(1).All((int n) => n >= 0))
		{
			throw Bad(name);
		}
		return new Area(array[0], array[1], array[2], array[3]);
	}

	private static InvalidDataException Bad(string why)
	{
		return new InvalidDataException("Invalid current Black Purgatory " + why);
	}
}
