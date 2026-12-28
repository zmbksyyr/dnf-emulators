using System.Net.Sockets;
using System.Text;

namespace Citris60.Server;

/// <summary>
/// 动态分配的 Citris 游戏频道监听端点描述（对应 C++ server_core.h ChannelEndpoint）。
/// </summary>
public readonly record struct ChannelEndpoint(byte Id, ushort Port);

/// <summary>
/// 多端口游戏服务器核心生命周期与线程调度引擎（1:1 对应 C++ server_core.{h,cpp}）。
/// 负责初始化静态目录与数据库、启动主入口/动态频道/HF2009/Citris2009/Bootstrap/GM 控制口、
/// NAT 探测、P2P TCP 中继、1 秒拍卖行到期维护线程以及优雅停机清理。
/// </summary>
public sealed class ServerCore : IDisposable
{
    private enum SocketRole
    {
        Session,
        Bootstrap,
        GmControl,
        DebugControl,
    }

    private sealed class ClientWorker
    {
        public Thread? Thread;
        public volatile bool Done;
    }

    // s331：「connection closed」每次断开都记，随探活连接量放大 → 60 秒一条聚合。
    private static long _lastCloseLogMs;
    private static int _closeLogSuppressed;

    private readonly GameServices _services;
    private readonly TcpServer _tcp = new();
    private readonly TcpServer _hf2009Tcp = new();
    private readonly TcpServer _citrisTcp = new();
    private readonly TcpServer _bootstrapTcp = new();
    private readonly TcpServer _gmControlTcp = new();
    private readonly TcpServer _debugControlTcp = new();
    private readonly RegisterServer _registerServer;
    private Thread? _debugControlAcceptThread;
    private readonly NatProbeServer _nat = new();
    private readonly List<TcpServer> _channelListeners = [];
    private readonly List<ChannelEndpoint> _endpoints = [];

    private Thread? _acceptThread;
    private Thread? _hf2009AcceptThread;
    private Thread? _citrisAcceptThread;
    private Thread? _bootstrapAcceptThread;
    private Thread? _gmControlAcceptThread;
    private Thread? _maintenanceThread;
    private readonly List<Thread> _channelAcceptThreads = [];

    private readonly object _lifecycleMutex = new();
    private readonly object _maintenanceMutex = new();
    private readonly object _clientMutex = new();
    private readonly HashSet<Socket> _clients = [];
    private List<ClientWorker> _clientThreads = [];

    private volatile bool _running;
    private int _connections;
    private int _disposed;

    public ServerCore(ServerConfig config)
    {
        _services = new GameServices(config);
        _registerServer = new RegisterServer(RegisterPlayerAccount);
    }

    private (long Id, string Error) RegisterPlayerAccount(string account, string password)
    {
        long id = _services.Characters.RegisterPlayerAccount(account, password, out string error);
        return (id, error);
    }

    public bool Running => _running;
    public ServerConfig Config => _services.Config;
    public GameServices Services => _services;
    public int PvfEntryCount => _services.Pvf?.Count ?? 0;
    public bool PvfOk => _services.Pvf?.Ok ?? false;
    public int ChannelScriptBytes => _services.ChannelScript.Length;
    public uint ConnectedClients => (uint)Math.Max(0, Volatile.Read(ref _connections));
    public IReadOnlyList<ChannelEndpoint> Endpoints => _endpoints;

    public static ServerCore StartServerFromConfig(ServerConfig config)
    {
        var core = new ServerCore(config);
        core.Start();
        return core;
    }

    public void Start()
    {
        lock (_lifecycleMutex)
        {
            if (_running)
                return;

            try
            {
                _services.Initialize();
                _services.BindMentorOnlineCheck(id => _services.Town.FindOnlineCharacter(id) is not null);

                ServerConfig config = _services.Config;
                string relayHost = string.IsNullOrEmpty(config.RelayHost)
                    ? config.AdvertisedHost
                    : config.RelayHost;

                if (string.IsNullOrEmpty(relayHost) ||
                    relayHost.Length >= 16 ||
                    !TcpServer.TryParseIpv4Literal(relayHost, out _))
                {
                    throw new InvalidOperationException("Citris relay requires an advertised IPv4 address");
                }

                _running = true;

                if (!_tcp.Start(config.Host, config.Port))
                {
                    _running = false;
                    return;
                }

                if (!_nat.Start(config.Host, config.NatPrimaryPort, config.NatSecondaryPort))
                {
                    StopLocked();
                    return;
                }
                _services.PublishNatPorts(_nat.Ports[0], _nat.Ports[1]);

                if (!_services.Relay.Start(config.Host, config.RelayTcpPort, config.RelayMaxClients))
                {
                    DnfLog.Err("relay", $"native relay startup failed port={config.RelayTcpPort}");
                    StopLocked();
                    return;
                }
                _services.PublishRelayPort(_services.Relay.Port);

                _endpoints.Clear();
                var ports = new List<ushort>();
                foreach (byte channelId in _services.Channels.ChannelIds)
                {
                    var listener = new TcpServer();
                    if (!listener.Start(config.Host, 0))
                    {
                        listener.Dispose();
                        StopLocked();
                        return;
                    }

                    ports.Add(listener.Port);
                    _endpoints.Add(new ChannelEndpoint(channelId, listener.Port));
                    DnfLog.Info("server", $"channel endpoint id={channelId} host={config.Host} port={listener.Port}");
                    _channelListeners.Add(listener);
                }
                _services.PublishChannelPorts(ports);

                if (config.Hf2009Port != 0 && !_hf2009Tcp.Start(config.Host, config.Hf2009Port))
                {
                    DnfLog.Err("server", $"HF2009 frontend listener failed host={config.Host} port={config.Hf2009Port}");
                    StopLocked();
                    return;
                }

                if (config.CitrisPort != 0 && !_citrisTcp.Start(config.Host, config.CitrisPort))
                {
                    DnfLog.Err("server", $"Citris frontend listener failed host={config.Host} port={config.CitrisPort}");
                    StopLocked();
                    return;
                }

                if (config.CitrisBootstrapPort != 0 && !_bootstrapTcp.Start(config.Host, config.CitrisBootstrapPort))
                {
                    DnfLog.Err("server", $"Citris bootstrap listener failed host={config.Host} port={config.CitrisBootstrapPort}");
                    StopLocked();
                    return;
                }

                if (config.GmControlPort != 0 && !_gmControlTcp.Start("127.0.0.1", config.GmControlPort))
                {
                    DnfLog.Err("server", $"GM control listener failed host=127.0.0.1 port={config.GmControlPort}");
                    StopLocked();
                    return;
                }

                if (config.RegisterPort != 0 && !_registerServer.Start(config.Host, config.RegisterPort))
                {
                    DnfLog.Err("register", $"player register listener failed host={config.Host} port={config.RegisterPort}");
                }

                if (config.DebugControlPort != 0 && !_debugControlTcp.Start("127.0.0.1", config.DebugControlPort))
                {
                    DnfLog.Err("server", $"A12 debug control listener failed host=127.0.0.1 port={config.DebugControlPort}");
                    StopLocked();
                    return;
                }

                IReadOnlyList<byte> channelIds = _services.Channels.ChannelIds;
                for (int i = 0; i < _channelListeners.Count; i++)
                {
                    TcpServer listener = _channelListeners[i];
                    byte channelId = channelIds[i];
                    var channelThread = new Thread(() => AcceptLoop(listener, channelId, FrontendProfile.CitrisCore, SocketRole.Session))
                    {
                        IsBackground = true,
                        Name = $"ChannelAccept-{channelId}",
                    };
                    _channelAcceptThreads.Add(channelThread);
                    channelThread.Start();
                }

                _acceptThread = new Thread(() => AcceptLoop(_tcp, 0, FrontendProfile.CitrisCore, SocketRole.Session))
                {
                    IsBackground = true,
                    Name = "MainAccept",
                };
                _acceptThread.Start();

                if (_hf2009Tcp.Running)
                {
                    DnfLog.Info("server", $"HF2009 frontend listening on {config.Host}:{_hf2009Tcp.Port}");
                    _hf2009AcceptThread = new Thread(() => AcceptLoop(_hf2009Tcp, 0, FrontendProfile.Hf2009, SocketRole.Session))
                    {
                        IsBackground = true,
                        Name = "Hf2009Accept",
                    };
                    _hf2009AcceptThread.Start();
                }

                if (_citrisTcp.Running)
                {
                    DnfLog.Info("server", $"Citris 2009 frontend listening on {config.Host}:{_citrisTcp.Port}");
                    _citrisAcceptThread = new Thread(() => AcceptLoop(_citrisTcp, 0, FrontendProfile.Citris2009, SocketRole.Session))
                    {
                        IsBackground = true,
                        Name = "Citris2009Accept",
                    };
                    _citrisAcceptThread.Start();
                }

                if (_bootstrapTcp.Running)
                {
                    DnfLog.Info("server", $"Citris bootstrap listening on {config.Host}:{_bootstrapTcp.Port}");
                    _bootstrapAcceptThread = new Thread(() => AcceptLoop(_bootstrapTcp, 0, FrontendProfile.Citris2009, SocketRole.Bootstrap))
                    {
                        IsBackground = true,
                        Name = "BootstrapAccept",
                    };
                    _bootstrapAcceptThread.Start();
                }

                if (_gmControlTcp.Running)
                {
                    DnfLog.Info("server", $"Citris GM control listening on 127.0.0.1:{_gmControlTcp.Port}");
                    _gmControlAcceptThread = new Thread(() => AcceptLoop(_gmControlTcp, 0, FrontendProfile.CitrisCore, SocketRole.GmControl))
                    {
                        IsBackground = true,
                        Name = "GmControlAccept",
                    };
                    _gmControlAcceptThread.Start();
                }

                if (_registerServer.Running)
                {
                    DnfLog.Info("register", $"player register listening on {config.Host}:{_registerServer.Port}");
                }

                if (_debugControlTcp.Running)
                {
                    DnfLog.Info("server", $"A12 debug control listening on 127.0.0.1:{_debugControlTcp.Port}");
                    _debugControlAcceptThread = new Thread(() => AcceptLoop(_debugControlTcp, 0, FrontendProfile.CitrisCore, SocketRole.DebugControl))
                    {
                        IsBackground = true,
                        Name = "A12DebugControlAccept",
                    };
                    _debugControlAcceptThread.Start();
                }

                _maintenanceThread = new Thread(MaintenanceLoop)
                {
                    IsBackground = true,
                    Name = "AuctionMaintenance",
                };
                _maintenanceThread.Start();
            }
            catch (Exception ex)
            {
                DnfLog.Err("server", $"startup failed: {ex.Message}");
                StopLocked();
            }
        }
    }

    public void Stop()
    {
        lock (_lifecycleMutex)
        {
            StopLocked();
        }
    }

