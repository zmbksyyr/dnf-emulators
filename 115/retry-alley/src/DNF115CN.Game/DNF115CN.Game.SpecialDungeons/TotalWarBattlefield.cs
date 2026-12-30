using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Game.Protocol;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.SpecialDungeons;

public sealed class TotalWarBattlefield
{
	public sealed record Checkpoint(TotalWarCn115.Cell[] Cells, int[] Gauges, int[] InitialGauges, int[] Dragons, int[] Named, int[] Hidden, int[] Brutes, ulong RandomState)
	{
		public Patrol[] Patrols { get; init; } = Array.Empty<Patrol>();
	}

	public sealed record Kill(int Monster, int? Dragon, bool ResetPotions, bool ClearRegion);

	public sealed record Patrol(int Id, byte Direction, DateTimeOffset Began, int Seconds, DateTimeOffset? PausedAt = null)
	{
		public DateTimeOffset Due => Began.AddSeconds(Seconds);
	}

	private readonly PvfTotalWarCatalog rules;

	private readonly TotalWarCn115.Cell[] cells;

	private readonly int[] gauges;

	private readonly int[] initialGauges;

	private readonly HashSet<int> dragons = new HashSet<int>();

	private readonly HashSet<int> named = new HashSet<int>();

	private readonly HashSet<int> hidden = new HashSet<int>();

	private readonly HashSet<int> brutes = new HashSet<int>();

	private ulong randomState;

	private readonly Dictionary<int, Patrol> patrols = new Dictionary<int, Patrol>();

	public IReadOnlyList<TotalWarCn115.Cell> Cells => Array.AsReadOnly(cells);

	public IReadOnlyList<int> Gauges => Array.AsReadOnly(gauges);

	public IReadOnlySet<int> DefeatedDragons => dragons.ToHashSet();

	public int CoinLimit => checked(rules.CoinLimit + hidden.Sum((int id) => rules.CoinBonuses.GetValueOrDefault(rules.HiddenObjects[id].Monster)));

	public int Morale => Math.Min(rules.MoraleMaximum, hidden.Sum((int id) => rules.MoraleBonuses.GetValueOrDefault(rules.HiddenObjects[id].Monster)));

	public int MoraleAttackRate => rules.MoraleAttackRates.GetValueOrDefault(Morale);

	public IReadOnlyList<Patrol> Patrols => patrols.Values.OrderBy((Patrol p) => p.Id).ToArray();

	public TotalWarBattlefield(PvfTotalWarCatalog rules, ulong seed)
	{
		this.rules = rules;
		randomState = seed;
		cells = Enumerable.Repeat(new TotalWarCn115.Cell(0, 0, 0, 0), 49).ToArray();
		checked
		{
			foreach (PvfTotalWarCatalog.Local local in from l in rules.Locals.Values
				where l.Named.HasValue
				orderby l.Named
				select l)
			{
				int[] array = (from p in Enumerable.Range(0, 49)
					where rules.Layout[p] == local.Id
					select p).ToArray();
				if (array.Length < 3 || !local.Brute.HasValue)
				{
					throw new InvalidDataException("Total War region has no spawn space");
				}
				Shuffle(array);
				cells[array[0]] = cells[array[0]]with
				{
					Brute = (byte)local.Brute.Value
				};
				cells[array[1]] = cells[array[1]]with
				{
					Named = (byte)local.Named.Value
				};
				cells[array[2]] = cells[array[2]]with
				{
					Hidden = (byte)rules.NamedMonsters[local.Named.Value].HiddenObject
				};
			}
			gauges = rules.InitialGauges.ToArray();
			Shuffle(gauges);
			initialGauges = gauges.ToArray();
		}
	}

	private TotalWarBattlefield(PvfTotalWarCatalog rules, Checkpoint saved)
	{
		this.rules = rules;
		cells = saved.Cells.ToArray();
		gauges = saved.Gauges.ToArray();
		initialGauges = saved.InitialGauges.ToArray();
		dragons.UnionWith(saved.Dragons);
		named.UnionWith(saved.Named);
		hidden.UnionWith(saved.Hidden);
		brutes.UnionWith(saved.Brutes);
		randomState = saved.RandomState;
		Patrol[] array = saved.Patrols;
		foreach (Patrol patrol in array)
		{
			patrols.Add(patrol.Id, patrol);
		}
	}

