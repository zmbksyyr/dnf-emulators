using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace DNF115CN.Persistence;

public sealed record SpecialDungeonEconomy(SpecialDungeonOwner Owner, uint ExpectedGold, uint GoldCost, uint GoldReward, IReadOnlyList<EquipmentMaterialConsumption> Materials, IReadOnlyList<EquipmentSharedConsumption> Shared, IReadOnlyList<CashShopDelivery> Deliveries, IReadOnlyList<InventoryStackUpdate> StackUpdates, IReadOnlyList<SpecialDungeonUsage> Usage)
{
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public DazzlementChange? Dazzlement { get; set; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public InventoryItemRecord? TunerPass { get; init; }

    public IReadOnlyList<InventoryItemRecord> InstanceConsumptions { get; set; } = Array.Empty<InventoryItemRecord>();

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public RubyCurseAccountChange? RubyCurse { get; set; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public WatcherGaugeChange? WatcherGauge { get; set; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public ArbitratorProgressChange? ArbitratorProgress { get; set; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public AsrahanLibraryProgressChange? AsrahanLibraryProgress { get; set; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public SpecialDungeonCharacterBinding? CharacterBinding { get; set; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public SpecialDungeonMail? Mail { get; set; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public CharacterFatigueConsumption? Fatigue { get; set; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public SpecialDungeonExperience? Experience { get; set; }
}
