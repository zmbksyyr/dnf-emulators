using System;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Protocol.Channel;
using DNF115CN.Protocol.Framing;

namespace DNF115CN.Game.Protocol;

public sealed class ChannelReplyWriter(ChannelReplyDialect dialect)
{
	public ChannelDialect Resolve(ChannelDialect requestDialect)
	{
		return dialect switch
		{
			ChannelReplyDialect.Legacy11 => ChannelDialect.Legacy11, 
			ChannelReplyDialect.Upper13 => ChannelDialect.Upper13, 
			_ => (requestDialect == ChannelDialect.Mixed4) ? ChannelDialect.Upper13 : requestDialect, 
		};
	}

	public byte[] Build(ChannelDialect requestDialect, int messageNo, ReadOnlySpan<byte> body, ushort sequence, out ChannelDialect used)
	{
		used = Resolve(requestDialect);
		if (used != ChannelDialect.Upper13)
		{
			return ChannelHeader11.Build((byte)messageNo, body, 124, 1);
		}
		return ChannelHeader13.Build((ushort)messageNo, body, sequence, 1);
	}

	public async Task SendAsync(ChannelConnectionState connection, ChannelFrame request, int messageNo, ReadOnlyMemory<byte> body, string description, CancellationToken ct)
	{
		byte[] array = Build(request.Dialect, messageNo, body.Span, connection.NextSequence(), out var used);
		await connection.Sink.SendAsync(array, $"{description} ({used})", ct).ConfigureAwait(continueOnCapturedContext: false);
	}
}