	public int Map(PvfTotalWarCatalog.Cell cell)
	{
		int num = Index(cell);
		if (!rules.Maps.TryGetValue(cell, out var value))
		{
			throw new InvalidDataException("Unmapped Total War cell");
		}
		if (cells[num].Named != 0)
		{
			return rules.NamedMonsters[cells[num].Named].Map;
		}
		return value;
	}

	public int[] Actors(PvfTotalWarCatalog.Cell cell)
	{
		int num = Index(cell);
		TotalWarCn115.Cell cell2 = cells[num];
		List<int> list = new List<int>();
		if (rules.Locals.TryGetValue(rules.Layout[num], out PvfTotalWarCatalog.Local value))
		{
			int? dragon = value.Dragon;
			if (dragon.HasValue)
			{
				int valueOrDefault = dragon.GetValueOrDefault();
				if (!dragons.Contains(valueOrDefault))
				{
					list.Add(rules.Dragons[valueOrDefault].Monster);
				}
			}
		}
		if (cell2.Named != 0)
		{
			list.Add(rules.NamedMonsters[cell2.Named].Monster);
		}
		if (cell2.Brute != 0)
		{
			list.Add(rules.Brutes[cell2.Brute].Monster);
		}
		if (cell2.Hidden != 0)
		{
			list.Add(rules.HiddenObjects[cell2.Hidden].Monster);
		}
		return list.ToArray();
	}

	public Kill? RecordKill(PvfTotalWarCatalog.Cell cell, int monster)
	{
		int num = Index(cell);
		TotalWarCn115.Cell cell2 = cells[num];
		int? dragon = null;
		bool clearRegion = false;
		rules.Locals.TryGetValue(rules.Layout[num], out PvfTotalWarCatalog.Local value);
		int? num2 = value?.Dragon;
		if (num2.HasValue)
		{
			int valueOrDefault = num2.GetValueOrDefault();
			if (rules.Dragons[valueOrDefault].Monster == monster && dragons.Add(valueOrDefault))
			{
				dragon = valueOrDefault;
				cells[num] = cell2 with
				{
					Cleared = 1
				};
				ClearRegion(rules.Dragons[valueOrDefault].Region);
				clearRegion = true;
				foreach (PvfTotalWarCatalog.Electric item in rules.ElectricGauges.Values.Where((PvfTotalWarCatalog.Electric g) => !dragons.Contains(g.Dragon)))
				{
					gauges[item.Id - 1] = Math.Min(item.Maximum, checked(gauges[item.Id - 1] + 1));
				}
				goto IL_0268;
			}
		}
		if (cell2.Named != 0 && rules.NamedMonsters[cell2.Named].Monster == monster && named.Add(cell2.Named))
		{
			ClearRegion(rules.NamedMonsters[cell2.Named].Region);
			clearRegion = true;
		}
		else if (cell2.Brute != 0 && rules.Brutes[cell2.Brute].Monster == monster && brutes.Add(cell2.Brute))
		{
			cells[num] = cell2 with
			{
				Brute = 0
			};
			patrols.Remove(cell2.Brute);
		}
		else
		{
			if (cell2.Hidden == 0 || rules.HiddenObjects[cell2.Hidden].Monster != monster || !hidden.Add(cell2.Hidden))
			{
				return null;
			}
			cells[num] = cell2 with
			{
				Hidden = 0
			};
		}
		goto IL_0268;
		IL_0268:
		return new Kill(monster, dragon, rules.PotionResetMonsters.Contains(monster), clearRegion);
	}

	private void ClearRegion(string region)
	{
		for (int i = 0; i < cells.Length; i++)
		{
			if (rules.Layout[i] == region)
			{
				cells[i] = cells[i]with
				{
					Cleared = 1,
					Named = 0,
					Brute = 0
				};
			}
		}
		int[] array = patrols.Keys.Where((int id) => !cells.Any((TotalWarCn115.Cell c) => c.Brute == id)).ToArray();
		foreach (int key in array)
		{
			patrols.Remove(key);
		}
	}

	public Checkpoint Capture()
	{
		return new Checkpoint(cells.ToArray(), gauges.ToArray(), initialGauges.ToArray(), dragons.Order().ToArray(), named.Order().ToArray(), hidden.Order().ToArray(), brutes.Order().ToArray(), randomState)
		{
			Patrols = Patrols.ToArray()
		};
	}

