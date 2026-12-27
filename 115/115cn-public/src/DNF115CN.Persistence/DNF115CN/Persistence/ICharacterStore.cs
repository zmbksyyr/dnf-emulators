using System.Collections.Generic;

namespace DNF115CN.Persistence;

public interface ICharacterStore
{
	IReadOnlyList<CharacterRecord> List(long accountId);

	CharacterRecord? Find(long accountId, long characterId);

	bool NameExists(string name);

	CharacterCreateResult Create(long accountId, string name, byte[] nameBytes, byte job, byte growth, int capacity);
}
