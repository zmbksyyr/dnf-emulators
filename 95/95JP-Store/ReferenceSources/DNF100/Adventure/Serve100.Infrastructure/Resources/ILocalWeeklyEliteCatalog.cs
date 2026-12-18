using System.Collections.Immutable;

namespace Serve100.Infrastructure.Resources;

public interface ILocalWeeklyEliteCatalog
{
	ImmutableDictionary<ushort, ImmutableArray<int>> Groups { get; }

	ImmutableArray<int> DefaultColumns { get; }
}
