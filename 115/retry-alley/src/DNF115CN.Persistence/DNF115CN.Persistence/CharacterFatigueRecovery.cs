namespace DNF115CN.Persistence;

public sealed record CharacterFatigueRecovery(CharacterFatigueState Expected, uint Item, ushort Amount, int DailyUses, long ValidUntil, byte Level, byte Job, byte Growth)
{
	public ushort BonusAmount { get; init; }
}
