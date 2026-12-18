using System.Buffers;
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using DfoServer.Game.Party;
using DfoServer.Infrastructure;

namespace DfoServer.Network.Relay;

// 组队UDP中转：按(scope,id)为每个队伍/决斗房间分配一个共用UDP端口。
// 所有成员的NOTI11都填服务器可达地址与该共用端口；成员发到该端口的数据报按“来源IP:来源端口”
// 识别发送者，再从同一端口转发给同队其他成员。所有人“发给队端口、从队端口收回”，
// 同一家用NAT下各成员的映射目标一致，不会因服务端换源端口被对端NAT丢弃。
// 关闭时整个服务不创建，调用侧原样使用客户端上报的端点。
internal sealed class PartyRelayService : IDisposable
{
    const int StatsIntervalSeconds = 60;
    const int MaxDatagramBytes = 65535;

    readonly ServerLog log;
    readonly IPAddress? configuredPublicAddress;
    readonly RelayPort[] ports;
    readonly Dictionary<PartyRelayGroup, RelayGroupState> groups = [];
    readonly Dictionary<ushort, IPAddress> peers = [];
    readonly CancellationTokenSource stop = new();
    readonly Timer statsTimer;
    readonly object gate = new();
    readonly TimeProvider time;
    readonly TimeSpan rebindTimeout;
    long useSequence;
    long exhaustedCount;
    long unassignedDrops;
    int disposed;

    public int BasePort { get; }
    public int PoolSize { get; }
    public int BoundPorts => ports.Length;
    // 单人队伍没有对端，保持客户端上报端点，不占用中转端口。
    public static bool ShouldRelay(int endpointCount) => endpointCount > 1;
    public string Describe => $"UDP {BasePort}-{BasePort + PoolSize - 1} bound={BoundPorts}/{PoolSize}" +
        (configuredPublicAddress is null ? "" : " public=" + configuredPublicAddress);

    internal static PartyRelayService? Start(ServerOptions options, ServerLog log, IPAddress? bindAddress = null,
        TimeProvider? time = null)
    {
        if (!options.PartyRelayEnabled)
        {
            log.Write("party_relay_bound", new
            {
                State = "disabled", Reason = "configuration",
                options.PartyRelayBasePort, options.PartyRelayPoolSize
            });
            return null;
        }
        var service = new PartyRelayService(options, log, bindAddress ?? IPAddress.Any, time ?? TimeProvider.System);
        if (service.BoundPorts != 0) return service;
        service.Dispose();
        return null;
    }

