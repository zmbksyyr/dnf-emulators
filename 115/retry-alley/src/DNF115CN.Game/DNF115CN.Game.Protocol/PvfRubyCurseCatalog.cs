using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfRubyCurseCatalog
{
	public sealed record FloorRule(int Floor, int Dungeon, int Difficulty, int Level, int Fatigue, MazeRule[] Mazes);

	public sealed record MazeRule(int[][] BossCells, int[] Bosses, bool MultipleBosses);

	public sealed record HiddenRule(int Dungeon, int Grade);

	public sealed record HiddenReward(int Grade, int FirstFloor, int LastFloor, int[][] Rolls);

	public sealed record JumpBand(int LastFloor, FrozenDictionary<int, int[]> Weights);

	public sealed record CompoundChance(int Grade, int Item, int Contribution, int Threshold, int Percent);

	public const string Path = "etc/curseofbloodyfruit/curseofbloodyfruitparameter.etc";

	public int World { get; }

	public int MinimumLevel { get; }

	public int MaximumFloor { get; }

	public int HiddenFatigue { get; }

	public int HiddenSpacing { get; }

	public int HiddenUpgradeRate { get; }

	public int HiddenBossRate { get; }

	public int[] HiddenMinimumFloors { get; }

	public FrozenDictionary<int, FloorRule> Floors { get; }

	public FrozenDictionary<int, HiddenRule> HiddenDungeons { get; }

	public FrozenDictionary<int, int[]> BossRewards { get; }

	public int[] BoxItems { get; }

	public HiddenReward[] HiddenRewards { get; }

	public JumpBand[] JumpBands { get; }

	public int[][] JumpRates { get; }

	public int[][] HiddenRates { get; }

	public int[][] HonorRewards { get; }

	public int[][] CompoundRates { get; }

	public int[][] CompoundLimits { get; }

	public string[] SourcePaths { get; }

	public string Fingerprint { get; }

	public PvfRubyCurseCatalog(Func<string, IReadOnlyList<PvfToken>> read, Func<string, int, string> resolve)
	{
		PvfRubyCurseCatalog pvfRubyCurseCatalog = this;
		SortedDictionary<string, IReadOnlyList<PvfToken>> inputs = new SortedDictionary<string, IReadOnlyList<PvfToken>>(StringComparer.Ordinal);
		IReadOnlyList<PvfToken> tokens = Read("etc/curseofbloodyfruit/curseofbloodyfruitparameter.etc");
		World = PvfSpecialFields.Integer(tokens, "worldmap index");
		MinimumLevel = PvfSpecialFields.Integer(tokens, "enterable level");
		MaximumFloor = PvfSpecialFields.Integer(tokens, "max floor count");
		int[][] array = (from r in Rows(tokens, "floor dungeon index", 2)
			orderby r[0]
			select r).ToArray();
		if (MaximumFloor <= 0 || World <= 0 || MinimumLevel <= 0 || array.Length != MaximumFloor || !array.Select((int[] r) => r[0]).SequenceEqual(Enumerable.Range(1, MaximumFloor)) || array.Any((int[] r) => r[1] <= 0) || array.Select((int[] r) => r[1]).Distinct().Count() != array.Length)
		{
			throw Bad("floor identities");
		}
		Floors = array.Select(delegate(int[] row)
		{
			PvfToken[] source = Read(resolve("dungeon", row[1])).ToArray();
			int[] starts = (from p in source.Select((PvfToken t, int i) => (t: t, i: i))
				where p.t.Kind == 3 && p.t.Label == "maze info"
				select p.i).ToArray();
			if (starts.Length == 0)
			{
				throw Bad("missing floor maze variants");
			}
			PvfToken[] subArray = source[..starts[0]];
			MazeRule[] mazes = Enumerable.Range(0, starts.Length).Select(delegate(int i)
			{
				IReadOnlyList<PvfToken> tokens2 = PvfSpecialFields.Blocks(source[starts[i]..((i + 1 < starts.Length) ? starts[i + 1] : source.Length)], "random boss map").Single();
				int[][] array6 = Rows(tokens2, "appear map", 2);
				int[] array7 = PvfSpecialFields.Integers(tokens2, "boss index");
				int[] array8 = PvfSpecialFields.Integers(tokens2, "multiple boss index");
				if (array7.Length != 0 && array8.Length != 0)
				{
					throw Bad("conflicting boss selectors");
				}
				if (array8.Length != 0)
				{
					array7 = array8;
				}
				if (array6.Length == 0 || array6.Any((int[] c) => c.Any((int v) => (v < 0 || v > 255) ? true : false)) || array6.Select((int[] c) => (c[0], c[1])).Distinct().Count() != array6.Length || array7.Length == 0 || array7.Any((int v) => v <= 0))
				{
					throw Bad("random boss selectors");
				}
				return new MazeRule(array6, array7, array8.Length != 0);
			}).ToArray();
			int num2 = PvfSpecialFields.Integer(subArray, "designate dungeon difficulty");
			int num3 = PvfSpecialFields.Integer(subArray, "basis level");
			int num4 = PvfSpecialFields.Integer(source, "use fatigue only start dungeon");
			bool flag = ((num2 < 0 || num2 > 255) ? true : false);
			bool flag2 = flag;
			if (!flag2)
			{
				bool flag3 = ((num3 < 1 || num3 > 255) ? true : false);
				flag2 = flag3;
			}
			if (flag2 || num4 < 0)
			{
				throw Bad("floor admission");
			}
			return new FloorRule(row[0], row[1], num2, num3, num4, mazes);
		}).ToFrozenDictionary((FloorRule f) => f.Floor);
		BoxItems = PvfSpecialFields.Integers(tokens, "boss reward item");
		if (BoxItems.Length == 0 || BoxItems.Any((int i) => i <= 0) || BoxItems.Distinct().Count() != BoxItems.Length)
		{
			throw Bad("reward identities");
		}
		int[][] array2 = Rows(tokens, "boss reward", BoxItems.Length + 1);
		if (array2.Length == 0 || array2.Any((int[] r) => !pvfRubyCurseCatalog.Floors.ContainsKey(r[0]) || !Weights(r[1..], partial: false)) || array2.Select((int[] r) => r[0]).Distinct().Count() != array2.Length)
		{
			throw Bad("boss reward weights");
		}
		BossRewards = array2.ToFrozenDictionary((int[] r) => r[0], (int[] r) => r[1..]);
		HonorRewards = Rows(tokens, "hornor reward", 5);
		CompoundRates = Rows(tokens, "reward compound rate", 3);
		CompoundLimits = Rows(tokens, "compound add info", 3);
		if (HonorRewards.Any((int[] r) => !pvfRubyCurseCatalog.Floors.ContainsKey(r[0]) || r[1] <= 0 || r.Skip(2).Any((int v) => v < 0)) || HonorRewards.Select((int[] r) => r[0]).Distinct().Count() != HonorRewards.Length || CompoundRates.Length != 4 || CompoundLimits.Length != 3 || CompoundRates.Any((int[] r) => r[0] <= 0 || r[2] <= 0) || CompoundRates.Take(CompoundLimits.Length).Any((int[] r) => r[1] < 0) || CompoundLimits.Any((int[] r) => r[0] < 2 || r[1] < r[0] || r[1] > 5 || r[2] < 0 || r[2] >= pvfRubyCurseCatalog.CompoundLimits.Length))
		{
			throw Bad("honor/compound tables");
		}
		int[][] array3 = Rows(tokens, "hidden dungeon info", 2);
		if (array3.Length < 2 || array3[..^1].Any((int[] r) => r.Any((int v) => v <= 0)) || array3[^1][0] <= 0 || array3[^1][1] != 0)
		{
			throw Bad("hidden identities");
		}
		HiddenRule[] array4 = array3[..^1].SelectMany((int[] r) => new HiddenRule[2]
		{
			new HiddenRule(r[0], 0),
			new HiddenRule(r[1], 1)
		}).Append(new HiddenRule(array3[^1][0], 2)).ToArray();
		if (array4.Select((HiddenRule r) => r.Dungeon).Distinct().Count() != array4.Length || array4.Any((HiddenRule r) => pvfRubyCurseCatalog.Floors.Values.Any((FloorRule f) => f.Dungeon == r.Dungeon)))
		{
			throw Bad("overlapping identities");
		}
		HiddenDungeons = array4.ToFrozenDictionary((HiddenRule r) => r.Dungeon);
		HiddenRule[] array5 = array4;
		foreach (HiddenRule hiddenRule in array5)
		{
			Read(resolve("dungeon", hiddenRule.Dungeon));
		}
		foreach (int item in BoxItems.Concat(CompoundRates.Select((int[] r) => r[0])).Concat(HonorRewards.Select((int[] r) => r[1])).Distinct())
		{
			Read(resolve("stackable", item));
		}
		HiddenFatigue = PvfSpecialFields.Integer(tokens, "use fatigue hidden dungeon");
		HiddenSpacing = PvfSpecialFields.Integer(tokens, "hidden prevent continuously appear");
		HiddenUpgradeRate = PvfSpecialFields.Integer(tokens, "hidden upgraded named rate");
		HiddenBossRate = PvfSpecialFields.Integer(tokens, "hidden boss rate");
		HiddenMinimumFloors = new string[3] { "named", "upgraded named", "boss" }.Select((string n) => PvfSpecialFields.Integer(tokens, "hidden minimum floor " + n)).ToArray();
		HiddenRates = Rows(tokens, "hidden dungeon rate", 3);
		if (HiddenFatigue < 0 || HiddenSpacing < 0 || HiddenUpgradeRate < 0 || HiddenBossRate < 0 || HiddenMinimumFloors.Any((int f) => !pvfRubyCurseCatalog.Floors.ContainsKey(f)) || !HiddenRates.Select((int[] r) => r[0]).SequenceEqual(Enumerable.Range(1, MaximumFloor)) || HiddenRates.Any((int[] r) => r.Skip(1).Any((int v) => v < 0)))
		{
			throw Bad("hidden parameters");
		}
		JumpRates = Rows(tokens, "jumping rate", 2);
		JumpBands = PvfSpecialFields.Blocks(tokens, "jumping floor rate").SelectMany((IReadOnlyList<PvfToken> b) => PvfSpecialFields.Blocks(b, "detail")).Select(delegate(IReadOnlyList<PvfToken> b)
		{
			if (b.Count == 0 || b.Any((PvfToken t) => !t.IsInteger))
			{
				throw Bad("jump band fields");
			}
			int[] array6 = b.Select((PvfToken t) => t.Bits).ToArray();
			Dictionary<int, int[]> dictionary = new Dictionary<int, int[]>();
			int num2 = 1;
			while (num2 < array6.Length)
			{
				int num3 = array6[num2++];
				if (num3 < 2 || num3 - 1 > array6.Length - num2)
				{
					throw Bad("jump distance");
				}
				int[] subArray = array6[num2..(num2 + num3 - 1)];
				num2 += num3 - 1;
				if (!Weights(subArray, partial: false) || !dictionary.TryAdd(num3, subArray))
				{
					throw Bad("jump weights");
				}
			}
			if (dictionary.Count == 0)
			{
				throw Bad("empty jump band");
			}
			return new JumpBand(array6[0], dictionary.ToFrozenDictionary());
		})
			.ToArray();
		if (JumpRates.Length == 0 || JumpRates.Any(delegate(int[] r)
		{
			bool flag = !pvfRubyCurseCatalog.Floors.ContainsKey(r[0]);
			if (!flag)
			{
				int num2 = r[1];
				bool flag2 = ((num2 < 0 || num2 > 100) ? true : false);
				flag = flag2;
			}
			return flag;
		}) || !JumpRates.Select((int[] r) => r[0]).SequenceEqual(JumpRates.Select((int[] r) => r[0]).Distinct().Order()) || JumpRates[^1][0] != MaximumFloor || !JumpBands.Select((JumpBand b) => b.LastFloor).SequenceEqual(JumpRates.Select((int[] r) => r[0])))
		{
			throw Bad("jump bands");
		}
		HiddenRewards = PvfSpecialFields.Blocks(tokens, "hidden reward").SelectMany((IReadOnlyList<PvfToken> b) => PvfSpecialFields.Blocks(b, "reward group")).SelectMany((IReadOnlyList<PvfToken> group, int grade2) => PvfSpecialFields.Blocks(group, "reward info").Select(delegate(IReadOnlyList<PvfToken> info)
		{
			int[][] array6 = Rows(info, "floor bound", 2);
			int[][] array7 = Rows(info, "reward table", pvfRubyCurseCatalog.BoxItems.Length);
			if (array6.Length != 1 || !pvfRubyCurseCatalog.Floors.ContainsKey(array6[0][0]) || !pvfRubyCurseCatalog.Floors.ContainsKey(array6[0][1]) || array6[0][0] > array6[0][1] || array7.Length == 0 || array7.Any((int[] r) => !Weights(r, partial: true)))
			{
				throw Bad("hidden rewards");
			}
			return new HiddenReward(grade2, array6[0][0], array6[0][1], array7);
		}))
			.ToArray();
		foreach (int grade in array4.Select((HiddenRule h) => h.Grade).Distinct())
		{
			if (!(from r in HiddenRewards
				where r.Grade == grade
				orderby r.FirstFloor
				select r).SelectMany((HiddenReward r) => Enumerable.Range(r.FirstFloor, r.LastFloor - r.FirstFloor + 1)).SequenceEqual(Enumerable.Range(HiddenMinimumFloors[grade], MaximumFloor - HiddenMinimumFloors[grade] + 1)))
			{
				throw Bad("hidden reward coverage");
			}
		}
		SourcePaths = inputs.Keys.ToArray();
		Fingerprint = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(Enumerable.Select(inputs, (KeyValuePair<string, IReadOnlyList<PvfToken>> p) => new
		{
			path = p.Key,
			tokens = p.Value.Select((PvfToken t) => new { t.Kind, t.Bits, t.Text })
		}))));
		IReadOnlyList<PvfToken> Read(string path)
		{
			if (!inputs.TryGetValue(path, out IReadOnlyList<PvfToken> value))
			{
				return inputs[path] = read(path);
			}
			return value;
		}
	}

	public FloorRule? FindFloor(int dungeon)
	{
		return Floors.Values.SingleOrDefault((FloorRule f) => f.Dungeon == dungeon);
	}

	public int RollNextFloor(int floor, Func<int> percentile)
	{
		if (!Floors.ContainsKey(floor))
		{
			throw new ArgumentOutOfRangeException("floor");
		}
		if (floor == MaximumFloor)
		{
			return floor + 1;
		}
		JumpBand jumpBand = JumpBands.First((JumpBand b) => floor <= b.LastFloor);
		int key = Math.Min(BossRewards.Keys.Where((int f) => f > floor).Min() - floor, jumpBand.Weights.Keys.Max());
		if (!jumpBand.Weights.TryGetValue(key, out int[] value) || Roll() >= JumpRates.First((int[] r) => floor <= r[0])[1])
		{
			return floor + 1;
		}
		int num = Roll();
		for (int num2 = 0; num2 < value.Length; num2++)
		{
			if (num < value[num2])
			{
				return floor + num2 + 2;
			}
			num -= value[num2];
		}
		throw Bad("incomplete jump weights");
		int Roll()
		{
			int num3 = percentile();
			if (num3 < 0 || num3 >= 100)
			{
				throw new ArgumentOutOfRangeException("percentile");
			}
			return num3;
		}
	}

	public int RollBox(int floor, int percentile)
	{
		if (!BossRewards.TryGetValue(floor, out int[] value))
		{
			return 0;
		}
		return Pick(value, percentile);
	}

	public int[] RollHiddenBoxes(int floor, int grade, Func<int> percentile)
	{
		return (from w in HiddenRewards.Single((HiddenReward r) => r.Grade == grade && floor >= r.FirstFloor && floor <= r.LastFloor).Rolls
			select Pick(w, percentile()) into i
			where i != 0
			select i).ToArray();
	}

	private int Pick(int[] weights, int roll)
	{
		if ((roll < 0 || roll >= 100) ? true : false)
		{
			throw new ArgumentOutOfRangeException("roll");
		}
		for (int i = 0; i < weights.Length; i++)
		{
			if (roll < weights[i])
			{
				return BoxItems[i];
			}
			roll -= weights[i];
		}
		return 0;
	}

	private static bool Weights(int[] row, bool partial)
	{
		if (row.All((int v) => v >= 0))
		{
			long num = ((IEnumerable<int>)row).Sum((Func<int, long>)((int v) => v));
			if (num > 0 && num <= 100)
			{
				if (!partial)
				{
					return row.Sum() == 100;
				}
				return true;
			}
		}
		return false;
	}

	private static int[][] Rows(IReadOnlyList<PvfToken> tokens, string name, int width)
	{
		int[] array = PvfSpecialFields.Integers(tokens, name);
		if (array.Length == 0 || array.Length % width != 0)
		{
			throw Bad(name);
		}
		return array.Chunk(width).ToArray();
	}

	private static InvalidDataException Bad(string message)
	{
		return new InvalidDataException("Invalid Ruby Curse " + message);
	}

	public bool IsBox(int item)
	{
		if (!BoxItems.Contains(item))
		{
			return CompoundRates.Any((int[] r) => r[0] == item);
		}
		return true;
	}

	public CompoundChance[] CompoundPreview(IReadOnlyList<int> items)
	{
		if (items.Count == 0)
		{
			return Array.Empty<CompoundChance>();
		}
		int[] array = items.Select((int id) => Array.FindIndex(CompoundRates, (int[] r) => r[0] == id)).ToArray();
		int num = array[0];
		if (num < 0 || num >= CompoundLimits.Length)
		{
			return Array.Empty<CompoundChance>();
		}
		int[] limit = CompoundLimits[num];
		if (items.Count < limit[0] || items.Count > limit[1] || array.Any((int g) => g < 0 || g > limit[2]))
		{
			return Array.Empty<CompoundChance>();
		}
		int total = array.Sum((int g) => CompoundRates[g][1]);
		return Enumerable.Range(((num == 0) ? (CompoundRates.Length - 2) : (CompoundRates.Length - 1)) - 2, 3).Reverse().Select(delegate(int grade)
		{
			int num2 = CompoundRates[grade][2];
			int percent = Math.Min(100, (int)((float)total / (float)num2 * 100f));
			return new CompoundChance(grade, CompoundRates[grade][0], total, num2, percent);
		})
			.ToArray();
	}

	public int Compound(IReadOnlyList<int> items, int percentile)
	{
		if ((percentile < 0 || percentile >= 100) ? true : false)
		{
			throw new ArgumentOutOfRangeException("percentile");
		}
		return CompoundPreview(items).FirstOrDefault((CompoundChance p) => percentile < p.Percent)?.Item ?? 0;
	}
}
