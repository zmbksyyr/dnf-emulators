namespace PvfLib;

public class AICharacterInfo
{
	public int Code { get; set; }

	public int X { get; set; }

	public int Y { get; set; }

	public int Direction { get; set; }

	public ApcFaction? Faction { get; set; }

	public ApcAIType AIType { get; set; }
}
