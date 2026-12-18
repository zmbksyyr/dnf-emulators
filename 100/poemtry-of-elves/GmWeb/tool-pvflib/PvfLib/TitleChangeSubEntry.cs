using System.Collections.Generic;

namespace PvfLib;

public sealed class TitleChangeSubEntry
{
	public int TargetItemId { get; set; }

	public List<TitleChangeWeightedItem> SuccessItems { get; } = new List<TitleChangeWeightedItem>();

	public List<TitleChangeWeightedItem> FailureItems { get; } = new List<TitleChangeWeightedItem>();
}
