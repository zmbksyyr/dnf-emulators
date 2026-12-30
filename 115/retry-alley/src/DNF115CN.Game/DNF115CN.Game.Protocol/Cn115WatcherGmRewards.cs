using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Game.Protocol;

public sealed record Cn115WatcherGmRewards(WisdomRewardRates Rates, Dictionary<int, decimal>? EquipmentItems)
{
	public Cn115WatcherGmRewards Copy()
	{
		Rates.Validate();
		Dictionary<int, decimal>? equipmentItems = EquipmentItems;
		if (equipmentItems != null && equipmentItems.Any((KeyValuePair<int, decimal> r) => r.Key <= 0 || r.Value < 0m || r.Value > 100m))
		{
			throw new InvalidDataException("Invalid frozen Watcher equipment weights");
		}
		return new Cn115WatcherGmRewards(Rates with
		{
			Materials = Rates.Materials.ToArray()
		}, (EquipmentItems == null) ? null : new Dictionary<int, decimal>(EquipmentItems));
	}

	public int Tier(uint seed)
	{
		Rates.Validate();
		long num = Cn115WatcherRandomPolicy.Draw(seed, "equipment").NextInt64(100000000L);
		if (!((decimal)num < Rates.MythicPercent * 1000000m))
		{
			if (!((decimal)num < (Rates.MythicPercent + Rates.EpicPercent) * 1000000m))
			{
				return 0;
			}
			return 4;
		}
		return 7;
	}

	public static Cn115WatcherGmRewards? Capture(DungeonDropProfile? profile, Cn115WatcherRandomPolicy native)
	{
		if ((object)profile != null && profile.Custom)
		{
			return new Cn115WatcherGmRewards(profile.Wisdom ?? new WisdomRewardRates(native.EpicPercent.GetValueOrDefault(), native.MythicPercent.GetValueOrDefault())
			{
				WishEpicPercent = 0m
			}, profile.GroundEquipmentItems).Copy();
		}
		return null;
	}
}
