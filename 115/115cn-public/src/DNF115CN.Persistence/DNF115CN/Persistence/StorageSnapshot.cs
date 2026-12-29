using System.Collections.Generic;

namespace DNF115CN.Persistence;

public sealed record StorageSnapshot(long Account, long Character, ushort FirstCapacity, ushort SecondCapacity, ushort AccountCapacity, uint AccountGold, uint CharacterGold, IReadOnlyList<InventoryItemRecord> Items, IReadOnlyList<long> LinkedInstances, string Revision, IReadOnlyDictionary<uint, uint> Materials);
