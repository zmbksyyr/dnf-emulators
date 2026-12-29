namespace DNF115CN.Game.Protocol;

public sealed record PvfAttendanceDailyScript(string Edition, bool Accumulate, int LevelLimit, string MailTitle, bool Popup, PvfAttendanceDailyScript.Day[] Days)
{
	public sealed record Day(int Index, ActivityRewardItem[] Items, bool Special);
}
