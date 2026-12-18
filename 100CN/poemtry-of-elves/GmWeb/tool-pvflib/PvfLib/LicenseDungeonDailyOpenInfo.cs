using System;
using System.Collections.Generic;

namespace PvfLib;

public sealed class LicenseDungeonDailyOpenInfo
{
	public int DayIndex { get; set; }

	public IReadOnlyList<int> DungeonIds { get; set; } = Array.Empty<int>();
}
