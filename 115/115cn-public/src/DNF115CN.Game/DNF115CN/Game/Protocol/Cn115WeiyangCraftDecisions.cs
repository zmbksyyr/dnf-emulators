using System;
using System.Collections.Generic;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115WeiyangCraftDecisions
{
	public Func<string, IReadOnlyList<int>, int>? WeightedIndex { get; set; } = PvfWeiyangResultRate.Draw;

	public Func<PvfWeiyangCompoundOutcomeCatalog.Odd, InventoryItemRecord, InventoryItemRecord, WeiyangOddCn115.Option[]>? RealOptions { get; set; }

	public Func<PvfWeiyangCompoundOutcomeCatalog, IReadOnlyList<PvfWeiyangCompoundOutcomeCatalog.Odd>, InventoryItemRecord, InventoryItemRecord, (uint Item, WeiyangOddCn115.Option[] Options)>? VirtualOutcome { get; set; }

	public Func<InventoryItemRecord, InventoryItemRecord, PvfWeiyangRewardCatalog.Floor, PvfWeiyangFusionCatalog, byte[]>? CompassOptions { get; set; }

	public Func<InventoryItemRecord, InventoryItemRecord, byte[]>? JadeCompass { get; set; }

	public Func<InventoryItemRecord, IReadOnlyList<PvfWeiyangCompoundOutcomeCatalog.Odd>, uint>? SealingItem { get; set; }

	public Func<IReadOnlyList<InventoryItemRecord>, PvfWeiyangCatalog, Cn115WeiyangCompassCompoundDecision>? CompassCompound { get; set; }

	public uint OddQuality { get; set; } = 999999999u;
}
