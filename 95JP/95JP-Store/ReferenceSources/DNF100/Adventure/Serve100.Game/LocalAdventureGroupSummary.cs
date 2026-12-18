namespace Serve100.Game;

public sealed record LocalAdventureGroupSummary(int TotalPoint, int Level, int ManageOption)
{
	public static readonly LocalAdventureGroupSummary Empty = new LocalAdventureGroupSummary(0, 0, 0);
}
