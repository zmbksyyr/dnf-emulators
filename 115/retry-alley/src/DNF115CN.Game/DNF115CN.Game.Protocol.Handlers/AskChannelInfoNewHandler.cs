using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Protocol;
using DNF115CN.Protocol.Channel;
using DNF115CN.Protocol.Framing;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class AskChannelInfoNewHandler(ChannelServices services) : IChannelMessageHandler
{
	public int MessageNo => 17;

	public async Task HandleAsync(ChannelConnectionState connection, ChannelFrame frame, CancellationToken ct)
	{
		ChannelInfoRequest request = ChannelInfoRequest.TryParse(frame.Body);
		if ((object)request == null)
		{
			services.Log.Write(ProtocolLogLevel.Warn, "CHANNEL", $"ASK_CHANNEL_INFO_NEW body 只有 {frame.Body.Length}B，不足 {24}B，按整份目录回应", connection.ConnectionId);
		}
		else
		{
			services.Log.Write(ProtocolLogLevel.Info, "CHANNEL", $"ASK_CHANNEL_INFO_NEW 请求 {request} 名字域={Hex.Of(request.NameField)}", connection.ConnectionId);
		}
		if (services.Options.SendScriptWithMsg17 && !connection.ScriptSent)
		{
			await GetScriptHandler.SendAsync(services, connection, frame, ct).ConfigureAwait(continueOnCapturedContext: false);
		}
		ChannelListLayout channelListLayout = services.Options.ListLayoutForMsg17;
		int num = services.Options.AckMsgNoForMsg17;
		string value = string.Empty;
		if (channelListLayout == ChannelListLayout.Probe)
		{
			(int Number, ChannelProbeStep Step) tuple = services.NextProbeStep();
			int item = tuple.Number;
			ChannelProbeStep item2 = tuple.Step;
			ChannelListLayout layout = item2.Layout;
			num = item2.AckMsgNo;
			channelListLayout = layout;
			value = $" probe={item}/{ChannelProbePlan.Steps.Count}";
			services.Log.Write(ProtocolLogLevel.Warn, "PROBE", $"本次用候选 {item}/{ChannelProbePlan.Steps.Count}：{item2}。" + "客户端若在这一条之后不再每 3 秒重连，就是它——把它固定回 config。", connection.ConnectionId);
		}
		ChannelListBuilder.WarnIfServerUnknown(services, connection, request);
		byte[] array = ChannelListBuilder.Build(services.Catalog.Servers, channelListLayout, request);
		ChannelListBuilder.DumpPlaintext(services, connection, "CHANNEL_INFO_NEW_ACK", channelListLayout, array);
		await services.Reply.SendAsync(connection, frame, num, services.Keys.Current().Wrap(array), $"CHANNEL_INFO_NEW_ACK msg={num} layout={channelListLayout} plain={array.Length}B{value}", ct).ConfigureAwait(continueOnCapturedContext: false);
		if (services.Options.PushScriptAfterChannelList && !connection.ScriptSent)
		{
			// 顺序：先目录、后脚本。客户端拿到目录后还需要脚本才能分出军团/攻坚等分组。
			await GetScriptHandler.SendAsync(services, connection, frame, ct).ConfigureAwait(continueOnCapturedContext: false);
		}
	}
}
