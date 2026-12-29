namespace DNF115CN.Persistence;

public interface ICharacterDeletionStore
{
	CharacterDeletionResult? Delete(long accountId, byte[] exactName);

	// Wire deletion must bind slot and exact name atomically; old stores fail closed.
	CharacterDeletionResult? Delete(long accountId, int expectedSlot, byte[] exactName) => null;
}
