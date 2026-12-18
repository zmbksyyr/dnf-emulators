using System;

namespace PvfLib;

public sealed class DungeonStoryIndependentRateInfo
{
	public int[] Values { get; set; } = Array.Empty<int>();

	public int ReferencedQuestId { get; set; }
}
