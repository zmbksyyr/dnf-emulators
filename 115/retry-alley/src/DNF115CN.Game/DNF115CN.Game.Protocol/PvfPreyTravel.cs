using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfPreyTravel
{
	public sealed record Area(int Id, RaidTownPosition Placement, int[] Neighbours, bool Entrance);

	public const int Ship = 3;

	public const int Defence = 5;

	public const int Assault = 4;

	private readonly Dictionary<int, Area> areas;

	public int Town { get; }

	public int Waiting { get; }

	public static int BoardingDeck(RaidPhase phase, int dungeon)
	{
		if (!phase.Rules.Prey.DefenceWeights.ContainsKey(dungeon) && !phase.Rules.Dungeons.Any((RaidRules.Dungeon d) => d.Id == dungeon && d.Type == "boss"))
		{
			return 4;
		}
		return 5;
	}

	public PvfPreyTravel(PvfGameContent content, PvfRaidCatalog raid)
		: this(raid, content.Source.Read(content.Documents.Resolve("town", content.Documents.Index("town")[raid.Integers("waiting room")[0]])).ToArray(), (string path) => content.Source.Read(content.Documents.Resolve("map", path)).ToArray())
	{
	}

	public PvfPreyTravel(PvfRaidCatalog raid, PvfToken[] town, Func<string, PvfToken[]> readMap)
	{
		if (!raid.IsPrey)
		{
			throw new ArgumentException("Prey travel requires its raid catalog");
		}
		int[] array = raid.Integers("waiting room");
		Town = array[0];
		Waiting = array[1];
		areas = new Dictionary<int, Area>();
		for (int i = 0; i < town.Length; i++)
		{
			if (town[i].Label != "area" || town[i].Kind != 3)
			{
				continue;
			}
			int num = Array.FindIndex(town, i + 1, (PvfToken t) => t.Label == "/area");
			if (num < i + 3 || !town[i + 1].IsInteger || town[i + 2].Kind != 6)
			{
				throw new InvalidDataException("Invalid Prey town area");
			}
			int bits = town[i + 1].Bits;
			bool flag = bits != Waiting;
			if (flag)
			{
				bool flag2 = (uint)(bits - 3) <= 2u;
				flag = !flag2;
			}
			if (flag)
			{
				i = num;
				continue;
			}
			IReadOnlyList<PvfSection> readOnlyList = PvfTokens.Sections(readMap(town[i + 2].Text), quotedLabels: false);
			int[][] source = (from r in Rows(readOnlyList, "virtual movable area", 4)
				where r[2] > 0 && r[3] > 0
				select r).ToArray();
			int[][] source2 = Rows(readOnlyList, "town movable area", 6).ToArray();
			int[] array2 = source.OrderByDescending((int[] r) => (long)r[2] * (long)r[3]).FirstOrDefault() ?? throw new InvalidDataException("Prey area has no standing rectangle");
			checked
			{
				int num2 = array2[0] + unchecked(array2[2] / 2);
				int num3 = array2[1] + unchecked(array2[3] / 2);
				flag = ((num2 < 0 || num2 > 65535) ? true : false);
				bool flag2 = flag;
				if (!flag2)
				{
					bool flag3 = ((num3 < 0 || num3 > 65535) ? true : false);
					flag2 = flag3;
				}
				if (flag2)
				{
					throw new InvalidDataException("Prey placement exceeds CN coordinates");
				}
				areas.Add(bits, new Area(bits, new RaidTownPosition(Town, bits, num2, num3), (from r in source2
					where r[4] == Town
					select r[5]).Distinct().ToArray(), readOnlyList.Any((PvfSection f) => f.Name == "dungeon start area" && f.Integers.Length == 4)));
				i = num;
			}
		}
		if (!areas.ContainsKey(Waiting) || !areas.ContainsKey(3) || !areas.ContainsKey(5) || !areas.ContainsKey(4) || !areas[5].Entrance || !areas[4].Entrance || areas[3].Entrance || !areas[3].Neighbours.Contains(5) || !areas[3].Neighbours.Contains(4))
		{
			throw new InvalidDataException("Current Prey deck topology is incomplete");
		}
	}

	private static IEnumerable<int[]> Rows(IReadOnlyList<PvfSection> fields, string name, int width)
	{
		foreach (PvfSection item in fields.Where((PvfSection f) => f.Name == name))
		{
			int[] values = item.Integers;
			if (item.Values.Any((PvfToken t) => !t.IsInteger) || values.Length % width != 0)
			{
				throw new InvalidDataException("Invalid Prey town geometry: " + name);
			}
			for (int i = 0; i < values.Length; i += width)
			{
				yield return values[i..(i + width)];
			}
		}
	}

	public bool CanMove(int from, int to)
	{
		if (areas.TryGetValue(from, out Area value))
		{
			if (from != to)
			{
				return value.Neighbours.Contains(to);
			}
			return true;
		}
		return false;
	}

	public bool IsDeck(int area)
	{
		if ((uint)(area - 3) <= 2u)
		{
			return true;
		}
		return false;
	}

	public RaidTownPosition Placement(int area)
	{
		if (!areas.TryGetValue(area, out Area value))
		{
			throw new InvalidDataException("Unknown Prey town area");
		}
		return value.Placement;
	}

	public RaidTownPosition Return(RaidRun run)
	{
		RaidRun.Status state = run.State;
		bool flag = (uint)(state - 5) <= 2u;
		return Placement((flag || (run.State == RaidRun.Status.PhaseResult && run.PhaseIndex == run.Rules.Phases.Length - 1)) ? Waiting : 3);
	}
}
