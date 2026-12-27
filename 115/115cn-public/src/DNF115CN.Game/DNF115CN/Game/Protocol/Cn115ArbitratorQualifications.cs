using System;
using System.Collections.Generic;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115ArbitratorQualifications(PvfArbitratorCatalog catalog, SqliteArbitratorEntitlementStore store)
{
	public object Read(long account, DateTimeOffset now)
	{
		ArbitratorEntitlements value = store.Read(account);
		return new
		{
			value = value,
			now = now.ToUnixTimeSeconds(),
			pcRoomFromPremium = false,
			stoneCost = StoneCost(catalog.StoneCost, catalog.Discounts, value, now.ToUnixTimeSeconds()),
			maximumReduction = catalog.StoneCost,
			discounts = catalog.Discounts,
			note = "本地测试资格，非官方授权：PC房与AradPass减免取当前PVF；契约减免为GM自定规则。资格仅作用于下次入场，不发送未取证的客户端资格通知。"
		};
	}

	public ArbitratorEntitlements Save(long account, ArbitratorEntitlements value)
	{
		return store.Save(account, value, catalog.StoneCost);
	}

	public int Cost(long account, DateTimeOffset now)
	{
		return StoneCost(catalog.StoneCost, catalog.Discounts, store.Read(account), now.ToUnixTimeSeconds());
	}

	public static int StoneCost(int original, IReadOnlyDictionary<string, int> discounts, ArbitratorEntitlements value, long now)
	{
		long num = (long)((value.PcRoomUntil > now) ? discounts.GetValueOrDefault("pcroom") : 0) + (long)((value.AradPassUntil > now) ? discounts.GetValueOrDefault("arad pass") : 0) + ((value.ContractUntil > now) ? value.ContractStoneReduction : 0);
		return checked((int)Math.Max(0L, original - num));
	}
}
