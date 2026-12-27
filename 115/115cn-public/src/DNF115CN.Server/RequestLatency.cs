using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace DNF115CN.Server.Diagnostics;

// Diagnostic durations are inclusive. Phase time and IO time overlap.
public sealed class RequestLatency : IDisposable
{
    public enum Cost { Log, WriteGate, WriteGap, SocketSend }
    private static readonly AsyncLocal<Trace?> active = new();
    private readonly Channel<object> queue = Channel.CreateBounded<object>(new BoundedChannelOptions(4096)
    { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });
    private readonly string directory;
    private Task? consumer;
    private long started;
    private long dropped;
    private int disabled;
    private readonly object startGate = new();
    private const int Minutes = 30;

    public RequestLatency(string directory) => this.directory = directory;

    public Trace? Begin(long connection, int port, byte category, ushort opcode, ushort sequence, long readStarted)
    {
        if (Volatile.Read(ref disabled) != 0) return null;
        lock (startGate)
        {
            if (started == 0) { started = Stopwatch.GetTimestamp(); consumer = Task.Run(Drain); }
        }
        if (Stopwatch.GetElapsedTime(started).TotalMinutes >= Minutes) return null;
        return new Trace(this, connection, port, category, opcode, sequence, readStarted);
    }

    public static Timer Measure(Cost cost) => new(active.Value, cost);
    public static void Mark(string stage, string? handler) => active.Value?.Phase(stage, handler);
    public static void Sent(int bytes) => active.Value?.Sent(bytes);

    public readonly struct Timer : IDisposable
    {
        private readonly Trace? trace;
        private readonly Cost cost;
        private readonly long start;
        internal Timer(Trace? trace, Cost cost) { this.trace = trace; this.cost = cost; start = trace == null ? 0 : Stopwatch.GetTimestamp(); }
        public void Dispose() { if (trace != null) trace.Add(cost, Stopwatch.GetTimestamp() - start); }
    }

    public sealed class Trace : IDisposable
    {
        private readonly RequestLatency owner;
        private readonly Trace? previous;
        private readonly long start = Stopwatch.GetTimestamp();
        private readonly DateTimeOffset time = DateTimeOffset.Now;
        private readonly long connection;
        private readonly int port;
        private readonly byte category;
        private readonly ushort opcode;
        private readonly ushort sequence;
        private readonly double readQueue;
        private readonly long[] costs = new long[4];
        private readonly double[] phases = new double[4];
        private int phase = -1;
        private long phaseStart;
        private string? handler;
        private string? error;
        private long bytes;
        private long sendCalls;
        private long firstSend;
        private int done;
        internal Trace(RequestLatency owner, long connection, int port, byte category, ushort opcode, ushort sequence, long readStarted)
        {
            this.owner = owner; this.connection = connection; this.port = port;
            this.category = category; this.opcode = opcode; this.sequence = sequence;
            readQueue = Stopwatch.GetElapsedTime(readStarted, start).TotalMilliseconds;
            previous = active.Value; active.Value = this;
        }
        public void Failed(Exception e) => error = e.GetType().Name;
        internal void Add(Cost cost, long ticks) { if (Volatile.Read(ref done) == 0) Interlocked.Add(ref costs[(int)cost], ticks); }
        internal void Sent(int count)
        {
            if (Volatile.Read(ref done) != 0) return;
            Interlocked.Add(ref bytes, count); Interlocked.Increment(ref sendCalls);
            Interlocked.CompareExchange(ref firstSend, Stopwatch.GetTimestamp(), 0);
        }
        internal void Phase(string stage, string? name)
        {
            long now = Stopwatch.GetTimestamp();
            if (phase >= 0) phases[phase] += Stopwatch.GetElapsedTime(phaseStart, now).TotalMilliseconds;
            phase = stage switch { "gate" => 0, "prepare" => 1, "handler" => 2, "reconcile" => 3, _ => -1 };
            phaseStart = now;
            if (name != null) handler = name;
        }
        public void Dispose()
        {
            if (Interlocked.Exchange(ref done, 1) != 0) return;
            Phase("finish", null);
            active.Value = previous;
            double Ms(int cost) => Math.Round(Interlocked.Read(ref costs[cost]) * 1000.0 / Stopwatch.Frequency, 3);
            var row = new {
                time, connection, port, category, opcode, sequence, handler, error,
                totalMs = Math.Round(Stopwatch.GetElapsedTime(start).TotalMilliseconds, 3),
                readQueueMs = Math.Round(readQueue, 3),
                operationGateMs = Math.Round(phases[0], 3), prepareMs = Math.Round(phases[1], 3),
                handlerMs = Math.Round(phases[2], 3), reconcileMs = Math.Round(phases[3], 3),
                logMs = Ms(0), writeGateMs = Ms(1), writeGapMs = Ms(2), socketSendMs = Ms(3),
                firstSendMs = firstSend == 0 ? (double?)null : Math.Round(Stopwatch.GetElapsedTime(start, firstSend).TotalMilliseconds, 3),
                socketSendCalls = sendCalls, sentBytes = bytes, droppedRecords = Interlocked.Read(ref owner.dropped)
            };
            if (!owner.queue.Writer.TryWrite(row)) Interlocked.Increment(ref owner.dropped);
        }
    }

    private async Task Drain()
    {
        StreamWriter? writer = null;
        string run = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + Environment.ProcessId;
        int part = 0;
        try
        {
            Directory.CreateDirectory(directory);
            while (true)
            {
                await Task.Delay(500).ConfigureAwait(false);
                while (queue.Reader.TryRead(out var row))
                {
                    if (writer == null || writer.BaseStream.Position >= 8 * 1024 * 1024)
                    {
                        writer?.Dispose();
                        string file = Path.Combine(directory, "latency-game-" + run + "-part" + part++ % 4 + ".jsonl");
                        writer = new StreamWriter(file, false, new UTF8Encoding(false), 65536);
                        writer.WriteLine(JsonSerializer.Serialize(new { type = "metadata", run, version = 1, minutes = Minutes,
                            note = "Phase and IO durations overlap; concurrent work can sum above wall time. No payload, account or password recorded." }));
                    }
                    writer.WriteLine(JsonSerializer.Serialize(row));
                }
                writer?.Flush();
                if (queue.Reader.Completion.IsCompleted) break;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { Interlocked.Exchange(ref disabled, 1); }
        finally { writer?.Dispose(); }
    }

    public void Dispose()
    {
        Interlocked.Exchange(ref disabled, 1);
        queue.Writer.TryComplete();
        try { consumer?.Wait(TimeSpan.FromSeconds(3)); } catch (AggregateException) { }
    }
}
