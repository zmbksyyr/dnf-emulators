using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfTotalWarCatalog
{
	public sealed record Area(int Town, int Index, int X, int Y);

	public sealed record Cell(int X, int Y);

	public sealed record Local(string Id, int? Dragon, int? Named, int? Brute, int? ElectricPower, string? Symbol, bool Start);

	public sealed record Actor(int Id, int Monster, string? Symbol, string? Region);

	public sealed record Named(int Id, int Map, int Monster, string Region, int ElectricPower, int HiddenObject, string Symbol);

	public sealed record Electric(int Id, int Maximum, int Dragon);

	public sealed record DragonBuff(int Step, int AttackRate, int DamageRate);

	public const string Path = "contents/2022/machinerevolution/etc/machinerevolution.cos";

	public int Dungeon { get; }

	public int MinimumLevel { get; }

	public int BasisLevel { get; }

	public bool DisableDrop { get; }

	public int PartyMaximum { get; }

	public int Channel { get; }

	public int MinimumFame { get; }

	public int WeeklyResetDay { get; }

	public PvfDungeonSpecialRewardCatalog Rewards { get; }

	public Area Waiting { get; }

	public Area Recruiting { get; }

	public int Fatigue { get; }

	public int TimeLimit { get; }

	public int DisconnectSeconds { get; }

	public int WeeklyEntries { get; }

	public int WeeklyRewards { get; }

	public int StartSeconds { get; }

	public int VoteSeconds { get; }

	public int RewardSeconds { get; }

	public int MovieSeconds { get; }

	public int CoinLimit { get; }

	public int PotionLimit { get; }

	public int MinimumBossKillsForReward { get; }

	public int DisconnectRewardRecipe { get; }

	public int AdditionalRewardRecipe { get; }

	public int DisconnectRecoveryItem { get; }

	public int[] RetrySeconds { get; }

	public int[] InitialGauges { get; }

	public int[] BruteMoveSeconds { get; }

	public int[] BruteEntryPosition { get; }

	public IReadOnlyDictionary<int, int> CoinBonuses { get; }

	public IReadOnlySet<int> PotionResetMonsters { get; }

	public int MoraleMaximum { get; }

	public IReadOnlyDictionary<int, int> MoraleBonuses { get; }

	public IReadOnlyDictionary<int, int> MoraleAttackRates { get; }

	public IReadOnlyDictionary<int, DragonBuff> DragonBuffs { get; }

	public IReadOnlyDictionary<int, Electric> ElectricGauges { get; }

	public IReadOnlyDictionary<string, Local> Locals { get; }

	public IReadOnlyList<string> Layout { get; }

	public IReadOnlyDictionary<Cell, int> Maps { get; }

	public IReadOnlyDictionary<Cell, int> Doors { get; }

	public Cell Start { get; }

	public Cell Result { get; }

	public IReadOnlyDictionary<int, Actor> Dragons { get; }

	public IReadOnlyDictionary<int, Actor> Brutes { get; }

	public IReadOnlyDictionary<int, Actor> HiddenObjects { get; }

	public IReadOnlyDictionary<int, Named> NamedMonsters { get; }

	public string Fingerprint { get; }

	public IReadOnlyDictionary<int, IReadOnlyList<Cell>> BrutePaths { get; }

	public PvfTotalWarCatalog(Func<string, IReadOnlyList<PvfToken>> read, Func<string, int, string> resolve)
	{
		PvfTotalWarCatalog pvfTotalWarCatalog = this;
		SortedDictionary<string, IReadOnlyList<PvfToken>> scripts = new SortedDictionary<string, IReadOnlyList<PvfToken>>(StringComparer.Ordinal);
		IReadOnlyList<PvfToken> script = Read("contents/2022/machinerevolution/etc/machinerevolution.cos");
		Dungeon = Number("dungeon index");
		Waiting = Location("party waiting area");
		Recruiting = Location("recruiting area");
		IReadOnlyList<PvfToken> tokens = PvfSpecialFields.Blocks(Read("etc/dungeonetc/antievilinfo.etc"), "specific info").Single((IReadOnlyList<PvfToken> b) => PvfSpecialFields.Integers(b, "dungeon index").Contains(pvfTotalWarCatalog.Dungeon));
		Channel = NonNegative(tokens, "channel kind");
		MinimumFame = NonNegative(tokens, "channel enter min fame");
		IReadOnlyList<PvfToken> readOnlyList = PvfSpecialFields.Field(tokens, "difficult");
		if (readOnlyList.Count != 2 || readOnlyList[0].Text != "all" || !readOnlyList[1].IsInteger || readOnlyList[1].Bits != MinimumFame)
		{
			throw Bad("difficulty fame");
		}
		WeeklyResetDay = Pairs(Read("etc/dungeonetc/dungeonincountinfo.etc"), "special weekly reset day")[Dungeon];
		int weeklyResetDay = WeeklyResetDay;
		if ((weeklyResetDay < 0 || weeklyResetDay > 6) ? true : false)
		{
			throw Bad("weekly reset day");
		}
		Rewards = new PvfDungeonSpecialRewardCatalog(Read("etc/dungeonspecialreward.etc"));
		if (!Rewards.Dungeons.TryGetValue(Dungeon, out PvfDungeonSpecialRewardCatalog.Dungeon value) || !value.Enabled || value.Roots.Count == 0)
		{
			throw Bad("normal reward");
		}
		PotionLimit = new PvfDungeonPotionCatalog(Read("etc/stackabledungeonlimit.etc")).Limit(Dungeon);
		Fatigue = Number("need fatigue");
		TimeLimit = Number("dungeon clear limit time");
		DisconnectSeconds = Number("disconnect wait time");
		WeeklyEntries = Number("max weekly play count");
		WeeklyRewards = Number("max weekly reward count");
		StartSeconds = Number("start time");
		VoteSeconds = Number("dungeon vote time");
		RewardSeconds = Number("reward time");
		MovieSeconds = Number("success movie time");
		CoinLimit = Number("coin limit");
		MinimumBossKillsForReward = Number("kill boss count for reward");
		DisconnectRewardRecipe = Number("disconnect clear reward booster");
		AdditionalRewardRecipe = Number("additional clear reward booster");
		DisconnectRecoveryItem = Number("disconnect recover reward item");
		RetrySeconds = PvfSpecialFields.Integers(script, "retry dungeon time");
		if (RetrySeconds.Length == 0 || RetrySeconds.Any((int n) => n <= 0))
		{
			throw Bad("retry dungeon time");
		}
		CoinBonuses = Pairs(script, "kill coin bonus");
		PotionResetMonsters = PvfSpecialFields.Integers(script, "reset stackable limit bonus").ToHashSet();
		IReadOnlyList<PvfToken> tokens2 = Block(script, "gauge info");
		IReadOnlyList<PvfToken> tokens3 = Block(tokens2, "morale gauge");
		MoraleMaximum = NonNegative(tokens3, "max gauge");
		MoraleBonuses = Pairs(tokens3, "monster index set");
		MoraleAttackRates = PvfSpecialFields.Blocks(Block(script, "morale gauge buff"), "info").ToDictionary((IReadOnlyList<PvfToken> b) => NonNegative(b, "value"), (IReadOnlyList<PvfToken> b) => NonNegative(b, "attack increase rate"));
		DragonBuffs = (from b in PvfSpecialFields.Blocks(Block(script, "dragon buff"), "info")
			select new DragonBuff(NonNegative(b, "step"), NonNegative(b, "monster attack increase rate"), NonNegative(b, "monster damage increase rate"))).ToDictionary((DragonBuff b) => b.Step);
		InitialGauges = PvfSpecialFields.Integers(tokens2, "random local gauge");
		ElectricGauges = (from b in PvfSpecialFields.Blocks(tokens2, "electric power")
			select new Electric(NonNegative(b, "id"), NonNegative(b, "max gauge"), NonNegative(b, "target dragon"))).ToDictionary((Electric e) => e.Id);
		IReadOnlyList<PvfToken> scope = Block(script, "local monster");
		BruteMoveSeconds = PvfSpecialFields.Integers(scope, "brute random move time");
		BruteEntryPosition = PvfSpecialFields.Integers(scope, "brute breakin pos");
		Dragons = Actors("dragon", "clear on kill");
		Brutes = Actors("brute", "move grid");
		HiddenObjects = Actors("hidden object", null);
		NamedMonsters = PvfSpecialFields.Blocks(scope, "named").Select((IReadOnlyList<PvfToken> b) =>
		{
			int num = NonNegative(b, "map index");
			IReadOnlyList<PvfToken> readOnlyList2 = PvfSpecialFields.Field(Read(resolve("map", num)), "monster");
			if (readOnlyList2.Count != 10 || !readOnlyList2[0].IsInteger || readOnlyList2[0].Bits <= 0)
			{
				throw Bad("named monster placement");
			}
			return new Named(NonNegative(b, "id"), num, readOnlyList2[0].Bits, PvfSpecialFields.Text(b, "clear on kill"), NonNegative(b, "set electric gauge monster die"), NonNegative(b, "set hidden object monster die"), PvfSpecialFields.Text(b, "dungeon symbol"));
		}).ToDictionary((Named a) => a.Id);
		Locals = (from b in PvfSpecialFields.Blocks(Block(script, "local info"), "local")
			select new Local(PvfSpecialFields.Text(b, "id"), PvfSpecialFields.OptionalInteger(b, "dragon"), PvfSpecialFields.OptionalInteger(b, "spawnable named"), PvfSpecialFields.OptionalInteger(b, "spawnable brute"), PvfSpecialFields.OptionalInteger(b, "electric power"), OptionalText(b, "dungeon symbol"), b.Any((PvfToken t) => t.Kind == 3 && t.Label == "start"))).ToDictionary((Local l) => l.Id);
		Layout = Array.AsReadOnly((from t in PvfSpecialFields.Field(script, "local layout")
			select t.Text ?? throw Bad("local layout")).ToArray());
		IReadOnlyList<PvfToken> dungeon = Read(resolve("dungeon", Dungeon));
		DisableDrop = dungeon.Any((PvfToken t) => t.Kind == 3 && t.Label == "disable drop item");
		MinimumLevel = NonNegative(dungeon, "minimum required level");
		BasisLevel = NonNegative(dungeon, "basis level");
		PartyMaximum = NonNegative(dungeon, "limit party count");
		Dictionary<Cell, int> maps;
		if (!(PvfSpecialFields.Text(dungeon, "dungeon type") != "pre bakal"))
		{
			int[] array = PvfSpecialFields.Integers(dungeon, "size");
			if (array != null && array.Length == 2 && array[0] == 7 && array[1] == 7 && Layout.Count == 49 && !Layout.Any((string text3) => text3 != "." && !pvfTotalWarCatalog.Locals.ContainsKey(text3)))
			{
				IReadOnlyList<PvfToken> source = PvfSpecialFields.Field(dungeon, "map specification");
				maps = new Dictionary<Cell, int>();
				foreach (PvfToken[] item in source.Chunk(4))
				{
					bool flag = item.Length != 4;
					if (!flag)
					{
						string text = item[0].Text;
						bool flag2 = ((text == "map" || text == "boss") ? true : false);
						flag = !flag2;
					}
					bool flag3 = flag || item.Skip(1).Any((PvfToken t) => !t.IsInteger);
					if (!flag3)
					{
						weeklyResetDay = item[1].Bits;
						bool flag2 = ((weeklyResetDay < 0 || weeklyResetDay > 6) ? true : false);
						flag3 = flag2;
					}
					bool flag4 = flag3;
					if (!flag4)
					{
						weeklyResetDay = item[2].Bits;
						bool flag2 = ((weeklyResetDay < 0 || weeklyResetDay > 6) ? true : false);
						flag4 = flag2;
					}
					if (flag4 || item[3].Bits <= 0 || !maps.TryAdd(new Cell(item[1].Bits, item[2].Bits), item[3].Bits))
					{
						throw Bad("map specification");
					}
				}
				Maps = maps;
				string text2 = PvfSpecialFields.Text(dungeon, "greed");
				string[] lines = (from l in text2.Split('\n')
					where !string.IsNullOrWhiteSpace(l)
					select new string(l.Where((char c) => !char.IsWhiteSpace(c)).ToArray())).ToArray();
				if (lines.Length != 7 || lines.Any((string l) => l.Length != 14 || Enumerable.Range(0, 7).Any((int x) =>
				{
					bool flag5 = l[x * 2] != l[x * 2 + 1];
					if (!flag5)
					{
						char c = l[x * 2];
						bool flag6 = ((c < 'A' || c > 'P') ? true : false);
						flag5 = flag6;
					}
					return flag5;
				})))
				{
					throw Bad("door grid");
				}
				Doors = maps.Keys.ToDictionary((Cell c) => c, (Cell c) => lines[c.Y][c.X * 2] - 65);
				Start = Position("start map");
				Result = Position("boss map");
				weeklyResetDay = PartyMaximum;
				if (((weeklyResetDay < 1 || weeklyResetDay > 4) ? true : false) || !Locals[Layout[Start.Y * 7 + Start.X]].Start || Dragons.Count != 3 || Brutes.Count != 3 || HiddenObjects.Count != 3 || NamedMonsters.Count != 3 || ElectricGauges.Count != 3 || InitialGauges.Length != 3 || BruteEntryPosition.Length != 2 || BruteMoveSeconds.Length == 0 || BruteMoveSeconds.Any((int n) => n <= 0) || MinimumBossKillsForReward > Dragons.Count)
				{
					throw Bad("actors or limits");
				}
				foreach (int id in Enumerable.Range(1, 3))
				{
					if (!Dragons.ContainsKey(id) || !Brutes.ContainsKey(id) || !HiddenObjects.ContainsKey(id) || !NamedMonsters.ContainsKey(id) || !ElectricGauges.TryGetValue(id, out Electric value2) || !Dragons.ContainsKey(value2.Dragon) || InitialGauges[id - 1] < 0 || InitialGauges[id - 1] > value2.Maximum || Locals.Values.Count((Local l) => l.Dragon == id) != 1 || Locals.Values.Count((Local l) => l.Named == id) != 1 || !HiddenObjects.ContainsKey(NamedMonsters[id].HiddenObject) || !ElectricGauges.ContainsKey(NamedMonsters[id].ElectricPower) || !CoinBonuses.ContainsKey(HiddenObjects[id].Monster))
					{
						throw Bad("linked regions");
					}
				}
				BrutePaths = Brutes.Values.ToDictionary((Actor b) => b.Id, (Actor b) => OrderBrutePath((from i in Enumerable.Range(0, pvfTotalWarCatalog.Layout.Count)
					where pvfTotalWarCatalog.Layout[i] == b.Region
					select new Cell(i % 7, i / 7)).ToArray()));
				string s = string.Join("\n", scripts.SelectMany((KeyValuePair<string, IReadOnlyList<PvfToken>> keyValuePair) => new string[1] { keyValuePair.Key }.Concat(keyValuePair.Value.Select((PvfToken t) => $"{t.Kind}|{t.Bits}|{t.Text}"))));
				Fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();
				return;
			}
		}
		throw Bad("world layout");
		IReadOnlyDictionary<int, Actor> Actors(string tag, string? regionTag)
		{
			return (from b in PvfSpecialFields.Blocks(scope, tag)
				select new Actor(NonNegative(b, "id"), NonNegative(b, "monster index"), OptionalText(b, "dungeon symbol"), (regionTag == null) ? null : PvfSpecialFields.Text(b, regionTag))).ToDictionary((Actor a) => a.Id);
		}
		Area Location(string field)
		{
			int[] array2 = PvfSpecialFields.Integers(script, field);
			if (array2.Length != 4 || array2.Any((int n) => n < 0))
			{
				throw Bad(field);
			}
			return new Area(array2[0], array2[1], array2[2], array2[3]);
		}
		int Number(string field)
		{
			return NonNegative(script, field);
		}
		Cell Position(string field)
		{
			int[] array2 = PvfSpecialFields.Integers(dungeon, field);
			if (array2.Length != 2 || !maps.ContainsKey(new Cell(array2[0], array2[1])))
			{
				throw Bad(field);
			}
			return new Cell(array2[0], array2[1]);
		}
		IReadOnlyList<PvfToken> Read(string path)
		{
			path = path.Replace('\\', '/').ToLowerInvariant();
			if (!scripts.TryGetValue(path, out IReadOnlyList<PvfToken> value3))
			{
				scripts.Add(path, value3 = read(path));
			}
			return value3;
		}
	}

	private static int NonNegative(IReadOnlyList<PvfToken> tokens, string field)
	{
		int num = PvfSpecialFields.Integer(tokens, field);
		if (num < 0)
		{
			throw Bad(field);
		}
		return num;
	}

	private static IReadOnlyList<PvfToken> Block(IReadOnlyList<PvfToken> tokens, string name)
	{
		return PvfSpecialFields.Blocks(tokens, name).Single();
	}

	private static string? OptionalText(IReadOnlyList<PvfToken> tokens, string name)
	{
		if (PvfSpecialFields.Field(tokens, name).Count != 0)
		{
			return PvfSpecialFields.Text(tokens, name);
		}
		return null;
	}

	private static Dictionary<int, int> Pairs(IReadOnlyList<PvfToken> tokens, string name)
	{
		int[] array = PvfSpecialFields.Integers(tokens, name);
		if (array.Length % 2 != 0 || array.Any((int n) => n < 0))
		{
			throw Bad(name);
		}
		return array.Chunk(2).ToDictionary((int[] r) => r[0], (int[] r) => r[1]);
	}

	private static InvalidDataException Bad(string field)
	{
		return new InvalidDataException("Invalid current Total War " + field);
	}

	private static IReadOnlyList<Cell> OrderBrutePath(Cell[] cells)
	{
		if (cells.Length < 2 || cells.Distinct().Count() != cells.Length)
		{
			throw Bad("brute path");
		}
		float num = (float)cells.Sum((Cell c) => c.X) / (float)cells.Length;
		float num2 = (float)cells.Sum((Cell c) => c.Y) / (float)cells.Length;
		List<Cell> list = cells.ToList();
		List<Cell> list2 = new List<Cell>();
		list2.Add(list[list.Count - 1]);
		List<Cell> list3 = list2;
		list.RemoveAt(list.Count - 1);
		while (list.Count > 0)
		{
			Cell cell = list3[list3.Count - 1];
			Cell[] source;
			if ((float)cell.X >= num)
			{
				source = (((float)cell.Y <= num2) ? new Cell[2]
				{
					new Cell(cell.X + 1, cell.Y),
					new Cell(cell.X, cell.Y + 1)
				} : new Cell[2]
				{
					new Cell(cell.X, cell.Y + 1),
					new Cell(cell.X - 1, cell.Y)
				});
			}
			else
			{
				source = (((float)cell.Y >= num2) ? new Cell[2]
				{
					new Cell(cell.X - 1, cell.Y),
					new Cell(cell.X, cell.Y - 1)
				} : new Cell[2]
				{
					new Cell(cell.X, cell.Y - 1),
					new Cell(cell.X + 1, cell.Y)
				});
			}
			Cell item = source.FirstOrDefault(list.Contains) ?? throw Bad("noncontiguous brute path");
			list3.Add(item);
			list.Remove(item);
		}
		Cell cell2 = list3[list3.Count - 1];
		Cell cell3 = list3[0];
		if (Math.Abs(cell2.X - cell3.X) + Math.Abs(cell2.Y - cell3.Y) != 1)
		{
			throw Bad("open brute path");
		}
		return list3.AsReadOnly();
	}

	public (Cell Destination, byte Direction) NextBruteCell(int id, Cell current, byte direction, IReadOnlySet<Cell> named)
	{
		if (direction > 1 || !BrutePaths.TryGetValue(id, out IReadOnlyList<Cell> value))
		{
			throw Bad("brute direction");
		}
		int num = value.ToList().IndexOf(current);
		if (num < 0)
		{
			throw Bad("brute position");
		}
		for (int i = 0; i <= value.Count; i++)
		{
			Cell cell = value[(num + ((direction == 1) ? 1 : (value.Count - 1))) % value.Count];
			if (!named.Contains(cell))
			{
				return (Destination: cell, Direction: direction);
			}
			direction = ((direction == 0) ? ((byte)1) : ((byte)0));
		}
		throw Bad("blocked brute path");
	}
}
