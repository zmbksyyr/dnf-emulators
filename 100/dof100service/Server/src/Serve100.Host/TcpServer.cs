using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed class TcpServer : IAsyncDisposable
{
    private static readonly System.Text.Json.JsonSerializerOptions JsonOptions=new(){MaxDepth=1024};
    private readonly ServerOptions _options;
    private readonly RemoteAddressFilter _remoteFilter;
    private readonly RouteRegistry _routes;
    private readonly IDiagnosticSink _diagnostics;
    private readonly ILogger _log;
    private readonly Func<GameSession> _sessionFactory;
    private readonly IConnectionLifecycle? _lifecycle;
    private readonly string _runId;
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentDictionary<string,Connection> _connections = new();
    private readonly List<Socket> _listeners = [];
    private readonly List<Task> _acceptors = [];
    private readonly SemaphoreSlim _slots;
    private int _waitingForSlot;
    private int _started;
    private readonly object _disposeGate=new();
    private Task? _disposeTask;
    private Exception? _diagnosticFailure;
    private long _closed;
    public int ChannelPort { get; private set; }
    public int GamePort { get; private set; }
    private readonly ConcurrentDictionary<int,int> _gameChannelPorts=new();
    private readonly LocalTcpRelay _tcpRelay;
    private readonly Func<int,bool>? _gameChannelAllowed;
    public int GameChannelPort(int channelId)=>_gameChannelPorts.TryGetValue(channelId,out int port)
        ?port:throw new InvalidOperationException("Game channel is not listening: "+channelId);
    public int ActiveConnections => _connections.Count;
    internal RouteContext? GameRoute(GameSession session)
        =>_connections.Values.FirstOrDefault(c=>ReferenceEquals(c.Session,session)&&c.Game&&!c.IsClosing)?.Context();
    /// <summary>内辅拾取复用正常拾取的完整处理链（投影锁、频道包装）。</summary>
    internal IFrameHandler? GameHandler(ushort opcode)
        =>_routes.TryGet(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),out var handler)?handler:null;
    public int ClosingConnections => _connections.Values.Count(c=>c.IsClosing);
    public int WaitingForConnectionSlot => Volatile.Read(ref _waitingForSlot);
    public int AvailableConnectionSlots => _slots.CurrentCount;
    public long ClosedConnections => Interlocked.Read(ref _closed);
    public string RunId => _runId;
    public bool NativePartyNotices { get; }
    public bool NativeChannelInformation { get; }
    public bool NativeTownProfile140 {get;}
    internal LocalGuildService? Guilds {get;init;}
    public ILocalPetNameCatalog? PetNames { get; }
    private ILocalProficiencyCatalog? Proficiency { get; }
    private ILocalSkillCatalog? Skills { get; }
    public TcpServer(ServerOptions options, RouteRegistry routes, IDiagnosticSink diagnostics, ILogger log,
        Func<GameSession>? sessionFactory = null, IConnectionLifecycle? lifecycle = null, string? runId = null,bool nativePartyNotices=false,bool nativeChannelInformation=false,
        ILocalPetNameCatalog? petNames=null,bool nativeTownProfile140=false,ILocalProficiencyCatalog? proficiency=null,LocalRelayDirectory? relayDirectory=null,
        ILocalSkillCatalog? skills=null,Func<int,bool>? gameChannelAllowed=null)
    {
        options.Validate(); _options=options;_remoteFilter=new(options.AllowedRemoteAddresses); _routes=routes;_diagnostics=diagnostics;_log=log;
        _tcpRelay=new LocalTcpRelay(log,relayDirectory);
        if(nativeChannelInformation && options.AdditionalGameChannels.Keys.Any(id=>id is <=0 or >255))
            throw new InvalidOperationException("Native channel information requires the published byte-sized local identities");
        _sessionFactory=sessionFactory ?? (()=>new GameSession(options.SessionQueueCapacity,new FoundationExecutor()));
        _lifecycle=lifecycle;
        _runId=runId ?? RuntimeLogging.ProcessRunId;
        NativePartyNotices=nativePartyNotices;NativeChannelInformation=nativeChannelInformation;
        NativeTownProfile140=nativeTownProfile140;
        PetNames=petNames;
        Proficiency=proficiency;
        Skills=skills;
        _gameChannelAllowed=gameChannelAllowed;
        _slots=new(options.MaximumConnections,options.MaximumConnections);
    }
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref _started,1) != 0) throw new InvalidOperationException("Server already started");
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var endpoints=new[]{(TransportKind.Channel,_options.ChannelPort,0),(TransportKind.Game,_options.GamePort,19)}
                .Concat(_options.AdditionalGameChannels.Select(c=>(TransportKind.Game,c.Value,c.Key)));
            foreach (var (kind,port,channelId) in endpoints)
            {
                var listener=new Socket(IPAddress.Parse(_options.Address).AddressFamily,SocketType.Stream,ProtocolType.Tcp);
                _listeners.Add(listener); listener.Bind(new IPEndPoint(IPAddress.Parse(_options.Address),port)); listener.Listen(_options.MaximumConnections);
                int actual=((IPEndPoint)listener.LocalEndPoint!).Port;
                if(kind==TransportKind.Channel) ChannelPort=actual;
                else { if(!_gameChannelPorts.TryAdd(channelId,actual))throw new InvalidOperationException("Duplicate game channel listener");if(channelId==19)GamePort=actual; }
                _acceptors.Add(AcceptAsync(listener,kind,channelId));
                _log.LogInformation("ListenerReady {Transport} {Address} {Port}",kind,_options.Address,actual);
                // 绑 0.0.0.0 时已覆盖所有回环别名，再绑别名在 Linux 上会 EADDRINUSE。
                foreach(string alias in _options.BindsAnyAddress?[]:_options.AliasAddresses)
                {
                    var mirror=new Socket(IPAddress.Parse(alias).AddressFamily,SocketType.Stream,ProtocolType.Tcp);
                    _listeners.Add(mirror); mirror.Bind(new IPEndPoint(IPAddress.Parse(alias),actual)); mirror.Listen(_options.MaximumConnections);
                    _acceptors.Add(AcceptAsync(mirror,kind,channelId));
                    _log.LogInformation("ListenerReady {Transport} {Address} {Port}",kind,alias,actual);
                }
            }
        }
        catch(Exception startFailure)
        {
            try {await StopAsync();}
            catch(Exception stopFailure){throw new AggregateException("Server startup failed and owned cleanup also failed",startFailure,stopFailure);}
            throw;
        }
    }
    private async Task AcceptAsync(Socket listener,TransportKind kind,int channelId)
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                Socket? socket=null;GameSession? session=null;Connection? connection=null;
                bool ownsSlot=false,registered=false;
                try
                {
                    // Idle listeners own no quota. Each accept loop can hold at most one
                    // accepted socket while waiting, so overload does not spawn unbounded tasks.
                    socket=await listener.AcceptAsync(_stop.Token);socket.NoDelay=true;
                    if(!_remoteFilter.Allows(socket.RemoteEndPoint))
                    {
                        _log.LogWarning("RemoteAddressRejected {Transport} {Remote}",kind,socket.RemoteEndPoint);
                        socket.Dispose();socket=null;continue;
                    }
                    // 组队 TCP 中继与游戏共用端口（同台服 df_relay_r 语法）：客户端连上即发首包，
                    // 头两字节 00 00 为中继登录，游戏首包恒为 class1。窥探有上限，超时按游戏连接处理。
                    if(kind==TransportKind.Game)
                    {
                        var peer=await ClassifyGameSocketAsync(socket);
                        if(peer==GamePeer.Closed)continue;
                        if(peer==GamePeer.Relay)
                        {
                            var relaySocket=socket;socket=null;
                            _=_tcpRelay.RunAsync(relaySocket,_stop.Token);
                            continue;
                        }
                        // GM 频道管理关闭的频道不再接受新的游戏连接；已建立的连接不受影响。
                        if(_gameChannelAllowed is {} channelAllowed&&!channelAllowed(channelId))
                        {
                            _log.LogInformation("GameChannelClosed {Channel} {Remote}",channelId,socket.RemoteEndPoint);
                            socket.Dispose();socket=null;continue;
                        }
                    }
                    Interlocked.Increment(ref _waitingForSlot);
                    try {await _slots.WaitAsync(_stop.Token);ownsSlot=true;}
                    finally {Interlocked.Decrement(ref _waitingForSlot);}
                    _stop.Token.ThrowIfCancellationRequested();
                    session=_sessionFactory() ?? throw new InvalidOperationException("Session factory returned null");
                    _stop.Token.ThrowIfCancellationRequested();
                    connection=new Connection(this,socket,kind,session,channelId);
                    if(!_connections.TryAdd(connection.Id,connection))throw new InvalidOperationException("Connection identity collision");
                    registered=true;
                    var running=connection;
                    // Transfer socket, session and quota together BEFORE RunConnectionAsync:
                    // a synchronously completed/failing run can already release its quota.
                    socket=null;session=null;connection=null;ownsSlot=false;registered=false;
                    running.Task=RunConnectionAsync(running);
                }
                catch(Exception ex) when(_stop.IsCancellationRequested && ex is OperationCanceledException or SocketException or ObjectDisposedException) {break;}
                catch(Exception ex)
                {
                    if(socket==null && connection==null && session==null && !ownsSlot)throw; // Listener failure, not one rejected admission.
                    _log.LogWarning(ex,"ConnectionAdmissionFailed {Transport}",kind);
                    await _diagnostics.RecordAsync(new(DateTimeOffset.UtcNow,Guid.NewGuid().ToString("N"),kind.ToString(),"Internal",null,null,[],
                        "ConnectionAdmissionFailure",ex.ToString(),Context:RuntimeLogging.Context(_runId,session?.Id,
                            localEndpoint:socket?.LocalEndPoint?.ToString(),remoteEndpoint:socket?.RemoteEndPoint?.ToString(),snapshot:session?.Snapshot),
                        Exception:DiagnosticException.Capture(ex)),CancellationToken.None);
                }
                finally
                {
                    try
                    {
                        if(connection!=null)
                        {if(registered)_connections.TryRemove(connection.Id,out _);await connection.DisposeAsync();}
                        else if(session!=null)await session.DisposeAsync();
                    }
                    finally {socket?.Dispose();if(ownsSlot)_slots.Release();}
                }
            }
        }
        catch(Exception ex) when (_stop.IsCancellationRequested && ex is OperationCanceledException or SocketException or ObjectDisposedException) { }
        catch(Exception ex) { _stop.Cancel();_log.LogError(ex,"ListenerFailed {Transport}",kind);throw; }
    }
    private enum GamePeer { Game, Relay, Closed }
    private async Task<GamePeer> ClassifyGameSocketAsync(Socket socket)
    {
        // A local game client waits for N1. Do not stall it, or the next accept on
        // this listener, for the full remote relay window on every reconnect.
        bool loopback=socket.RemoteEndPoint is IPEndPoint ep&&IPAddress.IsLoopback(ep.Address);
        byte[] probe=new byte[2];
        bool partialRelay=false;
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        timeout.CancelAfter(loopback?150:1500);
        try
        {
            while(true)
            {
                int seen=await socket.ReceiveAsync(probe,SocketFlags.Peek,timeout.Token);
                if(seen==0)return GamePeer.Closed;
                if(probe[0]!=0)return GamePeer.Game;
                if(seen==2)return LocalTcpRelay.IsRelayPrefix(probe)?GamePeer.Relay:GamePeer.Game;
                if(!partialRelay)
                {
                    partialRelay=true;
                    if(loopback)timeout.CancelAfter(1500);
                }
                await Task.Delay(10,timeout.Token);
            }
        }
        catch(OperationCanceledException) when(!_stop.IsCancellationRequested)
        {return partialRelay?GamePeer.Closed:GamePeer.Game;}
        catch(SocketException){return GamePeer.Closed;}
    }
    private async Task RunConnectionAsync(Connection c)
    {
        Serve100.Game.LocalAccountContext.Attach(c.Session); // 本连接的收包/路由处理都按会话绑定的账号访问存储
        Exception? failure=null;
        try { await c.RunAsync(); }
        catch(Exception ex)
        {
            failure=ex;
            try {_log.LogError(ex,"ConnectionFailed {Connection}",c.Id);}
            catch(Exception evidenceError)
            {
                RecordDiagnosticFailure(evidenceError);
                if(!ReferenceEquals(ex,evidenceError))await c.ReportCleanupFailureAsync(evidenceError,"ConnectionFailureLogger",ex);
            }
            try {await c.TraceFailureAsync(ex);}
            catch(Exception evidenceError)
            {if(!ReferenceEquals(ex,evidenceError))await c.ReportCleanupFailureAsync(evidenceError,"ConnectionFailureTrace",ex);}
        }
        finally
        {
            try { await c.DisposeAsync(); }
            catch(Exception cleanup)
            {
                if(failure!=null)await c.ReportCleanupFailureAsync(cleanup,"ConnectionDispose",failure);
                else
                {
                    try {await c.TraceFailureAsync(cleanup);}
                    catch(Exception evidenceError)
                    {if(!ReferenceEquals(cleanup,evidenceError))await c.ReportCleanupFailureAsync(evidenceError,"ConnectionDisposeTrace",cleanup);}
                }
            }
            finally { _connections.TryRemove(c.Id,out _); _slots.Release(); Interlocked.Increment(ref _closed); }
        }
    }
    private void RecordDiagnosticFailure(Exception error)=>Interlocked.CompareExchange(ref _diagnosticFailure,error,null);
    public async Task StopAsync()
    {
        _stop.Cancel(); foreach(var listener in _listeners) listener.Dispose();
        foreach(var connection in _connections.Values) connection.Cancel();
        Exception? failure=Volatile.Read(ref _diagnosticFailure);
        try {await Task.WhenAll(_acceptors);}catch(Exception ex){failure ??=ex;}
        // Accept loops have ended, so this snapshot cannot miss a newly accepted connection.
        // A failed acceptor/log writer must never bypass joining the owned connection tasks.
        try {await Task.WhenAll(_connections.Values.Select(c=>c.Task));}catch(Exception ex){failure ??=ex;}
        failure ??=Volatile.Read(ref _diagnosticFailure);
        try {_log.LogInformation("ServerStopped {RemainingConnections}",ActiveConnections);}catch(Exception ex){failure ??=ex;}
        if(failure!=null)System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }
    public ValueTask DisposeAsync()
    {
        TaskCompletionSource? completion=null;Task task;
        lock(_disposeGate)
        {
            if(_disposeTask==null){completion=new(TaskCreationOptions.RunContinuationsAsynchronously);_disposeTask=completion.Task;}
            task=_disposeTask;
        }
        if(completion!=null)_=CompleteDisposeAsync(completion);
        return new(task);
    }
    internal static async Task WaitForPeerEofAsync(Socket socket,CancellationToken token)
    {
        byte[] probe=new byte[1];
        using var timer=new PeriodicTimer(TimeSpan.FromMilliseconds(50));
        // A normal receive may drain readable data at any time. Only this nonempty
        // receive returning zero proves EOF; Peek leaves framing to the receive pump.
        while(await socket.ReceiveAsync(probe,SocketFlags.Peek,token)!=0)
            await timer.WaitForNextTickAsync(token);
    }
    private async Task CompleteDisposeAsync(TaskCompletionSource completion)
    {
        try
        {
            try {await StopAsync();}finally {_stop.Dispose();_slots.Dispose();}
            completion.TrySetResult();
        }
        catch(Exception ex){completion.TrySetException(ex);}
    }

    private sealed class Connection : IAsyncDisposable
    {
        private readonly TcpServer _server;
        private readonly Socket _socket;
        private readonly TransportKind _kind;
        private readonly int _channelId;
        private readonly GameSession _session;
        public GameSession Session=>_session;
        private readonly CancellationTokenSource _closed;
        private sealed record Correlation(string TraceId,string? RequestTraceId,byte? RequestClass,ushort? RequestOpcode,ushort? RequestSequence,
            DiagnosticSessionState? BeforeState=null);
        private sealed record FrameEnvelope(byte[] Raw,Correlation Correlation,DiagnosticSessionState? State=null);
        private readonly Channel<FrameEnvelope> _received, _outbound;
        private readonly FrameAccumulator _frames;
        // Unpatched-client codec; null keeps S9A1's plaintext wire. Traces always show plaintext.
        private readonly Serve100.Protocol.Native.NativeGameCodec? _native;
        // 调试开关：黄金回放（见 GoldenReplay），默认 null。
        private readonly GoldenReplay? _golden;
        private readonly string? _localEndpoint,_remoteEndpoint;
        private readonly IPEndPoint? _remoteEndPoint;
        // _outbound is SingleWriter=true; dispatch, death clock and the town
        // world may enqueue concurrently, so every producer serializes here.
        private readonly SemaphoreSlim _sendGate=new(1,1);
        private int _canceled;
        private readonly TaskCompletionSource _cancelCompleted=new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Exception? _cancelSecondary;
        private byte[] _dispatchRaw=[];
        private ushort? _dispatchSequence;
        private FramePayload? _dispatchPayload;
        private Correlation? _dispatchCorrelation;
        // A lifecycle clock was started before dispatch and has its own execution context.
        // Only awaited work originating in this request may inherit its causal identity.
        private readonly AsyncLocal<Correlation?> _requestCorrelation=new();
        private int _dispatchQueuedPackets;
        private int _queuedTownBootstraps;
        public bool IsClosing=>Volatile.Read(ref _canceled)!=0 || _closed.IsCancellationRequested;
        public string Id { get; }=Guid.NewGuid().ToString("N");
        public Task Task { get; set; }=System.Threading.Tasks.Task.CompletedTask;
        public Connection(TcpServer server,Socket socket,TransportKind kind,GameSession session,int channelId)
        {
            _server=server;_socket=socket;_kind=kind;_session=session;_channelId=channelId;
            _localEndpoint=socket.LocalEndPoint?.ToString();_remoteEndpoint=socket.RemoteEndPoint?.ToString();
            _remoteEndPoint=socket.RemoteEndPoint as IPEndPoint;
            _closed=CancellationTokenSource.CreateLinkedTokenSource(server._stop.Token);
            _received=Queue(server._options.ReceiveQueueCapacity);_outbound=Queue(server._options.SendQueueCapacity);
            _frames=new(kind,PacketDirection.ClientToServer,server._options.MaximumFrameBytes,server._options.ReceiveChunkBytes);
            if(kind==TransportKind.Game&&Serve100.Protocol.Native.NativeGameCodec.Enabled)_native=new();
            if(_native!=null)_golden=GoldenReplay.TryCreate();
        }
        private static Channel<FrameEnvelope> Queue(int n)=>Channel.CreateBounded<FrameEnvelope>(new BoundedChannelOptions(n)
        {SingleReader=true,SingleWriter=true,FullMode=BoundedChannelFullMode.Wait,AllowSynchronousContinuations=false});
        private async ValueTask Trace(byte[] raw,string outcome,string? detail=null,PacketDirection direction=PacketDirection.ClientToServer,
            FramePayload? payload=null,Correlation? correlation=null,Exception? exception=null,DiagnosticSessionState? state=null)
        {
            byte? cls=raw.Length>0?raw[0]:null;
            ushort? op=raw.Length>=(_kind==TransportKind.Channel?2:3)
                ? _kind==TransportKind.Channel?raw[1]:System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(1)):null;
            correlation ??=_requestCorrelation.Value;
            var context=RuntimeLogging.Context(_server._runId,_session.Id,correlation?.TraceId,correlation?.RequestTraceId,
                _localEndpoint,_remoteEndpoint,correlation?.RequestClass,correlation?.RequestOpcode,correlation?.RequestSequence,_session.Snapshot);
            context=context with {PreviousSession=correlation?.BeforeState};
            if(state!=null)context=context with {Session=state,CurrentSession=context.Session};
            try
            {
                await _server._diagnostics.RecordAsync(new(DateTimeOffset.UtcNow,Id,_kind.ToString(),direction.ToString(),cls,op,raw,outcome,detail,
                    payload ?? ProjectPayload(raw,direction),context,exception is null ? null : DiagnosticException.Capture(exception)),CancellationToken.None);
                bool expectedClose=IsClosing && exception is OperationCanceledException or ChannelClosedException or ObjectDisposedException;
                // frames.jsonl is the complete per-frame record. Events/console only receive frames that need
                // attention; logging every frame there blocks receive, dispatch and send on a slow writer.
                // Preserve selection milestones when high-volume frame logs rotate.
                // Log only the phase, never the account snapshot or packet body.
                if(_native!=null&&exception==null&&
                    (outcome=="Received"&&cls==1&&op is 4 or 7 or 8
                    ||outcome=="Sent"&&(cls==1&&op is 1 or 4 or 7||cls==0&&op==2&&correlation?.RequestOpcode==8)
                    ||detail==null&&outcome is "LocalEntrySelected" or "LocalEntrySelectionRejected"
                        or "LocalEntryRaidSelectionUnavailable" or "LocalEntryOculusSelectionUnavailable"
                        or "LocalEntryTownLoading" or "LocalEntryTownReady"))
                {
                    using var entryScope=_server._log.BeginScope(context);
                    _server._log.LogInformation("NativeEntryStep {Connection} {Channel} {Direction} {Class} {Opcode} {Outcome}",
                        Id,_channelId,direction,cls,op,outcome);
                    return;
                }
                // 合成失败现场会随大包迅速轮转，仅保留带业务原因的拒绝记录。
                bool craftingRejection=detail is not null&&outcome is "LocalAvatarCompoundRejected" or "LocalAbsoluteAvatarRejected" or "LocalUniqueAvatarRejected";
                if(!craftingRejection&&!NeedsAttention(outcome,exception,expectedClose))return;
                using var scope=_server._log.BeginScope(context);
                _server._log.Log(exception is null || expectedClose ? LogLevel.Information : LogLevel.Error,exception,
                    "FrameOutcome {Connection} {Transport} {Direction} {Class} {Opcode} {Outcome} {Detail} {FrameLength}",
                    Id,_kind,direction,cls,op,outcome,detail,raw.Length);
            }
            catch(Exception evidenceError){_server.RecordDiagnosticFailure(evidenceError);throw;}
        }
        private static bool NeedsAttention(string outcome,Exception? exception,bool expectedClose)=>
            exception is not null && !expectedClose || outcome is "Connected" or "PeerDisconnected" or "Disconnected" or "RejectedProtocol" or "RejectedFraming" or "DispatchFailed"
                or "SendFailed" or "SendEnqueueFailed" or "SocketError" or "ConnectionFailure" or "CommitOutcomeUnknown" or "ConnectionCleanupFailed";
        public ValueTask TraceFailureAsync(Exception error)=>Trace(_dispatchRaw,"ConnectionFailure",error.ToString(),
            payload:_dispatchPayload,correlation:_dispatchCorrelation,exception:error);
        public async ValueTask ReportCleanupFailureAsync(Exception error,string phase,Exception primary)
        {
            string detail=System.Text.Json.JsonSerializer.Serialize(new {Phase=phase,PrimaryError=primary.ToString()});
            try {await Trace(_dispatchRaw,"ConnectionCleanupFailed",detail,payload:_dispatchPayload,correlation:_dispatchCorrelation,exception:error);}
            catch(Exception evidenceError)
            {
                // Try the other mandatory channel independently if frame capture itself failed.
                Exception? loggerError=null;
                var context=RuntimeLogging.Context(_server._runId,_session.Id,_dispatchCorrelation?.TraceId,_dispatchCorrelation?.RequestTraceId,
                    _localEndpoint,_remoteEndpoint,_dispatchCorrelation?.RequestClass,_dispatchCorrelation?.RequestOpcode,
                    _dispatchCorrelation?.RequestSequence,_session.Snapshot);
                try
                {
                    using var scope=_server._log.BeginScope(context);
                    _server._log.LogError(error,"ConnectionCleanupFailed {Phase} {Connection} {PrimaryError}",phase,Id,primary.ToString());
                }
                catch(Exception failedLog){loggerError=failedLog;_server.RecordDiagnosticFailure(failedLog);}
                try
                {
                    Console.Error.WriteLine(System.Text.Json.JsonSerializer.Serialize(new {Outcome="ConnectionCleanupEvidenceFallback",Phase=phase,
                        Context=context,PrimaryError=DiagnosticException.Capture(primary),
                        CleanupError=DiagnosticException.Capture(error),EvidenceError=DiagnosticException.Capture(evidenceError),
                        LoggerError=loggerError is null ? null : DiagnosticException.Capture(loggerError)},JsonOptions));
                }
                catch(Exception stderrError){_server.RecordDiagnosticFailure(stderrError);} // Retain the first mandatory evidence failure even if stderr is unavailable.
            }
        }
        private Correlation ReceivedCorrelation(byte[] raw)
        {
            string id=Guid.NewGuid().ToString("N");
            byte? cls=raw.Length>0 ? raw[0] : null;
            ushort? op=raw.Length>=(_kind==TransportKind.Channel?2:3)
                ? _kind==TransportKind.Channel ? raw[1] : System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(1)) : null;
            ushort? sequence=_kind==TransportKind.Game && raw.Length>=13
                ? System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(11)) : null;
            return new(id,id,cls,op,sequence);
        }
        private FramePayload ProjectPayload(byte[] raw,PacketDirection direction)
        {
            // Pre-dispatch/canceled frames have no decoded local. This diagnostic projection is
            // bounded by the existing codec and expansion limits; it never changes acceptance.
            if(raw.Length==0)return new("NotApplicable");
            try {return ProjectPayload(PacketCodec.Decode(raw,_kind,direction,_server._options.MaximumFrameBytes));}
            catch(ProtocolException ex) {return new("Invalid",DecodeError:ex.Message);}
        }
        private FramePayload ProjectPayload(WirePacket packet)
        {
            byte[] plain=packet.Body;string encoding="wire";
            bool protectedChannel=packet.Transport==TransportKind.Channel && packet.Direction==PacketDirection.ServerToClient && packet.Opcode is 10 or 18;
            ushort? sequence=packet.Transport==TransportKind.Game ? packet.Sequence : null;
            bool compressed=packet.Compressed || protectedChannel;
            try
            {
                if(protectedChannel)
                {
                    encoding="channel-zlib-aes";
                    var state=_session.Snapshot.Get<ChannelHandshakeState>();
                    if(state==null || string.IsNullOrEmpty(state.Key))
                        return new("Unavailable",sequence,compressed,packet.Body,PlainBodyEncoding:encoding,
                            DecodeError:"Channel handshake state is unavailable");
                    plain=ChannelProtection.Unprotect(packet.Body,state.Key);
                }
                else if(packet.Transport==TransportKind.Channel && !(packet.Direction==PacketDirection.ClientToServer && packet.Opcode is 9 or 11 or 17
                    || packet.Direction==PacketDirection.ServerToClient && packet.Opcode==12))
                    return new("Unavailable",Body:packet.Body,DecodeError:"Channel payload encoding is not confirmed");
                else if(packet.Compressed){encoding="zlib";plain=Compression.Expand(packet.Body);}
                return new("Decoded",sequence,compressed,packet.Body,plain,encoding);
            }
            catch(ProtocolException ex)
            {return new("Invalid",sequence,compressed,packet.Body,PlainBodyEncoding:encoding,DecodeError:ex.Message);}
            catch(System.Security.Cryptography.CryptographicException)
            {return new("Invalid",sequence,compressed,packet.Body,PlainBodyEncoding:encoding,DecodeError:"Channel payload decryption failed");}
        }
        public void Cancel()
        {
            // Claim once, then enter the owner/cancellation callbacks without a connection lock.
            // COMMIT retirement can synchronously resume dispatch cancellation; holding a second
            // lock here would invert its order with the owner's publication gate.
            if(Interlocked.Exchange(ref _canceled,1)!=0)return;
            try
            {
                Exception? failure=null;
                try {_session.Cancel();}catch(Exception error){failure=error;}
                try {_closed.Cancel();}catch(Exception error){if(failure==null)failure=error;else _cancelSecondary=error;}
                if(failure!=null)System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
            }
            finally {_cancelCompleted.TrySetResult();}
        }
        private bool IsExpectedClose(Exception error)=>!ReferenceEquals(error,Volatile.Read(ref _server._diagnosticFailure))
            && IsClosing && error is OperationCanceledException or ChannelClosedException or ObjectDisposedException or SocketException;
        public async Task RunAsync()
        {
            Task receive=System.Threading.Tasks.Task.CompletedTask,send=receive,monitor=receive,dispatch=receive;
            Exception? failure=null;var secondary=new List<(string Phase,Exception Error)>();
            void Capture(Exception error,string phase)
            {
                if(failure==null)failure=error;
                else if(!ReferenceEquals(failure,error) && !secondary.Any(item=>ReferenceEquals(item.Error,error)))secondary.Add((phase,error));
            }
            async Task Cleanup(string phase,Func<Task> action,bool expectedCancellation=false)
            {
                try {await action();}
                catch(Exception error)
                {
                    if(expectedCancellation && IsExpectedClose(error))return;
                    Capture(error,phase);
                }
            }
            try
            {
                await Trace([],"Connected",_remoteEndpoint);
                receive=ReceiveAsync();send=SendAsync();monitor=MonitorPeerAsync();dispatch=OpenAndDispatchAsync();
                Task completed=await System.Threading.Tasks.Task.WhenAny(receive,dispatch,send,monitor,_session.Completion);
                await completed;
            }
            catch(Exception error)
            {
                if(!IsExpectedClose(error))Capture(error,"ConnectionRun");
            }
            finally
            {
                await Cleanup("Cancel",()=>{Cancel();return System.Threading.Tasks.Task.CompletedTask;});
                if(_cancelSecondary!=null)Capture(_cancelSecondary,"ConnectionTokenCancel");
                _received.Writer.TryComplete();_outbound.Writer.TryComplete();
                await Cleanup("SocketShutdown",()=>
                {
                    try {_socket.Shutdown(SocketShutdown.Both);}catch(SocketException){}catch(ObjectDisposedException){}
                    _socket.Dispose();return System.Threading.Tasks.Task.CompletedTask;
                });
                // No diagnostic call may bypass joining a socket task, the business owner, or its lifecycle release.
                await Cleanup("ReceiveJoin",()=>receive,true);await Cleanup("DispatchJoin",()=>dispatch,true);
                await Cleanup("SendJoin",()=>send,true);await Cleanup("PeerMonitorJoin",()=>monitor,true);
                await Cleanup("OwnerJoin",()=>_session.Completion);
                if(_session.UncertainCommit is {} fault)
                {
                    await Cleanup("CommitUncertaintyEvidence",async()=>
                    {
                        string detail=System.Text.Json.JsonSerializer.Serialize(new
                        {
                            fault.Phase,CommitResult=fault.Result,fault.SessionId,fault.EffectName,
                            Sequence=_dispatchSequence,CommandType=fault.Command.GetType().FullName,
                            Command=SafeCommitCommand(fault.Command),
                            ExceptionType=fault.Cause.GetType().FullName,Exception=fault.Cause.ToString()
                        });
                        await Trace(_dispatchRaw,"CommitOutcomeUnknown",detail,payload:_dispatchPayload,correlation:_dispatchCorrelation,exception:fault.Cause);
                    });
                }
                if(_server._lifecycle!=null)await Cleanup("LifecycleClosed",()=>_server._lifecycle.ClosedAsync(_kind,_session).AsTask());
                await Cleanup("ConnectionClosingEvidence",()=>Trace([],"ConnectionClosing","Owned socket tasks, owner and lifecycle joined").AsTask());
                while(_received.Reader.TryRead(out var frame))
                    await Cleanup("CanceledDispatchEvidence",()=>Trace(frame.Raw,"CanceledBeforeDispatch",correlation:frame.Correlation).AsTask());
                while(_outbound.Reader.TryRead(out var frame))
                    await Cleanup("CanceledSendEvidence",()=>Trace(frame.Raw,"CanceledBeforeSend",direction:PacketDirection.ServerToClient,
                        correlation:frame.Correlation,state:frame.State).AsTask());
                await Cleanup("DisconnectedEvidence",()=>Trace([],"Disconnected").AsTask());
            }
            foreach(var item in secondary)await ReportCleanupFailureAsync(item.Error,item.Phase,failure!);
            if(failure!=null)System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }
        private static object SafeCommitCommand(SessionCommand command)=>command switch
        {
            // These test-only transaction commands contain no credential material and existing
            // commit recovery tools consume their request/revision fields. Other command types
            // are represented by type only; recursive serialization could expose handshake keys.
            CounterCommand counter=>counter,
            AdjustmentCommand adjustment=>adjustment,
            _=>new {Type=command.GetType().FullName}
        };
        public bool Game=>_kind==TransportKind.Game;
        public RouteContext Context()=>Context((outcome,detail)=>Trace([],outcome,detail));
        private RouteContext Context(Func<string,string?,ValueTask> trace)=>new(_session,QueueSendAsync,trace)
        {
            ChannelId=_channelId,RemoteEndPoint=_remoteEndPoint,NativePartyNotices=_server.NativePartyNotices,
            // C143 often arrives while C120 is constructing the town. Observe it at send time.
            TownBootstrapQueued=_dispatchCorrelation?.RequestOpcode==120?HasQueuedTownBootstrap:null,
            NativeChannelInformation=_server.NativeChannelInformation,PetNames=_server.PetNames,NativeTownProfile140=_server.NativeTownProfile140,
            Proficiency=_server.Proficiency,Skills=_server.Skills,Guilds=_server.Guilds
        };
        private bool HasQueuedTownBootstrap()=>Volatile.Read(ref _queuedTownBootstraps)>0;
        private async Task OpenAndDispatchAsync()
        {
            if (_server._lifecycle != null)
                await _server._lifecycle.OpenedAsync(_kind,Context(),_closed.Token);
            await DispatchAsync();
        }
        private async Task ReceiveAsync()
        {
            byte[] buffer=new byte[_server._options.ReceiveChunkBytes];
            try
            {
                while(true)
                {
                    int count=await _socket.ReceiveAsync(buffer,SocketFlags.None,_closed.Token);
                    if(count==0) { _frames.Complete();return; }
                    var batch=_frames.Push(buffer.AsSpan(0,count)).Select(raw=>_native?.Inbound(raw) ?? raw).Select(raw=>new FrameEnvelope(raw,ReceivedCorrelation(raw))).ToArray();
                    foreach(var frame in batch) await Trace(frame.Raw,"Received",correlation:frame.Correlation);
                    for(int i=0;i<batch.Length;i++)
                    {
                        if(batch[i].Correlation is {RequestClass:1,RequestOpcode:143})
                            Interlocked.Increment(ref _queuedTownBootstraps);
                        try { await _received.Writer.WriteAsync(batch[i],_closed.Token); }
                        catch(OperationCanceledException)
                        { for(int j=i;j<batch.Length;j++)await Trace(batch[j].Raw,"CanceledBeforeEnqueue",correlation:batch[j].Correlation);throw; }
                        catch(ChannelClosedException)
                        { for(int j=i;j<batch.Length;j++)await Trace(batch[j].Raw,"CanceledBeforeEnqueue",correlation:batch[j].Correlation);throw; }
                    }
                }
            }
            catch(ProtocolException ex) { await Trace(_frames.PendingBytes,"RejectedFraming",ex.ToString(),exception:ex); }
            // Completing the queue can resume a pending writer inside a cancellation
            // callback, before linked-token notification finishes. It is still close.
            catch(ChannelClosedException) { }
            catch(Exception ex) when(IsClosing && ex is OperationCanceledException or SocketException or ObjectDisposedException or ChannelClosedException) { }
            catch(SocketException ex) { await Trace(_frames.PendingBytes,"SocketError",ex.SocketErrorCode.ToString(),exception:ex); }
            finally
            {
                Cancel();_received.Writer.TryComplete();
                if(_frames.BufferedBytes!=0) await Trace(_frames.PendingBytes,"IncompleteFrameOnClose","Partial TCP frame was not dispatched");
            }
        }
        private readonly IgnoredRequestBudget _ignored=new();
        private async Task DispatchAsync()
        {
            try
            {
                await foreach(var frame in _received.Reader.ReadAllAsync(_closed.Token))
                {
                    if(frame.Correlation is {RequestClass:1,RequestOpcode:143})
                        Interlocked.Decrement(ref _queuedTownBootstraps);
                    byte[] raw=frame.Raw;
                    FramePayload? payload=null;
                    SessionSnapshot? untouched=null;
                    try
                    {
                        _dispatchRaw=raw;
                        _dispatchCorrelation=frame.Correlation with {BeforeState=DiagnosticSessionState.Project(_session.Snapshot)};
                        _requestCorrelation.Value=_dispatchCorrelation;
                        _dispatchQueuedPackets=0;
                        _dispatchSequence=null;
                        _dispatchPayload=null;
                        WirePacket packet;
                        // 没有长度探测器的原生协议：解析失败时依次改用更长的候选长度重试（见下方 catch）。
                        var unprobed=new Queue<(byte[] Raw,WirePacket Packet)>();
                        if(_native?.Ready==true)
                        {
                            // Padded native body: let the route parser pick the real length (cheap parse probe, no side effects).
                            packet=PacketCodec.Decode(raw,_kind,PacketDirection.ClientToServer,_server._options.MaximumFrameBytes);
                            bool picked=false;
                            foreach(var cut in Serve100.Protocol.Native.NativeGameCodec.LengthCandidates(raw))
                            {
                                var trial=PacketCodec.Decode(cut,_kind,PacketDirection.ClientToServer,_server._options.MaximumFrameBytes);
                                var check=BodyProbes.For(trial.Opcode) ?? (_server._routes.TryGet(trial.Key,out var probe)?probe as IBodyProbe:null);
                                if(check==null){if(!picked){packet=trial;picked=true;}else unprobed.Enqueue((cut,trial));continue;}
                                if(check.Accepts(trial)){packet=trial;raw=cut;break;}
                            }
                        }
                        else packet=PacketCodec.Decode(raw,_kind,PacketDirection.ClientToServer,_server._options.MaximumFrameBytes);
                        _dispatchSequence=packet.Sequence;
                        _dispatchPayload=payload=ProjectPayload(packet);
                        await Trace(raw,"DispatchStarted",payload:payload);
                        if(_golden!=null&&_native?.Ready==true&&!GoldenReplay.PassThrough(packet))
                        {
                            string golden=await _golden.HandleAsync(packet,LocalChannelInformationPackets.ServerGroup,checked((byte)_channelId),QueueSendAsync,_closed.Token);
                            await Trace(raw,"GoldenReplay",golden,payload:payload);
                            await DispatchCompleted(raw,"GoldenReplay",golden,payload);continue;
                        }
                        if(!_server._routes.TryGet(packet.Key,out var handler))
                        {
                            await Trace(raw,"UnsupportedOpcode","PENDING; no reply sent",payload:payload);
                            await DispatchCompleted(raw,"UnsupportedOpcode","PENDING; no reply sent",payload);continue;
                        }
                        using var scope=_server._log.BeginScope(RuntimeLogging.Context(_server._runId,_session.Id,frame.Correlation.TraceId,
                            frame.Correlation.RequestTraceId,_localEndpoint,_remoteEndpoint,packet.Class,packet.Opcode,
                            _kind==TransportKind.Game ? packet.Sequence : null,_session.Snapshot));
                        RouteResult result;
                        while(true)
                        {
                            var before=_session.Snapshot;
                            untouched=before;
                            try
                            {
                                result=await handler.HandleAsync(packet,Context((outcome,detail)=>Trace(raw,outcome,detail,payload:payload)),_closed.Token);
                                break;
                            }
                            // 原生补零长度猜短了：只在没发出任何包、会话状态未变时换下一个候选长度重试，不会重复执行。
                            catch(ProtocolException retryEx) when(unprobed.Count>0&&Volatile.Read(ref _dispatchQueuedPackets)==0&&ReferenceEquals(before,_session.Snapshot))
                            {
                                await Trace(raw,"NativeLengthRetry",retryEx.Message,payload:payload);
                                (raw,packet)=unprobed.Dequeue();
                                _dispatchPayload=payload=ProjectPayload(packet);
                            }
                        }
                        await Trace(raw,result.Outcome,result.Detail,payload:payload);
                        await DispatchCompleted(raw,result.Outcome,result.Detail,payload);
                    }
                    catch(ProtocolException ex)
                    {
                        payload=payload is {} decoded ? decoded with {ParseError=ex.Message} : null;
                        await Trace(raw,"RejectedProtocol",ex.Message,payload:payload,exception:ex);
                        await DispatchCompleted(raw,"RejectedProtocol",ex.Message,payload);
                        // 已登录玩家点到我们看不懂的功能时只忽略这一个请求，不踢下线。封包本身已正确解码，
                        // 且没有回过包、会话状态没变，才算没有副作用；短时间内反复出错仍然断开。
                        if(untouched is not null&&_native?.Ready==true&&Volatile.Read(ref _dispatchQueuedPackets)==0
                            &&ReferenceEquals(untouched,_session.Snapshot)&&untouched.Get<Serve100.Game.LocalAccountSnapshot>() is not null
                            &&IgnoredRequestBudget.Recoverable(ex.Message)&&_ignored.Allow())continue;
                        Cancel();return;
                    }
                    catch(OperationCanceledException ex)
                    {await Trace(raw,"CanceledDuringDispatch",payload:payload,exception:ex);await DispatchCompleted(raw,"Canceled",ex.Message,payload);throw;}
                    catch(ChannelClosedException ex) when(IsClosing)
                    {await Trace(raw,"CanceledDuringDispatch",payload:payload,exception:ex);await DispatchCompleted(raw,"Canceled",ex.Message,payload);return;}
                    catch(Exception) when(_session.UncertainCommit!=null) {return;} // Recorded once after owner cleanup.
                    catch(Exception ex) {await Trace(raw,"DispatchFailed",ex.ToString(),payload:payload,exception:ex);throw;}
                    finally {_requestCorrelation.Value=null;}
                }
            }
            catch(OperationCanceledException) when(IsClosing) { }
            finally { Cancel(); }
        }
        private ValueTask DispatchCompleted(byte[] raw,string result,string? reason,FramePayload? payload)=>Trace(raw,"DispatchCompleted",
            System.Text.Json.JsonSerializer.Serialize(new {Result=result,Reason=reason,QueuedPackets=Volatile.Read(ref _dispatchQueuedPackets)}),payload:payload);
        private async ValueTask QueueSendAsync(byte[] raw,CancellationToken token)
        {
            var request=_requestCorrelation.Value;
            var correlation=new Correlation(Guid.NewGuid().ToString("N"),request?.TraceId,request?.RequestClass,request?.RequestOpcode,request?.RequestSequence,request?.BeforeState);
            var state=DiagnosticSessionState.Project(_session.Snapshot);
            try
            {
                _ = PacketCodec.Decode(raw,_kind,PacketDirection.ServerToClient,_server._options.MaximumFrameBytes);
                if(!_session.Snapshot.Active) throw new OperationCanceledException("Session closed");
                using var linked=CancellationTokenSource.CreateLinkedTokenSource(token,_closed.Token);
                await _sendGate.WaitAsync(linked.Token);
                try { await _outbound.Writer.WriteAsync(new((byte[])raw.Clone(),correlation,state),linked.Token); }
                finally { _sendGate.Release(); }
                if(request!=null)Interlocked.Increment(ref _dispatchQueuedPackets);
                await Trace(raw,"SendEnqueued",direction:PacketDirection.ServerToClient,correlation:correlation,state:state);
            }
            catch(Exception ex)
            {await Trace(raw,"SendEnqueueFailed",ex.ToString(),PacketDirection.ServerToClient,correlation:correlation,exception:ex,state:state);throw;}
        }
        private static readonly HashSet<ushort> DropOps=(Environment.GetEnvironmentVariable("SERVE100_NATIVE_DROP_OPS")??"")
            .Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries).Select(ushort.Parse).ToHashSet();
        private async Task SendAsync()
        {
            try
            {
                await foreach(var frame in _outbound.Reader.ReadAllAsync(_closed.Token))
                {
                    byte[] raw=frame.Raw;
                    // 调试开关 SERVE100_NATIVE_DROP_OPS=97,99,...：原生模式下不发这些 class0 推送，用于排查多发的包。
                    if(_native!=null&&raw.Length>=3&&raw[0]==0&&DropOps.Contains(System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(1))))
                    {await Trace(raw,"DroppedByDebugSwitch",direction:PacketDirection.ServerToClient,correlation:frame.Correlation,state:frame.State);continue;}
                    var payload=ProjectPayload(raw,PacketDirection.ServerToClient);
                    byte[] wire=_native?.Outbound(raw) ?? raw;
                    if(!_session.Snapshot.Active)
                    {await Trace(raw,"CanceledBeforeSend",direction:PacketDirection.ServerToClient,payload:payload,correlation:frame.Correlation,state:frame.State);return;}
                    int sent=0;
                    try
                    {
                        await Trace(raw,"Sending",direction:PacketDirection.ServerToClient,payload:payload,correlation:frame.Correlation,state:frame.State);
                        while(sent<wire.Length)
                        {
                            if(!_session.Snapshot.Active)
                            {
                                await Trace(raw,"SendFailed",$"retired owner after Sending; sent={sent}/{raw.Length}",PacketDirection.ServerToClient,payload,
                                    frame.Correlation,state:frame.State);
                                return;
                            }
                            int n=await _socket.SendAsync(wire.AsMemory(sent),SocketFlags.None,_closed.Token);
                            if(n==0) throw new IOException("Socket stopped sending"); sent+=n;
                        }
                        await Trace(raw,"Sent",direction:PacketDirection.ServerToClient,payload:payload,correlation:frame.Correlation,state:frame.State);
                    }
                    catch(Exception ex) when(ex is OperationCanceledException or SocketException or ObjectDisposedException or IOException)
                    {await Trace(raw,"SendFailed",$"sent={sent}/{raw.Length}; {ex}",PacketDirection.ServerToClient,payload,
                        frame.Correlation,ex,frame.State);throw;}
                }
            }
            catch(Exception ex) when(IsClosing && ex is OperationCanceledException or SocketException or ObjectDisposedException) { }
            catch(SocketException ex) { await Trace([],"SocketError",ex.SocketErrorCode.ToString(),PacketDirection.ServerToClient,exception:ex); }
            finally { Cancel(); }
        }
        private async Task MonitorPeerAsync()
        {
            // A blocked bounded queue must not prevent FIN from canceling in-flight commands.
            try
            {
                await WaitForPeerEofAsync(_socket,_closed.Token);
                Cancel();await Trace([],"PeerDisconnected");
            }
            catch(Exception ex) when(IsClosing && ex is OperationCanceledException or SocketException or ObjectDisposedException) { }
            finally { Cancel(); }
        }
        public async ValueTask DisposeAsync()
        {
            Cancel();
            // Owner cancellation can synchronously finish RunAsync and enter
            // this cleanup before the first Cancel reaches _closed.Cancel().
            // Pin the source until both cancellations return, without holding
            // a connection lock across owner callbacks.
            await _cancelCompleted.Task;
            _socket.Dispose();await _session.DisposeAsync();_closed.Dispose();_sendGate.Dispose();
        }
    }
}
