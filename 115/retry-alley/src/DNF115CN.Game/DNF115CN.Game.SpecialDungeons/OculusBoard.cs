using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Game.Protocol;

namespace DNF115CN.Game.SpecialDungeons;

public sealed class OculusBoard
{
	public sealed record Encounter(PvfSeonDungeon.Cell Cell, byte Type, int Monster);

	public sealed record Checkpoint(string RulesHash, int Mode, int Plan, int BossOrder, int NamedOrder, Encounter[] Encounters, PvfSeonDungeon.Cell[] Cleared);

	private readonly PvfOculusCatalog catalog;

	private readonly PvfOculusCatalog.Mode mode;

	private readonly Dictionary<PvfSeonDungeon.Cell, Encounter> encounters = new Dictionary<PvfSeonDungeon.Cell, Encounter>();

	private readonly HashSet<PvfSeonDungeon.Cell> cleared = new HashSet<PvfSeonDungeon.Cell>();

	public int Plan { get; }

	public int Mode => mode.Id;

	public int BossOrder { get; } = -1;

	public int NamedOrder { get; } = -1;

	public IReadOnlyList<Encounter> Encounters => (from e in encounters.Values
		orderby e.Cell.Y, e.Cell.X
		select e).ToArray();

	public IReadOnlySet<PvfSeonDungeon.Cell> Cleared => cleared.ToHashSet();

	public bool Complete => cleared.Contains(mode.BossCell);

	public int CoinBonus => Killed.Sum((int m) => mode.CoinBonuses.GetValueOrDefault(m));

	public int TimeBonusSeconds => Killed.Sum((int m) => checked(mode.Seconds * mode.TimeBonuses.GetValueOrDefault(m)) / 100);

	public bool ShopOpen => Killed.Contains(mode.ShopMonster);

	private HashSet<int> Killed => (from e in encounters.Values
		where e.Monster > 0 && cleared.Contains(e.Cell)
		select e.Monster).ToHashSet();

	public OculusBoard(PvfOculusCatalog catalog, int mode, Random random)
	{
		OculusBoard oculusBoard = this;
		this.catalog = catalog;
		this.mode = catalog.Modes[mode];
		Plan = -1;
		if (mode == 3)
		{
			BossOrder = random.Next(catalog.Abyss.BossOrders.Length);
			NamedOrder = random.Next(catalog.Abyss.NamedOrders.Length);
			for (int i = 0; i < catalog.Abyss.BossCells.Length; i++)
			{
				Add(catalog.Abyss.BossCells[i], Kind(catalog.Abyss.Bosses[catalog.Abyss.BossOrders[BossOrder][i]]), catalog.Abyss.Bosses[catalog.Abyss.BossOrders[BossOrder][i]]);
			}
			for (int j = 0; j < catalog.Abyss.NamedCells.Length; j++)
			{
				Add(catalog.Abyss.NamedCells[j], Kind(catalog.Abyss.Named[catalog.Abyss.NamedOrders[NamedOrder][j]]), catalog.Abyss.Named[catalog.Abyss.NamedOrders[NamedOrder][j]]);
			}
			Add(catalog.Abyss.Stair, 4, catalog.Abyss.Soryun);
		}
		else
		{
			Plan = random.Next(this.mode.Plans.Length);
			Queue<int> queue = Pool(this.mode.Seekers.Select((PvfOculusCatalog.Monster m) => m.Id));
			Queue<int> queue2 = Pool(this.mode.Imposters.Select((PvfOculusCatalog.Monster m) => m.Id));
			Queue<int> queue3 = Pool(this.mode.Kaiju.Select((PvfOculusCatalog.Monster m) => m.Id));
			PvfOculusCatalog.PlanRow[] array = this.mode.Plans[Plan];
			foreach (PvfOculusCatalog.PlanRow row in array)
			{
				PvfSeonDungeon.Cell[] array2 = (from m in this.mode.Maps
					where m.Floor == row.Floor - 1 && !oculusBoard.mode.Entrances.Contains(m.Cell)
					select m.Cell).ToArray();
				random.Shuffle(array2);
				int num2 = 0;
				for (int num3 = 0; num3 < row.Stairs; num3++)
				{
					Add(array2[num2++], 5, 0);
				}
				for (int num4 = 0; num4 < row.Seekers; num4++)
				{
					Add(array2[num2++], 1, queue.Dequeue());
				}
				for (int num5 = 0; num5 < row.Imposters; num5++)
				{
					Add(array2[num2++], 2, queue2.Dequeue());
				}
				for (int num6 = 0; num6 < row.Kaiju; num6++)
				{
					Add(array2[num2++], 3, queue3.Dequeue());
				}
				for (int num7 = 0; num7 < row.Soryun; num7++)
				{
					Add(array2[num2++], 4, this.mode.Soryun[random.Next(this.mode.Soryun.Length)]);
				}
			}
		}
		Add(this.mode.BossCell, 4, this.mode.Boss);
		Queue<int> Pool(IEnumerable<int> ids)
		{
			int[] array3 = ids.ToArray();
			random.Shuffle(array3);
			return new Queue<int>(array3);
		}
	}

