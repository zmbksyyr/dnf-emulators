namespace PvfLib;

public class BoosterRewardEntry
{
	public string RewardKind { get; set; }

	public string CharacterJobLabel { get; set; }

	public int Group { get; set; }

	public int DrawCount { get; set; } = 1;

	public int ItemId { get; set; }

	public int Weight { get; set; } = 10000;

	public int Count { get; set; } = 1;

	public int UsablePeriodDays { get; set; }
}
