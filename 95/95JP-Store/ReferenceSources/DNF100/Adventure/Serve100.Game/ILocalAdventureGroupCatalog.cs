using System.Collections.Generic;

namespace Serve100.Game;

public interface ILocalAdventureGroupCatalog
{
	LocalAdventureGroupSummary Calculate(IEnumerable<byte> characterLevels);

	int PointForLevel(byte level);
}
