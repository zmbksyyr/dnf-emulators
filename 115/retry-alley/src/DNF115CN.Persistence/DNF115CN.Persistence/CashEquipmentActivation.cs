using System;
using System.Text.Json.Serialization;

namespace DNF115CN.Persistence;

public sealed record CashEquipmentActivation(InventoryItemRecord? Expected, CashShopDelivery Target)
{
	[JsonIgnore]
	public (TimeProvider Clock, long DurationSeconds)? NameTagTerm { get; init; }
}
