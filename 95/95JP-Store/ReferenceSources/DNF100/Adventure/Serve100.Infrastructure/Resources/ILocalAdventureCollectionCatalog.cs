using System.Collections.Generic;
using System.Collections.Immutable;

namespace Serve100.Infrastructure.Resources;

public interface ILocalAdventureCollectionCatalog
{
	IReadOnlyDictionary<byte, byte> JobGroups { get; }

	IReadOnlyDictionary<byte, ImmutableArray<(byte Job, byte Branch)>> Slots { get; }

	byte? GroupOf(byte job);

	bool IsKnownKey(byte job, byte branch);
}
