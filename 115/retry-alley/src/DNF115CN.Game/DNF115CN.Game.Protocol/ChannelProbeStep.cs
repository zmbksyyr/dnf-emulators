namespace DNF115CN.Game.Protocol;

public readonly record struct ChannelProbeStep(ChannelListLayout Layout, int AckMsgNo)
{
	public override string ToString()
	{
		return $"{Layout}/msg{AckMsgNo}";
	}
}
