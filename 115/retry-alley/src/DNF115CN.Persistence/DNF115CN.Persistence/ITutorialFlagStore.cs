using System.Collections.Generic;

namespace DNF115CN.Persistence;

public interface ITutorialFlagStore
{
	IReadOnlyList<byte> TutorialFlags(long accountId, long characterId);

	bool AddTutorialFlag(long accountId, long characterId, byte flag);
}
