using System.Collections.Generic;

namespace PvfLib;

public sealed class ActTriggerInfo
{
	public int? FrameStart { get; set; }

	public int? FrameEnd { get; set; }

	public List<string> Selectors { get; set; } = new List<string>();

	public List<string> ObjectTypes { get; set; } = new List<string>();

	public int? ObjectIndex { get; set; }

	public bool CheckedNo { get; set; }

	public string Comparison { get; set; }

	public int? ComparisonValue { get; set; }

	public bool ComparisonPercent { get; set; }

	public List<ActBehaviorReference> BehaviorReferences { get; set; } = new List<ActBehaviorReference>();
}
