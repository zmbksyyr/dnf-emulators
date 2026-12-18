using System.Collections.Immutable;

namespace Serve100.Infrastructure.Resources;

public interface ILocalAradAreaCatalog
{
	ImmutableArray<LocalAradArea> Areas { get; }
}
