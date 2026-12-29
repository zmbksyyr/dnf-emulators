using DNF115CN.Protocol.Channel;

namespace DNF115CN.Protocol.Framing;

public sealed record ChannelFrame(ChannelDialect Dialect, int MsgNo, byte[] Raw, byte[] Body)
{
	public string Describe()
	{
		return Dialect switch
		{
			ChannelDialect.Legacy11 => ChannelHeader11.Parse(Raw).ToString(), 
			ChannelDialect.Upper13 => ChannelHeader13.Parse(Raw).ToString() + (ChannelHeader13.VerifyChecksum(Raw) ? " crc=ok" : " crc=BAD"), 
			ChannelDialect.Mixed4 => $"mixed4(msg={MsgNo} len={Raw.Length})", 
			_ => $"unknown({Raw.Length}B)", 
		};
	}
}
