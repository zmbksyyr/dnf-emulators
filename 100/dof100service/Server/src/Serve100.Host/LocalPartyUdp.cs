using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;

namespace Serve100.Host;

/// <summary>一条中继腿的成员归属：UDP 源必须来自该成员 TCP 连接的远端 IPv4。</summary>
public sealed record LocalRelayMember(Guid Session, ushort Actor, IPAddress? Address);

/// <summary>
/// 100CN 队友 NoPack 的 UDP 四层中继。每一对有序成员(A→B、B→A)各占一个
/// UDP 端口；A 发到 A→B 端口，中继从 B→A 端口回给 B，因此每个客户端看到的
/// “自己发送端口/对端来源端口”与 0/11 通告一致。载荷不解析、不修改。
/// </summary>
public sealed class LocalPartyRelay : IDisposable
{
    private const int PendingPacketLimit = 8, PendingByteLimit = 64 * 1024;
    private static readonly TimeSpan PendingLifetime = TimeSpan.FromSeconds(5);
    private sealed class Leg(ushort room, LocalRelayMember owner, LocalRelayMember peer, Socket socket)
    {
        public readonly ushort Room = room;
        public readonly LocalRelayMember Owner = owner, Peer = peer;
        public readonly Socket Socket = socket;
        public int Port => ((IPEndPoint)Socket.LocalEndPoint!).Port;
        public IPEndPoint? Learned;
        public readonly Queue<(byte[] Payload, long Received)> Pending = [];
        public int PendingBytes;
        public bool Draining, Closed, LearnedFromTraffic, RejectedLogged, PortChangeLogged;
        public double Tokens = 4000;
        public long Refilled = System.Diagnostics.Stopwatch.GetTimestamp();
        public long Forwarded, Dropped, Rejected;
    }
    private readonly IPAddress _bind, _advertise;
    private readonly bool _requireSameSource;
    private readonly int _portBase, _portCount;
    private readonly ILogger _log;
    private readonly UdpProbeObservations? _observations;
    private readonly object _sync = new();
    private readonly Dictionary<(ushort Room, Guid Owner, Guid Peer), Leg> _legs = [];
    private readonly HashSet<int> _used = [];
    private readonly CancellationTokenSource _stop = new();
    private readonly List<Task> _workers = [];
    private int _cursor;
    private bool _closed;

    public IPAddress Advertise => _advertise;

    public LocalPartyRelay(IPAddress bind, IPAddress advertise, int portBase, int portCount, bool requireSameSource,
        ILogger log, UdpProbeObservations? observations = null)
    {
        if (bind.AddressFamily != AddressFamily.InterNetwork || advertise.AddressFamily != AddressFamily.InterNetwork
            || advertise.Equals(IPAddress.Any) || portBase < 1 || portCount is < 12 or > 1024 || portBase + portCount > 65536)
            throw new ArgumentException("Invalid IPv4 party relay configuration");
        _bind = bind; _advertise = advertise; _portBase = portBase; _portCount = portCount;
        _requireSameSource = requireSameSource; _log = log; _observations = observations;
        _cursor = Random.Shared.Next(portCount);
    }

