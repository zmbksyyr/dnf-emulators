using System;
using System.Buffers.Binary;
using System.Threading;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol;

internal sealed class CharacterProjectionSink(IPacketSink inner) : IPacketSink
{
	private long revision;

	public long Revision => Interlocked.Read(in revision);

	public async Task SendAsync(ReadOnlyMemory<byte> frame, string description, CancellationToken ct)
	{
		await inner.SendAsync(frame, description, ct).ConfigureAwait(continueOnCapturedContext: false);
		bool flag = frame.Length >= 16 && frame.Span[0] == 0;
		if (flag)
		{
			ushort num = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(1));
			bool flag2 = ((num == 2 || (uint)(num - 13) <= 1u || num == 19) ? true : false);
			flag = flag2;
		}
		if (flag)
		{
			Interlocked.Increment(ref revision);
		}
	}
}
