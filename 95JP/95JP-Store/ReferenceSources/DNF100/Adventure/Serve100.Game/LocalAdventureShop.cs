using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalAdventureShop(byte Index, uint MaximumPoint, uint ExperiencePerPoint, ImmutableArray<LocalAdventureShopOffer> Offers);
