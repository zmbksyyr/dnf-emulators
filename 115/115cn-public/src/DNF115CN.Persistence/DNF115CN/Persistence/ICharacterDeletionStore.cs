namespace DNF115CN.Persistence;

public interface ICharacterDeletionStore
{
	CharacterDeletionResult? Delete(long accountId, byte[] exactName);
}
