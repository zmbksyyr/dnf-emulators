using System;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Protocol;
using DNF115CN.Server.Diagnostics;

namespace DNF115CN.Server.Hosting;

public sealed class SocketFrameWriter(Connection connection, ServerLog log, TimeSpan minimumGap) : IPacketSink
{
	private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);

	private long _lastWrite;

	public TimeSpan MinimumGap => minimumGap;

	public Task SendAsync(ReadOnlyMemory<byte> frame, string description, CancellationToken ct)
	{
		return WriteAsync(frame, description, ct);
	}

	public async Task WriteAsync(ReadOnlyMemory<byte> frame, string description, CancellationToken ct)
	{
		if (frame.IsEmpty)
		{
			return;
		}
		using (RequestLatency.Measure(RequestLatency.Cost.WriteGate))
			await _gate.WaitAsync(ct).ConfigureAwait(continueOnCapturedContext: false);
		try
		{
			if (minimumGap > TimeSpan.Zero && _lastWrite != 0L)
			{
				TimeSpan timeSpan = minimumGap - Stopwatch.GetElapsedTime(_lastWrite);
				if (timeSpan > TimeSpan.Zero)
				{
					using (RequestLatency.Measure(RequestLatency.Cost.WriteGap))
						await Task.Delay(timeSpan, ct).ConfigureAwait(continueOnCapturedContext: false);
				}
			}
			int num;
			for (int sent = 0; sent < frame.Length; sent += num)
			{
				using (RequestLatency.Measure(RequestLatency.Cost.SocketSend))
					num = await connection.Socket.SendAsync(frame.Slice(sent), SocketFlags.None, ct).ConfigureAwait(continueOnCapturedContext: false);
				if (num > 0) RequestLatency.Sent(num);
				if (num == 0)
				{
					throw new IOException("Socket send 返回 0 字节。");
				}
				log.Capture?.Record(connection.Id, connection.Protocol, "S2C", connection.BytesSent, connection.Socket.LocalEndPoint?.ToString() ?? "", connection.Remote?.ToString() ?? "", frame.Span.Slice(sent, num));
				connection.BytesSent += num;
			}
			_lastWrite = Stopwatch.GetTimestamp();
			log.Dump(connection.Id, "S2C", connection.Protocol, description, frame.Span);
		}
		finally
		{
			_gate.Release();
		}
	}
}
