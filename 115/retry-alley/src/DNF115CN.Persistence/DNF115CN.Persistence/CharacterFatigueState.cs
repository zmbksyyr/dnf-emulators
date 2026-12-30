namespace DNF115CN.Persistence;

public sealed record CharacterFatigueState(string Day, ushort Used, ushort Limit)
{
	public ushort BonusUsed { get; init; }

	public int BasicUsed => Used - BonusUsed;
}