	private OculusBoard(PvfOculusCatalog catalog, Checkpoint saved)
	{
		this.catalog = catalog;
		if (saved.RulesHash != catalog.Fingerprint || !catalog.Modes.TryGetValue(saved.Mode, out PvfOculusCatalog.Mode value))
		{
			throw Bad("identity");
		}
		mode = value;
		Plan = saved.Plan;
		BossOrder = saved.BossOrder;
		NamedOrder = saved.NamedOrder;
		if (saved.Encounters.Length > mode.Maps.Length || saved.Cleared.Distinct().Count() != saved.Cleared.Length || saved.Encounters.Select((Encounter e) => e.Cell).Distinct().Count() != saved.Encounters.Length || saved.Cleared.Any((PvfSeonDungeon.Cell c) => !mode.Maps.Any((PvfOculusCatalog.Map m) => m.Cell == c && m.Floor >= 0)))
		{
			throw Bad("positions");
		}
		Encounter[] array = saved.Encounters;
		foreach (Encounter encounter in array)
		{
			Add(encounter.Cell, encounter.Type, encounter.Monster);
		}
		if (!encounters.TryGetValue(mode.BossCell, out Encounter value2) || value2.Monster != mode.Boss || value2.Type != 4)
		{
			throw Bad("final boss");
		}
		if (mode.Id == 3)
		{
			if (Plan != -1 || BossOrder < 0 || BossOrder >= catalog.Abyss.BossOrders.Length || NamedOrder < 0 || NamedOrder >= catalog.Abyss.NamedOrders.Length || encounters.Count != catalog.Abyss.BossCells.Length + catalog.Abyss.NamedCells.Length + 2 || !encounters.TryGetValue(catalog.Abyss.Stair, out Encounter value3) || value3.Monster != catalog.Abyss.Soryun || value3.Type != 4)
			{
				throw Bad("abyss layout");
			}
			Check(catalog.Abyss.BossCells, catalog.Abyss.Bosses, catalog.Abyss.BossOrders[BossOrder]);
			Check(catalog.Abyss.NamedCells, catalog.Abyss.Named, catalog.Abyss.NamedOrders[NamedOrder]);
		}
		else
		{
			if (Plan < 0 || Plan >= mode.Plans.Length || BossOrder != -1 || NamedOrder != -1 || encounters.Values.Any((Encounter e) => mode.Entrances.Contains(e.Cell)))
			{
				throw Bad("spawn plan");
			}
			PvfOculusCatalog.PlanRow[] array2 = mode.Plans[Plan];
			foreach (PvfOculusCatalog.PlanRow row in array2)
			{
				Encounter[] floor = encounters.Values.Where((Encounter e) => Floor(e.Cell) == row.Floor - 1).ToArray();
				if (new int[5] { row.Seekers, row.Imposters, row.Kaiju, row.Soryun, row.Stairs }.Select((int n, int i) => floor.Count((Encounter e) => e.Type == i + 1) == n).Any((bool ok) => !ok))
				{
					throw Bad("floor population");
				}
			}
			(int, int[])[] array3 = new(int, int[])[4]
			{
				(1, mode.Seekers.Select((PvfOculusCatalog.Monster m) => m.Id).ToArray()),
				(2, mode.Imposters.Select((PvfOculusCatalog.Monster m) => m.Id).ToArray()),
				(3, mode.Kaiju.Select((PvfOculusCatalog.Monster m) => m.Id).ToArray()),
				(4, mode.Soryun)
			};
			for (int num = 0; num < array3.Length; num++)
			{
				(int, int[]) tuple = array3[num];
				int type = tuple.Item1;
				int[] ids = tuple.Item2;
				int[] array4 = (from e in encounters.Values
					where e.Type == type && e.Cell != mode.BossCell
					select e.Monster).ToArray();
				if (array4.Any((int id) => !ids.Contains(id)) || (type != 4 && array4.Distinct().Count() != array4.Length))
				{
					throw Bad("monster pool");
				}
			}
			if (encounters.Values.Any((Encounter e) => e.Cell != mode.BossCell && Floor(e.Cell) == mode.Entrances.Length - 1))
			{
				throw Bad("final floor population");
			}
		}
		cleared.UnionWith(saved.Cleared);
		foreach (PvfSeonDungeon.Cell item in cleared)
		{
			for (int num2 = 0; num2 < Floor(item); num2++)
			{
				if (!FloorUnlocked(num2))
				{
					throw Bad("floor clear prerequisites");
				}
			}
		}
		void Check(PvfSeonDungeon.Cell[] cells, int[] array5, int[] order)
		{
			for (int i = 0; i < cells.Length; i++)
			{
				if (!encounters.TryGetValue(cells[i], out Encounter value4) || value4.Monster != array5[order[i]] || value4.Type != Kind(value4.Monster))
				{
					throw Bad("abyss order");
				}
			}
		}
	}

