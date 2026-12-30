namespace DNF115CN.Persistence;

public interface ICharacterLocationStore
{
	bool SaveLocation(long accountId, long characterId, CharacterLocation location);
}
