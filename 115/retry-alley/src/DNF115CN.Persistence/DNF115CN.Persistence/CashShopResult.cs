using System;
using System.Collections.Generic;

namespace DNF115CN.Persistence;

public sealed record CashShopResult(CashShopStatus Status, long Balance)
{
	public IReadOnlyList<InventoryItemRecord> CommonDeliveries { get; init; } = Array.Empty<InventoryItemRecord>();
}