	public static TotalWarBattlefield Restore(PvfTotalWarCatalog rules, Checkpoint saved)
	{
		if (saved.Cells.Length != 49 || saved.Cells.Any((TotalWarCn115.Cell c) => (object)c == null || c.Cleared > 1 || c.Named > 3 || c.Brute > 3 || c.Hidden > 3 || (c.Named != 0 && c.Brute != 0)) || saved.Patrols.Select((Patrol p) => p.Id).Distinct().Count() != saved.Patrols.Length || saved.Gauges.Length != 3 || saved.InitialGauges.Length != 3 || !saved.InitialGauges.Order().SequenceEqual(rules.InitialGauges.Order()) || new int[4][] { saved.Dragons, saved.Named, saved.Hidden, saved.Brutes }.Any((int[] s) => s.Distinct().Count() != s.Length || s.Any((int num3) => (num3 < 1 || num3 > 3) ? true : false)))
		{
			throw new InvalidDataException("Invalid Total War battlefield checkpoint");
		}
		TotalWarBattlefield totalWarBattlefield = new TotalWarBattlefield(rules, saved);
		int id;
		for (id = 1; id <= 3; id++)
		{
			string region = rules.NamedMonsters[id].Region;
			int num = Enumerable.Range(0, 49).Single((int i) => rules.Locals.TryGetValue(rules.Layout[i], out PvfTotalWarCatalog.Local value) && value.Dragon == id);
			bool flag = totalWarBattlefield.dragons.Contains(id) || totalWarBattlefield.named.Contains(id);
			if ((uint)saved.Cells[num].Cleared != (totalWarBattlefield.dragons.Contains(id) ? 1u : 0u) || saved.Cells.Count((TotalWarCn115.Cell c) => c.Named == id) != ((!flag) ? 1 : 0) || saved.Cells.Count((TotalWarCn115.Cell c) => c.Brute == id) != ((!flag && !totalWarBattlefield.brutes.Contains(id)) ? 1 : 0) || saved.Cells.Count((TotalWarCn115.Cell c) => c.Hidden == id) != ((!totalWarBattlefield.hidden.Contains(id)) ? 1 : 0) || saved.Gauges[id - 1] < saved.InitialGauges[id - 1] || saved.Gauges[id - 1] > rules.ElectricGauges[id].Maximum)
			{
				throw new InvalidDataException("Total War actors disagree with progression");
			}
			for (int num2 = 0; num2 < 49; num2++)
			{
				TotalWarCn115.Cell cell = saved.Cells[num2];
				if (((cell.Named == id || cell.Brute == id || cell.Hidden == id) && rules.Layout[num2] != region) || (rules.Layout[num2] == region && (uint)cell.Cleared != (flag ? 1u : 0u)))
				{
					throw new InvalidDataException("Total War actor moved outside its authored region");
				}
			}
		}
		totalWarBattlefield.ValidatePatrols();
		return totalWarBattlefield;
	}

	private static int Index(PvfTotalWarCatalog.Cell cell)
	{
		int x = cell.X;
		if (x >= 0 && x < 7)
		{
			x = cell.Y;
			if (x >= 0 && x < 7)
			{
				return cell.Y * 7 + cell.X;
			}
		}
		throw new InvalidDataException("Invalid Total War cell");
	}

	private void Shuffle(int[] values)
	{
		for (int num = values.Length - 1; num > 0; num--)
		{
			int num2 = Draw(num + 1);
			ref int reference = ref values[num];
			ref int reference2 = ref values[num2];
			int num3 = values[num2];
			int num4 = values[num];
			reference = num3;
			reference2 = num4;
		}
	}

	private int Draw(int maximum)
	{
		ulong num = (randomState += 11400714819323198485uL);
		long num2 = (long)(num ^ (num >> 30)) * -4658895280553007687L;
		long num3 = (num2 ^ (num2 >>> 27)) * -7723592293110705685L;
		return (int)((ulong)(num3 ^ (num3 >>> 31)) % (ulong)(uint)maximum);
	}

