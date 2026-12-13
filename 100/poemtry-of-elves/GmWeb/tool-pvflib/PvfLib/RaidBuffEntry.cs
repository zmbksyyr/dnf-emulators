namespace PvfLib;

public sealed class RaidBuffEntry
{
	public string Target { get; set; } = string.Empty;

	public int CooldownSeconds { get; set; }

	public int DurationSeconds { get; set; }

	public int EffectValue { get; set; }
}
