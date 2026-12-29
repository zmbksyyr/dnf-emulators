using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Game.Protocol;

public sealed class PvfRewardExpansion
{
	private const int MaximumDepth = 32;

	private const int MaximumWork = 65536;

	private readonly Dictionary<uint, PvfBoosterTable.Group[]> tables;

	public PvfRewardExpansion(IReadOnlyDictionary<uint, PvfBoosterTable.Group[]> source)
	{
		tables = source.ToDictionary<KeyValuePair<uint, PvfBoosterTable.Group[]>, uint, PvfBoosterTable.Group[]>((KeyValuePair<uint, PvfBoosterTable.Group[]> p) => p.Key, (KeyValuePair<uint, PvfBoosterTable.Group[]> p) => p.Value.Select((PvfBoosterTable.Group g) => g with
		{
			Candidates = g.Candidates.ToArray()
		}).ToArray());
		Dictionary<uint, (long Cost, int Height)> costs = new Dictionary<uint, (long, int)>();
		HashSet<uint> path = new HashSet<uint>();
		foreach (uint key in tables.Keys)
		{
			Check(key, 0);
		}
		(long Cost, int Height) Check(uint item, int depth)
		{
			if (!tables.TryGetValue(item, out PvfBoosterTable.Group[] value))
			{
				return (Cost: 1L, Height: 0);
			}
			if (depth >= 32 || !path.Add(item))
			{
				throw new InvalidDataException("Cyclic or excessive reward carrier graph: " + item);
			}
			if (costs.TryGetValue(item, out (long, int) value2))
			{
				if (depth + value2.Item2 >= 32)
				{
					throw new InvalidDataException("Excessive reward carrier depth: " + item);
				}
				path.Remove(item);
				return value2;
			}
			if (item == 0 || value.Length == 0)
			{
				throw new InvalidDataException("Empty reward carrier: " + item);
			}
			long num = 1L;
			int num2 = 0;
			PvfBoosterTable.Group[] array = value;
			foreach (PvfBoosterTable.Group obj in array)
			{
				if (obj.Draws <= 0 || obj.Candidates.Length == 0 || obj.Candidates.Any((PvfBoosterTable.Candidate c) => c.Weight <= 0 || c.Quantity == 0) || ((IEnumerable<PvfBoosterTable.Candidate>)obj.Candidates).Sum((Func<PvfBoosterTable.Candidate, long>)((PvfBoosterTable.Candidate c) => c.Weight)) > int.MaxValue)
				{
					throw new InvalidDataException("Invalid reward carrier weights: " + item);
				}
				long num3 = 0L;
				PvfBoosterTable.Candidate[] candidates = obj.Candidates;
				foreach (PvfBoosterTable.Candidate candidate in candidates)
				{
					(long, int) tuple = Check(candidate.Item, depth + 1);
					num2 = Math.Max(num2, tuple.Item2 + 1);
					long val = (tables.ContainsKey(candidate.Item) ? Math.Min(65537L, tuple.Item1 * candidate.Quantity) : 1);
					num3 = Math.Max(num3, val);
				}
				num += Math.Min(65537L, num3 * obj.Draws);
				if (num > 65536)
				{
					throw new InvalidDataException("Excessive reward carrier expansion: " + item);
				}
			}
			if (depth + num2 >= 32)
			{
				throw new InvalidDataException("Excessive reward carrier depth: " + item);
			}
			path.Remove(item);
			costs[item] = (num, num2);
			return (Cost: num, Height: num2);
		}
	}

	public PvfOrdinaryRewards.Reward[] Roll(uint item, uint quantity, Random random)
	{
		List<PvfOrdinaryRewards.Reward> result = new List<PvfOrdinaryRewards.Reward>();
		int work = 0;
		Expand(item, quantity, 0);
		return result.ToArray();
		void Expand(uint id, uint count, int depth)
		{
			if (++work > 65536 || depth >= 32)
			{
				throw new InvalidDataException("Reward carrier work budget exceeded");
			}
			if (id != 0 && count != 0)
			{
				if (!tables.TryGetValue(id, out PvfBoosterTable.Group[] value))
				{
					result.Add(new PvfOrdinaryRewards.Reward(id, count));
				}
				else
				{
					for (uint num = 0u; num < count; num++)
					{
						PvfBoosterTable.Group[] array = value;
						foreach (PvfBoosterTable.Group obj in array)
						{
							for (int j = 0; j < obj.Draws; j++)
							{
								PvfBoosterTable.Candidate candidate = PvfBoosterTable.Pick(obj, random.Next(obj.Candidates.Sum((PvfBoosterTable.Candidate c) => c.Weight)));
								Expand(candidate.Item, candidate.Quantity, depth + 1);
							}
						}
					}
				}
			}
		}
	}
}
