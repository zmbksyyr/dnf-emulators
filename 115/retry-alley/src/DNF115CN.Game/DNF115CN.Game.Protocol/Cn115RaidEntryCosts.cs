using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public static class Cn115RaidEntryCosts
{
	public sealed record Availability(bool CanPay, uint CarriedCount, PvfModernRaidCatalog.EntryCost? Selected);

	public static Availability Assess(IReadOnlyList<PvfModernRaidCatalog.EntryCost> alternatives, IReadOnlyList<InventoryItemRecord> items, Func<uint, PvfContentRecord?> lookup, DateTimeOffset now, bool freeMaterials = false)
	{
		if (freeMaterials || alternatives.Count == 0)
		{
			return new Availability(CanPay: true, 0u, null);
		}
		uint num = 0u;
		foreach (PvfModernRaidCatalog.EntryCost cost in alternatives)
		{
			PvfContentRecord source = lookup(cost.Item) ?? throw new InvalidDataException("Missing authored raid entry item");
			PvfStackableInventoryRules.Rule rule = PvfStackableInventoryRules.Read(source);
			if (rule.Item != cost.Item || cost.Count == 0)
			{
				throw new InvalidDataException("Invalid authored raid entry cost");
			}
			ulong num2 = 0uL;
			foreach (InventoryItemRecord item in items.Where((InventoryItemRecord i) => i.Item == cost.Item && Cn115MaterialInventory.CanConsume(i, rule)))
			{
				if (item.State.Length == 212 && BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(2)) == cost.Item && !Cn115ItemExpiration.IsExpired(item.State, rule.ExpirationLocal, now, permanent: false))
				{
					num2 += BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(6));
				}
			}
			num = (uint)Math.Min(num2, 4294967295uL);
			if (num >= cost.Count)
			{
				return new Availability(CanPay: true, num, cost);
			}
		}
		return new Availability(CanPay: false, num, null);
	}
}
