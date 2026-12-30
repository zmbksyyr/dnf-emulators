using DNF115CN.Game.Protocol;

namespace DNF115CN.Server.Configuration;

public sealed class ChannelConfig
{
	public string KeySuffix { get; set; } = "000007";

	public string ScriptPath { get; set; } = "channel_script.txt";

	public string ScriptVersion { get; set; } = "20240701";

	public ChannelListLayout ListLayoutForMsg1 { get; set; }

	public ChannelListLayout ListLayoutForMsg17 { get; set; }

	public int AckMsgNoForMsg17 { get; set; } = 18;

	public bool SendScriptWithMsg17 { get; set; }

	/// <summary>连接建立（CONNECT_ACK）后立刻推送频道脚本，不等客户端发 msg9。
	/// 客户端不一定每次都来要脚本，没拿到脚本就没有军团/攻坚等分组。</summary>
	public bool PushScriptOnConnect { get; set; } = true;

	/// <summary>发完频道目录 ACK（msg18）之后再补一帧频道脚本。
	/// 与 SendScriptWithMsg17（脚本在目录之前）相反，顺序是「先目录、后脚本」。</summary>
	public bool PushScriptAfterChannelList { get; set; }

	public ChannelReplyDialect ReplyDialect { get; set; }

	public int WriteGapMs { get; set; } = 12;

	public bool BatchRepliesPerRead { get; set; }

	public int IdleTimeoutSeconds { get; set; } = 120;
}
