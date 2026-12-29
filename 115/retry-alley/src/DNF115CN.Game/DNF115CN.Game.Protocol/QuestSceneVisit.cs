namespace DNF115CN.Game.Protocol;

public sealed record QuestSceneVisit(uint Map, byte X, byte Y, short[] OutPosition, short[] ReturnPosition, uint[] TriggerDeaths, uint[] ReturnDeaths)
{
	public bool LiveReturnSignal { get; init; }
}
