using System.Collections.Generic;

namespace PvfLib;

public sealed class RaidBuffDefinition
{
	public string TypeName { get; set; } = string.Empty;

	public List<RaidBuffEntry> Entries { get; } = new List<RaidBuffEntry>();
}
