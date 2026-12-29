using System.Collections.Generic;

namespace DNF115CN.Persistence;

public sealed record InventoryCraftState(long Account, long Character, uint Gold, IReadOnlyList<InventoryItemRecord> Items, IReadOnlyDictionary<long, long> Revisions)
{
	public AccountVaultGoldBalance? AccountVault { get; init; }
}
