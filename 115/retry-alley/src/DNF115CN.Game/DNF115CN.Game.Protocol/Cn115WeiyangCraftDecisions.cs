using System;
using System.Collections.Generic;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115WeiyangCraftDecisions
{
	public Func<string, IReadOnlyList<int>, int>? WeightedIndex { get; init; } = PvfWeiyangResultRate.Draw;

	public Func<PvfWeiyangCompoundOutcomeCatalog.Odd, InventoryItemRecord, InventoryItemRecord, WeiyangOddCn115.Option[]>? RealOptions { get; init; }

	public Func<PvfWeiyangCompoundOutcomeCatalog, IReadOnlyList<PvfWeiyangCompoundOutcomeCatalog.Odd>, InventoryItemRecord, InventoryItemRecord, (uint Item, WeiyangOddCn115.Option[] Options)>? VirtualOutcome { get; init; }

	public Func<InventoryItemRecord, InventoryItemRecord, PvfWeiyangRewardCatalog.Floor, PvfWeiyangFusionCatalog, byte[]>? CompassOptions { get; init; }

	public Func<InventoryItemRecord, InventoryItemRecord, byte[]>? JadeCompass { get; init; }

	public Func<InventoryItemRecord, IReadOnlyList<PvfWeiyangCompoundOutcomeCatalog.Odd>, uint>? SealingItem { get; init; }

	public Func<IReadOnlyList<InventoryItemRecord>, PvfWeiyangCatalog, Cn115WeiyangCompassCompoundDecision>? CompassCompound { get; init; }

	public uint OddQuality { get; init; } = 999999999u;
}