	public static OculusBoard Restore(PvfOculusCatalog catalog, Checkpoint saved)
	{
		return new OculusBoard(catalog, saved);
	}

	public Checkpoint Capture()
	{
		return new Checkpoint(catalog.Fingerprint, mode.Id, Plan, BossOrder, NamedOrder, Encounters.ToArray(), (from c in cleared
			orderby c.Y, c.X
			select c).ToArray());
	}

	public int Floor(PvfSeonDungeon.Cell cell)
	{
		return mode.Maps.SingleOrDefault((PvfOculusCatalog.Map m) => m.Cell == cell)?.Floor ?? (-1);
	}

	public bool CanVisit(PvfSeonDungeon.Cell cell)
	{
		int num = Floor(cell);
		if (num < 0)
		{
			return false;
		}
		return Enumerable.Range(0, num).All(FloorUnlocked);
	}

	public bool CanMove(PvfSeonDungeon.Cell from, PvfSeonDungeon.Cell to, bool roomCleared)
	{
		if (Complete || !roomCleared || from == to || !CanVisit(from) || !CanVisit(to))
		{
			return false;
		}
		PvfOculusCatalog.Map map = mode.Maps.Single((PvfOculusCatalog.Map m) => m.Cell == from);
		PvfOculusCatalog.Map map2 = mode.Maps.Single((PvfOculusCatalog.Map m) => m.Cell == to);
		if (map.Floor != map2.Floor)
		{
			if (map.Warps.Contains(to) && IsStair(from))
			{
				return FloorUnlocked(map.Floor);
			}
			return false;
		}
		int num = to.X - from.X;
		int num2 = to.Y - from.Y;
		(int, int) tuple;
		switch (num)
		{
		case 1:
			if (num2 != 0)
			{
				goto default;
			}
			tuple = (1, 4);
			break;
		case -1:
			if (num2 != 0)
			{
				goto default;
			}
			tuple = (4, 1);
			break;
		case 0:
			if (num2 != -1)
			{
				if (num2 != 1)
				{
					goto default;
				}
				tuple = (8, 2);
				break;
			}
			tuple = (2, 8);
			break;
		default:
			tuple = (0, 0);
			break;
		}
		var (num3, num4) = tuple;
		if (num3 != 0 && (map.Doors & num3) != 0)
		{
			return (map2.Doors & num4) != 0;
		}
		return false;
	}

	public bool Clear(PvfSeonDungeon.Cell cell)
	{
		if (Complete || !CanVisit(cell))
		{
			return false;
		}
		return cleared.Add(cell);
	}

	private bool IsStair(PvfSeonDungeon.Cell cell)
	{
		if (encounters.TryGetValue(cell, out Encounter value))
		{
			if (value.Type != 5)
			{
				if (mode.Id == 3)
				{
					return value.Monster == catalog.Abyss.Soryun;
				}
				return false;
			}
			return true;
		}
		return false;
	}

	private bool FloorUnlocked(int floor)
	{
		if (encounters.Values.Any((Encounter e) => Floor(e.Cell) == floor && IsStair(e.Cell) && cleared.Contains(e.Cell)))
		{
			return encounters.Values.Where((Encounter e) => Floor(e.Cell) == floor && (e.Type == 4 || (mode.Id == 3 && catalog.Abyss.Bosses.Contains(e.Monster)))).All((Encounter e) => cleared.Contains(e.Cell));
		}
		return false;
	}

	private byte Kind(int monster)
	{
		if (!mode.Seekers.Any((PvfOculusCatalog.Monster m) => m.Id == monster))
		{
			if (!mode.Imposters.Any((PvfOculusCatalog.Monster m) => m.Id == monster))
			{
				if (!mode.Kaiju.Any((PvfOculusCatalog.Monster m) => m.Id == monster))
				{
					return 4;
				}
				return 3;
			}
			return 2;
		}
		return 1;
	}

	private void Add(PvfSeonDungeon.Cell cell, byte type, int monster)
	{
		bool flag = Floor(cell) < 0;
		if (!flag)
		{
			bool flag2 = ((type < 1 || type > 5) ? true : false);
			flag = flag2;
		}
		if (flag || ((type == 5) ? ((byte)monster != 0) : (monster <= 0)) || !encounters.TryAdd(cell, new Encounter(cell, type, monster)))
		{
			throw Bad("encounter");
		}
	}

	private static InvalidDataException Bad(string message)
	{
		return new InvalidDataException("Invalid Oculus board " + message);
	}
}
