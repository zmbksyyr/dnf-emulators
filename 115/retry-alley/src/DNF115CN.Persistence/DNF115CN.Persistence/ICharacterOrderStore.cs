namespace DNF115CN.Persistence;

public interface ICharacterOrderStore
{
	bool ChangeOrder(long accountId, CharacterOrderChange change, int capacity);
}
