using DNF115CN.Game.Protocol;

namespace DNF115CN.Server.Configuration;

public sealed class ChannelConfig
{
	public string KeySuffix { get; set; } = string.Empty;

	public string ScriptPath { get; set; } = "channel_script.txt";

	public string ScriptVersion { get; set; } = "20240701";

	public ChannelListLayout ListLayoutForMsg1 { get; set; }

	public ChannelListLayout ListLayoutForMsg17 { get; set; }

	public int AckMsgNoForMsg17 { get; set; } = 18;

	public bool SendScriptWithMsg17 { get; set; }

	public ChannelReplyDialect ReplyDialect { get; set; }

	public int WriteGapMs { get; set; } = 12;

	public bool BatchRepliesPerRead { get; set; }

	public int IdleTimeoutSeconds { get; set; } = 120;
}
