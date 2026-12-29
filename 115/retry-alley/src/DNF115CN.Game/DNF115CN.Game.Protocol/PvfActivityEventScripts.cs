namespace DNF115CN.Game.Protocol;

public sealed record PvfActivityEventScripts(PvfAttendanceDailyScript? Attendance, PvfHoneyTimeScript? HoneyTime, PvfPeriodConnectionScript? PeriodConnection = null)
{
	public const int AttendanceEvent = 331;

	public const int HoneyTimeEvent = 313;

	public const int PeriodConnectionEvent = 387;

	public const string PeriodConnectionPath = "event/periodconnectionkeepingevent.evt";
}
