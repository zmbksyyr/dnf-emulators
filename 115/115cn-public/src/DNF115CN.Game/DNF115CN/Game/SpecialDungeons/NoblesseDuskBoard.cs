using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Game.Protocol;

namespace DNF115CN.Game.SpecialDungeons;

public sealed class NoblesseDuskBoard
{
	public sealed record Grid(PvfSeonDungeon.Cell Cell, int Attribute, bool Bonus, bool Cleared);

	public sealed record Checkpoint(Grid[] Grids, int[] Buffs, bool BossDefeated);

	private readonly PvfNoblesseDuskCatalog rules;

	private readonly Dictionary<PvfSeonDungeon.Cell, Grid> grids = new Dictionary<PvfSeonDungeon.Cell, Grid>();

	private readonly HashSet<int> buffs = new HashSet<int>();

	public IReadOnlyList<Grid> Grids => (from g in grids.Values
		orderby g.Cell.Y, g.Cell.X
		select g).ToArray();

	public IReadOnlyList<int> Buffs => buffs.Order().ToArray();

	public bool BossDefeated { get; private set; }

	public NoblesseDuskBoard(PvfNoblesseDuskCatalog rules, Random random)
	{
		Random random2 = random;
		NoblesseDuskBoard noblesseDuskBoard = this;
		this.rules = rules;
		foreach (PvfNoblesseDuskCatalog.Fixed fixedGrid in rules.FixedGrids)
		{
			grids.Add(fixedGrid.Cell, new Grid(fixedGrid.Cell, fixedGrid.Attribute, Bonus: false, Cleared: false));
		}
		Add(rules.BuffCells, rules.BuffCount, (from a in rules.Attributes.Values
			where a.Kind == 0
			select a.Id).ToArray(), bonus: false);
		Add(rules.BonusCells, rules.BonusCount, rules.BonusAttributes.Select((PvfNoblesseDuskCatalog.Attribute a) => a.Id).ToArray(), bonus: true);
		grids.Add(rules.Common.Start, new Grid(rules.Common.Start, rules.StartAttribute, Bonus: false, Cleared: true));
		void Add(IReadOnlyList<PvfSeonDungeon.Cell> cells, int count, int[] choices, bool bonus)
		{
			PvfSeonDungeon.Cell[] array = cells.ToArray();
			random2.Shuffle(array);
			for (int i = 0; i < array.Length; i++)
			{
				grids.Add(array[i], new Grid(array[i], (i < count) ? choices[random2.Next(choices.Length)] : 0, bonus && i < count, Cleared: false));
			}
		}
	}

	public bool CanEnter(PvfSeonDungeon.Cell cell)
	{
		if (!BossDefeated)
		{
			if (!grids.ContainsKey(cell))
			{
				if (cell == rules.Common.Boss)
				{
					return rules.FixedGrids.All((PvfNoblesseDuskCatalog.Fixed f) => grids[f.Cell].Cleared);
				}
				return false;
			}
			return true;
		}
		return false;
	}

	public void Clear(PvfSeonDungeon.Cell cell)
	{
		if (!CanEnter(cell))
		{
			return;
		}
		if (cell == rules.Common.Boss)
		{
			BossDefeated = true;
			return;
		}
		Grid grid = grids[cell];
		if (!grid.Cleared)
		{
			if (rules.Attributes.TryGetValue(grid.Attribute, out PvfNoblesseDuskCatalog.Attribute value) && value.Kind == 0)
			{
				buffs.Add(value.Id);
			}
			grids[cell] = grid with
			{
				Cleared = true
			};
		}
	}

	public Checkpoint Capture()
	{
		return new Checkpoint(Grids.ToArray(), Buffs.ToArray(), BossDefeated);
	}

	public static NoblesseDuskBoard Restore(PvfNoblesseDuskCatalog rules, Checkpoint s)
	{
		NoblesseDuskBoard board = new NoblesseDuskBoard(rules, new Random(0));
		if (s.Grids.Length != board.grids.Count || s.Grids.Select((Grid g) => g.Cell).Distinct().Count() != s.Grids.Length || s.Grids.Any((Grid g) => !board.grids.ContainsKey(g.Cell) || g.Attribute < 0 || (g.Attribute != 0 && !rules.Attributes.ContainsKey(g.Attribute))) || rules.FixedGrids.Any((PvfNoblesseDuskCatalog.Fixed f) => !s.Grids.Any((Grid g) => g.Cell == f.Cell && g.Attribute == f.Attribute && !g.Bonus)) || !s.Grids.Any((Grid g) => g.Cell == rules.Common.Start && g.Attribute == rules.StartAttribute && g.Cleared && !g.Bonus) || s.Grids.Where((Grid g) => rules.BuffCells.Contains(g.Cell)).Any((Grid g) => g.Bonus || (g.Attribute != 0 && rules.Attributes[g.Attribute].Kind != 0)) || s.Grids.Where((Grid g) => rules.BonusCells.Contains(g.Cell)).Any((Grid g) => g.Bonus != (g.Attribute != 0) || (g.Attribute != 0 && !rules.BonusAttributes.Any((PvfNoblesseDuskCatalog.Attribute a) => a.Id == g.Attribute))) || s.Grids.Count((Grid g) => rules.BuffCells.Contains(g.Cell) && g.Attribute != 0) != rules.BuffCount || s.Grids.Count((Grid g) => g.Bonus) != rules.BonusCount || s.Buffs.Distinct().Count() != s.Buffs.Length)
		{
			throw Bad();
		}
		if (!(from g in s.Grids
			where g.Cleared && rules.Attributes.TryGetValue(g.Attribute, out PvfNoblesseDuskCatalog.Attribute value) && value.Kind == 0
			select g.Attribute).ToHashSet().SetEquals(s.Buffs) || (s.BossDefeated && rules.FixedGrids.Any((PvfNoblesseDuskCatalog.Fixed f) => !s.Grids.Single((Grid g) => g.Cell == f.Cell).Cleared)))
		{
			throw Bad();
		}
		board.grids.Clear();
		Grid[] array = s.Grids;
		foreach (Grid grid in array)
		{
			board.grids.Add(grid.Cell, grid);
		}
		board.buffs.UnionWith(s.Buffs);
		board.BossDefeated = s.BossDefeated;
		return board;
	}

	private static InvalidDataException Bad()
	{
		return new InvalidDataException("Invalid Noblesse Dusk checkpoint");
	}
}
