namespace PvfLib;

public sealed class AvatarSelectAbilityChangeEntry
{
	public string SourceScope { get; set; }

	public string TargetScope { get; set; }

	public int AvatarGrade { get; set; } = -1;

	public int Param { get; set; } = -1;
}
