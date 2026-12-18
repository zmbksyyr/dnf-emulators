namespace Serve100.Game;

public sealed record LocalAdventureShopOffer(uint ItemId, byte MinimumAdventureLevel, uint UnitPrice, uint PurchaseLimit, byte RestrictionCode);