    public void Sync(ushort room, IReadOnlyList<LocalRelayMember> members)
    {
        if (room == 0 || members.Count is < 2 or > 4 || members.Select(m => m.Session).Distinct().Count() != members.Count
            || members.Select(m => m.Actor).Distinct().Count() != members.Count
            || members.Any(m => m.Actor is 0 or ushort.MaxValue))
            throw new ArgumentException("Invalid party relay members");
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_closed, this);
            var wanted = members.SelectMany(a => members.Where(b => b != a)
                .Select(b => (Key: (room, a.Session, b.Session), Owner: a, Peer: b))).ToArray();
            var created = new List<((ushort, Guid, Guid) Key, Leg Leg)>();
            try
            {
                foreach (var row in wanted)
                {
                    if (_legs.TryGetValue(row.Key, out var existing) && existing.Owner == row.Owner && existing.Peer == row.Peer) continue;
                    Socket? socket = null;
                    for (int n = 0; n < _portCount; n++)
                    {
                        int port = _portBase + _cursor; _cursor = (_cursor + 1) % _portCount;
                        if (_used.Contains(port)) continue;
                        try
                        {
                            socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                            socket.Bind(new IPEndPoint(_bind, port)); _used.Add(port); break;
                        }
                        catch (SocketException) { socket?.Dispose(); socket = null; }
                    }
                    if (socket is null) throw new IOException("Party UDP relay port pool is exhausted");
                    created.Add((row.Key, new Leg(room, row.Owner, row.Peer, socket)));
                }
            }
            catch
            {
                foreach (var row in created) { _used.Remove(row.Leg.Port); row.Leg.Socket.Dispose(); }
                throw;
            }
            foreach (var row in _legs.Where(r => r.Key.Room == room && (!wanted.Any(w => w.Key == r.Key) || created.Any(c => c.Key == r.Key))).ToArray())
                Close(row.Key, row.Value);
            foreach (var row in created) _legs.Add(row.Key, row.Leg);
            foreach (var row in created) _workers.Add(ReadLoop(row.Leg));
            _workers.RemoveAll(t => t.IsCompleted);
        }
    }

    public int Endpoint(ushort room, Guid owner, Guid peer)
    {
        lock (_sync) return _legs.TryGetValue((room, owner, peer), out var leg) ? leg.Port : 0;
    }

    public void Remove(ushort room)
    {
        lock (_sync) foreach (var row in _legs.Where(r => r.Key.Room == room).ToArray()) Close(row.Key, row.Value);
    }

    public bool SeedFromProbe(ushort room, Guid owner, ushort reportedPort)
    {
        if (_observations is null || reportedPort == 0) return false;
        lock (_sync)
        {
            bool seeded = false;
            foreach (var leg in _legs.Values.Where(l => l.Room == room && l.Owner.Session == owner
                && !l.LearnedFromTraffic && l.Owner.Address is not null))
            {
                if (!_observations.TryGet(leg.Owner.Address!, reportedPort, out var actual)) { leg.Learned = null; continue; }
                if (!actual.Equals(leg.Learned)) { leg.Learned = actual; DrainTo(leg); }
                seeded = true;
            }
            return seeded;
        }
    }

    private void Close((ushort Room, Guid Owner, Guid Peer) key, Leg leg)
    {
        int port = leg.Port; leg.Closed = true; _legs.Remove(key); _used.Remove(port);
        try { leg.Socket.Dispose(); } catch { }
        leg.Dropped += leg.Pending.Count; leg.Pending.Clear(); leg.PendingBytes = 0;
        _log.LogDebug("PartyUdpLegClosed Party={Room} Owner={Owner} Peer={Peer} Forwarded={Forwarded} Dropped={Dropped} Rejected={Rejected}",
            leg.Room, leg.Owner.Actor, leg.Peer.Actor, leg.Forwarded, leg.Dropped, leg.Rejected);
    }
    private Leg? Reverse(Leg leg) => _legs.GetValueOrDefault((leg.Room, leg.Peer.Session, leg.Owner.Session));
    private IPEndPoint? Destination(Leg? leg)
    {
        if (leg?.Learned is not { } learned) return null;
        if (leg.LearnedFromTraffic) return learned;
        if (_observations is null || _observations.TryGet(learned.Address, checked((ushort)learned.Port), out _)) return learned;
        leg.Learned = null; return null;
    }
    private static void ExpirePending(Leg leg, long now)
    {
        while (leg.Pending.TryPeek(out var head) && System.Diagnostics.Stopwatch.GetElapsedTime(head.Received, now) >= PendingLifetime)
        { leg.Pending.Dequeue(); leg.PendingBytes -= head.Payload.Length; leg.Dropped++; }
    }
    private void DrainTo(Leg reverse)
    {
        if (Reverse(reverse) is not { Draining: false } leg || leg.Pending.Count == 0) return;
        leg.Draining = true;
        _workers.RemoveAll(t => t.IsCompleted);
        _workers.Add(Task.Run(() => Drain(leg)));
    }
    private async Task Drain(Leg leg)
    {
        while (true)
        {
            Leg? reverse; IPEndPoint? destination; byte[] payload;
            lock (_sync)
            {
                if (leg.Closed || _closed) return;
                ExpirePending(leg, System.Diagnostics.Stopwatch.GetTimestamp());
                reverse = Reverse(leg); destination = Destination(reverse);
                if (destination is null || leg.Pending.Count == 0) { leg.Draining = false; return; }
                payload = leg.Pending.Dequeue().Payload; leg.PendingBytes -= payload.Length;
            }
            await Forward(leg, reverse!, destination, payload);
        }
    }
    private async Task Forward(Leg leg, Leg reverse, IPEndPoint destination, byte[] payload)
    {
        try
        {
            await reverse.Socket.SendToAsync(payload, SocketFlags.None, destination, _stop.Token);
            lock (_sync) leg.Forwarded++;
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException or OperationCanceledException)
        { lock (_sync) leg.Dropped++; }
    }
    private async Task ReadLoop(Leg leg)
    {
        byte[] buffer = new byte[65536];
        EndPoint any = new IPEndPoint(IPAddress.Any, 0);
        while (!_stop.IsCancellationRequested)
        {
            SocketReceiveFromResult received;
            try { received = await leg.Socket.ReceiveFromAsync(buffer, SocketFlags.None, any, _stop.Token); }
            catch (OperationCanceledException) { return; }
            catch (ObjectDisposedException) { return; }
            catch (SocketException) { lock (_sync) if (leg.Closed) return; try { await Task.Delay(50, _stop.Token); } catch (OperationCanceledException) { return; } continue; }
            var source = (IPEndPoint)received.RemoteEndPoint;
            Leg? reverse; IPEndPoint? destination;
            lock (_sync)
            {
                if (leg.Closed || _closed) return;
                if (_requireSameSource && leg.Owner.Address is { } owned && !source.Address.Equals(owned))
                {
                    leg.Rejected++;
                    if (!leg.RejectedLogged) { leg.RejectedLogged = true; _log.LogWarning("PartyUdpSourceRejected Party={Room} Owner={Owner} Peer={Peer} Source={Source}", leg.Room, leg.Owner.Actor, leg.Peer.Actor, source); }
                    continue;
                }
                long now = System.Diagnostics.Stopwatch.GetTimestamp();
                leg.Tokens = Math.Min(4000, leg.Tokens + System.Diagnostics.Stopwatch.GetElapsedTime(leg.Refilled, now).TotalSeconds * 8000);
                leg.Refilled = now;
                if (leg.Tokens < 1) { leg.Dropped++; continue; }
                leg.Tokens--;
                if (received.ReceivedBytes == 0) continue;
                // 忽略 26 字节自定义注册包（客户端桥使用）；原生客户端只发 NoPack 数据。
                if (received.ReceivedBytes == 26 && buffer.AsSpan(0, 8).SequenceEqual("DNF-P2P1"u8)) continue;
                byte[] payload = buffer.AsSpan(0, received.ReceivedBytes).ToArray();
                if (leg.Learned is not null && !leg.Learned.Equals(source))
                {
                    if (!leg.PortChangeLogged) { leg.PortChangeLogged = true; _log.LogInformation("PartyUdpSourcePortChanged Party={Room} Owner={Owner} Peer={Peer} NewPort={Port}", leg.Room, leg.Owner.Actor, leg.Peer.Actor, source.Port); }
                }
                leg.Learned = source; leg.LearnedFromTraffic = true;
                DrainTo(leg);
                reverse = Reverse(leg); destination = Destination(reverse);
                if (destination is null || leg.Draining || leg.Pending.Count != 0)
                {
                    ExpirePending(leg, now);
                    if (reverse is null || leg.Pending.Count >= PendingPacketLimit || payload.Length > PendingByteLimit - leg.PendingBytes) leg.Dropped++;
                    else { leg.Pending.Enqueue((payload, now)); leg.PendingBytes += payload.Length; }
                    if (destination is not null) DrainTo(reverse!);
                    continue;
                }
            }
            await Forward(leg, reverse!, destination, received.ReceivedBytes == 0 ? [] : buffer[..received.ReceivedBytes]);
        }
    }

    public void Dispose()
    {
        Task[] running;
        lock (_sync)
        {
            if (_closed) return;
            _closed = true; _stop.Cancel();
            foreach (var row in _legs.ToArray()) Close(row.Key, row.Value);
            running = _workers.ToArray();
        }
        try { Task.WhenAll(running).Wait(TimeSpan.FromSeconds(3)); } catch { }
        _stop.Dispose();
    }
}

