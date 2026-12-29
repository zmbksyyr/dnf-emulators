namespace DNF115CN.Game.Sessions;

public static class SessionStateMachine
{
	public static bool CanTransition(SessionState from, SessionState to)
	{
		if (to == from + 1)
		{
			return true;
		}
		if (to == SessionState.RosterReady)
		{
			return from >= SessionState.CharacterSelected;
		}
		return false;
	}
}