    PartyRelayService(ServerOptions options, ServerLog log, IPAddress bindAddress, TimeProvider time)
    {
        this.log = log;
        this.time = time;
        BasePort = options.PartyRelayBasePort;
        PoolSize = options.PartyRelayPoolSize;
        rebindTimeout = TimeSpan.FromSeconds(options.PartyRelayRebindTimeoutSeconds);
        configuredPublicAddress = ConfiguredPublicAddress(options);
        // 公网地址若确为本机地址，就把中转收发绑定到它，保证转发的源IP等于NOTI11通告地址；
        // NAT/端口映射部署中该地址不在本机，绑定失败后仍监听 Any，由系统选择出口地址。
        IPAddress effectiveBind = ResolveBindAddress(bindAddress, configuredPublicAddress);
        var bound = new List<RelayPort>(PoolSize);
        var failures = new List<object>();
        for (int index = 0; index < PoolSize; index++)
        {
            int number = BasePort + index;
            Socket? socket = null;
            try
            {
                socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                socket.ReceiveBufferSize = 1 << 20;
                socket.SendBufferSize = 1 << 20;
                socket.Bind(new IPEndPoint(effectiveBind, number));
                bound.Add(new RelayPort(number, socket));
            }
            catch (SocketException error)
            {
                socket?.Dispose();
                failures.Add(new { Port = number, Reason = error.SocketErrorCode.ToString() });
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or ObjectDisposedException)
            {
                socket?.Dispose();
                failures.Add(new { Port = number, Reason = error.GetType().Name });
            }
        }
        ports = [.. bound];
        log.Write("party_relay_bound", new
        {
            State = ports.Length == 0 ? "unavailable" : failures.Count == 0 ? "bound" : "partial",
            BasePort, PoolSize, Bound = ports.Length, Address = effectiveBind.ToString(),
            PublicAddress = configuredPublicAddress?.ToString(), Failures = failures.ToArray()
        });
        // 绑定失败时保留空池：调用侧拿到的不是null但不会分配，避免启动直接失败。
        if (ports.Length == 0)
        {
            statsTimer = new Timer(_ => { }, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            return;
        }
        foreach (var port in ports) _ = Task.Run(() => ReceiveAsync(port));
        statsTimer = new Timer(_ => FlushStats(), null, TimeSpan.FromSeconds(StatsIntervalSeconds), TimeSpan.FromSeconds(StatsIntervalSeconds));
    }

    static IPAddress? ConfiguredPublicAddress(ServerOptions options)
    {
        if (!string.IsNullOrWhiteSpace(options.PublicAddress) && IPAddress.TryParse(options.PublicAddress, out var configured) &&
            configured.AddressFamily == AddressFamily.InterNetwork) return configured;
        // 未配置公网地址时沿用既有服务端通告地址；connection 模式由每条连接的实际本地地址补足。
        if (options.AdvertisedAddress != "connection" && IPAddress.TryParse(options.AdvertisedAddress, out var advertised) &&
            advertised.AddressFamily == AddressFamily.InterNetwork) return advertised;
        return null;
    }

    static IPAddress ResolveBindAddress(IPAddress requested, IPAddress? publicAddress)
    {
        if (requested.AddressFamily != AddressFamily.InterNetwork || !requested.Equals(IPAddress.Any) || publicAddress is null)
            return requested;
        Socket? probe = null;
        try
        {
            probe = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            probe.Bind(new IPEndPoint(publicAddress, 0));
            return publicAddress;
        }
        catch (SocketException)
        {
            return requested;
        }
        finally
        {
            probe?.Dispose();
        }
    }

    // 记录角色的TCP公网来源；UDP来源必须与它一致，避免任意主机向队端口注包后转发给队友。
    public void Observe(ushort actor, IPAddress peer)
    {
        if (actor == 0 || Normalize(peer) is not { } address) return;
        lock (gate)
        {
            if (Volatile.Read(ref disposed) != 0) return;
            peers[actor] = address;
            foreach (var state in groups.Values)
            {
                if (!state.Members.TryGetValue(actor, out var member) || Equals(member.PeerAddress, address)) continue;
                // 重连或换网后旧UDP来源失效，等下一次数据报重新学习。
                member.PeerAddress = address;
                member.Source = null;
            }
        }
    }

    // 把每行的OuterAddress/Port替换为服务器中转地址与该队共用的中转端口；
    // InnerAddress、Nat、Mtu保持客户端上报值。
    // 未启用、未绑定或没有可用服务器地址时返回原数组，不改变现有NOTI11填充。
    public PartyEndpointRow[] Rewrite(PartyRelayGroup group, PartyEndpointRow[] rows, IPAddress? connectionAddress)
    {
        if (rows.Length == 0 || Volatile.Read(ref disposed) != 0) return rows;
        // 只有Actor安装行而没有实际端点时不占端口，避免空队伍长期占用端口池。
        if (rows.All(row => row.Endpoint is null)) return rows;
        if (Normalize(configuredPublicAddress ?? connectionAddress) is not { } serverAddress) return rows;
        uint raw = Raw(serverAddress);
        List<RelayAllocationEvent> allocations = [];
        lock (gate)
        {
            if (!groups.TryGetValue(group, out var state))
            {
                state = new RelayGroupState(group);
                groups.Add(group, state);
            }
            if (EnsurePortLocked(state, serverAddress, allocations) is not { } port) return rows;
            state.LastUsed = ++useSequence;
            for (int index = 0; index < rows.Length; index++)
            {
                var row = rows[index];
                if (row.Endpoint is not { } endpoint) continue;
                EnsureMemberLocked(state, row.Actor, endpoint.Port);
                // 端口在ushort范围内，由ServerOptions校验端口池上限。
                rows[index] = row with
                {
                    Endpoint = endpoint with { OuterAddress = raw, Port = checked((ushort)port.Number) }
                };
            }
        }
        foreach (var allocation in allocations)
        {
            // LRU 抢占活跃队伍不是正常缩容：必须留下可检索的 exhausted 事件，避免端口耗尽被静默吞掉。
            if (allocation.State == "reclaimed")
                log.Write("party_relay_exhausted", new
                {
                    Group = allocation.Group.ToString(), ReclaimedGroup = allocation.ReclaimedGroup?.ToString(),
                    Port = allocation.Port, PoolSize, BoundPorts, ActiveGroups = allocation.ActiveGroups
                });
            LogAllocation(allocation);
        }
        return rows;
    }

    // 成员离队/队伍解散时归还；队内仍有成员时保留共用端口。未分配过端口时为空操作。
    public void Release(PartyRelayGroup group, IReadOnlyList<ushort> actors)
    {
        if (actors.Count == 0) return;
        lock (gate)
        {
            if (!groups.TryGetValue(group, out var state)) return;
            foreach (ushort actor in actors) state.Members.Remove(actor);
            if (state.Members.Count == 0) ReleaseGroupLocked(state);
        }
    }

    public void Release(PartyRelayGroup group, ushort actor) => Release(group, [actor]);

    // 队伍首次构包时分配一个共用端口；端口耗尽时回收最久未使用的整队端口。
    RelayPort? EnsurePortLocked(RelayGroupState state, IPAddress serverAddress, List<RelayAllocationEvent> events)
    {
        if (state.Port is { } current) return current;
        RelayPort? port = null;
        foreach (var candidate in ports)
        {
            if (candidate.Owner is not null) continue;
            port = candidate;
            break;
        }
        if (port is null)
        {
            RelayGroupState? victim = null;
            int activeGroups = 0;
            foreach (var candidate in groups.Values)
            {
                if (candidate.Port is not null) activeGroups++;
                if (candidate.Port is null || ReferenceEquals(candidate, state)) continue;
                if (victim is null || candidate.LastUsed < victim.LastUsed) victim = candidate;
            }
            if (victim?.Port is { } reclaimedPort)
            {
                exhaustedCount++;
                events.Add(new("reclaimed", state.Group, reclaimedPort.Number, serverAddress.ToString(), victim.Group, activeGroups));
                ReleaseGroupLocked(victim);
                port = reclaimedPort;
            }
        }
        if (port is null) return null;
        port.Owner = state;
        state.Port = port;
        events.Add(new("allocated", state.Group, port.Number, serverAddress.ToString(), null));
        return port;
    }

    RelayMember EnsureMemberLocked(RelayGroupState state, ushort actor, ushort reportedPort)
    {
        if (state.Members.TryGetValue(actor, out var member))
        {
            member.ReportedPort = reportedPort;
            if (member.PeerAddress is null && peers.TryGetValue(actor, out var peer)) member.PeerAddress = peer;
            return member;
        }
        member = new RelayMember(actor, peers.GetValueOrDefault(actor), reportedPort, time.GetTimestamp());
        state.Members.Add(actor, member);
        return member;
    }

    void ReleaseGroupLocked(RelayGroupState state)
    {
        if (state.Port is { } port)
        {
            if (ReferenceEquals(port.Owner, state)) port.Owner = null;
            state.Port = null;
        }
        state.Members.Clear();
        groups.Remove(state.Group);
    }

    async Task ReceiveAsync(RelayPort port)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(MaxDatagramBytes);
        EndPoint remote = new IPEndPoint(IPAddress.Any, 0);
        try
        {
            while (!stop.IsCancellationRequested)
            {
                SocketReceiveFromResult received;
                try
                {
                    received = await port.Socket.ReceiveFromAsync(buffer.AsMemory(0, MaxDatagramBytes), SocketFlags.None, remote, stop.Token);
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (SocketException error) when (stop.IsCancellationRequested || error.SocketErrorCode is
                    SocketError.OperationAborted or SocketError.Interrupted or SocketError.ConnectionReset or SocketError.MessageSize)
                {
                    break;
                }
                catch (SocketException)
                {
                    // 非关闭原因的单次接收失败不能停掉整条端口；短暂退避后继续。
                    try { await Task.Delay(10, stop.Token); }
                    catch (OperationCanceledException) { break; }
                    continue;
                }
                if (received.ReceivedBytes <= 0 || received.RemoteEndPoint is not IPEndPoint source) continue;
                Handle(port, source, buffer.AsSpan(0, received.ReceivedBytes));
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    void Handle(RelayPort port, IPEndPoint source, ReadOnlySpan<byte> payload)
    {
        RelayGroupState state;
        RelayMember? sender;
        RelayBindOutcome outcome;
        IPEndPoint[] targets = [];
        RelayBindReject? rejection = null;
        Socket socket;
        int portNumber = port.Number;
        long now = time.GetTimestamp();
        lock (gate)
        {
            if (port.Owner is not { } owner)
            {
                Interlocked.Increment(ref unassignedDrops);
                return;
            }
            state = owner;
            socket = port.Socket;
            state.Datagrams++;
            state.LastUsed = ++useSequence;
            IPAddress? normalized = Normalize(source.Address);
            if (normalized is null)
            {
                state.Drops++;
                state.UnknownSource++;
                return;
            }
            var incoming = new IPEndPoint(normalized, source.Port);
            sender = ResolveSenderLocked(state, incoming, now, out outcome);
            if (sender is null)
            {
                state.Drops++;
                state.UnknownSource++;
                if (outcome.RejectReason is { } reason)
                {
                    state.BindRejects++;
                    rejection = new RelayBindReject(state.Group.ToString(), portNumber, incoming,
                        outcome.Actor, reason);
                }
            }
            else
            {
                sender.LastSeen = now;
                targets = [.. state.Members.Values
                    .Where(member => !ReferenceEquals(member, sender) && member.Source is not null)
                    .Select(member => member.Source!)
                    .Distinct()];
                if (targets.Length == 0) state.NoPeer++;
            }
        }
        if (rejection is { } rejected)
        {
            log.Write("party_relay_bind_reject", new
            {
                Group = rejected.Group, Port = rejected.Port,
                Address = rejected.Source.Address.ToString(), PeerPort = rejected.Source.Port,
                Actor = rejected.Actor, Reason = rejected.Reason
            });
        }
        if (sender is null) return;
        if (outcome.Rebind is { } info)
        {
            log.Write("party_relay_rebind", new
            {
                Group = state.Group.ToString(), Port = portNumber, Actor = info.Actor,
                OldAddress = info.Old.Address.ToString(), OldPort = info.Old.Port,
                NewAddress = info.New.Address.ToString(), NewPort = info.New.Port,
                IntervalSeconds = info.IntervalSeconds, Reason = info.Reason
            });
        }
        if (outcome.Kind != RelayBindKind.None)
        {
            log.Write("party_relay_peer", new
            {
                Group = state.Group.ToString(), Port = portNumber, Actor = sender.Actor,
                Address = source.Address.ToString(), PeerPort = source.Port,
                State = outcome.Kind switch
                {
                    RelayBindKind.AssignedUnlearned => "assigned-unlearned",
                    RelayBindKind.Rebound => "rebound",
                    _ => "learned"
                }
            });
        }
        if (targets.Length == 0) return;
        int sent = 0;
        foreach (var target in targets)
        {
            try
            {
                socket.SendTo(payload, SocketFlags.None, target);
                sent++;
            }
            catch (Exception error) when (error is SocketException or ObjectDisposedException)
            {
            }
        }
        lock (gate)
        {
            state.Forwarded += sent;
            int failed = targets.Length - sent;
            if (failed <= 0) return;
            state.Drops += failed;
            state.SendFailed += failed;
        }
    }

    // 来源归属规则按固定优先级执行，命中即固定，避免同一来源在两个成员之间来回抢：
    // 1) 已学习的(来源IP:来源端口)精确命中，直接归属原成员；
    // 2) 队内还有未学习成员时，陌生来源只分配给未学习者——先匹配上报PORT，再匹配自身TCP来源IP，
    //    最后取Actor最小者；只要存在未学习者，绝不改动任何已学习成员的映射；
    // 3) 全员已学习后才允许超时重绑，且必须恰好一人静默、旧来源确实无包、新端口未被队友占用。
    RelayMember? ResolveSenderLocked(RelayGroupState state, IPEndPoint source, long now,
        out RelayBindOutcome outcome)
    {
        outcome = default;
        foreach (var member in state.Members.Values)
            if (member.Source is { } known && known.Equals(source)) return member;

        List<RelayMember> unlearned = [.. state.Members.Values.Where(member => member.Source is null)];
        if (unlearned.Count != 0)
        {
            List<RelayMember> candidates =
                [.. unlearned.Where(member => SourceCanBelongTo(state, member, source.Address))];
            // 全队都还没有任何成员被 Observe（同 NAT/登录器刚组好队时常见）：此时无从校验来源，
            // 退化为“按 Actor 顺序分配给未学习者”，否则所有数据报都会被当成陌生来源丢光。
            if (candidates.Count == 0 && !state.Members.Values.Any(member => member.PeerAddress is not null))
                candidates = [.. unlearned];
            if (candidates.Count == 0)
            {
                outcome = new(RelayBindKind.None, "has-unlearned", 0, null);
                return null;
            }
            // 保留同NAT的明确端口信号；端口均被改写或多人同报一端口时，先匹配自身TCP来源，
            // 再退化到未观测成员借用队友IP，不能让小Actor抢走已知属于队友的来源。
            var matched = candidates.OrderByDescending(member => member.ReportedPort == source.Port)
                .ThenByDescending(member => member.PeerAddress?.Equals(source.Address) == true)
                .ThenBy(member => member.Actor).First();
            // 只剩一个未学习者时归属没有歧义；多人竞争时才标记为“分配给未学习者”。
            var kind = unlearned.Count == 1 ? RelayBindKind.Learned : RelayBindKind.AssignedUnlearned;
            BindSource(matched, source, now);
            outcome = new(kind, null, matched.Actor, null);
            return matched;
        }

        if (rebindTimeout <= TimeSpan.Zero)
        {
            outcome = new(RelayBindKind.None, "disabled", 0, null);
            return null;
        }
        // 恰好一名成员超过阈值未发包才有唯一候选；两名以上同时静默无法判断新来源属于谁。
        List<RelayMember> silent = [.. state.Members.Values.Where(member =>
            member.Source is not null && Elapsed(member.LastSeen, now) >= rebindTimeout)];
        if (silent.Count > 1)
        {
            outcome = new(RelayBindKind.None, "multiple-timeout", 0, null);
            return null;
        }
        if (silent.Count == 0)
        {
            outcome = new(RelayBindKind.None, "no-timeout", 0, null);
            return null;
        }
        var candidate = silent[0];
        if (!SourceCanBelongTo(state, candidate, source.Address))
        {
            outcome = new(RelayBindKind.None, "foreign-address", candidate.Actor, null);
            return null;
        }
        if (state.Members.Values.Any(member => !ReferenceEquals(member, candidate) &&
            member.Source is { } occupied && occupied.Port == source.Port))
        {
            outcome = new(RelayBindKind.None, "port-taken", candidate.Actor, null);
            return null;
        }
        // LastSeen只在该成员的数据报成功归属时刷新；超过阈值即证明旧来源在窗口内没有包。
        var previous = candidate.Source!;
        double interval = Elapsed(candidate.LastSeen, now).TotalSeconds;
        var rebind = new RelayRebindEvent(candidate.Actor, previous, source, Math.Round(interval, 3), "timeout");
        BindSource(candidate, source, now);
        state.SourceRebinds++;
        outcome = new(RelayBindKind.Rebound, null, candidate.Actor, rebind);
        return candidate;
    }

    // 未观测到TCP来源的成员，只有在该来源IP与队内某个已观测成员一致时才允许认领：
    // 同NAT下“一个成员Observe成功、另一个还没来得及Observe”可以补齐，又不会被任意主机注包。
    static bool SourceCanBelongTo(RelayGroupState state, RelayMember member, IPAddress address)
    {
        if (member.PeerAddress is { } peer) return peer.Equals(address);
        return state.Members.Values.Any(other =>
            other.PeerAddress is { } observed && observed.Equals(address));
    }

    TimeSpan Elapsed(long from, long to) => to > from ? time.GetElapsedTime(from, to) : TimeSpan.Zero;

    static void BindSource(RelayMember member, IPEndPoint source, long now)
    {
        member.Source = source;
        member.LastSeen = now;
    }

    internal void FlushStats()
    {
        if (Volatile.Read(ref disposed) != 0) return;
        List<object> forwarded = [];
        List<object> dropped = [];
        long unassigned;
        long exhausted;
        int poolUsed;
        long unlearnedTotal = 0;
        long bindRejectsTotal = 0;
        lock (gate)
        {
            unassigned = Interlocked.Exchange(ref unassignedDrops, 0);
            exhausted = exhaustedCount;
            exhaustedCount = 0;
            poolUsed = groups.Values.Count(state => state.Port is not null);
            foreach (var (group, state) in groups.ToArray())
            {
                // PeersLearned按“当前已学习成员数”输出，成员增减时不会被误读成映射全部丢失；
                // Unlearned是本周期该队尚未认出UDP来源的成员数。
                int learned = state.Members.Values.Count(member => member.Source is not null);
                int unlearned = state.Members.Count - learned;
                unlearnedTotal += unlearned;
                bindRejectsTotal += state.BindRejects;
                if (state.Datagrams != 0 || state.Forwarded != 0 || state.NoPeer != 0 || state.Drops != 0)
                {
                    forwarded.Add(new
                    {
                        Group = group.ToString(), Port = state.Port?.Number ?? 0, Members = state.Members.Count,
                        Unlearned = unlearned, PeersLearned = learned, state.Datagrams, state.Forwarded,
                        state.NoPeer, state.SourceRebinds, state.BindRejects
                    });
                    if (state.Drops != 0)
                        dropped.Add(new
                        {
                            Group = group.ToString(), Port = state.Port?.Number ?? 0, Dropped = state.Drops,
                            state.UnknownSource, state.SendFailed
                        });
                }
                state.Reset();
            }
        }
        // 每分钟固定输出池水位；ExhaustedCount 是本周期内 LRU 抢占活跃队伍的次数。
        log.Write("party_relay_stats", new
        {
            PoolUsed = poolUsed, PoolSize, BoundPorts, ExhaustedCount = exhausted,
            Unlearned = unlearnedTotal, BindRejects = bindRejectsTotal
        });
        foreach (var detail in forwarded) log.Write("party_relay_forward", detail);
        foreach (var detail in dropped) log.Write("party_relay_drop", detail);
        if (unassigned != 0)
            log.Write("party_relay_drop", new { Group = "unassigned", Dropped = unassigned, Reason = "unassigned-port" });
    }

    void LogAllocation(RelayAllocationEvent allocation) => log.Write("party_relay_alloc", new
    {
        State = allocation.State, Group = allocation.Group.ToString(), Port = allocation.Port,
        PublicAddress = allocation.PublicAddress, ReclaimedGroup = allocation.ReclaimedGroup?.ToString()
    });

    static IPAddress? Normalize(IPAddress? address)
    {
        if (address is null) return null;
        var value = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        return value.AddressFamily == AddressFamily.InterNetwork ? value : null;
    }

    static uint Raw(IPAddress address) => BinaryPrimitives.ReadUInt32LittleEndian(address.GetAddressBytes());

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        statsTimer.Dispose();
        try { stop.Cancel(); }
        catch (ObjectDisposedException) { }
        foreach (var port in ports)
        {
            try { port.Socket.Dispose(); }
            catch (ObjectDisposedException) { }
        }
    }

    sealed class RelayPort(int number, Socket socket)
    {
        public int Number { get; } = number;
        public Socket Socket { get; } = socket;
        // 仅在服务锁内读写。
        public RelayGroupState? Owner { get; set; }
    }

    sealed class RelayGroupState(PartyRelayGroup group)
    {
        public PartyRelayGroup Group { get; } = group;
        public RelayPort? Port { get; set; }
        public Dictionary<ushort, RelayMember> Members { get; } = [];
        public long LastUsed { get; set; }
        public long Datagrams, Forwarded, NoPeer, Drops, UnknownSource, SendFailed, BindRejects, SourceRebinds;

        public void Reset()
        {
            Datagrams = Forwarded = NoPeer = Drops = UnknownSource = SendFailed = BindRejects = SourceRebinds = 0;
        }
    }

    sealed class RelayMember(ushort actor, IPAddress? peerAddress, ushort reportedPort, long lastSeen)
    {
        public ushort Actor { get; } = actor;
        public IPAddress? PeerAddress { get; set; } = peerAddress;
        public ushort ReportedPort { get; set; } = reportedPort;
        public IPEndPoint? Source { get; set; }
        // 单调时间戳：每成功收到该成员的数据报就刷新，用于“恰好一名成员静默超时”的判定。
        public long LastSeen { get; set; } = lastSeen;
    }

    readonly record struct RelayAllocationEvent(string State, PartyRelayGroup Group, int Port,
        string? PublicAddress, PartyRelayGroup? ReclaimedGroup, int ActiveGroups = 0);

    readonly record struct RelayRebindEvent(ushort Actor, IPEndPoint Old, IPEndPoint New,
        double IntervalSeconds, string Reason);

    readonly record struct RelayBindReject(string Group, int Port, IPEndPoint Source, ushort Actor, string Reason);

    readonly record struct RelayBindOutcome(RelayBindKind Kind, string? RejectReason, ushort Actor,
        RelayRebindEvent? Rebind);

    enum RelayBindKind : byte
    {
        None,
        Learned,
        AssignedUnlearned,
        Rebound
    }
}
