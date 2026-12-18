namespace PvfLib;

public sealed class ActBehaviorInfo
{
	public int Index { get; set; }

	public bool SetsAction { get; set; }

	public int? CustomActionIndex { get; set; }

	public bool RestoresHp { get; set; }

	public int? RestoreHpValue { get; set; }

	public bool RestoreHpPercent { get; set; }
}
