using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Game.Protocol;

namespace DNF115CN.Game.SpecialDungeons;

public sealed class SolidarisRoute
{
	public sealed record Ship(PvfSeonDungeon.Cell Cell, int Type, bool Yujin, bool Cleared);

	public sealed record Buff(int Type, int Level, int Uses, DateTimeOffset? AvailableAt);

	public sealed record Checkpoint(string RulesHash, int Difficulty, Ship?[][] Stages, int InitialBuff, PvfSeonDungeon.Cell[] Visits, Buff[] Buffs);

	private readonly PvfSolidarisCatalog rules;

	private readonly Ship?[][] stages;

	private readonly List<PvfSeonDungeon.Cell> visits = new List<PvfSeonDungeon.Cell>();

	private readonly Dictionary<int, Buff> buffs = Enumerable.Range(1, 4).ToDictionary((int i) => i, (int i) => new Buff(i, 0, 0, null));

	public int Difficulty { get; }

	public int InitialBuff { get; }

	public int Stage => visits.Count - 1;

	public PvfSeonDungeon.Cell Position
	{
		get
		{
			List<PvfSeonDungeon.Cell> list = visits;
			return list[list.Count - 1];
		}
	}

	public bool Complete
	{
		get
		{
			if (Stage == stages.Length - 1)
			{
				return Current.Cleared;
			}
			return false;
		}
	}

	public IReadOnlyList<Buff> Buffs => buffs.Values.OrderBy((Buff b) => b.Type).ToArray();

	public Ship?[][] Stages => stages.Select((Ship[] s) => s.ToArray()).ToArray();

	public Ship Current => stages[Stage].Single((Ship s) => s?.Cell == Position);

	public SolidarisRoute(PvfSolidarisCatalog rules, int difficulty, Random random)
	{
		this.rules = rules;
		Difficulty = difficulty;
		if (!rules.Layouts.TryGetValue(difficulty, out PvfSolidarisCatalog.Layout[] value))
		{
			throw Bad("difficulty");
		}
		HashSet<PvfSeonDungeon.Cell> used = new HashSet<PvfSeonDungeon.Cell>();
		stages = new Ship[value.Length][];
		for (int num = 0; num < value.Length; num++)
		{
			PvfSolidarisCatalog.Layout layout = value[num];
			PvfSeonDungeon.Cell[] array = rules.Candidates[layout.Candidate].Where((PvfSeonDungeon.Cell c) => !used.Contains(c)).ToArray();
			random.Shuffle(array);
			int num2 = random.Next(layout.Minimum, layout.Maximum + 1);
			if (array.Length < num2)
			{
				throw Bad("route exhausts candidates");
			}
			int num3 = (layout.Yujin ? random.Next(num2) : (-1));
			stages[num] = new Ship[3];
			for (int num4 = 0; num4 < num2; num4++)
			{
				PvfSeonDungeon.Cell cell = array[num4];
				used.Add(cell);
				PvfSolidarisCatalog.Ship ship = rules.Ships[cell];
				stages[num][num2 switch
				{
					2 => num4 * 2, 
					1 => 1, 
					_ => num4, 
				}] = new Ship(cell, ship.Type, num4 == num3, Cleared: false);
			}
		}
		visits.Add(stages[0].Single((Ship s) => (object)s != null).Cell);
		InitialBuff = random.Next(1, 5);
	}

	private SolidarisRoute(PvfSolidarisCatalog rules, Checkpoint s)
	{
		this.rules = rules;
		Difficulty = s.Difficulty;
		InitialBuff = s.InitialBuff;
		stages = s.Stages.Select((Ship[] r) => r.ToArray()).ToArray();
		visits.AddRange(s.Visits);
		Buff[] array = s.Buffs;
		foreach (Buff buff in array)
		{
			buffs[buff.Type] = buff;
		}
	}

	public bool CanMove(PvfSeonDungeon.Cell target)
	{
		if (!Current.Cleared || Complete || Stage + 1 >= stages.Length)
		{
			return false;
		}
		int num = Array.FindIndex(stages[Stage], (Ship s) => s?.Cell == Position);
		int num2 = Array.FindIndex(stages[Stage + 1], (Ship s) => s?.Cell == target);
		if (num2 >= 0)
		{
			return Math.Abs(num - num2) <= 1;
		}
		return false;
	}

	public bool Move(PvfSeonDungeon.Cell target)
	{
		if (!CanMove(target))
		{
			return false;
		}
		visits.Add(target);
		return true;
	}

	public byte MovementDirection(PvfSeonDungeon.Cell target)
	{
		if (!CanMove(target))
		{
			throw Bad("unconnected destination");
		}
		int num = Array.FindIndex(stages[Stage], (Ship s) => s?.Cell == Position);
		int num2 = Array.FindIndex(stages[Stage + 1], (Ship s) => s?.Cell == target);
		if (num2 >= num)
		{
			if (num2 <= num)
			{
				return 1;
			}
			return 3;
		}
		return 2;
	}

