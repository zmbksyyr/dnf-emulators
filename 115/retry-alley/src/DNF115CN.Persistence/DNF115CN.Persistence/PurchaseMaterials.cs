using System.Collections.Generic;

namespace DNF115CN.Persistence;

public sealed record PurchaseMaterials(IReadOnlyList<InventoryConsumption> Items, IReadOnlyList<EquipmentSharedConsumption> Shared);