/// <summary>最近 120 秒内由真实 UDP 源观察到的端点；客户端自报 IP/端口不直接采信。</summary>
public sealed class UdpProbeObservations
{
    private readonly Func<long> _now;
    private readonly object _gate = new();
    private readonly Dictionary<IPEndPoint, long> _seen = [];
    private long _nextPrune;
    public const long LifetimeMilliseconds = 120000;
    public UdpProbeObservations(Func<long>? clock = null) => _now = clock ?? (() => Environment.TickCount64);

    public bool Observe(IPEndPoint endpoint, bool heartbeat = false)
    {
        if (endpoint.Address.AddressFamily != AddressFamily.InterNetwork || endpoint.Address.Equals(IPAddress.Any) || endpoint.Port < 1) return false;
        lock (_gate)
        {
            long time = _now();
            bool existing = _seen.TryGetValue(endpoint, out long previous) && time - previous <= LifetimeMilliseconds;
            if (heartbeat && !existing) { _seen.Remove(endpoint); return false; }
            if (!existing && _seen.Count >= 8192)
            {
                if (time >= _nextPrune)
                {
                    _nextPrune = time + 1000;
                    foreach (var old in _seen.Where(r => time - r.Value > LifetimeMilliseconds).Select(r => r.Key).ToArray()) _seen.Remove(old);
                }
                if (_seen.Count >= 8192) return false;
            }
            _seen[new IPEndPoint(endpoint.Address, endpoint.Port)] = time;
            return true;
        }
    }
    public bool TryGet(IPAddress address, ushort port, out IPEndPoint endpoint)
    {
        endpoint = new(address, port);
        lock (_gate)
        {
            if (!_seen.TryGetValue(endpoint, out long time)) return false;
            if (_now() - time <= LifetimeMilliseconds) return true;
            _seen.Remove(endpoint); return false;
        }
    }
}

