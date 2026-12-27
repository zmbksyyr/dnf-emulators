using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Protocol.Framing;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class AskChannelInfoHandler(ChannelServices services) : IChannelMessageHandler
{
	public int MessageNo => 1;

	public Task HandleAsync(ChannelConnectionState connection, ChannelFrame frame, CancellationToken ct)
	{
		ChannelListLayout channelListLayout = ((services.Options.ListLayoutForMsg1 == ChannelListLayout.Probe) ? services.NextProbeStep().Step.Layout : services.Options.ListLayoutForMsg1);
		byte[] array = ChannelListBuilder.Build(services.Catalog.Servers, channelListLayout, null);
		ChannelListBuilder.DumpPlaintext(services, connection, "CHANNEL_INFO_ACK", channelListLayout, array);
		return services.Reply.SendAsync(connection, frame, 3, services.Keys.Current().Wrap(array), $"CHANNEL_INFO_ACK layout={channelListLayout} plain={array.Length}B", ct);
	}
}
