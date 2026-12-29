using System;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Protocol;
using DNF115CN.Server.Diagnostics;

namespace DNF115CN.Server.Hosting;

public sealed class SocketFrameWriter(Connection connection, ServerLog log, TimeSpan minimumGap) : IGuardedPacketSink
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private long _lastWrite;
    private bool _writeFailed;

    public TimeSpan MinimumGap => minimumGap;

    public Task SendAsync(ReadOnlyMemory<byte> frame, string description, CancellationToken ct)
        => WriteAsync(frame, description, ct);

    public async Task WriteAsync(ReadOnlyMemory<byte> frame, string description, CancellationToken ct)
        => _ = await WriteCoreAsync(frame, description, null, ct).ConfigureAwait(false);

    public Task<bool> SendGuardedAsync(ReadOnlyMemory<byte> frame, string description,
        Func<bool> isCurrent, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(isCurrent);
        return WriteCoreAsync(frame, description, isCurrent, ct);
    }

    private async Task<bool> WriteCoreAsync(ReadOnlyMemory<byte> frame, string description,
        Func<bool>? isCurrent, CancellationToken ct)
    {
        if (frame.IsEmpty) return false;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        bool writeStarted = false;
        try
        {
            ThrowIfClosed();
            ct.ThrowIfCancellationRequested();
            if (isCurrent?.Invoke() == false) return false;
            if (minimumGap > TimeSpan.Zero && _lastWrite != 0)
            {
                TimeSpan remaining = minimumGap - Stopwatch.GetElapsedTime(_lastWrite);
                if (remaining > TimeSpan.Zero) await Task.Delay(remaining, ct).ConfigureAwait(false);
            }
            // The selection may change while queued or while the write gap is awaited.
            // S7 uses this same gate: an accepted old frame finishes before S7 can start.
            ThrowIfClosed();
            ct.ThrowIfCancellationRequested();
            if (isCurrent?.Invoke() == false) return false;
            writeStarted = true;
            for (int sent = 0; sent < frame.Length;)
            {
                int count = await connection.Socket.SendAsync(frame.Slice(sent), SocketFlags.None, ct).ConfigureAwait(false);
                if (count == 0) throw new IOException("Socket send returned zero bytes.");
                log.Capture?.Record(connection.Id, connection.Protocol, "S2C", connection.BytesSent,
                    connection.Socket.LocalEndPoint?.ToString() ?? "", connection.Remote?.ToString() ?? "",
                    frame.Span.Slice(sent, count));
                connection.BytesSent += count;
                sent += count;
            }
            _lastWrite = Stopwatch.GetTimestamp();
            log.Dump(connection.Id, "S2C", connection.Protocol, description, frame.Span);
            return true;
        }
        catch when (writeStarted)
        {
            // A cancelled/failed send can have written a prefix even if SendAsync did not report it.
            // Never allow the next frame onto that stream, including a queued S7 acknowledgement.
            _writeFailed = true;
            connection.CloseRequested = true;
            try { connection.Socket.Shutdown(SocketShutdown.Both); }
            catch (SocketException) { }
            catch (ObjectDisposedException) { }
            connection.Socket.Dispose();
            throw;
        }
        finally { _gate.Release(); }
    }

    private void ThrowIfClosed()
    {
        if (_writeFailed || connection.CloseRequested)
            throw new IOException("Connection is closed; no further frames can be written.");
    }
}
