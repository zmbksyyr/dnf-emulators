namespace PvfLib;

public class TownPermission
{
	public int NeedLevel { get; set; } = -1;

	public int NeedQuest { get; set; } = -1;

	public string ExceptionalCharacter { get; set; }

	public int ExceptionalNeedQuest { get; set; } = -1;

	public int ExceptionalNeedLevel { get; set; } = -1;

	public string PlayMovie { get; set; }
}
