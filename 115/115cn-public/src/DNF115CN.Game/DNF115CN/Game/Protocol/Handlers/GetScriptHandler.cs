using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Protocol.Framing;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class GetScriptHandler(ChannelServices services) : IChannelMessageHandler
{
	public int MessageNo => 9;

	public Task HandleAsync(ChannelConnectionState connection, ChannelFrame frame, CancellationToken ct)
	{
		return SendAsync(services, connection, frame, ct);
	}

	internal static async Task SendAsync(ChannelServices services, ChannelConnectionState connection, ChannelFrame frame, CancellationToken ct)
	{
		byte[] scriptPlaintext = services.Catalog.ScriptPlaintext;
		await services.Reply.SendAsync(connection, frame, 10, services.Keys.Current().Wrap(scriptPlaintext), $"SCRIPT_ACK plain={scriptPlaintext.Length}B", ct).ConfigureAwait(continueOnCapturedContext: false);
		connection.ScriptSent = true;
	}
}