	public bool ClearRoom()
	{
		if (Current.Cleared)
		{
			return false;
		}
		int num = Array.FindIndex(stages[Stage], (Ship s) => s?.Cell == Position);
		Ship current = Current;
		stages[Stage][num] = current with
		{
			Cleared = true
		};
		int key = ((Stage == 0) ? InitialBuff : current.Type);
		buffs[key] = buffs[key]with
		{
			Level = Math.Min(rules.MaximumBuffLevel, buffs[key].Level + Increment(Stage, current))
		};
		return true;
	}

	private int Increment(int stage, Ship ship)
	{
		if (stage != 0)
		{
			if (!ship.Yujin)
			{
				return rules.NormalBuffIncrement;
			}
			return rules.YujinBuffIncrement;
		}
		return rules.StartBuffIncrement;
	}

	public bool UseBuff(int type, DateTimeOffset now)
	{
		if (Complete || !buffs.TryGetValue(type, out Buff buff) || buff.Level == 0 || buff.AvailableAt > now)
		{
			return false;
		}
		int serverMilliseconds = rules.Buffs.Single((PvfSolidarisCatalog.Buff b) => b.ShipType == type && b.Level == buff.Level).ServerMilliseconds;
		buffs[type] = buff with
		{
			Uses = checked(buff.Uses + 1),
			AvailableAt = now.AddMilliseconds(serverMilliseconds)
		};
		return true;
	}

	public Checkpoint Capture()
	{
		return new Checkpoint(rules.Fingerprint, Difficulty, Stages, InitialBuff, visits.ToArray(), Buffs.ToArray());
	}

	public static SolidarisRoute Restore(PvfSolidarisCatalog rules, Checkpoint s)
	{
		PvfSolidarisCatalog.Layout[] value = default(PvfSolidarisCatalog.Layout[]);
		bool flag = s.RulesHash != rules.Fingerprint || !rules.Layouts.TryGetValue(s.Difficulty, out value) || s.Stages.Length != value.Length || s.Stages.Any((Ship[] r) => r.Length != 3);
		if (!flag)
		{
			int initialBuff = s.InitialBuff;
			bool flag2 = ((initialBuff < 1 || initialBuff > 4) ? true : false);
			flag = flag2;
		}
		if (flag || s.Visits.Length < 1 || s.Visits.Length > s.Stages.Length || s.Visits[0] != rules.Common.Start || s.Buffs.Length != 4 || !s.Buffs.Select((Buff b) => b.Type).Order().SequenceEqual(Enumerable.Range(1, 4)))
		{
			throw Bad("checkpoint shape");
		}
		Ship[] array = (from r in s.Stages.SelectMany((Ship[] r) => r)
			where (object)r != null
			select (r)).ToArray();
		if (array.Select((Ship r) => r.Cell).Distinct().Count() != array.Length)
		{
			throw Bad("repeated room");
		}
		for (int stage = 0; stage < s.Stages.Length; stage++)
		{
			Ship[] array2 = s.Stages[stage];
			PvfSolidarisCatalog.Layout rule = value[stage];
			Ship[] array3 = (from r in array2
				where (object)r != null
				select (r)).ToArray();
			if (array3.Length < rule.Minimum || array3.Length > rule.Maximum || array3.Count((Ship r) => r.Yujin) != (rule.Yujin ? 1 : 0) || array3.Any((Ship r) => !rules.Candidates[rule.Candidate].Contains(r.Cell) || !rules.Ships.TryGetValue(r.Cell, out PvfSolidarisCatalog.Ship value2) || r.Type != value2.Type || (r.Cleared && (stage >= s.Visits.Length || s.Visits[stage] != r.Cell))) || (array3.Length == 1 && (object)array2[1] == null) || (array3.Length == 2 && (object)array2[1] != null))
			{
				throw Bad("checkpoint layout");
			}
			if (stage < s.Visits.Length)
			{
				int num = Array.FindIndex(array2, (Ship r) => r?.Cell == s.Visits[stage]);
				if (num < 0 || (stage < s.Visits.Length - 1 && !array2[num].Cleared) || (stage > 0 && Math.Abs(num - Array.FindIndex(s.Stages[stage - 1], (Ship r) => r?.Cell == s.Visits[stage - 1])) > 1))
				{
					throw Bad("checkpoint route");
				}
			}
		}
		SolidarisRoute solidarisRoute = new SolidarisRoute(rules, s);
		int[] levels = new int[5];
		int stage2;
		for (stage2 = 0; stage2 < s.Visits.Length; stage2++)
		{
			Ship ship = s.Stages[stage2].Single((Ship r) => r?.Cell == s.Visits[stage2]);
			if (ship.Cleared)
			{
				int num2 = ((stage2 == 0) ? s.InitialBuff : ship.Type);
				levels[num2] = Math.Min(rules.MaximumBuffLevel, levels[num2] + solidarisRoute.Increment(stage2, ship));
			}
		}
		if (s.Buffs.Any((Buff b) => b.Level != levels[b.Type] || b.Uses < 0 || b.Uses == 0 != !b.AvailableAt.HasValue || (b.Uses > 0 && b.Level == 0)))
		{
			throw Bad("checkpoint buffs");
		}
		return solidarisRoute;
	}

	private static InvalidDataException Bad(string name)
	{
		return new InvalidDataException("Invalid Solidaris route: " + name);
	}
}
