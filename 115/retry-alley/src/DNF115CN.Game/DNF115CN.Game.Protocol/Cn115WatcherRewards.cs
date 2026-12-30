using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using DNF115CN.Game.SpecialDungeons;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115WatcherRewards(PvfWatcherCatalog catalog, PvfWatcherRewards pools, Cn115Inventory inventory)
{
	public byte[][] Roll(WatcherRun run, byte[] record)
	{
		if (!run.Variant.Paid)
		{
			return Array.Empty<byte[]>();
		}
		int monster = BinaryPrimitives.ReadInt32LittleEndian(record.AsSpan(8));
		if (catalog.Dummies.Contains(monster))
		{
			return Array.Empty<byte[]>();
		}
		List<(uint, uint)> list = new List<(uint, uint)>();
		if (catalog.HellActors.Contains(monster))
		{
			int rewardTier = run.RewardTier;
			if (rewardTier != 0)
			{
				uint num = PvfMonsterDrops.Choose(Cn115GmDropRules.ItemPool((rewardTier == 7) ? pools.Pools[2] : pools.Epic, run.GmRewards?.EquipmentItems), Cn115WatcherRandomPolicy.Draw(run.Seed, "boss-pool"));
				if (num != 0)
				{
					list.Add((num, 1u));
				}
			}
			Cn115WatcherGmRewards gmRewards = run.GmRewards;
			if ((object)gmRewards != null)
			{
				list.AddRange(from row in Cn115GmDropRules.Materials(gmRewards.Rates.Materials, Cn115WatcherRandomPolicy.Draw(run.Seed, "gm-materials"))
					select (Item: row.Item, Count: row.Count));
			}
		}
		PvfWatcherCatalog.Intruder? intruder = run.Battle.Intruder;
		if ((object)intruder != null && intruder.Monster == monster && pools.IntruderGroups.TryGetValue(monster, out var value))
		{
			list.Add((PvfMonsterDrops.Choose(pools.Pools[value], Cn115WatcherRandomPolicy.Draw(run.Seed, "intruder-pool")), 1u));
		}
		return list.Select<(uint, uint), byte[]>(((uint Item, uint Count) item, int index) => inventory.NewGroundState(item.Item, item.Count, Cn115WatcherRandomPolicy.Draw(run.Seed, $"instance:{monster}:{index}"))).ToArray();
	}
}
