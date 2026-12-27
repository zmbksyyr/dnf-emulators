using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;

namespace DNF115CN.Game.Protocol;

public sealed class PvfDungeonDrops(PvfDungeonDrops.Data data)
{
	public sealed record Group(long[][] Equipment, long[][] Materials);

	public sealed record Profile(int[][] Groups, bool[] MaterialIcons, Dictionary<uint, int[]> Monsters);

	public sealed record Dungeon(Profile[] Profiles, byte GoldBasisLevel);

	public sealed record Data(Dictionary<uint, Dungeon> Dungeons, Dictionary<int, Group> Groups, Dictionary<uint, PvfBoosterTable.Group[]> Bundles, string[] MissingReferences);

	private readonly PvfRewardExpansion expansion = new PvfRewardExpansion(data.Bundles);

	private readonly ConcurrentDictionary<(uint Dungeon, byte Difficulty, uint Monster, bool Equipment), long[][]> pools = new ConcurrentDictionary<(uint, byte, uint, bool), long[][]>();

	public Profile? Find(uint dungeon, byte difficulty)
	{
		if (!data.Dungeons.TryGetValue(dungeon, out Dungeon value) || difficulty >= value.Profiles.Length || !Declares(value.Profiles[difficulty]))
		{
			return null;
		}
		return value.Profiles[difficulty];
	}

	public static bool Declares(Profile profile)
	{
		if (!profile.Groups.Any((int[] g) => g.Length != 0))
		{
			return profile.Monsters.Values.Any((int[] g) => g.Length != 0);
		}
		return true;
	}

	public byte GoldBasis(uint dungeon, byte fallback)
	{
		if (!data.Dungeons.TryGetValue(dungeon, out Dungeon value) || value.GoldBasisLevel <= 0)
		{
			return fallback;
		}
		return value.GoldBasisLevel;
	}

	public long[][] Pool(uint dungeon, byte difficulty, uint monster, bool equipment)
	{
		return pools.GetOrAdd((dungeon, difficulty, monster, equipment), ((uint Dungeon, byte Difficulty, uint Monster, bool Equipment) key) =>
		{
			Profile p = Find(key.Dungeon, key.Difficulty);
			if ((object)p == null)
			{
				return Array.Empty<long[]>();
			}
			IEnumerable<int> enumerable = p.Groups.SelectMany((int[] g, int i) => g.Where((int id) => (!key.Equipment) ? (p.MaterialIcons[i] || !data.Groups.TryGetValue(id, out Group value) || value.Equipment.Length == 0) : (!p.MaterialIcons[i])));
			if (key.Equipment)
			{
				enumerable = enumerable.Concat(p.Monsters.GetValueOrDefault(key.Monster) ?? Array.Empty<int>());
			}
			return enumerable.Distinct().Where(data.Groups.ContainsKey).SelectMany((int id) => (!key.Equipment) ? data.Groups[id].Materials : data.Groups[id].Equipment)
				.ToArray();
		});
	}

	public IEnumerable<PvfOrdinaryRewards.Reward> Expand(uint item, Random random)
	{
		return expansion.Roll(item, 1u, random);
	}
}