    private void StopLocked()
    {
        if (!_running && _channelListeners.Count == 0 && !_tcp.Running &&
            !_hf2009Tcp.Running && !_citrisTcp.Running && !_bootstrapTcp.Running && !_gmControlTcp.Running)
        {
            _services.Characters.Close();
            return;
        }

        DnfLog.Info("server", $"stop begin listeners={_channelListeners.Count} clients={ConnectedClients}");
        _running = false;

        _nat.Stop();
        _services.Relay.Stop();

        lock (_maintenanceMutex)
        {
            Monitor.PulseAll(_maintenanceMutex);
        }
        JoinIfAlive(ref _maintenanceThread);

        _tcp.Stop();
        _hf2009Tcp.Stop();
        _citrisTcp.Stop();
        _bootstrapTcp.Stop();
        _gmControlTcp.Stop();
        _debugControlTcp.Stop();
        _registerServer.Stop();
        foreach (TcpServer listener in _channelListeners)
            listener.Stop();

        DnfLog.Info("server", "stop listeners closed; joining accept workers");
        JoinIfAlive(ref _acceptThread);
        JoinIfAlive(ref _hf2009AcceptThread);
        JoinIfAlive(ref _citrisAcceptThread);
        JoinIfAlive(ref _bootstrapAcceptThread);
        JoinIfAlive(ref _gmControlAcceptThread);
        JoinIfAlive(ref _debugControlAcceptThread);

        foreach (Thread thread in _channelAcceptThreads)
        {
            if (thread.IsAlive && Thread.CurrentThread != thread)
                thread.Join();
        }
        _channelAcceptThreads.Clear();
        _channelListeners.Clear();

        DnfLog.Info("server", "stop accept workers joined; interrupting clients");
        List<ClientWorker> clients;
        lock (_clientMutex)
        {
            foreach (Socket socket in _clients)
            {
                try
                {
                    socket.Shutdown(SocketShutdown.Both);
                }
                catch (SocketException ex)
                {
                    DnfLog.Warn("server", $"stop client shutdown failed error={(int)ex.SocketErrorCode}");
                }
                catch
                {
                    // 套接字可能已被对端关闭
                }
            }
            clients = _clientThreads;
            _clientThreads = [];
        }

        DnfLog.Info("server", $"stop joining {clients.Count} client workers");
        foreach (ClientWorker worker in clients)
        {
            if (worker.Thread is not null && worker.Thread.IsAlive && Thread.CurrentThread != worker.Thread)
                worker.Thread.Join();
        }

        _services.Characters.Close();
        DnfLog.Info("server", "server stopped");
    }

    private static void JoinIfAlive(ref Thread? thread)
    {
        Thread? target = Interlocked.Exchange(ref thread, null);
        if (target is not null && target.IsAlive && Thread.CurrentThread != target)
            target.Join();
    }

