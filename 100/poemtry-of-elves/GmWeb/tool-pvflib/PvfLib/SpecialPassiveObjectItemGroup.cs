using System;
using System.Collections.Generic;

namespace PvfLib;

public sealed class SpecialPassiveObjectItemGroup
{
	public int GroupIndex { get; }

	public int LevelOverride { get; }

	public IReadOnlyList<SpecialPassiveObjectItem> Items { get; }

	public SpecialPassiveObjectItemGroup(int groupIndex, int levelOverride, IReadOnlyList<SpecialPassiveObjectItem> items)
	{
		GroupIndex = groupIndex;
		LevelOverride = levelOverride;
		Items = items ?? Array.Empty<SpecialPassiveObjectItem>();
	}
}
