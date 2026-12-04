using System;
using System.Collections.Immutable;
using System.Threading;
using System.Threading.Tasks;

namespace Serve100.Game;

public interface ILocalAdventureGroupStore
{
	Task<LocalAdventureGroupState> ReadAdventureGroupAsync(string account, CancellationToken token);

	Task<LocalAdventureGroupState> AddExperienceAsync(string account, ulong gain, bool maxLevelCharacter, IAdventure2018Catalog catalog, IAdventureShopCatalog? shop, CancellationToken token);

	Task<LocalAdventureGroupState> RenameAsync(string account, string groupName, CancellationToken token);

	Task<bool> IsGroupNameAvailableAsync(string account, string groupName, CancellationToken token);

	Task<bool> SpendPointsAsync(string account, byte shop, uint amount, CancellationToken token);

	Task<bool> SpendCapsuleChargeAsync(string account, long amount, CancellationToken token);

	Task AddPointsAsync(string account, byte shop, uint amount, CancellationToken token);

	Task<bool> TryPurchaseAsync(string account, byte shop, uint itemId, uint count, uint limit, uint amount, CancellationToken token);

	Task RefundPurchaseAsync(string account, byte shop, uint itemId, uint count, uint amount, CancellationToken token);

	Task AddCapsuleChargeAsync(string account, long amount, CancellationToken token, long maximum = long.MaxValue);

	Task<LocalAdventureGroupState> RegisterRepresentativeAsync(string account, LocalAdventureRepresentative representative, CancellationToken token);

	Task<LocalAradState> MutateAradAsync(string account, Func<LocalAradState, LocalAradState> mutate, CancellationToken token);

	Task<ImmutableDictionary<ushort, LocalWeeklyEliteGroup>> ReadWeeklyEliteAsync(string account, CancellationToken token);

	Task WriteWeeklyEliteAsync(string account, ushort group, LocalWeeklyEliteGroup groupState, CancellationToken token);

	Task<LocalAdventureGroupState> UnregisterRepresentativeAsync(string account, byte job, byte packedGrow, CancellationToken token);

	Task<LocalAdventureGroupState> SelectChallengeAsync(string account, ushort category, CancellationToken token);

	Task SaveCollectionItemAsync(string account, LocalAdventureCollectionItem item, CancellationToken token);

	Task RemoveCollectionItemAsync(string account, byte box, uint itemId, CancellationToken token);

	Task<LocalAradState> ReadAradAsync(string account, CancellationToken token);

	Task<LocalAradState> WriteAradAsync(string account, LocalAradState state, CancellationToken token);
}
