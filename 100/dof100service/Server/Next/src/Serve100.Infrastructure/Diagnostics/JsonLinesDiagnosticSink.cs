using System.Text.Json;
using System.Threading.Channels;
using Serve100.Game;

namespace Serve100.Infrastructure.Diagnostics;

public sealed class JsonLinesDiagnosticSink : IDiagnosticSink, IAsyncDisposable
{
    private readonly Channel<FrameTrace> _queue;
    private readonly Task _writer;
    public Task Completion => _writer;
    public JsonLinesDiagnosticSink(string path, int capacity = 64)
    {
        if (capacity is < 1 or > 4096) throw new ArgumentOutOfRangeException(nameof(capacity));
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        _queue = Channel.CreateBounded<FrameTrace>(new BoundedChannelOptions(capacity)
        { SingleReader = true, FullMode = BoundedChannelFullMode.Wait, AllowSynchronousContinuations = false });
        _writer = WriteAsync(path);
    }
    public async ValueTask RecordAsync(FrameTrace trace, CancellationToken cancellationToken)
    {
        if (_writer.IsCompleted) await _writer; // Propagate disk failure, never silently discard traces.
        await _queue.Writer.WriteAsync(trace with { Raw = (byte[])trace.Raw.Clone() }, cancellationToken);
    }
    private async Task WriteAsync(string path)
    {
        try
        {
            await using var output = new StreamWriter(new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read, 8192, true));
            await foreach (var trace in _queue.Reader.ReadAllAsync())
            {
                await output.WriteLineAsync(JsonSerializer.Serialize(new
                { trace.Time, trace.Connection, trace.Transport, trace.Direction, trace.Class, trace.Opcode,
                    RawHex = Convert.ToHexString(trace.Raw), Length = trace.Raw.Length, trace.Outcome, trace.Detail }));
                await output.FlushAsync();
            }
        }
        catch (Exception ex) { _queue.Writer.TryComplete(ex); throw; }
    }
    public async ValueTask DisposeAsync() { _queue.Writer.TryComplete(); await _writer; }
}
