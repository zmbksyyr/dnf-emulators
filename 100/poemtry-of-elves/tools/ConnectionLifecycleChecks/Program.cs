using FreshRoot;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Reflection;

internal static class Program
{
    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(6);

    private static void Check(bool valid, string name)
    {
        if (!valid) throw new InvalidOperationException(name);
    }

    private static T Field<T>(object obj, string field) =>
        (T)obj.GetType().GetField(field, Members)!.GetValue(obj)!;
    private static object? Call(object obj, string method, params object[] args) =>
        obj.GetType().GetMethod(method, Members)!.Invoke(obj, args);

    private static (GameServer Server, FileLog Log) NewServer(string test)
    {
        string root = Directory.CreateDirectory(Path.Combine(Environment.CurrentDirectory, test)).FullName;
        var log = new FileLog(root);
        // Malformed port prevents a socket connection even if a local DB exists.
        var cfg = new AppConfig
        {
            PublicAddress = "127.0.0.1",
            Database = new AppConfig.DbConfig { Host = "127.0.0.1", Port = -1, Database = "test", Username = "test", Password = "" }
        };
        var store = new CharStore(cfg, log, root);
        Check(!store.PostgresUp, "file storage required");
        return (new GameServer(cfg, store, log), log);
    }

    private static GameSession Player(int id) => new()
    {
        Account = "synthetic", Authed = true, Stream = new MemoryStream(),
        Phase = "CharacterList", Selected = new CharRow(id, "synthetic", 0, "sample", 100, 0, "{}")
    };

    // Deterministically exchange the entry exactly when TryRemove hashes the key.
    // A key-only TryRemove would delete the just-installed replacement.
    private sealed class SwitchOnLookup : IEqualityComparer<int>
    {
        internal Action? Next;
        public bool Equals(int x, int y) => x == y;
        public int GetHashCode(int key)
        {
            Interlocked.Exchange(ref Next, null)?.Invoke();
            return key.GetHashCode();
        }
    }

    private static void Replacement()
    {
        var (server, _) = NewServer("replacement");
        var comparer = new SwitchOnLookup();
        var online = new ConcurrentDictionary<int, GameSession>(comparer);
        typeof(GameServer).GetField("_online", Members)!.SetValue(server, online);
        const int id = 101;
        var old = Player(id);
        var next = Player(id);
        ((Task)Call(server, "RegisterOnlineAsync", old)!).GetAwaiter().GetResult();
        Check(ReferenceEquals(online[id], old), "initial registration failed");
        bool swapped = false;
        comparer.Next = () => { swapped = online.TryUpdate(id, next, old); };
        Call(server, "UnregisterOnline", old);
        Check(swapped, "replacement did not execute");
        Check(online.TryGetValue(id, out var current) && ReferenceEquals(current, next), "old logout removed newer connection");
        Call(server, "UnregisterOnline", old);
        Check(ReferenceEquals(online[id], next), "repeated cleanup removed the new connection");
        Call(server, "UnregisterOnline", next);
        Check(online.IsEmpty, "current session not removed");
        Console.WriteLine("PASS replacement while unregistering, stale cleanup replay and current logout");
    }

    private static async Task Cleanup()
    {
        var (server, log) = NewServer("disconnect");
        const int id = 102;
        var player = Player(id);
        using var stream = player.Stream!;
        ((Task)Call(server, "RegisterOnlineAsync", player)!).GetAwaiter().GetResult();
        Check(server.IsOnline(id), "registration missing");
        // This test owns the server. Breaking two independent cleanup steps forces
        // real ObjectDisposedExceptions from WaitAsync without source patches.
        Field<SemaphoreSlim>(server, "_tradeGate").Dispose();
        Field<SemaphoreSlim>(server, "_partyGate").Dispose();
        await ((Task)Call(server, "DisconnectSessionAsync", stream, player)!).WaitAsync(Limit);
        Check(player.Stream is null, "session retained stream");
        Check(!server.IsOnline(id), "failed cleanup left online character");
        var text = File.ReadAllText(log.Path);
        Check(text.Contains("CancelPlayerTradeForSessionAsync") && text.Contains("ClearPartyOnDisconnectAsync"), "both injected faults must be reported");
        var next = Player(id);
        ((Task)Call(server, "RegisterOnlineAsync", next)!).GetAwaiter().GetResult();
        Check(server.IsOnline(id), "relogin blocked");
        Call(server, "UnregisterOnline", next);
        Console.WriteLine("PASS two independent cleanup failures, stream detach, online removal and relogin");
    }