    private void MaintenanceLoop()
    {
        while (_running)
        {
            try
            {
                if (!_services.Characters.ExpireAuctions())
                    DnfLog.Warn("auction", "expiry transaction failed; retrying on next maintenance pass");
                if (!_services.Characters.ExpireMails())
                    DnfLog.Warn("mail", "mail expiry cleanup failed; retrying on next maintenance pass");
#if !VANILLA
                // s209：66 号活动「骑士源助力活动」引擎（开窗/播报/快照/开奖/发奖，1 秒一次）。
                _services.TickKnightDuel(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
#endif
            }
            catch (Exception ex)
            {
                DnfLog.Err("auction", $"expiry worker failed: {ex.Message}");
            }

            lock (_maintenanceMutex)
            {
                if (_running)
                    Monitor.Wait(_maintenanceMutex, TimeSpan.FromSeconds(1));
            }
        }
    }

    private void AcceptLoop(TcpServer listener, byte channelId, FrontendProfile profile, SocketRole role)
    {
        while (_running && listener.Running)
        {
            Socket? client = listener.Accept();
            if (client is null)
                break;

            lock (_clientMutex)
            {
                if (!_running)
                {
                    TcpServer.Close(client);
                    break;
                }

                for (int i = _clientThreads.Count - 1; i >= 0; i--)
                {
                    ClientWorker existing = _clientThreads[i];
                    if (existing.Done)
                    {
                        if (existing.Thread is not null && existing.Thread.IsAlive && Thread.CurrentThread != existing.Thread)
                            existing.Thread.Join();
                        _clientThreads.RemoveAt(i);
                    }
                }

                try
                {
                    _clients.Add(client);
                    var worker = new ClientWorker();
                    _clientThreads.Add(worker);
                    try
                    {
                        Socket capturedClient = client;
                        worker.Thread = new Thread(() =>
                        {
                            try
                            {
                                if (role == SocketRole.Bootstrap)
                                    BootstrapLoop(capturedClient);
                                else if (role == SocketRole.GmControl)
                                    GmControlLoop(capturedClient);
                                else if (role == SocketRole.DebugControl)
                                    DebugControlLoop(capturedClient);
                                else
                                    ClientLoop(capturedClient, channelId, profile);
                            }
                            finally
                            {
                                worker.Done = true;
                            }
                        })
                        {
                            IsBackground = true,
                            Name = $"ClientWorker-{role}-{channelId}",
                        };
                        worker.Thread.Start();
                    }
                    catch
                    {
                        _clientThreads.RemoveAt(_clientThreads.Count - 1);
                        throw;
                    }

                    if (role == SocketRole.Session)
                        Interlocked.Increment(ref _connections);
                }
                catch (Exception ex)
                {
                    _clients.Remove(client);
                    TcpServer.Close(client);
                    DnfLog.Err("server", $"could not create connection worker: {ex.Message}");
                }
            }
        }
    }

    private void ClientLoop(Socket client, byte channelId, FrontendProfile profile)
    {
        try
        {
            using var session = new ServerSession(_services, () => _running, client, channelId, profile);
            session.Run();
        }
        catch (Exception ex)
        {
            DnfLog.Err("server", $"connection failed: {ex.Message}");
        }

        lock (_clientMutex)
        {
            _clients.Remove(client);
            TcpServer.Close(client);
        }

        Interlocked.Decrement(ref _connections);
        long closeNow = Environment.TickCount64;
        long closeLast = Interlocked.Read(ref _lastCloseLogMs);
        if (closeNow - closeLast >= 60_000 &&
            Interlocked.CompareExchange(ref _lastCloseLogMs, closeNow, closeLast) == closeLast)
        {
            int closeSup = Interlocked.Exchange(ref _closeLogSuppressed, 0);
            DnfLog.Info("server", $"connection closed (+{closeSup} suppressed in 60s)");
        }
        else
        {
            Interlocked.Increment(ref _closeLogSuppressed);
        }
    }

    private void BootstrapLoop(Socket client)
    {
        DnfLog.Info("citris", "bootstrap control socket connected");
        Span<byte> sink = stackalloc byte[1024];

        while (_running)
        {
            int ready = TcpServer.PollReadable(client, 250_000);
            if (ready < 0 || !_running)
                break;
            if (ready == 0)
                continue;

            int got;
            try
            {
                got = client.Receive(sink, SocketFlags.None);
            }
            catch
            {
                break;
            }

            if (got <= 0)
                break;
        }

        lock (_clientMutex)
        {
            _clients.Remove(client);
            TcpServer.Close(client);
        }

        DnfLog.Info("citris", "bootstrap control socket closed");
    }

    /// <summary>对照原版 A12 127.0.0.1:7002：读一行命令，回表，关闭。</summary>
    private void DebugControlLoop(Socket client)
    {
        try
        {
            var line = new List<byte>(128);
            var buf = new byte[512];
            ulong deadline = (ulong)Environment.TickCount64 + 5000UL;
            while (_running && line.Count < 4096 && !line.Contains((byte)'\n') && (ulong)Environment.TickCount64 < deadline)
            {
                if (TcpServer.PollReadable(client, 200_000) <= 0) continue;
                int got = client.Receive(buf, SocketFlags.None);
                if (got <= 0) break;
                line.AddRange(buf.AsSpan(0, got).ToArray());
            }
            string cmd = Encoding.UTF8.GetString(line.ToArray()).Split('\n')[0].TrimEnd('\r');
            string reply = A12DebugControl.Handle(cmd, _services, _endpoints);
            TcpServer.SendAll(client, Encoding.UTF8.GetBytes(reply));
        }
        catch
        {
        }
        finally
        {
            TcpServer.Close(client);
        }
    }

    private void GmControlLoop(Socket client)
    {
        var lineBytes = new List<byte>(512);
        ulong deadline = (ulong)Environment.TickCount64 + 5000UL;
        Span<byte> chunk = stackalloc byte[512];

        while (_running && lineBytes.Count < 8192 && !lineBytes.Contains((byte)'\n'))
        {
            ulong now = (ulong)Environment.TickCount64;
            if (now >= deadline)
                break;

            ulong remainMs = deadline - now;
            int pollUs = (int)Math.Min((ulong)int.MaxValue, remainMs * 1000UL);
            int ready = TcpServer.PollReadable(client, pollUs);
            if (ready <= 0)
                break;

            int got;
            try
            {
                got = client.Receive(chunk, SocketFlags.None);
            }
            catch
            {
                break;
            }

            if (got <= 0)
                break;

            for (int i = 0; i < got; i++)
                lineBytes.Add(chunk[i]);
        }

        if (lineBytes.Count > 0)
        {
            int nl = lineBytes.IndexOf((byte)'\n');
            int len = nl < 0 ? lineBytes.Count : nl;
            string payload = Encoding.UTF8.GetString(lineBytes.ToArray(), 0, len);

            string reply;
            if (!TryHandleExtendedGmControl(payload, out reply))
            {
                if (!CitrisCompat.ParseGmControlJsonLine(payload, out GmControlRequest req, out string error))
                {
                    reply = CitrisCompat.BuildGmControlJsonReply(false, error);
                }
                else if (!_services.Town.QueueGmCommand(req.AccountId, req.CharacterId, req.Command))
                {
                    reply = CitrisCompat.BuildGmControlJsonReply(false, "所选角色当前没有在线会话，请先进入城镇");
                }
                else
                {
                    DnfLog.Info("gm", $"online GM command queued account={req.AccountId} character={req.CharacterId} cmd={req.Command}");
                    reply = CitrisCompat.BuildGmControlJsonReply(true);
                }
            }

            byte[] replyBytes = Encoding.UTF8.GetBytes(reply);
            TcpServer.SendAll(client, replyBytes);
        }

        lock (_clientMutex)
        {
            _clients.Remove(client);
            TcpServer.Close(client);
        }
    }

    private bool TryHandleExtendedGmControl(string payload, out string reply)
    {
        reply = string.Empty;
        if (string.IsNullOrWhiteSpace(payload) || !payload.Contains("\"op\"", StringComparison.Ordinal))
            return false;

        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(payload);
            var root = doc.RootElement;
            if (root.ValueKind != System.Text.Json.JsonValueKind.Object ||
                !root.TryGetProperty("op", out var opProp) ||
                opProp.ValueKind != System.Text.Json.JsonValueKind.String)
            {
                return false;
            }

            string op = opProp.GetString() ?? string.Empty;
            long accountId = root.TryGetProperty("account_id", out var accProp) && accProp.TryGetInt64(out long a) ? a : 0;

            if (op == "list")
            {
                var online = _services.Town.ListOnlinePlayers(accountId);
                var rows = new List<object>(online.Count);
                foreach (var (actorId, accId, charId) in online)
                {
                    bool gmEnabled = _services.Characters.GmEnabled(accId);
                    string name = $"角色#{charId}";
                    int level = 1;
                    foreach (CharacterRecord rec in _services.Characters.List(accId))
                    {
                        if (rec.CharacterId == charId)
                        {
                            name = rec.Name;
                            level = rec.Level;
                            break;
                        }
                    }
                    rows.Add(new
                    {
                        id = charId,
                        account_id = accId,
                        name,
                        level,
                        session_id = $"{accId}:{charId}:{actorId}",
                        authorized = true,
                        enabled = gmEnabled,
                    });
                }
                reply = System.Text.Json.JsonSerializer.Serialize(new { ok = true, characters = rows }) + "\n";
                return true;
            }

            if (op == "set_gm")
            {
                long charId = root.TryGetProperty("character_id", out var charProp) && charProp.TryGetInt64(out long c) ? c : 0;
                bool enabled = root.TryGetProperty("enabled", out var enProp) && enProp.ValueKind == System.Text.Json.JsonValueKind.True;
                var online = _services.Town.ListOnlinePlayers(accountId);
                if (accountId <= 0 || !online.Any(p => p.CharacterId == charId))
                {
                    reply = CitrisCompat.BuildGmControlJsonReply(false, "角色已退出或切换，请刷新在线角色");
                    return true;
                }
                if (!_services.Characters.SetGmEnabled(accountId, enabled))
                {
                    reply = CitrisCompat.BuildGmControlJsonReply(false, "更新账号 GM 状态失败");
                    return true;
                }
                DnfLog.Info("gm", $"online GM mode updated account={accountId} character={charId} enabled={(enabled ? 1 : 0)}");
                reply = System.Text.Json.JsonSerializer.Serialize(new { ok = true, applied = true, enabled }) + "\n";
                return true;
            }

            if (op == "sendnoti")
            {
                // 2026-12-17 phase8: 在线发送任意 ServerNotification（id + 十六进制包体），用于验证 222/232 惩罚锁通知假设。
                long charId = root.TryGetProperty("character_id", out var charProp) && charProp.TryGetInt64(out long c) ? c : 0;
                int notiId = root.TryGetProperty("id", out var idProp) && idProp.TryGetInt32(out int iv) ? iv : -1;
                string hex = root.TryGetProperty("hex", out var hexProp) && hexProp.ValueKind == System.Text.Json.JsonValueKind.String
                    ? (hexProp.GetString() ?? string.Empty) : string.Empty;
                byte[] body;
                try { body = Convert.FromHexString(hex.Replace(" ", string.Empty)); }
                catch { reply = CitrisCompat.BuildGmControlJsonReply(false, "invalid hex body"); return true; }
                if (notiId < 0 || notiId > 0xFFFF || body.Length > 4096)
                {
                    reply = CitrisCompat.BuildGmControlJsonReply(false, "invalid noti id or body length");
                    return true;
                }
                var targetConn = _services.Town.FindOnlineCharacter(charId);
                if (targetConn is null)
                {
                    reply = CitrisCompat.BuildGmControlJsonReply(false, "character not online");
                    return true;
                }
                var notiFrame = new WireFrame { Type = 0, ProtocolId = (ushort)notiId, Body = body };
                bool sentOk = _services.Town.Send(targetConn, notiFrame, charId);
                DnfLog.Info("gm", $"sendnoti id={notiId} bodyLen={body.Length} ok={(sentOk ? 1 : 0)} character={charId}");
                reply = CitrisCompat.BuildGmControlJsonReply(sentOk, sentOk ? string.Empty : "send failed");
                return true;
            }

            if (op == "quests")
            {
                // 2026-12-18 phase8: 只读诊断口 —— 返回角色等级/经验/任务进度 + 当前可接任务 id 列表（与 availableQuests() 同口径，eventEnabled=false）。
                long charId = root.TryGetProperty("character_id", out var qCharProp) && qCharProp.TryGetInt64(out long qc) ? qc : 0;
                CharacterRecord? rec = null;
                foreach (CharacterRecord r in _services.Characters.List(accountId))
                {
                    if (r.CharacterId == charId) { rec = r; break; }
                }
                if (rec is null)
                {
                    reply = CitrisCompat.BuildGmControlJsonReply(false, "character not found");
                    return true;
                }
                var completedSet = new HashSet<ushort>(_services.Characters.CompletedQuests(charId));
                var avail = new List<ushort>();
                foreach (var kv in _services.QuestCatalog)
                {
                    if (QuestRules.QuestAvailable(kv.Key, kv.Value, rec, completedSet, false))
                        avail.Add(kv.Key);
                }
                avail.Sort();
                var activeRows = new List<object>(rec.Quests.Count);
                foreach (CharacterQuest q in rec.Quests)
                    activeRows.Add(new { id = q.Id, progress = q.Progress });
                reply = System.Text.Json.JsonSerializer.Serialize(new
                {
                    ok = true,
                    character_id = charId,
                    level = rec.Level,
                    exp = rec.Exp,
                    gold = rec.Gold,
                    used_fatigue = rec.UsedFatigue,
                    max_fatigue = rec.MaxFatigue,
                    active = activeRows,
                    available = avail,
                    completed = completedSet.OrderBy(x => x).ToList(),
                }) + "\n";
                return true;
            }

#if !VANILLA
            if (op == "mod_state")
            {
                // 2026-12-25 s284b 客户端内辅（act8qol）轮询 WebGM「MOD 开关」状态。
                // 请求：{"op":"mod_state","key":"extreme_altar"}；响应：{ok,key,enabled}
                string modKey = "extreme_altar";
                if (root.TryGetProperty("key", out var keyEl) && keyEl.ValueKind == System.Text.Json.JsonValueKind.String)
                {
                    modKey = keyEl.GetString() ?? modKey;
                }
                bool modEnabled = ModSwitches.IsKnown(modKey) && _services.Characters.ReadModSwitch(modKey);
                reply = System.Text.Json.JsonSerializer.Serialize(new { ok = true, key = modKey, enabled = modEnabled }) + "\n";
                return true;
            }

            if (op == "mod_state_all")
            {
                // 2026-12-25 s298：内辅一次拿全 7 个 MOD 开关（act8qol modhide 扫描 7 个 key 用）。
                // 响应：{"ok":true,"extreme_altar":1|0,"goblin_kingdom":1|0,...}\n
                var sb = new System.Text.StringBuilder("{\"ok\":true");
                foreach (string k in ModSwitches.AllKeys)
                {
                    sb.Append(",\"").Append(k).Append("\":").Append(_services.Characters.ReadModSwitch(k) ? '1' : '0');
                }
                sb.Append("}\n");
                reply = sb.ToString();
                return true;
            }

            if (op == "abyss")
            {
                // 2026-12-20 phase12 深渊燃魂（OP·105度 内辅「深渊燃魂」页）控制口。
                //   sub=status             → 当前免门票/四档爆率/角色是否已解锁
                //   sub=set_free_ticket    → {enabled:true|false} 免门票全局开关
                //   sub=set_rates          → {rates:[普通,高级,神器,史诗]} 0.1% 单位，合计必须 1000
                //   sub=reset_rates        → 恢复 PVF 原表
                //   sub=global_on          → 排队 /gm questclear abyss：一键完成全部深渊任务 + 本角色永久解锁
                string sub = root.TryGetProperty("sub", out var subProp) && subProp.ValueKind == System.Text.Json.JsonValueKind.String
                    ? (subProp.GetString() ?? string.Empty) : string.Empty;
                long abyssCharId = root.TryGetProperty("character_id", out var abyssCharProp) && abyssCharProp.TryGetInt64(out long acId) ? acId : 0;
                AbyssSettings abyss = _services.Abyss;

                // 内辅（act8qol.dll）只知道启动参数的登录账号名：按 account_name 解析 account_id，再取该账号当前在线的唯一角色。
                if (accountId <= 0 && root.TryGetProperty("account_name", out var accNameProp) && accNameProp.ValueKind == System.Text.Json.JsonValueKind.String)
                {
                    string accName = accNameProp.GetString() ?? string.Empty;
                    if (accName.Length > 0)
                    {
                        long found = _services.Characters.FindAccountId(accName);
                        if (found > 0) accountId = found;
                    }
                }
                if (abyssCharId <= 0 && accountId > 0)
                {
                    var onlineRow = _services.Town.ListOnlinePlayers(accountId);
                    if (onlineRow.Count == 1) abyssCharId = onlineRow[0].CharacterId;
                }

                if (sub == "status")
                {
                    reply = System.Text.Json.JsonSerializer.Serialize(new
                    {
                        ok = true,
                        free_ticket = abyss.FreeTicket,
                        rates = abyss.EffectiveRates(),
                        rates_custom = abyss.Rates is not null,
                        default_rates = AbyssSettings.DefaultRates,
                        unlocked = abyssCharId > 0 && abyss.IsUnlocked(abyssCharId),
                        unlocked_count = abyss.UnlockedCharacters.Count,
                        hell_quests = abyss.HellQuestIds.Count,
                    }) + "\n";
                    return true;
                }

                if (sub == "set_free_ticket")
                {
                    bool on = root.TryGetProperty("enabled", out var abyssEnProp) && abyssEnProp.ValueKind == System.Text.Json.JsonValueKind.True;
                    abyss.SetFreeTicket(on);
                    DnfLog.Info("abyss", $"free ticket mode = {(on ? 1 : 0)} (character={abyssCharId})");
                    reply = System.Text.Json.JsonSerializer.Serialize(new { ok = true, free_ticket = abyss.FreeTicket }) + "\n";
                    return true;
                }

                if (sub == "set_rates")
                {
                    int[]? nr = null;
                    if (root.TryGetProperty("rates", out var abyssRatesProp) &&
                        abyssRatesProp.ValueKind == System.Text.Json.JsonValueKind.Array && abyssRatesProp.GetArrayLength() == 4)
                    {
                        nr = new int[4];
                        int idx = 0;
                        foreach (var el in abyssRatesProp.EnumerateArray())
                        {
                            if (el.ValueKind != System.Text.Json.JsonValueKind.Number || !el.TryGetInt32(out int v)) { nr = null; break; }
                            nr[idx++] = v;
                        }
                    }
                    if (nr is null || !abyss.SetRates(nr[0], nr[1], nr[2], nr[3]))
                    {
                        reply = CitrisCompat.BuildGmControlJsonReply(false, "四档爆率必须为非负数且合计 100.0%");
                        return true;
                    }
                    DnfLog.Info("abyss", $"rates overridden = {string.Join(",", nr)} (0.1% units, character={abyssCharId})");
                    reply = System.Text.Json.JsonSerializer.Serialize(new { ok = true, rates = abyss.EffectiveRates(), rates_custom = true }) + "\n";
                    return true;
                }

                if (sub == "reset_rates")
                {
                    abyss.ResetRates();
                    DnfLog.Info("abyss", $"rates reset to PVF default (character={abyssCharId})");
                    reply = System.Text.Json.JsonSerializer.Serialize(new { ok = true, rates = abyss.EffectiveRates(), rates_custom = false }) + "\n";
                    return true;
                }

                if (sub == "global_on")
                {
                    if (abyssCharId <= 0 || accountId <= 0)
                    {
                        reply = CitrisCompat.BuildGmControlJsonReply(false, "缺少 account_id / character_id");
                        return true;
                    }
                    if (abyss.IsUnlocked(abyssCharId))
                    {
                        reply = System.Text.Json.JsonSerializer.Serialize(new { ok = true, already = true, unlocked = true }) + "\n";
                        return true;
                    }
                    // 走在线会话的聊天通道执行 /gm questclear abyss（该指令对内辅放行，不要求账号 GM 权限）。
                    if (!_services.Town.QueueGmCommand(accountId, abyssCharId, "/gm questclear abyss"))
                    {
                        reply = CitrisCompat.BuildGmControlJsonReply(false, "角色当前不在线（需先进入游戏城镇）");
                        return true;
                    }
                    DnfLog.Info("abyss", $"global unlock queued account={accountId} character={abyssCharId}");
                    reply = System.Text.Json.JsonSerializer.Serialize(new { ok = true, queued = true }) + "\n";
                    return true;
                }

                reply = CitrisCompat.BuildGmControlJsonReply(false, "unknown abyss sub: " + sub);
                return true;
            }

            if (op == "qol")
            {
                // 2026-12-21 phase12 "OP·105度游戏管家"（内辅 act8qol.dll「内辅功能」页）控制口。
                //   sub=gate      → {ok, character_id, enabled}  该角色是否已由 GM 开启管家（~ 呼出门禁）
                //   sub=status    → 已应用到服务端的按角色运行参数
                //   sub=apply     → {settings:{score3s,auto_card,fast_room,fast_room_force,disjoint_grade,sell_grade,include_creature,adult}}
                //   sub=disjoint | sell | room(arg) | card(arg) → 排队内嵌指令 /gm qol <sub>（会话线程内执行）
                string sub = root.TryGetProperty("sub", out var qolSubProp) && qolSubProp.ValueKind == System.Text.Json.JsonValueKind.String
                    ? (qolSubProp.GetString() ?? string.Empty) : string.Empty;
                long qolCharId = root.TryGetProperty("character_id", out var qolCharProp) && qolCharProp.TryGetInt64(out long qcId) ? qcId : 0;
                if (accountId <= 0 && root.TryGetProperty("account_name", out var qolAccNameProp) && qolAccNameProp.ValueKind == System.Text.Json.JsonValueKind.String)
                {
                    string accName = qolAccNameProp.GetString() ?? string.Empty;
                    if (accName.Length > 0)
                    {
                        long found = _services.Characters.FindAccountId(accName);
                        if (found > 0) accountId = found;
                    }
                }
                if (qolCharId <= 0 && accountId > 0)
                {
                    var onlineRow = _services.Town.ListOnlinePlayers(accountId);
                    if (onlineRow.Count == 1) qolCharId = onlineRow[0].CharacterId;
                }
                QolSettings qol = _services.Qol;

                if (sub == "gate")
                {
                    bool guardOn = qol.IsGuardEnabled(qolCharId);
                    reply = System.Text.Json.JsonSerializer.Serialize(new { ok = true, character_id = qolCharId, enabled = guardOn }) + "\n";
                    return true;
                }

                // 2026-12-26 s302 内辅「隐藏副本」页入口（诺斯玛尔 暴戾搜捕团 101/102/103 等选图点不到的废案副本）：
                //   sub=enter_dungeon → {dungeon, difficulty(可省), mode(可省)}，排队 /gm qol dgn <id> <diff> <mode> 在会话线程里走 SELECT_DUNGEON；
                //   MOD 开关门禁仍由 Handle_SELECT_DUNGEON 统一拦截（grim_low 关闭 → 入图被拒）。
                if (sub == "enter_dungeon")
                {
                    if (Edition.Vanilla)
                    {
                        reply = CitrisCompat.BuildGmControlJsonReply(false, "当前版本不提供隐藏副本入口");
                        return true;
                    }
                    if (qolCharId <= 0) { reply = CitrisCompat.BuildGmControlJsonReply(false, "角色当前不在线（需先进入游戏）"); return true; }
                    int edDungeon = root.TryGetProperty("dungeon", out var edProp) && edProp.TryGetInt32(out int edv) ? edv : 0;
                    int edDiff = root.TryGetProperty("difficulty", out var edDiffProp) && edDiffProp.TryGetInt32(out int eddv) ? Math.Clamp(eddv, 0, 255) : 0;
                    int edMode = root.TryGetProperty("mode", out var edModeProp) && edModeProp.TryGetInt32(out int edmv) ? Math.Clamp(edmv, 0, 255) : 0;
                    if (edDungeon < 1 || edDungeon > 65535)
                    {
                        reply = CitrisCompat.BuildGmControlJsonReply(false, "缺少或非法的 dungeon");
                        return true;
                    }
                    bool edQueued = _services.Town.QueueGmCommand(accountId, qolCharId, $"/gm qol dgn {edDungeon} {edDiff} {edMode}");
                    DnfLog.Info("qol", $"enter_dungeon request character={qolCharId} dungeon={edDungeon} difficulty={edDiff} mode={edMode} queued={(edQueued ? 1 : 0)}");
                    reply = System.Text.Json.JsonSerializer.Serialize(new { ok = edQueued, character_id = qolCharId, dungeon = edDungeon, queued = edQueued }) + "\n";
                    return true;
                }

                // s331：内辅「决斗场」按钮 —— sub=pvp 排队 /gm qol pvp（QuickJoin + Ready，房主自动等对手开局）；
                //        sub=pvp_leave 排队 /gm qol pvpleave（离房回城）。复用 s282 已真机跑通的决斗场全链路。
                if (sub == "pvp" || sub == "pvp_leave")
                {
                    if (qolCharId <= 0) { reply = CitrisCompat.BuildGmControlJsonReply(false, "角色当前不在线（需先进入游戏）"); return true; }
                    string pvpCmd = sub == "pvp" ? "/gm qol pvp" : "/gm qol pvpleave";
                    bool pvpQueued = _services.Town.QueueGmCommand(accountId, qolCharId, pvpCmd);
                    DnfLog.Info("qol", $"pvp request sub={sub} character={qolCharId} queued={(pvpQueued ? 1 : 0)}");
                    reply = System.Text.Json.JsonSerializer.Serialize(new { ok = pvpQueued, character_id = qolCharId, queued = pvpQueued }) + "\n";
                    return true;
                }

                if (sub == "status")
                {
                    QolCharState st = qol.Get(qolCharId);
                    reply = System.Text.Json.JsonSerializer.Serialize(new
                    {
                        ok = true,
                        character_id = qolCharId,
                        guard = qol.IsGuardEnabled(qolCharId),
                        score3s = st.Score3s,
                        auto_card = st.AutoCard,
                        fast_room = st.FastRoom,
                        fast_room_force = st.FastRoomForce,
                        disjoint_grade = st.DisjointGrade,
                        sell_grade = st.SellGrade,
                        grade_mask = st.GradeMask,
                        disj_mask = st.DisjMask,      // s190：热键分解 独立品质框
                        sell_mask = st.SellMask,      // s190：热键出售 独立品质框
                        disj_lv_min = st.DisjLvMin, disj_lv_max = st.DisjLvMax,
                        sell_lv_min = st.SellLvMin, sell_lv_max = st.SellLvMax,
                        include_creature = st.IncludeCreature,
                        adult = st.Adult,
                        inf_weight = st.InfWeight,
                    }) + "\n";
                    return true;
                }

                if (sub == "set_guard")
                {
                    bool on = root.TryGetProperty("enabled", out var qgProp) && qgProp.ValueKind == System.Text.Json.JsonValueKind.True;
                    if (qolCharId <= 0) { reply = CitrisCompat.BuildGmControlJsonReply(false, "缺少 character_id"); return true; }
                    bool okSet = qol.SetGuard(qolCharId, on);
                    DnfLog.Info("qol", $"guard set character={qolCharId} enabled={(on ? 1 : 0)} ok={(okSet ? 1 : 0)}");
                    reply = System.Text.Json.JsonSerializer.Serialize(new { ok = okSet, character_id = qolCharId, enabled = qol.IsGuardEnabled(qolCharId) }) + "\n";
                    return true;
                }

                if (sub == "apply")
                {
                    if (qolCharId <= 0) { reply = CitrisCompat.BuildGmControlJsonReply(false, "角色当前不在线（需先进入游戏）"); return true; }
                    var st = qol.Get(qolCharId);
                    if (root.TryGetProperty("settings", out var stProp) && stProp.ValueKind == System.Text.Json.JsonValueKind.Object)
                    {
                        bool JBool(string name, bool def) => stProp.TryGetProperty(name, out var p) && (p.ValueKind == System.Text.Json.JsonValueKind.True || p.ValueKind == System.Text.Json.JsonValueKind.False) ? p.GetBoolean() : def;
                        int JInt(string name, int def) => stProp.TryGetProperty(name, out var p) && p.ValueKind == System.Text.Json.JsonValueKind.Number && p.TryGetInt32(out int v) ? v : def;
                        st.Score3s = JBool("score3s", st.Score3s);
                        st.AutoCard = Math.Clamp(JInt("auto_card", st.AutoCard), 0, 4);
                        st.FastRoom = Math.Clamp(JInt("fast_room", st.FastRoom), 0, 2);
                        st.FastRoomForce = JBool("fast_room_force", st.FastRoomForce);
                        st.DisjointGrade = Math.Clamp(JInt("disjoint_grade", st.DisjointGrade), 0, 4);
                        st.SellGrade = Math.Clamp(JInt("sell_grade", st.SellGrade), 0, 4);
                        bool hasGradeMask = stProp.TryGetProperty("grade_mask", out _);
                        st.GradeMask = Math.Clamp(JInt("grade_mask", st.GradeMask), 0, 63);   // s186 快捷行囊：热键分解/出售 品质清单位图（旧字段，保留兼容）
                        // s190 快捷行囊：热键分解 / 热键出售 分开独立品质框 + 各自等级范围（0=留空 → 默认 1 / 60）
                        if (stProp.TryGetProperty("disj_mask", out _)) st.DisjMask = Math.Clamp(JInt("disj_mask", st.DisjMask), 0, 63);
                        else if (hasGradeMask) st.DisjMask = st.GradeMask;   // 旧版内辅只传 grade_mask → 两边同为旧清单
                        if (stProp.TryGetProperty("sell_mask", out _)) st.SellMask = Math.Clamp(JInt("sell_mask", st.SellMask), 0, 63);
                        else if (hasGradeMask) st.SellMask = st.GradeMask;
                        st.DisjLvMin = Math.Clamp(JInt("disj_lv_min", st.DisjLvMin), 0, 60);
                        st.DisjLvMax = Math.Clamp(JInt("disj_lv_max", st.DisjLvMax), 0, 60);
                        st.SellLvMin = Math.Clamp(JInt("sell_lv_min", st.SellLvMin), 0, 60);
                        st.SellLvMax = Math.Clamp(JInt("sell_lv_max", st.SellLvMax), 0, 60);
                        st.IncludeCreature = JBool("include_creature", st.IncludeCreature);
                        st.Adult = JBool("adult", st.Adult);
                        st.InfWeight = JBool("inf_weight", st.InfWeight);
                    }
                    bool prevInfWeight = qol.Get(qolCharId).InfWeight;
                    qol.Apply(qolCharId, st);
                    // 无限负重是属性块字段（偏移 58），变化时需立即 push 一次新属性给客户端（重开背包可见重量条变化）
                    if (prevInfWeight != st.InfWeight && accountId > 0)
                        _services.Town.QueueGmCommand(accountId, qolCharId, "/gm qol godsync");
                    DnfLog.Info("qol", $"apply character={qolCharId} score3s={(st.Score3s ? 1 : 0)} card={st.AutoCard} room={st.FastRoom} force={(st.FastRoomForce ? 1 : 0)} disj_mask={st.DisjMask} sell_mask={st.SellMask} disj_lv={st.DisjLvMin}-{st.DisjLvMax} sell_lv={st.SellLvMin}-{st.SellLvMax} creature={(st.IncludeCreature ? 1 : 0)} infw={(st.InfWeight ? 1 : 0)}");
                    reply = System.Text.Json.JsonSerializer.Serialize(new { ok = true, applied = true, character_id = qolCharId }) + "\n";
                    return true;
                }

                // 2026-12-20 phase13 上帝模式：
                //   sub=god_status → 读该角色持久化的上帝模式状态 {immune, stats[30]}
                //   sub=god_apply  → {immune, stats[30]} 持久化到 runtime\qol_god.json 并排队 /gm qol godsync 立即下发新属性
                //   sub=god_probe  → 调试探针（内存态）：往 83 字节属性块指定偏移写值，可选 push=true 立即下发
                if (sub == "god_status")
                {
                    QolGodState gs = qol.GetGod(qolCharId);
                    int[] baseVals = new int[QolGodStats.Count];
                    if (qolCharId > 0 && accountId > 0)
                    {
                        var rec = _services.Characters.List(accountId).Find(c => c.CharacterId == qolCharId);
                        if (rec is not null) baseVals = QolGodStats.BasePanelValues(rec.Stats);
                    }
                    // s252：活动 67「天界的神力」开启期间内辅上帝模式属性锁定 —— 对面板下发全 0 + god_locked 标记，内辅自动禁用/清空并提示
                    bool godLocked = EventGodStatsRules.IsActive;
                    int[] godStatsOut = godLocked ? new int[QolGodStats.Count] : gs.Stats;
                    reply = System.Text.Json.JsonSerializer.Serialize(new
                    {
                        ok = true,
                        character_id = qolCharId,
                        immune = gs.Immune,
                        stats = godStatsOut,
                        @base = baseVals,
                        god_locked = godLocked,
                        god_has_saved = gs.HasAnyStat,
                    }) + "\n";
                    return true;
                }

                // 2026-12-23 s194 无限霸体药水（7748）：内辅进副本自动使用触发轮询
                //   sub=infarmor_poll → {ok, character_id, guard, immune, in_dungeon, seq, used, has_item}
                //   seq 每次进副本加载完成后 +1；used==seq 表示本进本已成功使用过无限霸体药水；has_item 背包主空间是否持有 7748
                if (sub == "infarmor_poll")
                {
                    QolGodState igs = qol.GetGod(qolCharId);
                    (int infSeq, int infUsed, bool infInDungeon) = qol.GetInfArmorRun(qolCharId);
                    bool hasPotion = false;
                    if (qolCharId > 0)
                    {
                        try
                        {
                            var inv = _services.Characters.ListItems(qolCharId);
                            for (int ii = 0; ii < inv.Count; ii++)
                            {
                                CharacterItem it = inv[ii];
                                if (it.Space == 0 && it.ItemKey == QolSettings.InfArmorPotionItemId && it.ItemCount > 0) { hasPotion = true; break; }
                            }
                        }
                        catch { }
                    }
                    reply = System.Text.Json.JsonSerializer.Serialize(new
                    {
                        ok = true,
                        character_id = qolCharId,
                        guard = qol.IsGuardEnabled(qolCharId),
                        immune = igs.Immune,
                        in_dungeon = infInDungeon,
                        seq = infSeq,
                        used = infUsed,
                        has_item = hasPotion,
                    }) + "\n";
                    return true;
                }

                if (sub == "god_apply")
                {
                    if (qolCharId <= 0) { reply = CitrisCompat.BuildGmControlJsonReply(false, "角色当前不在线（需先进入游戏）"); return true; }
                    QolGodState gs = qol.GetGod(qolCharId);
                    // s252：活动 67「天界的神力」开启期间内辅上帝模式锁定 —— 修改无法保存也不生效；残留属性清 0，确保活动期间管家属性不生效
                    if (EventGodStatsRules.IsActive)
                    {
                        bool hadResidual = gs.HasAnyStat;
                        if (hadResidual)
                        {
                            gs.Stats = new int[QolGodStats.Count];
                            qol.SetGod(qolCharId, gs);
                        }
                        DnfLog.Info("qol", $"god apply locked by event67 character={qolCharId} clearedResidual={(hadResidual ? 1 : 0)}");
                        reply = System.Text.Json.JsonSerializer.Serialize(new
                        {
                            ok = false,
                            locked = true,
                            character_id = qolCharId,
                            error = "活动67「天界的神力」开启中，管家上帝模式属性已锁定（修改无法保存也不生效，活动关闭后才可设置）",
                            immune = gs.Immune,
                            stats = gs.Stats,
                        }) + "\n";
                        return true;
                    }
                    if (root.TryGetProperty("immune", out var imProp) && (imProp.ValueKind == System.Text.Json.JsonValueKind.True || imProp.ValueKind == System.Text.Json.JsonValueKind.False))
                        gs.Immune = imProp.GetBoolean();
                    int[] baseVals = new int[QolGodStats.Count];
                    if (accountId > 0)
                    {
                        var rec = _services.Characters.List(accountId).Find(c => c.CharacterId == qolCharId);
                        if (rec is not null) baseVals = QolGodStats.BasePanelValues(rec.Stats);
                    }
                    if (root.TryGetProperty("stats", out var gstProp) && gstProp.ValueKind == System.Text.Json.JsonValueKind.Array)
                    {
                        int[] arr = new int[QolGodStats.Count];
                        int gi = 0;
                        foreach (var el in gstProp.EnumerateArray())
                        {
                            if (gi >= arr.Length) break;
                            arr[gi++] = el.ValueKind == System.Text.Json.JsonValueKind.Number && el.TryGetInt32(out int gv)
                                ? Math.Clamp(gv, -QolGodStats.MaxAbsValue, QolGodStats.MaxAbsValue) : 0;
                        }
                        // 阈值校验（服务端权威）：越界则整单拒绝并回传错误说明（内辅弹窗提示）
                        var errs = new List<string>();
                        for (int vi = 0; vi < arr.Length; vi++)
                        {
                            string? err = QolGodStats.Validate(vi, arr[vi], baseVals[vi]);
                            if (err is not null) errs.Add(err);
                        }
                        if (errs.Count > 0)
                        {
                            DnfLog.Info("qol", $"god apply rejected character={qolCharId} errors={errs.Count} first='{errs[0]}'");
                            reply = System.Text.Json.JsonSerializer.Serialize(new { ok = false, character_id = qolCharId, errors = errs }) + "\n";
                            return true;
                        }
                        gs.Stats = arr;
                    }
                    QolGodState saved = qol.SetGod(qolCharId, gs);
                    bool syncQueued = _services.Town.QueueGmCommand(accountId, qolCharId, "/gm qol godsync");
                    DnfLog.Info("qol", $"god apply character={qolCharId} immune={(saved.Immune ? 1 : 0)} stats=[{string.Join(",", saved.Stats)}] sync={(syncQueued ? 1 : 0)}");
                    reply = System.Text.Json.JsonSerializer.Serialize(new { ok = true, character_id = qolCharId, immune = saved.Immune, stats = saved.Stats, queued = syncQueued }) + "\n";
                    return true;
                }

                if (sub == "god_probe")
                {
                    var list = new List<QolProbeEntry>();
                    if (root.TryGetProperty("fields", out var fpProp) && fpProp.ValueKind == System.Text.Json.JsonValueKind.Array)
                    {
                        foreach (var el in fpProp.EnumerateArray())
                        {
                            if (el.ValueKind != System.Text.Json.JsonValueKind.Object) continue;
                            list.Add(new QolProbeEntry
                            {
                                Off = el.TryGetProperty("off", out var po) && po.TryGetInt32(out int pov) ? pov : -1,
                                Type = el.TryGetProperty("type", out var pt) && pt.ValueKind == System.Text.Json.JsonValueKind.String ? (pt.GetString() ?? "u16") : "u16",
                                Val = el.TryGetProperty("val", out var pv) && pv.TryGetInt32(out int pvv) ? pvv : 0,
                            });
                        }
                    }
                    qol.SetProbe(list);
                    bool probePush = root.TryGetProperty("push", out var pp) && pp.ValueKind == System.Text.Json.JsonValueKind.True;
                    if (probePush && accountId > 0 && qolCharId > 0)
                        _services.Town.QueueGmCommand(accountId, qolCharId, "/gm qol godsync");
                    DnfLog.Info("qol", $"god probe set count={list.Count} push={(probePush ? 1 : 0)}");
                    reply = System.Text.Json.JsonSerializer.Serialize(new { ok = true, count = list.Count }) + "\n";
                    return true;
                }

                // 2026-12-22 s161 巅峰模式（内辅第 7 页签，位于上帝模式旁）：
                //   sub=peak_status → 当前角色等级/职业/基础职业名/4 转职名/4 觉醒名/强化必成标记
                //   sub=peak_apply  → {level, job_switch, grow, awaken, quests[], enhance} 校验后排队 /gm qol peak ... 在会话线程执行
                if (sub == "peak_status")
                {
                    bool found = false;
                    int pkLevel = 0, pkJob = 0, pkGrow = 0, pkAwk = 0;
                    uint pkExp = 0;
                    string pkName = string.Empty;
                    CharacterRecord? pkRec = null;
                    if (qolCharId > 0 && accountId > 0)
                    {
                        var rec = _services.Characters.List(accountId).Find(c => c.CharacterId == qolCharId);
                        if (rec is not null)
                        {
                            found = true;
                            pkRec = rec;
                            pkLevel = rec.Level; pkJob = rec.Job; pkGrow = rec.GrowType; pkAwk = rec.AwakeningType; pkExp = rec.Exp; pkName = rec.Name;
                        }
                    }
                    // s187 模块6 副职业专职：当前副职业（1 附魔/2 炼金/3 分解/4 控偶，0 未专职）、熟练度等级、分解机等级
                    int pkExpertJob = 0, pkExpertLv = 0, pkExpertMl = 0;
                    if (pkRec is not null && pkRec.ExpertJob > 0)
                    {
                        pkExpertJob = pkRec.ExpertJob;
                        pkExpertMl = (int)pkRec.ExpertMachineLevel;
                        pkExpertLv = _services.ExpertProduction.TryGetValue(pkRec.ExpertJob, out ExpertProductionRules? pkExpRules) && pkExpRules is not null
                            ? (int)pkExpRules.LevelAt(pkRec.ExpertExperience) : 0;
                    }
                    QolPeakRules.CareerNames(_services.Pvf, _services.Config, pkJob, out string pkBase, out string[] pkGrowNames, out string[] pkAwkNames);
                    string pkClass = found ? QolPeakRules.CareerLine(_services.Pvf, _services.Config, pkJob, pkGrow, pkAwk) : string.Empty;
                    // s235 模块1 宠物等级：出战宠物（space3 slot19）等级 / 物种脚本 [max level] 上限 / 宠物名
                    bool pkPetHas = false;
                    int pkPetLevel = 0, pkPetMax = 0;
                    string pkPetName = string.Empty;
                    if (found && qolCharId > 0)
                    {
                        CharacterItem? pkPetItem = null;
                        foreach (CharacterItem pit in _services.Characters.ListItems(qolCharId))
                        {
                            if (pit.Space == 3 && pit.SlotIndex == 19 && pit.CreatureUid != 0) { pkPetItem = pit; break; }
                        }
                        if (pkPetItem is not null && _services.EquipmentList.TryGetValue(pkPetItem.ItemKey, out string? pkPetEqPath))
                        {
                            try
                            {
                                string pkPetEqText = _services.Pvf.ReadText("equipment/" + pkPetEqPath);
                                CreatureEquipmentRule pkPetEqRule = CreatureRules.ReadCreatureEquipment(pkPetEqText);
                                Dictionary<uint, string> pkSpeciesMap = PvfScriptHelpers.ParseItemList(_services.Pvf.ReadText("creature/creature.lst"));
                                if (pkSpeciesMap.TryGetValue(pkPetEqRule.Species, out string? pkSpPath))
                                {
                                    CreatureDefinition pkPetDef = CreatureRules.ReadCreatureDefinition(pkPetEqText, _services.Pvf.ReadText("creature/" + pkSpPath));
                                    if (pkPetDef.Valid && pkPetDef.MaximumLevel > 0)
                                    {
                                        pkPetHas = true;
                                        pkPetMax = (int)pkPetDef.MaximumLevel;
                                        var pkPetList = new List<CreatureRecord>();
                                        if (_services.Characters.ListCreatures(accountId, qolCharId, pkPetList))
                                        {
                                            foreach (CreatureRecord pcr in pkPetList)
                                            {
                                                if (pcr.Uid == pkPetItem.CreatureUid) { pkPetLevel = pcr.Level; break; }
                                            }
                                        }
                                        pkPetName = QolRareVoucherRules.ResolveItemName(_services.Pvf, pkPetEqPath, string.Empty);
                                    }
                                }
                            }
                            catch (Exception ex)
                            {
                                DnfLog.Warn("qol", $"peak_status pet read failed char={qolCharId}: {ex.GetBaseException().Message}");
                            }
                        }
                    }
                    // UnsafeRelaxedJsonEscaping：中文职业名直出 UTF-8（不转 \uXXXX），act8qol 面板按 UTF-8→GBK 直接显示
                    var pkJsonOpt = new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
                    // s234：活动 60 / 59 开启期间管家模块4 / 模块5 锁定 —— 对面板按「未启用（-1）」下发并带 locked 标记，内辅会自动取消勾选；DB 残留不动
                    bool pkEnhanceLocked = _services.IsEventActive(EventEnhanceRateRules.EventId);
                    bool pkComposeLocked = _services.IsEventActive(EventComposeRateRules.EventId);
                    int pkEnhancePct = qol.PeakEnhancePercent(qolCharId);
                    int pkComposePct = qol.PeakComposePercent(qolCharId);
                    reply = System.Text.Json.JsonSerializer.Serialize(new
                    {
                        ok = true,
                        character_id = qolCharId,
                        ready = found,
                        name = pkName,
                        level = pkLevel,
                        exp = pkExp,
                        job = pkJob,
                        grow = pkGrow,
                        awakening = pkAwk,
                        base_name = pkBase,
                        class_name = pkClass,
                        job_names = pkGrowNames,
                        awaken_names = pkAwkNames,
                        enhance_sure = !pkEnhanceLocked && pkEnhancePct >= 100,
                        compose_sure = !pkComposeLocked && pkComposePct >= 100,   // s185 模块5 合成必中（长期生效标记）
                        enhance_pct = pkEnhanceLocked ? -1 : pkEnhancePct,   // s226 模块4 强化成功率 %（-1=关闭，0=必败，100=必成；s234 活动60开启时固定 -1）
                        compose_pct = pkComposeLocked ? -1 : pkComposePct,   // s226 模块5 合成必中率 %（-1=关闭，0=不出稀有，100=必中；s234 活动59开启时固定 -1）
                        enhance_locked = pkEnhanceLocked,                    // s234 活动60「装备强化乐翻天」开启中 → 管家模块4 已锁定
                        compose_locked = pkComposeLocked,                    // s234 活动59「天空套的合同旅途」开启中 → 管家模块5 已锁定
                        enhance_free = !pkEnhanceLocked && qol.PeakEnhanceFree(qolCharId),   // s238 模块4 免金币免材料（活动60开启时锁定为 false）
                        compose_free = !pkComposeLocked && qol.PeakComposeFree(qolCharId),   // s238 模块5 免金币免材料（活动59开启时锁定为 false）
                        ej = pkExpertJob,                                  // s187 模块6 当前副职业
                        el = pkExpertLv,                                   // s187 模块6 当前熟练度等级（PVF 上限 7）
                        eml = pkExpertMl,                                  // s187 模块6 当前分解机等级（分解师 1–11）
                        pet_has = pkPetHas,                                // s235 模块1 是否穿戴出战宠物（space3 slot19）
                        pet_level = pkPetLevel,                            // s235 出战宠物当前等级
                        pet_max_level = pkPetMax,                          // s235 宠物物种 [max level] 上限（多数 50；amy/bobo 20）
                        pet_name = pkPetName,                              // s235 出战宠物名（PVF 中文名）
                    }, pkJsonOpt) + "\n";
                    return true;
                }

                if (sub == "peak_apply")
                {
                    if (qolCharId <= 0 || accountId <= 0)
                    {
                        reply = CitrisCompat.BuildGmControlJsonReply(false, "角色当前不在线（需先进入游戏）");
                        return true;
                    }
                    var tokens = new List<string>();
                    int pkTargetLevel = root.TryGetProperty("level", out var pkLvProp) && pkLvProp.TryGetInt32(out int pkLv) ? pkLv : 0;
                    if (pkTargetLevel != 0)
                    {
                        if (pkTargetLevel < QolPeakRules.MinLevel || pkTargetLevel > QolPeakRules.MaxLevel)
                        {
                            reply = System.Text.Json.JsonSerializer.Serialize(new { ok = false, error = "无效：目标等级必须在 1–60 之间" }) + "\n";
                            return true;
                        }
                        tokens.Add("lv=" + pkTargetLevel.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    }
                    // s235 模块1 宠物等级：pet_lv=目标等级（1..物种 [max level]；上限在会话线程按当前出战宠物物种再校验）
                    int pkPetLvTarget = root.TryGetProperty("pet_lv", out var pkPetLvProp) && pkPetLvProp.TryGetInt32(out int pkPetLv) ? pkPetLv : 0;
                    if (pkPetLvTarget != 0)
                    {
                        if (pkPetLvTarget < 1 || pkPetLvTarget > 60)
                        {
                            reply = System.Text.Json.JsonSerializer.Serialize(new { ok = false, error = "无效：宠物目标等级必须在 1–60 之间" }) + "\n";
                            return true;
                        }
                        tokens.Add("plv=" + pkPetLvTarget.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    }
                    bool pkJobSw = root.TryGetProperty("job_switch", out var pkJswProp) && pkJswProp.ValueKind == System.Text.Json.JsonValueKind.True;
                    if (pkJobSw)
                    {
                        int pkGrow = root.TryGetProperty("grow", out var pkGrowProp) && pkGrowProp.TryGetInt32(out int pkGv) ? Math.Clamp(pkGv, 0, 4) : 0;
                        int pkAwk = root.TryGetProperty("awaken", out var pkAwkProp) && pkAwkProp.TryGetInt32(out int pkAv) ? Math.Clamp(pkAv, 0, 1) : 0;
                        tokens.Add("jb=" + pkGrow.ToString(System.Globalization.CultureInfo.InvariantCulture));
                        if (pkAwk > 0) tokens.Add("aw=" + pkAwk.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    }
                    var pkModes = new List<string>();
                    if (root.TryGetProperty("quests", out var pkQProp) && pkQProp.ValueKind == System.Text.Json.JsonValueKind.Array)
                    {
                        foreach (var el in pkQProp.EnumerateArray())
                        {
                            if (el.ValueKind != System.Text.Json.JsonValueKind.String) continue;
                            string m = (el.GetString() ?? string.Empty).ToLowerInvariant();
                            if (QolPeakRules.IsQuestMode(m) && !pkModes.Contains(m)) pkModes.Add(m);
                        }
                        if (pkModes.Contains("all")) pkModes = ["all"];
                    }
                    if (pkModes.Count > 0) tokens.Add("qs=" + string.Join(",", pkModes));
                    if (root.TryGetProperty("enhance", out var pkEnhProp) && (pkEnhProp.ValueKind == System.Text.Json.JsonValueKind.True || pkEnhProp.ValueKind == System.Text.Json.JsonValueKind.False))
                        tokens.Add("en=" + (pkEnhProp.GetBoolean() ? "1" : "0"));
                    // s185 模块5 合成必中（长期生效标记，cm=1 开 / cm=0 关）
                    if (root.TryGetProperty("compose", out var pkCsProp) && (pkCsProp.ValueKind == System.Text.Json.JsonValueKind.True || pkCsProp.ValueKind == System.Text.Json.JsonValueKind.False))
                        tokens.Add("cm=" + (pkCsProp.GetBoolean() ? "1" : "0"));
                    // s226 模块4/5 刻度尺百分比：enhance_pct / compose_pct = -1 关闭（不干预，走原概率）；0..100 字面百分比（0=必定失败/不出稀有，100=必成/必中）
                    if (root.TryGetProperty("enhance_pct", out var pkEpProp) && pkEpProp.ValueKind == System.Text.Json.JsonValueKind.Number && pkEpProp.TryGetInt32(out int pkEp))
                    {
                        if (pkEp < -1 || pkEp > 100)
                        {
                            reply = System.Text.Json.JsonSerializer.Serialize(new { ok = false, error = "无效：强化成功率必须在 0–100 之间（-1=关闭）" }) + "\n";
                            return true;
                        }
                        tokens.Add("ep=" + pkEp.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    }
                    if (root.TryGetProperty("compose_pct", out var pkCpProp) && pkCpProp.ValueKind == System.Text.Json.JsonValueKind.Number && pkCpProp.TryGetInt32(out int pkCp))
                    {
                        if (pkCp < -1 || pkCp > 100)
                        {
                            reply = System.Text.Json.JsonSerializer.Serialize(new { ok = false, error = "无效：合成必中率必须在 0–100 之间（-1=关闭）" }) + "\n";
                            return true;
                        }
                        tokens.Add("cp=" + pkCp.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    }
                    // s238 模块4/5 免金币免材料：enhance_free / compose_free（bool）→ ef=1/0、cf=1/0
                    if (root.TryGetProperty("enhance_free", out var pkEfProp) && (pkEfProp.ValueKind == System.Text.Json.JsonValueKind.True || pkEfProp.ValueKind == System.Text.Json.JsonValueKind.False))
                        tokens.Add("ef=" + (pkEfProp.GetBoolean() ? "1" : "0"));
                    if (root.TryGetProperty("compose_free", out var pkCfProp) && (pkCfProp.ValueKind == System.Text.Json.JsonValueKind.True || pkCfProp.ValueKind == System.Text.Json.JsonValueKind.False))
                        tokens.Add("cf=" + (pkCfProp.GetBoolean() ? "1" : "0"));
                    // s187 模块6 副职业专职：ej=1..4（附魔/炼金/分解/控偶）+ el=1..11（分解师=分解机等级；其余=熟练度等级，超 PVF 上限按上限）
                    int pkEjProp2 = root.TryGetProperty("expert_job", out var pkEjVal) && pkEjVal.TryGetInt32(out int pkEjInt) ? pkEjInt : 0;
                    if (pkEjProp2 != 0)
                    {
                        int pkElInt = root.TryGetProperty("expert_lv", out var pkElVal) && pkElVal.TryGetInt32(out int pkElV) ? pkElV : 0;
                        if (pkEjProp2 < 1 || pkEjProp2 > 4)
                        {
                            reply = System.Text.Json.JsonSerializer.Serialize(new { ok = false, error = "无效：副职业编号必须在 1–4 之间" }) + "\n";
                            return true;
                        }
                        if (pkElInt < 1 || pkElInt > 11)
                        {
                            reply = System.Text.Json.JsonSerializer.Serialize(new { ok = false, error = "无效：副职业等级必须在 1–11 之间" }) + "\n";
                            return true;
                        }
                        tokens.Add("ej=" + pkEjProp2.ToString(System.Globalization.CultureInfo.InvariantCulture));
                        tokens.Add("el=" + pkElInt.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    }
                    if (tokens.Count == 0)
                    {
                        reply = CitrisCompat.BuildGmControlJsonReply(false, "未选择任何巅峰模式模块");
                        return true;
                    }
                    string pkCmd = "/gm qol peak " + string.Join(";", tokens);
                    bool pkQueued = _services.Town.QueueGmCommand(accountId, qolCharId, pkCmd);
                    DnfLog.Info("qol", $"queue '{pkCmd}' account={accountId} character={qolCharId} ok={(pkQueued ? 1 : 0)}");
                    reply = System.Text.Json.JsonSerializer.Serialize(new { ok = pkQueued, queued = pkQueued }) + "\n";
                    return true;
                }

                // 2026-12-22 s162 稀有装扮兑换券「自选兑换」（内辅弹出式窗口，不占页签）：
                //   sub=rare_peek   → {pending, have} 轻量轮询（内辅 1.2s 一次），pending=true 时内辅自动弹出兑换窗
                //   sub=rare_status → {pending, have, job, base_name, set_names, item_names, item_opts}
                //                     套装名用 ~ 分隔；条目名/条目属性串用 ; 分隔（条目顺序 = 套装0 部位0..7、套装1 部位0..7…）；每条属性用 ~ 分隔
                //   sub=rare_apply  → {idx, opt} 排队 /gm qol rare idx=N;opt=M（扣 1 张券 + 发放 Durability=opt 的装扮）
                //   sub=rare_cancel → 取消待选（不扣券）
                if (sub == "rare_peek" || sub == "rare_status")
                {
                    bool rFound = false;
                    int rJob = 0, rLevel = 0;
                    string rName = string.Empty;
                    if (qolCharId > 0 && accountId > 0)
                    {
                        var rRec = _services.Characters.List(accountId).Find(c => c.CharacterId == qolCharId);
                        if (rRec is not null) { rFound = true; rJob = rRec.Job; rLevel = rRec.Level; rName = rRec.Name; }
                    }
                    int rHave = 0;
                    if (rFound)
                    {
                        try
                        {
                            foreach (var it in _services.Characters.ListItems(qolCharId))
                                if (it.Space == 0 && it.ItemKey == QolRareVoucherRules.VoucherId && it.ItemCount > 0) rHave += (int)it.ItemCount;
                        }
                        catch { }
                    }
                    bool rPending = rFound && qol.IsRarePending(qolCharId);
                    if (sub == "rare_peek")
                    {
                        reply = System.Text.Json.JsonSerializer.Serialize(new
                        {
                            ok = true,
                            ready = rFound,
                            pending = rPending,
                            have = rHave,
                        }) + "\n";
                        return true;
                    }
                    QolRareVoucherRules.Catalog? rCat = rFound ? QolRareVoucherRules.Get(_services.Pvf, rJob) : null;
                    var rSetNames = new List<string>();
                    var rItemNames = new List<string>();
                    var rItemOpts = new List<string>();
                    if (rCat is not null)
                    {
                        rSetNames = rCat.SetNames;
                        for (int i = 0; i < rCat.Entries.Count; i++)
                        {
                            rItemNames.Add(rCat.Entries[i].Name);
                            rItemOpts.Add(string.Join("~", rCat.Entries[i].Options));
                        }
                    }
                    QolPeakRules.CareerNames(_services.Pvf, _services.Config, rJob, out string rBase, out _, out _);
                    var rJsonOpt = new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
                    reply = System.Text.Json.JsonSerializer.Serialize(new
                    {
                        ok = true,
                        character_id = qolCharId,
                        ready = rFound,
                        pending = rPending,
                        have = rHave,
                        job = rJob,
                        level = rLevel,
                        name = rName,
                        base_name = rBase,
                        set_names = string.Join("~", rSetNames),
                        item_names = string.Join(";", rItemNames),
                        item_opts = string.Join(";", rItemOpts),
                    }, rJsonOpt) + "\n";
                    return true;
                }

                if (sub == "rare_apply")
                {
                    if (qolCharId <= 0 || accountId <= 0)
                    {
                        reply = CitrisCompat.BuildGmControlJsonReply(false, "角色当前不在线（需先进入游戏）");
                        return true;
                    }
                    int rIdx = root.TryGetProperty("idx", out var rIdxProp) && rIdxProp.TryGetInt32(out int rIdxV) ? rIdxV : -1;
                    int rOpt = root.TryGetProperty("opt", out var rOptProp) && rOptProp.TryGetInt32(out int rOptV) ? rOptV : 0;
                    if (rIdx < 0 || rIdx > 128 || rOpt < 0 || rOpt > 32)
                    {
                        reply = System.Text.Json.JsonSerializer.Serialize(new { ok = false, error = "无效：装扮/属性编号越界" }) + "\n";
                        return true;
                    }
                    string rCmd = "/gm qol rare idx=" + rIdx.ToString(System.Globalization.CultureInfo.InvariantCulture) +
                                  ";opt=" + rOpt.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    bool rQueued = _services.Town.QueueGmCommand(accountId, qolCharId, rCmd);
                    DnfLog.Info("qol", $"queue '{rCmd}' account={accountId} character={qolCharId} ok={(rQueued ? 1 : 0)}");
                    reply = System.Text.Json.JsonSerializer.Serialize(new { ok = rQueued, queued = rQueued }) + "\n";
                    return true;
                }

                if (sub == "rare_cancel")
                {
                    if (qolCharId > 0) qol.SetRarePending(qolCharId, false);
                    DnfLog.Info("qol", $"rare cancel character={qolCharId}");
                    reply = System.Text.Json.JsonSerializer.Serialize(new { ok = true }) + "\n";
                    return true;
                }

                // 2026-12-23 s205 宇宙之眼的源助力自选礼盒（7750，内辅弹出式自选窗，自选 1 件奖池物品）：
                //   sub=cosmo_peek   → {pending, have} 轻量轮询（内辅 1.2s 一次），pending=true 时内辅自动弹出「源助力自选礼盒」窗
                //   sub=cosmo_status → {pending, have, count, item_ids, item_names, item_rar, item_lv, item_kind}
                //                      （均为 ; 分隔，顺序 = QolCosmoBoxRules.Pool 下标：稀有度降序→等级升序→id 升序）
                //   sub=cosmo_apply  → {idx} 排队 /gm qol cosmo idx=N（扣 1 个礼盒 + 发放所选物品）
                //   sub=cosmo_cancel → 取消待选（不扣盒）
                if (sub == "cosmo_peek" || sub == "cosmo_status")
                {
                    bool cFound = false;
                    if (qolCharId > 0 && accountId > 0)
                    {
                        var cRec = _services.Characters.List(accountId).Find(c => c.CharacterId == qolCharId);
                        if (cRec is not null) cFound = true;
                    }
                    int cHave = 0;
                    if (cFound)
                    {
                        try
                        {
                            foreach (var it in _services.Characters.ListItems(qolCharId))
                                if (it.Space == 0 && it.ItemKey == QolCosmoBoxRules.BoxId && it.ItemCount > 0) cHave += (int)it.ItemCount;
                        }
                        catch { }
                    }
                    bool cPending = cFound && qol.IsCosmoPending(qolCharId);
                    if (sub == "cosmo_peek")
                    {
                        reply = System.Text.Json.JsonSerializer.Serialize(new
                        {
                            ok = true,
                            ready = cFound,
                            pending = cPending,
                            have = cHave,
                        }) + "\n";
                        return true;
                    }
                    var cJsonOpt = new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
                    reply = System.Text.Json.JsonSerializer.Serialize(new
                    {
                        ok = true,
                        character_id = qolCharId,
                        ready = cFound,
                        pending = cPending,
                        have = cHave,
                        count = QolCosmoBoxRules.Pool.Length,
                        item_ids = QolCosmoBoxRules.IdsCsv,
                        item_names = QolCosmoBoxRules.NamesCsv,
                        item_rar = QolCosmoBoxRules.RarsCsv,
                        item_lv = QolCosmoBoxRules.LvsCsv,
                        item_kind = QolCosmoBoxRules.KindsCsv,
                    }, cJsonOpt) + "\n";
                    return true;
                }

                if (sub == "cosmo_apply")
                {
                    if (qolCharId <= 0 || accountId <= 0)
                    {
                        reply = CitrisCompat.BuildGmControlJsonReply(false, "角色当前不在线（需先进入游戏）");
                        return true;
                    }
                    int cIdx = root.TryGetProperty("idx", out var cIdxProp) && cIdxProp.TryGetInt32(out int cIdxV) ? cIdxV : -1;
                    if (cIdx < 0 || cIdx >= QolCosmoBoxRules.Pool.Length)
                    {
                        reply = System.Text.Json.JsonSerializer.Serialize(new { ok = false, error = "无效：物品编号越界" }) + "\n";
                        return true;
                    }
                    string cCmd = "/gm qol cosmo idx=" + cIdx.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    bool cQueued = _services.Town.QueueGmCommand(accountId, qolCharId, cCmd);
                    DnfLog.Info("qol", $"queue '{cCmd}' account={accountId} character={qolCharId} ok={(cQueued ? 1 : 0)}");
                    reply = System.Text.Json.JsonSerializer.Serialize(new { ok = cQueued, queued = cQueued }) + "\n";
                    return true;
                }

                if (sub == "cosmo_cancel")
                {
                    if (qolCharId > 0) qol.SetCosmoPending(qolCharId, false);
                    DnfLog.Info("qol", $"cosmo cancel character={qolCharId}");
                    reply = System.Text.Json.JsonSerializer.Serialize(new { ok = true }) + "\n";
                    return true;
                }

                // 2026-12-22 s181 时装分解（内辅第 8 页签「时装分解」）：
                //   sub=avatar_list      → 可分解装扮列表（未过期/未锁定/可分解）+ 当前宇宙之眼/灿烂的宇宙灵魂数量
                //   sub=avatar_disjoint  → {slot,key} 排队 /gm qol avdisj slot=N;key=K（扣 1 件 + 按规则发奖）
                if (sub == "avatar_list")
                {
                    if (qolCharId <= 0 || accountId <= 0 || _services.Pvf is null)
                    {
                        reply = CitrisCompat.BuildGmControlJsonReply(false, "角色当前不在线（需先进入游戏）");
                        return true;
                    }
                    int adCount = 0, adSkipped = 0, adEyes = 0, adSouls = 0;
                    int adRareDisj = 0, adHigh = 0, adLow = 0;   // s192：一键分解稀有 / 一键分解高级(grade2) / 一键分解普通(grade1) 计数（均按可分解口径）
                    var adSb = new System.Text.StringBuilder();
                    try
                    {
                        List<CharacterItem> adItems = _services.Characters.ListItems(qolCharId);
                        var adLocks = new List<ItemLockState>();
                        _services.Characters.ListItemLocks(qolCharId, adLocks);
                        for (int ai = 0; ai < adItems.Count; ai++)
                        {
                            CharacterItem it = adItems[ai];
                            if (it.Space == 0 && it.ItemKey == AvatarDisjointRules.UniverseEye) { adEyes += (int)it.ItemCount; continue; }
                            if (it.Space == 0 && it.ItemKey == AvatarDisjointRules.BrilliantSoul) { adSouls += (int)it.ItemCount; continue; }
                            if (it.Space != 1) continue;
                            if (it.ItemKey == 0 || it.ItemKey == uint.MaxValue || !_services.EquipmentList.TryGetValue(it.ItemKey, out string? adPath))
                            {
                                adSkipped++;
                                continue;
                            }
                            string adText = _services.Pvf.ReadText("equipment/" + adPath);
                            ItemCommerce adInfo = PvfScriptHelpers.ReadItemCommerce(adText);
                            EquipmentRule adRule = EquipmentRules.ReadEquipmentRule(adText);
                            bool adRare = AvatarDisjointRules.IsRareAvatar(adInfo);
                            bool adOk = !adInfo.ImpossibleDisjoint && (it.ExpiresAt == 0 || adRare) && adInfo.Grade >= 1 && adInfo.Grade <= 3 && adRule.Valid && adRule.Slot <= 8;
                            bool adLocked = false;
                            for (int li = 0; li < adLocks.Count; li++)
                            {
                                if (adLocks[li].State != 0 && adLocks[li].Space == 1 && adLocks[li].Slot == it.SlotIndex) { adLocked = true; break; }
                            }
                            if (adOk && !adLocked && it.ItemCount == 1)
                            {
                                if (adRare) adRareDisj++;
                                else if (adInfo.Grade == 2) adHigh++;
                                else if (adInfo.Grade == 1) adLow++;
                            }
                            if (!adOk || adLocked) { adSkipped++; continue; }
                            if (adCount >= 128) { adSkipped++; continue; }
                            string adName = QolRareVoucherRules.ResolveItemName(_services.Pvf, adPath, "装扮#" + it.ItemKey);
                            adName = adName.Replace(";", " ").Replace("|", " ").Replace("\"", "'").Replace("\r", " ").Replace("\n", " ");
                            if (adName.Length > 24) adName = adName[..24];
                            if (adSb.Length > 0) adSb.Append(';');
                            adSb.Append(it.SlotIndex).Append('|').Append(it.ItemKey).Append('|').Append(adRare ? '1' : '0').Append('|').Append(adName);
                            adCount++;
                        }
                    }
                    catch (Exception ex)
                    {
                        DnfLog.Warn("qol", $"avatar_list failed character={qolCharId}: {ex.Message}");
                        reply = CitrisCompat.BuildGmControlJsonReply(false, "读取装扮栏失败: " + ex.Message);
                        return true;
                    }
                    var adJsonOpt = new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
                    reply = System.Text.Json.JsonSerializer.Serialize(new
                    {
                        ok = true,
                        character_id = qolCharId,
                        count = adCount,
                        skipped = adSkipped,
                        eyes = adEyes,
                        souls = adSouls,
                        disj_rare = adRareDisj,
                        disj_high = adHigh,
                        disj_low = adLow,
                        avatars = adSb.ToString(),
                    }, adJsonOpt) + "\n";
                    return true;
                }

                // s192：一键批量（分解稀有装扮 / 分解高级装扮 / 分解普通装扮）→ 排队 /gm qol avbulk mode=...
                if (sub == "avatar_bulk")
                {
                    if (qolCharId <= 0 || accountId <= 0)
                    {
                        reply = CitrisCompat.BuildGmControlJsonReply(false, "角色当前不在线（需先进入游戏）");
                        return true;
                    }
                    string adBulkMode = root.TryGetProperty("mode", out var adBulkProp) && adBulkProp.ValueKind == System.Text.Json.JsonValueKind.String
                        ? (adBulkProp.GetString() ?? "").Trim().ToLowerInvariant() : "";
                    if (adBulkMode != "disj_rare" && adBulkMode != "disj_high" && adBulkMode != "disj_normal")
                    {
                        reply = System.Text.Json.JsonSerializer.Serialize(new { ok = false, error = "无效：一键模式仅支持 disj_rare / disj_high / disj_normal" }) + "\n";
                        return true;
                    }
                    string adBulkCmd = "/gm qol avbulk mode=" + adBulkMode;
                    bool adBulkQueued = _services.Town.QueueGmCommand(accountId, qolCharId, adBulkCmd);
                    DnfLog.Info("qol", $"queue '{adBulkCmd}' account={accountId} character={qolCharId} ok={(adBulkQueued ? 1 : 0)}");
                    reply = System.Text.Json.JsonSerializer.Serialize(new { ok = adBulkQueued, queued = adBulkQueued }) + "\n";
                    return true;
                }

                if (sub == "avatar_disjoint")
                {
                    if (qolCharId <= 0 || accountId <= 0)
                    {
                        reply = CitrisCompat.BuildGmControlJsonReply(false, "角色当前不在线（需先进入游戏）");
                        return true;
                    }
                    int adSlot = root.TryGetProperty("slot", out var adSlotProp) && adSlotProp.TryGetInt32(out int adSlotV) ? adSlotV : -1;
                    uint adKey = root.TryGetProperty("key", out var adKeyProp) && adKeyProp.TryGetUInt32(out uint adKeyV) ? adKeyV : 0;
                    if (adSlot < 0 || adSlot > 255 || adKey == 0)
                    {
                        reply = System.Text.Json.JsonSerializer.Serialize(new { ok = false, error = "无效：装扮位置/编号越界" }) + "\n";
                        return true;
                    }
                    string adCmd = "/gm qol avdisj slot=" + adSlot.ToString(System.Globalization.CultureInfo.InvariantCulture) +
                                   ";key=" + adKey.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    bool adQueued = _services.Town.QueueGmCommand(accountId, qolCharId, adCmd);
                    DnfLog.Info("qol", $"queue '{adCmd}' account={accountId} character={qolCharId} ok={(adQueued ? 1 : 0)}");
                    reply = System.Text.Json.JsonSerializer.Serialize(new { ok = adQueued, queued = adQueued }) + "\n";
                    return true;
                }

                // 2026-12-22 s182 宠物转化（内辅「宠物转化」页签）：
                //   sub=pet_list    → 宠物栏(space=7, slot 0..139)可转化宠物/宠物蛋列表 + 当前灿烂的宇宙灵魂数量
                //   sub=pet_convert → {slot,key} 排队 /gm qol petconv slot=N;key=K（扣 1 件宠物 + 按规则发灿烂的宇宙灵魂）
                if (sub == "pet_list")
                {
                    if (qolCharId <= 0 || accountId <= 0 || _services.Pvf is null)
                    {
                        reply = CitrisCompat.BuildGmControlJsonReply(false, "角色当前不在线（需先进入游戏）");
                        return true;
                    }
                    int pcCount = 0, pcSkipped = 0, pcSouls = 0;
                    int pcRare = 0, pcHigh = 0;   // s192：一键转化稀有 / 高级宠物计数
                    var pcSb = new System.Text.StringBuilder();
                    try
                    {
                        List<CharacterItem> pcItems = _services.Characters.ListItems(qolCharId);
                        var pcLocks = new List<ItemLockState>();
                        _services.Characters.ListItemLocks(qolCharId, pcLocks);
                        for (int pi = 0; pi < pcItems.Count; pi++)
                        {
                            CharacterItem it = pcItems[pi];
                            if (it.Space == 0 && it.ItemKey == PetConvertRules.BrilliantSoul) { pcSouls += (int)it.ItemCount; continue; }
                            if (it.Space != 7 || it.SlotIndex > 139) continue;
                            if (it.ItemKey == 0 || it.ItemKey == uint.MaxValue || !_services.EquipmentList.TryGetValue(it.ItemKey, out string? pcPath))
                            {
                                pcSkipped++;
                                continue;
                            }
                            string pcText = _services.Pvf.ReadText("equipment/" + pcPath);
                            ItemCommerce pcInfo = PvfScriptHelpers.ReadItemCommerce(pcText);
                            CreatureEquipmentRule pcCreature = CreatureRules.ReadCreatureEquipment(pcText);
                            bool pcOk = pcInfo.EquipmentType == "`[creature]`" && pcCreature.Valid && pcCreature.Subtype != 2 && it.ExpiresAt == 0 && it.ItemCount == 1;
                            bool pcLocked = false;
                            for (int li = 0; li < pcLocks.Count; li++)
                            {
                                if (pcLocks[li].State != 0 && pcLocks[li].Space == 7 && pcLocks[li].Slot == it.SlotIndex) { pcLocked = true; break; }
                            }
                            if (pcOk && !pcLocked)
                            {
                                if (PetConvertRules.IsEpicRarity(pcInfo.Rarity)) pcRare++;
                                else if (pcInfo.Rarity == 1) pcHigh++;
                            }
                            if (!pcOk || pcLocked) { pcSkipped++; continue; }
                            if (pcCount >= 128) { pcSkipped++; continue; }
                            string pcName = QolRareVoucherRules.ResolveItemName(_services.Pvf, pcPath, "宠物#" + it.ItemKey);
                            bool pcEgg = PetConvertRules.IsEggName(pcName);
                            pcName = pcName.Replace(";", " ").Replace("|", " ").Replace("\"", "'").Replace("\r", " ").Replace("\n", " ");
                            if (pcName.Length > 24) pcName = pcName[..24];
                            if (pcSb.Length > 0) pcSb.Append(';');
                            // slot|key|rarity|egg|hatched|name
                            pcSb.Append(it.SlotIndex).Append('|').Append(it.ItemKey).Append('|').Append(pcInfo.Rarity).Append('|').Append(pcEgg ? '1' : '0').Append('|').Append(it.CreatureUid != 0 ? '1' : '0').Append('|').Append(pcName);
                            pcCount++;
                        }
                    }
                    catch (Exception ex)
                    {
                        DnfLog.Warn("qol", $"pet_list failed character={qolCharId}: {ex.Message}");
                        reply = CitrisCompat.BuildGmControlJsonReply(false, "读取宠物栏失败: " + ex.Message);
                        return true;
                    }
                    var pcJsonOpt = new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
                    reply = System.Text.Json.JsonSerializer.Serialize(new
                    {
                        ok = true,
                        character_id = qolCharId,
                        count = pcCount,
                        skipped = pcSkipped,
                        souls = pcSouls,
                        rare_n = pcRare,
                        high_n = pcHigh,
                        pets = pcSb.ToString(),
                    }, pcJsonOpt) + "\n";
                    return true;
                }

                // s192：一键批量转化（稀有宠物 / 高级宠物）→ 排队 /gm qol petbulk mode=rare|high
                if (sub == "pet_bulk")
                {
                    if (qolCharId <= 0 || accountId <= 0)
                    {
                        reply = CitrisCompat.BuildGmControlJsonReply(false, "角色当前不在线（需先进入游戏）");
                        return true;
                    }
                    string pcBulkMode = root.TryGetProperty("mode", out var pcBulkProp) && pcBulkProp.ValueKind == System.Text.Json.JsonValueKind.String
                        ? (pcBulkProp.GetString() ?? "").Trim().ToLowerInvariant() : "";
                    if (pcBulkMode != "rare" && pcBulkMode != "high")
                    {
                        reply = System.Text.Json.JsonSerializer.Serialize(new { ok = false, error = "无效：一键模式仅支持 rare / high" }) + "\n";
                        return true;
                    }
                    string pcBulkCmd = "/gm qol petbulk mode=" + pcBulkMode;
                    bool pcBulkQueued = _services.Town.QueueGmCommand(accountId, qolCharId, pcBulkCmd);
                    DnfLog.Info("qol", $"queue '{pcBulkCmd}' account={accountId} character={qolCharId} ok={(pcBulkQueued ? 1 : 0)}");
                    reply = System.Text.Json.JsonSerializer.Serialize(new { ok = pcBulkQueued, queued = pcBulkQueued }) + "\n";
                    return true;
                }

                if (sub == "pet_convert")
                {
                    if (qolCharId <= 0 || accountId <= 0)
                    {
                        reply = CitrisCompat.BuildGmControlJsonReply(false, "角色当前不在线（需先进入游戏）");
                        return true;
                    }
                    int pcSlot = root.TryGetProperty("slot", out var pcSlotProp) && pcSlotProp.TryGetInt32(out int pcSlotV) ? pcSlotV : -1;
                    uint pcKey = root.TryGetProperty("key", out var pcKeyProp) && pcKeyProp.TryGetUInt32(out uint pcKeyV) ? pcKeyV : 0;
                    if (pcSlot < 0 || pcSlot > 139 || pcKey == 0)
                    {
                        reply = System.Text.Json.JsonSerializer.Serialize(new { ok = false, error = "无效：宠物槽位/编号越界" }) + "\n";
                        return true;
                    }
                    string pcCmd = "/gm qol petconv slot=" + pcSlot.ToString(System.Globalization.CultureInfo.InvariantCulture) +
                                   ";key=" + pcKey.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    bool pcQueued = _services.Town.QueueGmCommand(accountId, qolCharId, pcCmd);
                    DnfLog.Info("qol", $"queue '{pcCmd}' account={accountId} character={qolCharId} ok={(pcQueued ? 1 : 0)}");
                    reply = System.Text.Json.JsonSerializer.Serialize(new { ok = pcQueued, queued = pcQueued }) + "\n";
                    return true;
                }

                if (sub is "disjoint" or "sell" or "room" or "card" or "kill" or "pickall" or "draw")
                {
                    if (qolCharId <= 0 || accountId <= 0)
                    {
                        reply = CitrisCompat.BuildGmControlJsonReply(false, "角色当前不在线（需先进入游戏）");
                        return true;
                    }
                    string arg = root.TryGetProperty("arg", out var argProp) && argProp.ValueKind == System.Text.Json.JsonValueKind.String
                        ? (argProp.GetString() ?? string.Empty) : string.Empty;
                    arg = new string(arg.Where(char.IsLetterOrDigit).ToArray());
                    string cmd = "/gm qol " + sub + (arg.Length > 0 ? " " + arg : string.Empty);
                    bool queued = _services.Town.QueueGmCommand(accountId, qolCharId, cmd);
                    DnfLog.Info("qol", $"queue '{cmd}' account={accountId} character={qolCharId} ok={(queued ? 1 : 0)}");
                    reply = System.Text.Json.JsonSerializer.Serialize(new { ok = queued, queued }) + "\n";
                    return true;
                }

                reply = CitrisCompat.BuildGmControlJsonReply(false, "unknown qol sub: " + sub);
                return true;
            }
#endif

            if (op == "simcmd")
            {
                // 2026-12-20 phase11: 协议级调试口 —— 往在线角色的会话队列注入一条「模拟客户端上行帧」，走同一 Dispatch 路径。
                long charId = root.TryGetProperty("character_id", out var scProp) && scProp.TryGetInt64(out long sc) ? sc : 0;
                int cmdId = root.TryGetProperty("id", out var idProp) && idProp.TryGetInt32(out int iv) ? iv : -1;
                string hex = root.TryGetProperty("hex", out var hexProp) && hexProp.ValueKind == System.Text.Json.JsonValueKind.String
                    ? (hexProp.GetString() ?? string.Empty) : string.Empty;
                byte[] body;
                try { body = Convert.FromHexString(hex.Replace(" ", string.Empty)); }
                catch { reply = CitrisCompat.BuildGmControlJsonReply(false, "invalid hex body"); return true; }
                if (cmdId < 0 || cmdId > 0xFFFF || body.Length > 4096)
                {
                    reply = CitrisCompat.BuildGmControlJsonReply(false, "invalid cmd id or body length");
                    return true;
                }
                var simFrame = new WireFrame { Type = 1, ProtocolId = (ushort)cmdId, Body = body };
                bool queued = _services.Town.QueueSimFrame(accountId, charId, simFrame);
                DnfLog.Info("gm", $"simcmd queued account={accountId} character={charId} id={cmdId} bodyLen={body.Length} ok={(queued ? 1 : 0)}");
                reply = CitrisCompat.BuildGmControlJsonReply(queued, queued ? string.Empty : "character not online");
                return true;
            }
        }
        catch
        {
            return false;
        }

        return false;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            Stop();
            _services.Dispose();
        }
    }
}
