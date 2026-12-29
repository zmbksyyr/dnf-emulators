using System.Collections.Generic;

namespace DNF115CN.Persistence;

public sealed record StoragePlan(IReadOnlyList<StorageItemChange> Changes, IReadOnlyList<InventoryItemRecord> Added, byte[] Response, ushort? FirstCapacity = null, ushort? SecondCapacity = null, ushort? AccountCapacity = null, uint? AccountGold = null, uint? CharacterGold = null, IReadOnlyDictionary<uint, uint>? MaterialCosts = null);
