namespace DNF115CN.Persistence;

public sealed record CharacterCreateResult(CharacterCreateOutcome Outcome, CharacterRecord? Character)
{
	// Odyssey quotas also return SlotsFull but do not exhaust the general roster.
	public bool RosterCapacityReached { get; init; }
}