	public void StartPatrols(DateTimeOffset now)
	{
		if (patrols.Count != 0)
		{
			throw new InvalidDataException("Total War patrols already started");
		}
		foreach (int id in rules.Brutes.Keys.Order())
		{
			if (cells.Any((TotalWarCn115.Cell c) => c.Brute == id))
			{
				patrols.Add(id, new Patrol(id, 0, now, Delay()));
			}
		}
	}

	public bool AdvancePatrols(DateTimeOffset now, PvfTotalWarCatalog.Cell? occupied)
	{
		bool result = false;
		foreach (Patrol patrol2 in Patrols)
		{
			bool flag = BruteCell(patrol2.Id) == occupied;
			if (flag && !patrol2.PausedAt.HasValue)
			{
				patrols[patrol2.Id] = patrol2 with
				{
					PausedAt = ((now < patrol2.Due) ? now : patrol2.Due)
				};
				result = true;
			}
			else
			{
				if (flag)
				{
					continue;
				}
				DateTimeOffset? pausedAt = patrol2.PausedAt;
				if (pausedAt.HasValue)
				{
					DateTimeOffset valueOrDefault = pausedAt.GetValueOrDefault();
					if (now < valueOrDefault)
					{
						throw new InvalidDataException("Total War patrol clock moved backwards");
					}
					patrols[patrol2.Id] = patrol2 with
					{
						Began = patrol2.Began + (now - valueOrDefault),
						PausedAt = null
					};
					result = true;
				}
			}
		}
		int num = 0;
		while (true)
		{
			Patrol patrol = (from p in Patrols
				where !p.PausedAt.HasValue && p.Due <= now
				orderby p.Due, p.Id
				select p).FirstOrDefault();
			if ((object)patrol == null)
			{
				break;
			}
			if (num >= 4096)
			{
				throw new InvalidDataException("Total War patrol advance exceeds content time budget");
			}
			PvfTotalWarCatalog.Cell cell = BruteCell(patrol.Id);
			HashSet<PvfTotalWarCatalog.Cell> hashSet = (from i in Enumerable.Range(0, cells.Length)
				where cells[i].Named != 0
				select new PvfTotalWarCatalog.Cell(i % 7, i / 7)).ToHashSet();
			var (cell2, direction) = rules.NextBruteCell(patrol.Id, cell, patrol.Direction, hashSet);
			cells[Index(cell)] = cells[Index(cell)]with
			{
				Brute = 0
			};
			cells[Index(cell2)] = cells[Index(cell2)]with
			{
				Brute = checked((byte)patrol.Id)
			};
			patrols[patrol.Id] = new Patrol(patrol.Id, direction, patrol.Due, Delay(), (cell2 == occupied) ? new DateTimeOffset?(patrol.Due) : ((DateTimeOffset?)null));
			result = true;
			num++;
		}
		return result;
	}

	public PvfTotalWarCatalog.Cell BruteCell(int id)
	{
		int num = Array.FindIndex(cells, (TotalWarCn115.Cell c) => c.Brute == id);
		if (num < 0)
		{
			throw new InvalidDataException("Total War brute is absent");
		}
		return new PvfTotalWarCatalog.Cell(num % 7, num / 7);
	}

	internal void ReleasePatrol(int id, DateTimeOffset now)
	{
		if (patrols.TryGetValue(id, out Patrol value))
		{
			DateTimeOffset? pausedAt = value.PausedAt;
			if (pausedAt.HasValue)
			{
				DateTimeOffset valueOrDefault = pausedAt.GetValueOrDefault();
				patrols[id] = value with
				{
					Began = value.Began + (now - valueOrDefault),
					PausedAt = null
				};
			}
		}
	}

	private int Delay()
	{
		return rules.BruteMoveSeconds[Draw(rules.BruteMoveSeconds.Length)];
	}

	private void ValidatePatrols()
	{
		if (patrols.Any<KeyValuePair<int, Patrol>>((KeyValuePair<int, Patrol> p) => p.Key != p.Value.Id || !rules.Brutes.ContainsKey(p.Key) || p.Value.Direction > 1 || !cells.Any((TotalWarCn115.Cell c) => c.Brute == p.Key) || !rules.BruteMoveSeconds.Contains(p.Value.Seconds) || p.Value.PausedAt < p.Value.Began || p.Value.PausedAt > p.Value.Due))
		{
			throw new InvalidDataException("Invalid Total War patrol checkpoint");
		}
	}
}