/// <summary>
/// 100CN NoPack 探测端口：只接受单字节包，0=心跳，其它值回显调用方的真实
/// IPv4/端口（7 字节：[2, ip[3],ip[2],ip[1],ip[0], portLo, portHi]）。
/// </summary>
public sealed class LocalPartyUdpProbe : IDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly List<Socket> _sockets = [];
    private readonly List<Task> _workers = [];
    private readonly ILogger _log;
    private readonly UdpProbeObservations _observations;
    private readonly Func<IPAddress, bool>? _authorized;
    public int[] Ports { get; }

    public LocalPartyUdpProbe(IPAddress bind, int first, int second, ILogger log, UdpProbeObservations observations, Func<IPAddress, bool>? authorizedSource = null)
    {
        if (bind.AddressFamily != AddressFamily.InterNetwork || first is < 1 or > 65535 || second is < 1 or > 65535 || first == second)
            throw new ArgumentException("Invalid IPv4 party probe configuration");
        _log = log; _observations = observations; _authorized = authorizedSource;
        var ports = new List<int>();
        try
        {
            foreach (int port in new[] { first, second })
            {
                var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                socket.Bind(new IPEndPoint(bind, port));
                if (OperatingSystem.IsWindows()) try { socket.IOControl(unchecked((IOControlCode)0x9800000C), new byte[4], null); } catch { }
                _sockets.Add(socket); ports.Add(port);
            }
            Ports = ports.ToArray();
            foreach (var socket in _sockets) _workers.Add(Run(socket));
        }
        catch { Dispose(); throw; }
    }

    private async Task Run(Socket socket)
    {
        byte[] buffer = new byte[8];
        EndPoint any = new IPEndPoint(IPAddress.Any, 0);
        long window = Environment.TickCount64; int count = 0;
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                var received = await socket.ReceiveFromAsync(buffer, SocketFlags.None, any, _stop.Token);
                long now = Environment.TickCount64;
                if (now - window >= 1000) { window = now; count = 0; }
                if (received.ReceivedBytes != 1 || ++count > 2000) continue;
                var endpoint = (IPEndPoint)received.RemoteEndPoint;
                if (_authorized is not null && !_authorized(endpoint.Address)) continue;
                if (buffer[0] == 0) { _observations.Observe(endpoint, heartbeat: true); continue; }
                _observations.Observe(endpoint);
                await socket.SendToAsync(Response(endpoint), SocketFlags.None, endpoint, _stop.Token);
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { break; }
            catch (ObjectDisposedException) when (_stop.IsCancellationRequested) { break; }
            catch (SocketException e)
            {
                if (_stop.IsCancellationRequested) break;
                _log.LogDebug("PartyUdpProbeSocketError {Error}", e.SocketErrorCode);
                try { await Task.Delay(100, _stop.Token); } catch (OperationCanceledException) { break; }
            }
        }
    }

    public static byte[] Response(IPEndPoint endpoint)
    {
        var ip = endpoint.Address.GetAddressBytes();
        if (ip.Length != 4 || endpoint.Port < 1) throw new ArgumentException("IPv4 source required");
        byte[] reply = [2, ip[3], ip[2], ip[1], ip[0], 0, 0];
        BinaryPrimitives.WriteUInt16LittleEndian(reply.AsSpan(5), checked((ushort)endpoint.Port));
        return reply;
    }

    public void Dispose()
    {
        _stop.Cancel();
        foreach (var socket in _sockets) try { socket.Dispose(); } catch { }
        try { Task.WhenAll(_workers).Wait(TimeSpan.FromSeconds(2)); } catch { }
        _stop.Dispose();
    }
}
