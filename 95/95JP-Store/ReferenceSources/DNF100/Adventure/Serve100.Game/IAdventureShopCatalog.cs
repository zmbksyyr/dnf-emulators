using System.Collections.Immutable;

namespace Serve100.Game;

public interface IAdventureShopCatalog
{
	ImmutableArray<LocalAdventureShop> Shops { get; }

	LocalAdventureCapsuleRules Capsules { get; }

	LocalAdventureShopOffer? FindOffer(byte shop, uint itemId);
}
