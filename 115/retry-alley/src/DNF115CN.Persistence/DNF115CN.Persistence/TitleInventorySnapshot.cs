using System.Collections.Generic;

namespace DNF115CN.Persistence;

public sealed record TitleInventorySnapshot(
    IReadOnlyList<InventoryItemRecord> Items,
    IReadOnlyDictionary<uint, uint> SharedMaterials,
    IReadOnlySet<uint> PendingSharedMaterialItems);
