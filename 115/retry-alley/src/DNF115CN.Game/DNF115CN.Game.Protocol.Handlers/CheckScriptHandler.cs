using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Protocol.Framing;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class CheckScriptHandler(ChannelServices services) : IChannelMessageHandler
{
	public const int VersionFieldOffset = 4;

	public const int MaxVersionLength = 16;

	public const int PlaintextLength = 20;

	public int MessageNo => 5;

	public Task HandleAsync(ChannelConnectionState connection, ChannelFrame frame, CancellationToken ct)
	{
		string text = services.Options.ScriptVersion;
		if (text.Length > 16)
		{
			text = text.Substring(0, 16);
		}
		byte[] array = new byte[20];
		Encoding.ASCII.GetBytes(text.AsSpan(), array.AsSpan(4));
		return services.Reply.SendAsync(connection, frame, 6, services.Keys.Current().Encrypt(array), "CHECK_SCRIPT_ACK version=" + text, ct);
	}
}
