namespace Serve100.Game;

public sealed record LocalAdventureShopDebit(byte Shop, uint ItemId, uint Count, uint Limit, uint Amount);
