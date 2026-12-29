using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Game.Protocol;

public static class PvfMonsterDrops
{
	public sealed record Independent(int Type, uint Item, int[] Probabilities, int[] Counts, int MinimumLevel, int MaximumLevel, int Difficulty, long[][] Pool, int[] ExcludedDungeons);

	public sealed record Sources(long[][] Stackables, Dictionary<uint, long[][]> Monsters, Dictionary<uint, Independent[]> Independent, Dictionary<int, long[][]> World, string[] MissingReferences);

	public static uint Choose(long[][] pool, Random random)
	{
		long num = pool.Sum((long[] row) => row[1]);
		if (num <= 0)
		{
			return 0u;
		}
		long num2 = random.NextInt64(num);
		foreach (long[] array in pool)
		{
			if ((num2 -= array[1]) < 0)
			{
				return checked((uint)array[0]);
			}
		}
		throw new InvalidDataException("Invalid weighted drop pool");
	}

	public static int Occurrences(int type, int probability, Random random)
	{
		if (probability <= 0)
		{
			return 0;
		}
		return type switch
		{
			0 => (random.Next(1000000) < probability) ? 1 : 0, 
			1 => probability / 1000000 + ((random.Next(1000000) < probability % 1000000) ? 1 : 0), 
			_ => throw new InvalidDataException("Unknown independent probability mode"), 
		};
	}

	public static IEnumerable<PvfOrdinaryRewards.Reward> Roll(Sources data, uint monster, byte level, byte difficulty, byte dungeonLevel, uint dungeon, Random random, bool includeWorld = true)
	{
		if (data.Monsters.TryGetValue(monster, out long[][] value))
		{
			uint num = Choose(value, random);
			if (num != 0)
			{
				yield return new PvfOrdinaryRewards.Reward(num, 1u);
			}
		}
		if (data.Independent.TryGetValue(monster, out Independent[] value2))
		{
			Independent[] array = value2;
			foreach (Independent entry in array)
			{
				if (difficulty >= entry.Counts.Length || (entry.MinimumLevel > 0 && dungeonLevel < entry.MinimumLevel) || (entry.MaximumLevel > 0 && dungeonLevel > entry.MaximumLevel) || (entry.Difficulty >= 0 && entry.Difficulty != difficulty) || entry.ExcludedDungeons.Contains(checked((int)dungeon)))
				{
					continue;
				}
				for (int j = 0; j < entry.Counts[difficulty]; j++)
				{
					for (int n = Occurrences(entry.Type, entry.Probabilities[difficulty], random); n > 0; n--)
					{
						uint num2 = ((entry.Pool.Length != 0) ? Choose(entry.Pool, random) : entry.Item);
						if (num2 != 0)
						{
							yield return new PvfOrdinaryRewards.Reward(num2, 1u);
						}
					}
				}
			}
		}
		if (includeWorld && data.World.TryGetValue(level, out long[][] value3) && random.Next(100000) < value3.Sum((long[] r) => r[1]))
		{
			uint num3 = Choose(value3, random);
			if (num3 != 0)
			{
				yield return new PvfOrdinaryRewards.Reward(num3, 1u);
			}
		}
	}
}
