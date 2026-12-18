using System.Collections.Generic;

namespace PvfLib;

public sealed class StackableStatusIncreaseEntry
{
	public string EffectType { get; set; }

	public List<int> Values { get; set; } = new List<int>();
}
