namespace PvfLib;

public readonly struct SpecialPassiveObjectItem(int itemId, int weight)
{
	public int ItemId { get; } = itemId;

	public int Weight { get; } = weight;
}
