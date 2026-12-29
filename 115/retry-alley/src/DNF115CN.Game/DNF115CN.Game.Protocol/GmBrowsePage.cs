using System.Collections.Generic;

namespace DNF115CN.Game.Protocol;

public sealed record GmBrowsePage(IReadOnlyList<GmBrowseRow> Rows, int Total, int Offset, int Limit);
