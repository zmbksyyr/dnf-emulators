namespace DNF115CN.Game.Protocol;

public sealed record ChannelServiceOptions(ChannelListLayout ListLayoutForMsg1, ChannelListLayout ListLayoutForMsg17, ChannelReplyDialect ReplyDialect, string ScriptVersion, int AckMsgNoForMsg17 = 18, bool SendScriptWithMsg17 = false, bool PushScriptOnConnect = false, bool PushScriptAfterChannelList = false);
