using System;
using System.Collections.Generic;

namespace PvfLib;

public sealed class DungeonStoryModeInfo
{
	public int DifficultySize { get; set; } = -1;

	public int[] FirstDifficultyRates { get; set; } = Array.Empty<int>();

	public int[] IncreaseDifficultyRates { get; set; } = Array.Empty<int>();

	public int[] IncreaseExperienceRates { get; set; } = Array.Empty<int>();

	public List<int> QuestIds { get; set; } = new List<int>();

	public List<DungeonStoryIndependentRateInfo> IndependentRates { get; set; } = new List<DungeonStoryIndependentRateInfo>();
}
