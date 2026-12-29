using System.Collections.Generic;

namespace DNF115CN.Persistence;

public sealed record ItemIndexPage(IReadOnlyList<ItemIndexRow> Rows, int Total, int Offset, int Limit);
