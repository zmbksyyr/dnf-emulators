namespace DNF115CN.Protocol.Channel;

public static class ChannelMsg
{
	public const int AskChannelInfo = 1;

	public const int UpdateChannelInfo = 2;

	public const int ChannelInfoAck = 3;

	public const int CheckScript = 5;

	public const int CheckScriptAck = 6;

	public const int GetScript = 9;

	public const int ScriptAck = 10;

	public const int Connect = 11;

	public const int ConnectAck = 12;

	public const int GetGcInfo = 13;

	public const int GcInfoAck = 14;

	public const int AskChannelInfoNew = 17;

	public const int ChannelInfoNewAck = 18;

	public static string Describe(int msg)
	{
		return msg switch
		{
			1 => "ASK_CHANNEL_INFO", 
			2 => "UPDATE_CHANNEL_INFO", 
			3 => "CHANNEL_INFO_ACK", 
			5 => "CHECK_SCRIPT", 
			6 => "CHECK_SCRIPT_ACK", 
			9 => "GET_SCRIPT", 
			10 => "SCRIPT_ACK", 
			11 => "CONNECT", 
			12 => "CONNECT_ACK", 
			13 => "GET_GC_INFO", 
			14 => "GC_INFO_ACK", 
			17 => "ASK_CHANNEL_INFO_NEW", 
			18 => "CHANNEL_INFO_NEW_ACK", 
			_ => "UNKNOWN", 
		};
	}
}
