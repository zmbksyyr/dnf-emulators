using System.Collections.Generic;

namespace PvfLib;

public sealed class TitleChangeMainEntry
{
	public int SourceItemId { get; set; }

	public int SuccessRate { get; set; }

	public List<TitleChangeTargetEntry> Targets { get; } = new List<TitleChangeTargetEntry>();
}
