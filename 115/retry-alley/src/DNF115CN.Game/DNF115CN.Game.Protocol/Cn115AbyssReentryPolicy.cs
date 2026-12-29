namespace DNF115CN.Game.Protocol;

/// <summary>
/// Admission predicate for the one supported room-local retry case. This is intentionally
/// narrower than ordinary dungeon navigation: only a settled run of the configured Abyss
/// dungeon may keep its room connection long enough to reopen that same dungeon.
/// </summary>
public static class Cn115AbyssReentryPolicy
{
	public static bool CanReopenRoomLocalEntry(QuestAdventureState? run, uint configuredAbyssDungeon)
		=> run is null || IsSettledAbyssRun(run, configuredAbyssDungeon);

	public static bool IsSettledAbyssRun(QuestAdventureState? run, uint configuredAbyssDungeon)
		=> run is { Settled: true }
			&& configuredAbyssDungeon != 0
			&& run.Profile.Id == configuredAbyssDungeon;

	public static bool CanTargetSettledAbyss(QuestAdventureState? run, uint configuredAbyssDungeon, uint requestedDungeon)
		=> IsSettledAbyssRun(run, configuredAbyssDungeon)
			&& requestedDungeon == run!.Profile.Id;

	/// <summary>
	/// Validates the dungeon selected while an entry menu is opened from the current room.
	/// A settled Abyss retry is a same-dungeon operation; ordinary first-entry selection still
	/// follows the regular profile eligibility checks in the caller.
	/// </summary>
	public static bool CanSelectRoomLocalEntry(QuestAdventureState? run, uint configuredAbyssDungeon, uint requestedDungeon)
		=> run is null
			|| CanTargetSettledAbyss(run, configuredAbyssDungeon, requestedDungeon);
}
