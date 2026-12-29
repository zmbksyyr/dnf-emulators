using System.Collections.Generic;

namespace DNF115CN.Persistence;

public sealed record ExplorerBookState(IReadOnlyList<uint> Items, IReadOnlyList<uint> Groups);
