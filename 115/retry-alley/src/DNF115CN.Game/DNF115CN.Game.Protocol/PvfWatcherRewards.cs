using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfWatcherRewards
{
	public const string Path = "etc/helldropepicitemtable.etc";

	public long[][] Epic { get; }

	public FrozenDictionary<int, long[][]> Pools { get; }

	public FrozenDictionary<int, int> IntruderGroups { get; }

	public PvfWatcherRewards(PvfWatcherCatalog catalog, IReadOnlyList<PvfToken> tokens, Func<int, string> monsterPath, Func<uint, PvfContentRecord?> equipment, Func<uint, PvfContentRecord?> stackable)
	{
		PvfWatcherRewards pvfWatcherRewards = this;
		int num = -1;
		Dictionary<(int Area, int Group), long[][]> groups = new Dictionary<(int, int), long[][]>();
		foreach (PvfSection item3 in PvfTokens.Sections(tokens, quotedLabels: false))
		{
			if (item3.Name == "drop area")
			{
				num = item3.Integers.Single();
				continue;
			}
			bool flag = item3.Name == "drop epic item list";
			if (flag)
			{
				bool flag2 = ((num == 78 || num == 120) ? true : false);
				flag = flag2;
			}
			if (flag)
			{
				int[] integers = item3.Integers;
				if (integers.Length < 3 || integers.Length % 2 != 1 || item3.Values.Any((PvfToken t) => !t.IsInteger))
				{
					throw new InvalidDataException("Invalid Watcher pool");
				}
				groups.Add((num, integers[0]), (from r in integers[1..].Chunk(2)
					select new long[2]
					{
						r[0],
						r[1]
					}).ToArray());
			}
		}
		Epic = groups[(78, 2)];
		Pools = Enumerable.Range(2, 7).ToFrozenDictionary((int g) => g, (int g) => groups[(120, g)]);
		foreach (var item4 in new(long[][], int)[2]
		{
			(Epic, 4),
			(Pools[2], 7)
		}.Concat(from g in Enumerable.Range(3, 6)
			select (pvfWatcherRewards.Pools[g], 4)))
		{
			long[][] item = item4.Item1;
			int item2 = item4.Item2;
			long[][] array = item;
			foreach (long[] array2 in array)
			{
				if (array2[0] <= 0 || array2[1] <= 0)
				{
					throw new InvalidDataException("Invalid Watcher item weight");
				}
				uint arg = checked((uint)array2[0]);
				PvfContentRecord pvfContentRecord = equipment(arg);
				if ((object)pvfContentRecord != null)
				{
					if (pvfContentRecord.Sections.GetProperty("[rarity]")[0][0].GetInt32() != item2)
					{
						throw new InvalidDataException("Watcher reward rarity changed");
					}
				}
				else if (item2 != 4 || (object)stackable(arg) == null)
				{
					throw new InvalidDataException("Missing Watcher reward item");
				}
			}
		}
		IntruderGroups = catalog.BreakInDropActors.ToFrozenDictionary((int m) => m, delegate(int m)
		{
			string text = monsterPath(m).ToLowerInvariant();
			if (!text.Contains("/new_sponger/"))
			{
				if (!text.Contains("/hell_lodos/"))
				{
					if (!text.Contains("/hell_nameless_gate_keeper/"))
					{
						if (!text.Contains("/hell_roxy/"))
						{
							if (!text.Contains("/hell_nex/"))
							{
								if (!text.Contains("/hell_assassinofmist_cain/"))
								{
									if (!text.Contains("/new_prion/"))
									{
										throw new InvalidDataException("Unknown Watcher reward family");
									}
									return 8;
								}
								return 7;
							}
							return 6;
						}
						return 5;
					}
					return 4;
				}
				return 3;
			}
			return 2;
		});
	}
}
