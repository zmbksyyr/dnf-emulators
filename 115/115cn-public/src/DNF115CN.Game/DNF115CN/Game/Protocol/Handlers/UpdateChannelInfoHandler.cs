using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Protocol.Channel;
using DNF115CN.Protocol.Framing;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class UpdateChannelInfoHandler(ChannelServices services) : IChannelMessageHandler
{
	public int MessageNo => 2;

	public Task HandleAsync(ChannelConnectionState connection, ChannelFrame frame, CancellationToken ct)
	{
		ChannelEndpoint ch = services.Catalog.Servers[0].Channels[0];
		return services.Reply.SendAsync(connection, frame, 3, ChannelDirectoryBuilder.BuildCn90Update(ch), "CHANNEL_INFO_ACK(update, 明文)", ct);
	}
}
