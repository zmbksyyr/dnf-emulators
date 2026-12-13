using System.Collections.Generic;

namespace PvfLib;

public sealed class UpgradeLimitCubeInfo
{
	public List<LimitedCubeItemRequirement> ConditionItems { get; } = new List<LimitedCubeItemRequirement>();

	public List<LimitedCubeItemRequirement> AdditionalMaterials { get; } = new List<LimitedCubeItemRequirement>();

	public List<LimitedCubeResultEntry> Results { get; } = new List<LimitedCubeResultEntry>();
}
