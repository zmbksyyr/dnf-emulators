using System.Collections.Generic;

namespace DNF115CN.Game.Protocol;

public static class ChannelProbePlan
{
	public static readonly IReadOnlyList<ChannelProbeStep> Steps = new global::_003C_003Ez__ReadOnlyArray<ChannelProbeStep>(new ChannelProbeStep[9]
	{
		new ChannelProbeStep(ChannelListLayout.Cn115, 18),
		new ChannelProbeStep(ChannelListLayout.Us110Echo, 18),
		new ChannelProbeStep(ChannelListLayout.Bare, 18),
		new ChannelProbeStep(ChannelListLayout.Us110, 3),
		new ChannelProbeStep(ChannelListLayout.Us110Echo, 3),
		new ChannelProbeStep(ChannelListLayout.Bare, 3),
		new ChannelProbeStep(ChannelListLayout.Cn90, 3),
		new ChannelProbeStep(ChannelListLayout.Us110, 18),
		new ChannelProbeStep(ChannelListLayout.Cn90, 18)
	});
}
