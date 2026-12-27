namespace DNF115CN.Game.Protocol;

public sealed record PvfPeriodConnectionScript(string Edition, PvfPeriodConnectionScript.Week[] Weeks, PvfPeriodConnectionScript.Accumulated[] Rewards, bool ClickRewards, uint DungeonBonusSeconds, int LevelLimit)
{
	public sealed record Week(int Index, uint Seconds, ActivityRewardItem Item, string Title);

	public sealed record Accumulated(int Count, ActivityRewardItem Item, string Title);
}
