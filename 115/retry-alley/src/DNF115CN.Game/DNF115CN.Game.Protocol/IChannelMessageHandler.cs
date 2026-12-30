using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Protocol.Framing;

namespace DNF115CN.Game.Protocol;

public interface IChannelMessageHandler
{
	int MessageNo { get; }

	Task HandleAsync(ChannelConnectionState connection, ChannelFrame frame, CancellationToken ct);
}
