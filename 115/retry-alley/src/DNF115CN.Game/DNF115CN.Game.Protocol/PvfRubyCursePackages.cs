using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class PvfRubyCursePackages
{
	public FrozenSet<uint> Packages { get; }

	public FrozenSet<uint> AccountPackages { get; }

	public FrozenDictionary<uint, PvfBoosterTable.Group[]> Rewards { get; }

	public uint[] Roots { get; }

	public uint[] Items { get; }

	public PvfRubyCursePackages(PvfRubyCurseCatalog rules, Func<uint, PvfContentRecord?> stackable, Func<uint, PvfContentRecord?> equipment)
	{
		Roots = (from i in rules.BoxItems.Concat(rules.CompoundRates.Select((int[] r) => r[0])).Concat(rules.HonorRewards.Select((int[] r) => r[1]))
			select checked((uint)i)).Distinct().Order().ToArray();
		HashSet<uint> hashSet = new HashSet<uint>();
		Dictionary<uint, PvfBoosterTable.Group[]> dictionary = new Dictionary<uint, PvfBoosterTable.Group[]>();
		HashSet<uint> hashSet2 = new HashSet<uint>();
		Queue<uint> queue = new Queue<uint>(Roots);
		uint result;
		while (queue.TryDequeue(out result))
		{
			if (!hashSet.Add(result))
			{
				continue;
			}
			if (hashSet.Count > 4096)
			{
				throw new InvalidDataException("Excessive Ruby reward graph");
			}
			PvfContentRecord pvfContentRecord = stackable(result);
			if ((object)pvfContentRecord == null)
			{
				if ((object)equipment(result) == null)
				{
					throw new InvalidDataException($"Missing Ruby reward {result}");
				}
				continue;
			}
			PvfConsumableRules.Rule rule = PvfConsumableRules.Read(pvfContentRecord, permanentItems: true);
			bool flag;
			switch (rule.Type)
			{
			case "[booster]":
			case "[booster random]":
			case "[cera booster]":
				flag = true;
				break;
			default:
				flag = false;
				break;
			}
			if (!flag)
			{
				continue;
			}
			PvfBoosterTable.Group[] array = PvfBoosterTable.Read(pvfContentRecord);
			dictionary.Add(result, array);
			if (rule.Jobs.Length != 0 && rule.Jobs.All((string j) => j == "[account]"))
			{
				hashSet2.Add(result);
			}
			foreach (PvfBoosterTable.Candidate item in array.SelectMany((PvfBoosterTable.Group g) => g.Candidates))
			{
				queue.Enqueue(item.Item);
			}
		}
		Packages = dictionary.Keys.ToFrozenSet();
		Rewards = dictionary.ToFrozenDictionary();
		AccountPackages = hashSet2.ToFrozenSet();
		Items = hashSet.Order().ToArray();
	}
}
