namespace DNF115CN.Persistence;

/// <summary>
/// Provides the narrow compatibility repair for non-Odyssey characters whose
/// level proves the tutorial gate is stale, without granting tutorial rewards.
/// </summary>
public interface ILeveledTutorialStateRepair
{
	CharacterRecord? RepairLegacyTutorialGate(long accountId, long characterId);
}
