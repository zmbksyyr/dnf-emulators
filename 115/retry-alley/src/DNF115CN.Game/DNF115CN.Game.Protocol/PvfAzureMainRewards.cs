using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfAzureMainRewards
{
	public sealed record Candidate(uint Item, int Weight, int Group);

	public int[] Groups { get; }

	public Candidate[] Equipment { get; }

	public PvfAzureMainRewards(Func<string, IReadOnlyList<PvfToken>> read, Func<uint, PvfContentRecord?> equipment,
        string dungeonPath = PvfAzureMainCatalog.DungeonPath)
    {
        if (dungeonPath != PvfAzureMainCatalog.DungeonPath && dungeonPath != PvfLibraryExpedition.ScenePath && dungeonPath != PvfTempleExpedition.TerminalPath && dungeonPath != PvfMoonLakeExpedition.TerminalPath && dungeonPath != PvfCastleExpedition.TerminalPath && dungeonPath != PvfFinalTrialExpedition.TerminalPath)
            throw Bad("unregistered reward source");
        var lists = PvfSpecialFields.Blocks(read(dungeonPath), "difficulty dropitem group list");
        var pools = lists.SelectMany(row => PvfSpecialFields.Blocks(row, "group info"))
            .Select(row => PvfSpecialFields.Integers(row, "normal group index")).ToArray();
        // The Library repeats the same ordinary pool across its four brackets. Never multiply its weight.
        if (pools.Length == 0 || pools.Skip(1).Any(row => !row.SequenceEqual(pools[0])) ||
            (dungeonPath == PvfAzureMainCatalog.DungeonPath && (lists.Count() != 1 || pools.Length != 1)))
            throw Bad("conflicting bracket pools");
        int[] array = pools[0];
		List<int> list = new List<int>();
		int num;
		for (int i = 0; i < array.Length; i += num)
		{
			num = array[i++];
			if (num <= 0 || num > array.Length - i)
			{
				throw Bad("group extent");
			}
			list.AddRange(array.AsSpan(i, num).ToArray());
		}
		Groups = list.Distinct().ToArray();
		if (Groups.Length == 0 || Groups.Any((int g) => g <= 0))
		{
			throw Bad("normal groups");
		}
		ILookup<int, IReadOnlyList<PvfToken>> lookup = PvfSpecialFields.Blocks(read("etc/dungeondroptablebygroup.etc"), "table").ToLookup((IReadOnlyList<PvfToken> t) => PvfSpecialFields.Integer(t, "group"));
		List<Candidate> list2 = new List<Candidate>();
		int[] groups = Groups;
		for (int num2 = 0; num2 < groups.Length; num2++)
		{
			int group = groups[num2];
			IReadOnlyList<PvfToken>[] found = lookup[group].ToArray();
			if (found.Length == 0)
			{
				throw Bad("missing group " + group);
			}
			int[] array2 = Rows("smart drop item");
			if (array2.Length == 0)
			{
				array2 = Rows("drop item");
			}
			checked
			{
				foreach (int[] item in array2.Chunk(2))
				{
					if (item[0] < -1 || item[1] < 0)
					{
						throw Bad("pool row");
					}
					if (item[0] > 0 && item[1] > 0 && (object)equipment((uint)item[0]) != null)
					{
						list2.Add(new Candidate((uint)item[0], item[1], group));
					}
				}
			}
			int[] Rows(string label)
			{
				int[][] rows = (from t in found
					select PvfSpecialFields.Integers(t, label) into r
					where r.Length != 0
					select r).ToArray();
				if (rows.Any((int[] r) => r.Length % 2 != 0) || rows.Skip(1).Any((int[] r) => !r.SequenceEqual(rows[0])))
				{
					throw Bad("conflicting pool " + group);
				}
				return rows.FirstOrDefault() ?? Array.Empty<int>();
			}
		}
		if (list2.Count == 0)
		{
			throw Bad("empty equipment pool");
		}
		Equipment = list2.ToArray();
	}

	public PvfContentRewardRecipe.Selection[] Roll(Random random, AzureMainLocalRewardPolicy policy)
	{
		policy.Validate();
		int num = random.Next(policy.CountWeights.Sum());
		int count = 0;
		while ((num -= policy.CountWeights[count++]) >= 0)
		{
		}
		long total = ((IEnumerable<Candidate>)Equipment).Sum((Func<Candidate, long>)((Candidate e) => e.Weight));
		return Enumerable.Range(0, count).Select((Func<int, PvfContentRewardRecipe.Selection>)delegate
		{
			long ticket = random.NextInt64(total);
			return new PvfContentRewardRecipe.Selection(Equipment.First((Candidate e) => (ticket -= e.Weight) < 0).Item, 1u, null);
		}).ToArray();
	}

	private static InvalidDataException Bad(string detail)
	{
		return new InvalidDataException("Azure Main rewards: " + detail);
	}
}
