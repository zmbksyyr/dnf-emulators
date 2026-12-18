namespace PvfLib;

public sealed class RaidStateReward
{
	public string RewardType { get; set; } = string.Empty;

	public int State { get; set; }

	public int Weight { get; set; }

	public int ItemId { get; set; }

	public int Flags { get; set; }
}
