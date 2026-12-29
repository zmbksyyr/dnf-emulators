using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115GmDropRules
{
	private readonly AtomicJsonSettings<DropRateState> file;

	private DropRateState current;

	public Func<uint, bool> IsNormal105 { get; init; } = (uint _) => false;

	public DropRateState Snapshot => Volatile.Read(in current);

	public DungeonAccessSettings Access => Snapshot.Access;

	public Cn115GmDropRules(string databasePath, Action<DropRateState>? validate = null)
	{
		file = new AtomicJsonSettings<DropRateState>(databasePath + ".drop-rates.json", () => new DropRateState(Guid.Empty, new DropPercentages(), Array.Empty<DungeonDropOverride>(), new WisdomRewardRates(0m, 0m)), (DropRateState s) => s.Revision, (DropRateState s, Guid revision) => s with
		{
			Revision = revision
		}, delegate(DropRateState s)
		{
			s.Validate();
			validate?.Invoke(s);
		});
		current = file.Read();
	}

	public DropRateState Read()
	{
		DropRateState value = file.Read();
		Volatile.Write(ref current, value);
		return JsonSerializer.Deserialize<DropRateState>(JsonSerializer.Serialize(value));
	}

	public DropRateState Save(DropRateState request)
	{
		DropRateState value = file.Save(request);
		Volatile.Write(ref current, value);
		return Read();
	}

	public static bool Wins(decimal chance, Random random)
	{
		return (decimal)random.NextInt64(100000000L) < chance * 1000000m;
	}

	public static int[] RarityWeights(int[] cumulative)
	{
		return (from r in Enumerable.Range(0, cumulative.Length)
			select Math.Max(0, Math.Clamp(cumulative[r], 0, 1000000) - ((r != 0) ? Math.Clamp(cumulative[r - 1], 0, 1000000) : 0))).ToArray();
	}

	public static int ChooseRarity(int[] cumulative, Func<int, bool> available, Func<int, decimal?> configured, Random random, bool strict)
	{
		if (!Enumerable.Range(0, cumulative.Length).Any((int r) => configured(r).HasValue))
		{
			int roll = random.Next(1, 1000001);
			return Array.FindIndex(cumulative, (int r) => roll <= r);
		}
		int[] weights = RarityWeights(cumulative);
		return (int)(Choose(Enumerable.Range(0, weights.Length).Where(available).Select(delegate(int r)
		{
			long[] obj = new long[2]
			{
				r + 1,
				0L
			};
			decimal? num = configured(r);
			obj[1] = Math.Max(((num.GetValueOrDefault() > 0m) & num.HasValue) ? 1 : 0, weights[r]);
			return obj;
		})
			.ToArray(), (uint id) => (int)(id - 1), configured, null, random, strict) - 1);
	}

	public static IEnumerable<PvfContentRewardRecipe.Selection> Materials(WisdomMaterialRule[] rows, Random random)
	{
		foreach (WisdomMaterialRule row in rows)
		{
			for (int n = 0; n < row.Rolls; n++)
			{
				if (Wins(row.ChancePercent, random))
				{
					yield return checked(new PvfContentRewardRecipe.Selection((uint)row.ItemId, (uint)random.Next(row.CountMin, row.CountMax + 1), null));
				}
			}
		}
	}

	public static long[][] ItemPool(long[][] native, IReadOnlyDictionary<int, decimal>? configured)
	{
		if (configured == null)
		{
			return native;
		}
		return (from r in native.Where(delegate(long[] r)
			{
				long num = r[0];
				return num > 0 && num <= int.MaxValue && r[1] > 0 && configured.GetValueOrDefault((int)r[0]) > 0m;
			})
			group r by r[0] into g
			select new long[2]
			{
				g.Key,
				Math.Max(1L, decimal.ToInt64(decimal.Round(configured[(int)g.Key] * 1000000m)))
			}).ToArray();
	}

	public static uint Choose(long[][] native, Func<uint, int> rarity, Func<int, decimal?> configured, IReadOnlyDictionary<int, decimal>? items, Random random, bool strict = true)
	{
		long[][] array = ItemPool(native, items);
		if (!Enumerable.Range(0, 9).Any((int r) => configured(r).HasValue))
		{
			return PvfMonsterDrops.Choose(array, random);
		}
		IGrouping<int, long[]>[] groups = (from r in array
			where r[1] > 0
			group r by rarity(checked((uint)r[0]))).ToArray();
		decimal specified = Enumerable.Range(0, 9).Sum((int r) => configured(r).GetValueOrDefault());
		decimal inherited = groups.Where((IGrouping<int, long[]> g) => !configured(g.Key).HasValue).Sum((IGrouping<int, long[]> g) => ((IEnumerable<long[]>)g).Sum((Func<long[], decimal>)((long[] r) => r[1])));
		decimal[] weights = groups.Select(delegate(IGrouping<int, long[]> g)
		{
			decimal? num4 = configured(g.Key);
			return num4 ?? ((!(inherited > 0m)) ? 0m : ((100m - specified) * ((IEnumerable<long[]>)g).Sum((Func<long[], decimal>)((long[] r) => r[1])) / inherited));
		}).ToArray();
		decimal num = weights.Sum();
		if (num <= 0m)
		{
			if (!strict)
			{
				return PvfMonsterDrops.Choose(array, random);
			}
			return 0u;
		}
		decimal num2 = (decimal)random.NextInt64(100000000L) / 100000000m * num;
		for (int num3 = 0; num3 < groups.Length; num3++)
		{
			if ((num2 -= weights[num3]) < 0m)
			{
				return PvfMonsterDrops.Choose(groups[num3].ToArray(), random);
			}
		}
		return PvfMonsterDrops.Choose(groups.Last((IGrouping<int, long[]> g) => weights[Array.IndexOf(groups, g)] > 0m).ToArray(), random);
	}
}
