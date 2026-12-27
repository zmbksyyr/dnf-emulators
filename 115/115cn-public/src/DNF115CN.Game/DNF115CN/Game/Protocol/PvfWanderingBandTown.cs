namespace DNF115CN.Game.Protocol;

public sealed record PvfWanderingBandTown(int Event, string Edition, string MailTitle, PvfWanderingBandTown.Block[][] Villages, PvfWanderingBandTown.Block[] Sub)
{
	public sealed record Block(uint Energy, ActivityRewardItem Reward);

	public const int SubVillage = 4;
}
