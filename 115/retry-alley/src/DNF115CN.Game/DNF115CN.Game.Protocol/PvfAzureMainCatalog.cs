using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfAzureMainCatalog : ITimedSoloCatalog
{
    string ITimedSoloCatalog.StorageKey => DNF115CN.Game.SpecialDungeons.AzureMainRunStore.Content;
    uint ITimedSoloCatalog.StartContent => checked((uint)DNF115CN.Protocol.Game.AzureMainCn115.StartContent);
    byte ITimedSoloCatalog.PartyMode => DNF115CN.Protocol.Game.AzureMainCn115.PartyMode;
    int ITimedSoloCatalog.ChannelType => 102;

	public sealed record Position(int X, int Y);

	public sealed record Grid(string Kind, Position Start, Position[] Cells);

	public sealed record Kraken(int Monster, Position Position, int DeathMonster);

	public sealed record Maze(int Index, int Weight, Position Start, Position Boss, Cell[] Cells);

	public sealed record Cell(string Kind, Position Position, int Map);

	public sealed record Warp(Position From, Position To);

	public const string Path = "contents/2025/azuremain/etc/main.cos";

	public const string DungeonPath = "contents/2025/azuremain/dungeon/azuremain.dgn";

	public int Dungeon { get; }

	public int CounterDungeon { get; }

	public int MinimumLevel { get; }

	public int BasisLevel { get; }

	public int Fatigue { get; }

	public int TimeLimitSeconds { get; }

	public int StartSeconds { get; }

	public int WeeklyEntries { get; }

	public int WeeklyRewards { get; }

	public int SoloCoins { get; }

	public int PartyCoins { get; }

	public int Boss { get; }

	public int DisconnectSeconds { get; }

	public PvfLegionCatalog.Area Recruiting { get; }

	public PvfLegionCatalog.Area Waiting { get; }

	public Grid[] Grids { get; }

	public Kraken[] Krakens { get; }

	public Maze[] Mazes { get; }

	public Warp[] Warps { get; }

	public string RulesHash { get; }

	public PvfAzureMainCatalog(Func<string, IReadOnlyList<PvfToken>> read, IReadOnlyDictionary<int, string> dungeons)
	{
		IReadOnlyList<PvfToken> readOnlyList = read("contents/2025/azuremain/etc/main.cos");
		IReadOnlyList<PvfToken> readOnlyList2 = read("contents/2025/azuremain/dungeon/azuremain.dgn");
		Dungeon = dungeons.Single<KeyValuePair<int, string>>((KeyValuePair<int, string> r) => r.Value.Equals("contents/2025/azuremain/dungeon/azuremain.dgn", StringComparison.OrdinalIgnoreCase)).Key;
		if (Positive(readOnlyList, "dungeon index") != Dungeon || PvfSpecialFields.Text(readOnlyList2, "dungeon type") != "azure main")
		{
			throw Bad("dungeon identity");
		}
		CounterDungeon = Positive(readOnlyList, "incount dungeon index");
		MinimumLevel = Positive(readOnlyList, "need level");
		BasisLevel = Positive(readOnlyList2, "basis level");
		if (MinimumLevel != Positive(readOnlyList2, "minimum required level") || BasisLevel > 255)
		{
			throw Bad("levels");
		}
		Fatigue = Positive(readOnlyList, "need fatigue");
		TimeLimitSeconds = Positive(readOnlyList, "dungeon clear limit time");
		StartSeconds = Positive(readOnlyList, "start time");
		WeeklyEntries = Positive(readOnlyList, "weekly max dungeon incount");
		WeeklyRewards = Positive(readOnlyList, "weekly max reward count");
		DisconnectSeconds = Positive(readOnlyList, "disconnect wait time");
		Boss = Positive(readOnlyList, "last boss monster index");
		int[] array = PvfSpecialFields.Integers(readOnlyList, "start coin");
		if (array == null || array.Length != 2 || array[0] <= 0 || array[1] <= 0)
		{
			throw Bad("start coin");
		}
		SoloCoins = array[0];
		PartyCoins = array[1];
		Recruiting = Area(readOnlyList, "recruiting area");
		Waiting = Area(readOnlyList, "party waiting area");
		if (Recruiting.Town != Waiting.Town || Recruiting.Index == Waiting.Index)
		{
			throw Bad("waiting area");
		}
		Grids = PvfSpecialFields.Blocks(PvfSpecialFields.Blocks(readOnlyList, "dungeon").Single(), "grid").Select(delegate(IReadOnlyList<PvfToken> g)
		{
			int[] array2 = PvfSpecialFields.Integers(g, "coordinates");
			if (array2.Length == 0 || array2.Length % 2 != 0)
			{
				throw Bad("grid coordinates");
			}
			Position[] array3 = array2.Chunk(2).Select(Coordinate).ToArray();
			Position position = Coordinate(PvfSpecialFields.Integers(g, "start coordinate"));
			if (!array3.Contains(position) || array3.Distinct().Count() != array3.Length)
			{
				throw Bad("grid start/duplicates");
			}
			return new Grid(PvfSpecialFields.Text(g, "type"), position, array3);
		}).ToArray();
		if (Grids.Length == 0 || Grids.Select((Grid g) => g.Kind).Distinct().Count() != Grids.Length || Grids.SelectMany((Grid g) => g.Cells).Distinct().Count() != Grids.Sum((Grid g) => g.Cells.Length))
		{
			throw Bad("grids");
		}
		Krakens = (from k in PvfSpecialFields.Blocks(PvfSpecialFields.Blocks(readOnlyList, "kraken list").Single(), "kraken")
			select new Kraken(Positive(k, "index"), Coordinate(PvfSpecialFields.Integers(k, "show coordinate")), Positive(k, "died monster index"))).ToArray();
		if (Krakens.Length == 0 || Krakens.Any((Kraken k) => !Grids.SelectMany((Grid g) => g.Cells).Contains(k.Position)))
		{
			throw Bad("kraken placement");
		}
		PvfToken[] tokens = readOnlyList2.ToArray();
		int[] starts = (from p in tokens.Select((PvfToken t, int i) => (t: t, i: i))
			where p.t.Kind == 3 && p.t.Label == "maze info"
			select p.i).ToArray();
		Mazes = starts.Select(delegate(int start, int index)
		{
			PvfToken[] subArray = tokens[start..((index + 1 < starts.Length) ? starts[index + 1] : tokens.Length)];
			IReadOnlyList<PvfToken> readOnlyList3 = PvfSpecialFields.Field(subArray, "map specification");
			if (readOnlyList3.Count == 0 || readOnlyList3.Count % 4 != 0)
			{
				throw Bad("maze maps");
			}
			Cell[] array2 = readOnlyList3.Chunk(4).Select(delegate(PvfToken[] row)
			{
				string text = row[0].Text;
				if ((!(text == "map") && !(text == "boss")) || 1 == 0)
				{
					throw Bad("map kind");
				}
				return new Cell(row[0].Text, Coordinate(new int[2]
				{
					Number(row[1]),
					Number(row[2])
				}), Number(row[3]));
			}).ToArray();
			Position first = Coordinate(PvfSpecialFields.Integers(subArray, "default start map"));
			Position position = Coordinate(PvfSpecialFields.Integers(subArray, "boss map"));
			int num = PvfSpecialFields.Integer(subArray, "maze chance rate");
			if (num < 0 || array2.Any((Cell c) => c.Map <= 0) || array2.Select((Cell c) => c.Position).Distinct().Count() != array2.Length || !array2.Select((Cell c) => c.Position).ToHashSet().SetEquals(Grids.SelectMany((Grid g) => g.Cells)) || !array2.Any((Cell c) => c.Position == first) || array2.SingleOrDefault((Cell c) => c.Kind == "boss")?.Position != position)
			{
				throw Bad("maze identity/weight");
			}
			return new Maze(index, num, first, position, array2);
		}).ToArray();
		if (Mazes.Length == 0 || ((IEnumerable<Maze>)Mazes).Sum((Func<Maze, long>)((Maze m) => m.Weight)) == 0L)
		{
			throw Bad("playable maze weights");
		}
		Warps = (from w in PvfAdventureBuilder.Warps(tokens)
			select new Warp(new Position(w.Item1, w.Item2), new Position(w.Item3, w.Item4))).ToArray();
		if (Warps.Distinct().Count() != Warps.Length || Warps.Any((Warp w) => w.From == w.To || Mazes.Any((Maze m) => !m.Cells.Any((Cell c) => c.Position == w.From) || !m.Cells.Any((Cell c) => c.Position == w.To))))
		{
			throw Bad("warps");
		}
		RulesHash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new IReadOnlyList<PvfToken>[2] { readOnlyList, readOnlyList2 }.Select((IReadOnlyList<PvfToken> stream) => stream.Select((PvfToken t) => new { t.Kind, t.Bits, t.Text }).ToArray()).ToArray())));
	}

	public Maze SelectMaze(Random random)
	{
		long num = random.NextInt64(((IEnumerable<Maze>)Mazes).Sum((Func<Maze, long>)((Maze m) => m.Weight)));
		Maze[] mazes = Mazes;
		foreach (Maze maze in mazes)
		{
			num -= maze.Weight;
			if (num < 0)
			{
				return maze;
			}
		}
		throw Bad("maze selection");
	}

	private static Position Coordinate(int[] values)
	{
		if (values != null && values.Length == 2)
		{
			int num = values[0];
			if (num >= 0 && num <= 255)
			{
				int num2 = values[1];
				if (num2 >= 0 && num2 <= 255)
				{
					return new Position(values[0], values[1]);
				}
			}
		}
		throw Bad("coordinate extent");
	}

	private static PvfLegionCatalog.Area Area(IReadOnlyList<PvfToken> tokens, string label)
	{
		int[] array = PvfSpecialFields.Integers(tokens, label);
		if (array == null || array.Length != 4 || array[0] <= 0 || array[1] < 0 || array[2] < 0 || array[3] < 0)
		{
			throw Bad(label);
		}
		return new PvfLegionCatalog.Area(array[0], array[1], array[2], array[3]);
	}

	private static int Positive(IReadOnlyList<PvfToken> tokens, string label)
	{
		int num = PvfSpecialFields.Integer(tokens, label);
		if (num <= 0)
		{
			throw Bad(label);
		}
		return num;
	}

	private static int Number(PvfToken t)
	{
		if (!t.IsInteger)
		{
			throw Bad("integer");
		}
		return t.Bits;
	}

	private static InvalidDataException Bad(string detail)
	{
		return new InvalidDataException("Current CN Azure Main: " + detail);
	}
}