    private static async Task Loopback()
    {
        var (server, log) = NewServer("loopback");
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var ep = (IPEndPoint)listener.LocalEndpoint;
        using var stop = new CancellationTokenSource();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var run = server.RunAsync(listener, stop.Token);
        using var first = new TcpClient(AddressFamily.InterNetwork);
        using var second = new TcpClient(AddressFamily.InterNetwork);
        async Task<int> Greet(TcpClient client)
        {
            await client.ConnectAsync(ep.Address, ep.Port, deadline.Token);
            var frame = new byte[16];
            var stream = client.GetStream();
            await stream.ReadExactlyAsync(frame, deadline.Token);
            int length = BitConverter.ToInt32(frame,3);
            Check(frame[0] == 1 && BitConverter.ToUInt16(frame,1) == 1 && length is >= 25 and <= 512, "expected game hello");
            var body = new byte[length-16];
            await stream.ReadExactlyAsync(body, deadline.Token);
            return BitConverter.ToInt32(body, 5);
        }
        try
        {
            int a = await Greet(first);
            // Keep the first client idle and connected. A serial listener cannot greet the second.
            int b = await Greet(second);
            Check(a != b && !run.IsCompleted, "concurrent greetings not observed");
            var gate = Field<SemaphoreSlim>(server, "_partyGate");
            await gate.WaitAsync(deadline.Token);
            try
            {
                stop.Cancel();
                // Neither session can finish while the real party cleanup gate is held.
                await Task.WhenAny(run, Task.Delay(120, deadline.Token));
                Check(!run.IsCompleted, "listener returned with sessions still blocked in cleanup");
            }
            finally { gate.Release(); }
            await run.WaitAsync(Limit);
            Check(!File.ReadAllText(log.Path).Contains("drain timeout"), "unexpected listener timeout");
            foreach (var client in new[] { first, second })
            {
                int read = await client.GetStream().ReadAsync(new byte[1], deadline.Token);
                Check(read == 0, "server did not close accepted connection");
            }
            Console.WriteLine("PASS two concurrent game clients greeted on loopback, stopped listener and both sockets drained");
        }
        finally { stop.Cancel(); listener.Stop(); }
    }

    private static async Task Tracker()
    {
        var type = typeof(GameServer).Assembly.GetType("FreshRoot.ConnectionTasks", true)!;
        var logs = new ConcurrentQueue<string>();
        object tracker = Activator.CreateInstance(type, Members, null, [(Action<string>)logs.Enqueue, "session-test"], null)!;
        int Count() => (int)type.GetProperty("Count", Members)!.GetValue(tracker)!;
        void Track(Task t) => Call(tracker, "Track", t);
        Task Drain(TimeSpan t) => ((Task)Call(tracker, "DrainAsync", t)!).WaitAsync(Limit);
        async Task Until(Func<bool> ok)
        {
            using var cts = new CancellationTokenSource(Limit);
            while (!ok()) await Task.Delay(5, cts.Token);
        }
        Track(Task.CompletedTask);
        Track(Task.FromCanceled(new CancellationToken(true)));
        await Drain(TimeSpan.FromSeconds(1));
        await Until(() => Count()==0);
        Check(logs.IsEmpty, "normal completion or cancellation logged as a fault");
        var one = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var two = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Track(one.Task); Track(two.Task);
        Check(Count()==2, "pending tasks lost");
        var drain = Drain(TimeSpan.FromSeconds(3));
        Check(!drain.IsCompleted, "premature drain");
        one.SetResult();
        two.SetException(new InvalidOperationException("synthetic-fault"));
        await drain;
        await Until(() => Count()==0 && logs.Count>=1);
        Check(logs.Count==1, "unexpected number of connection fault logs");
        var delayed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Track(delayed.Task);
        await Drain(TimeSpan.FromMilliseconds(50));
        Check(logs.Any(line => line.Contains("timeout", StringComparison.OrdinalIgnoreCase)), "timeout not reported");
        Check(Count()==1, "timed-out task no longer observed");
        delayed.SetException(new IOException("late-fault"));
        await Until(() => Count()==0 && logs.Count>=3);
        Check(logs.Count==3, "late fault should be observed once");
        foreach (var line in logs) Console.WriteLine("TRACK " + line);
        Console.WriteLine("PASS tracker completion, cancellation, overlap, faults, timeout and late cleanup");
    }

    public static async Task<int> Main(string[] args)
    {
        try { await Run(args); return 0; }
        catch (Exception ex) { Console.Error.WriteLine($"FAIL {ex}"); return 1; }
    }

    private static async Task Run(string[] args)
    {
        var prior = Directory.GetCurrentDirectory();
        var dir = Directory.CreateTempSubdirectory("freshroot-connections-");
        try
        {
            Directory.SetCurrentDirectory(dir.FullName);
            Replacement();
            if (args.Contains("--race-only")) return;
            await Cleanup();
            await Loopback();
            await Tracker();
            Console.WriteLine("PASS all session checks");
        }
        finally
        {
            Directory.SetCurrentDirectory(prior);
            dir.Delete(recursive: true);
        }
    }
}
