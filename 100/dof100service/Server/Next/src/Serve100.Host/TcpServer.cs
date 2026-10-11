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
    private readonly ServerOptions _options;
    private readonly RouteRegistry _routes;
    private readonly IDiagnosticSink _diagnostics;
    private readonly ILogger _log;
    private readonly Func<GameSession> _sessionFactory;
    private readonly IConnectionLifecycle? _lifecycle;
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentDictionary<string,Connection> _connections = new();
    private readonly List<Socket> _listeners = [];
    private readonly List<Task> _acceptors = [];
    private readonly SemaphoreSlim _slots;
    private int _waitingForSlot;
    private int _started;
    private readonly object _disposeGate=new();
    private Task? _disposeTask;
    private long _closed;
    public int ChannelPort { get; private set; }
    public int GamePort { get; private set; }
    public int ActiveConnections => _connections.Count;
    public int ClosingConnections => _connections.Values.Count(c=>c.IsClosing);
    public int WaitingForConnectionSlot => Volatile.Read(ref _waitingForSlot);
    public int AvailableConnectionSlots => _slots.CurrentCount;
    public long ClosedConnections => Interlocked.Read(ref _closed);
    public TcpServer(ServerOptions options, RouteRegistry routes, IDiagnosticSink diagnostics, ILogger log,
        Func<GameSession>? sessionFactory = null, IConnectionLifecycle? lifecycle = null)
    {
        options.Validate(); _options=options; _routes=routes;_diagnostics=diagnostics;_log=log;
        _sessionFactory=sessionFactory ?? (()=>new GameSession(options.SessionQueueCapacity,new FoundationExecutor()));
        _lifecycle=lifecycle;
        _slots=new(options.MaximumConnections,options.MaximumConnections);
    }
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref _started,1) != 0) throw new InvalidOperationException("Server already started");
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var (kind,port) in new[]{(TransportKind.Channel,_options.ChannelPort),(TransportKind.Game,_options.GamePort)})
            {
                var listener=new Socket(IPAddress.Parse(_options.Address).AddressFamily,SocketType.Stream,ProtocolType.Tcp);
                _listeners.Add(listener); listener.Bind(new IPEndPoint(IPAddress.Parse(_options.Address),port)); listener.Listen(_options.MaximumConnections);
                int actual=((IPEndPoint)listener.LocalEndPoint!).Port;
                if(kind==TransportKind.Channel) ChannelPort=actual; else GamePort=actual;
                _acceptors.Add(AcceptAsync(listener,kind));
                _log.LogInformation("ListenerReady {Transport} {Address} {Port}",kind,_options.Address,actual);
            }
        }
        catch { await StopAsync(); throw; }
    }
    private async Task AcceptAsync(Socket listener,TransportKind kind)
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
                    Interlocked.Increment(ref _waitingForSlot);
                    try {await _slots.WaitAsync(_stop.Token);ownsSlot=true;}
                    finally {Interlocked.Decrement(ref _waitingForSlot);}
                    _stop.Token.ThrowIfCancellationRequested();
                    session=_sessionFactory() ?? throw new InvalidOperationException("Session factory returned null");
                    _stop.Token.ThrowIfCancellationRequested();
                    connection=new Connection(this,socket,kind,session);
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
                        "ConnectionAdmissionFailure",ex.ToString()),CancellationToken.None);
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
        catch(Exception ex) { _log.LogError(ex,"ListenerFailed {Transport}",kind); _stop.Cancel(); throw; }
    }
    private async Task RunConnectionAsync(Connection c)
    {
        try { await c.RunAsync(); }
        catch(Exception ex)
        {
            _log.LogError(ex,"ConnectionFailed {Connection}",c.Id);
            await _diagnostics.RecordAsync(new(DateTimeOffset.UtcNow,c.Id,"Connection","Internal",null,null,[],"ConnectionFailure",ex.ToString()),CancellationToken.None);
        }
        finally
        {
            try { await c.DisposeAsync(); }
            finally { _connections.TryRemove(c.Id,out _); _slots.Release(); Interlocked.Increment(ref _closed); }
        }
    }
    public async Task StopAsync()
    {
        _stop.Cancel(); foreach(var listener in _listeners) listener.Dispose();
        foreach(var connection in _connections.Values) connection.Cancel();
        await Task.WhenAll(_acceptors);
        // Accept loops have ended, so this snapshot cannot miss a newly accepted connection.
        await Task.WhenAll(_connections.Values.Select(c=>c.Task));
        _log.LogInformation("ServerStopped {RemainingConnections}",ActiveConnections);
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
    private async Task CompleteDisposeAsync(TaskCompletionSource completion)
    {
        try {await StopAsync();_stop.Dispose();_slots.Dispose();completion.TrySetResult();}
        catch(Exception ex){completion.TrySetException(ex);}
    }

    private sealed class Connection : IAsyncDisposable
    {
        private readonly TcpServer _server;
        private readonly Socket _socket;
        private readonly TransportKind _kind;
        private readonly GameSession _session;
        private readonly CancellationTokenSource _closed;
        private readonly Channel<byte[]> _received, _outbound;
        private readonly FrameAccumulator _frames;
        private int _canceled;
        private byte[] _dispatchRaw=[];
        private ushort? _dispatchSequence;
        private FramePayload? _dispatchPayload;
        public bool IsClosing=>Volatile.Read(ref _canceled)!=0 || _closed.IsCancellationRequested;
        public string Id { get; }=Guid.NewGuid().ToString("N");
        public Task Task { get; set; }=System.Threading.Tasks.Task.CompletedTask;
        public Connection(TcpServer server,Socket socket,TransportKind kind,GameSession session)
        {
            _server=server;_socket=socket;_kind=kind;_session=session;
            _closed=CancellationTokenSource.CreateLinkedTokenSource(server._stop.Token);
            _received=Queue(server._options.ReceiveQueueCapacity);_outbound=Queue(server._options.SendQueueCapacity);
            _frames=new(kind,PacketDirection.ClientToServer,server._options.MaximumFrameBytes,server._options.ReceiveChunkBytes);
        }
        private static Channel<byte[]> Queue(int n)=>Channel.CreateBounded<byte[]>(new BoundedChannelOptions(n)
        {SingleReader=true,SingleWriter=true,FullMode=BoundedChannelFullMode.Wait,AllowSynchronousContinuations=false});
        private async ValueTask Trace(byte[] raw,string outcome,string? detail=null,PacketDirection direction=PacketDirection.ClientToServer,
            FramePayload? payload=null)
        {
            byte? cls=raw.Length>0?raw[0]:null;
            ushort? op=raw.Length>=(_kind==TransportKind.Channel?2:3)
                ? _kind==TransportKind.Channel?raw[1]:System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(1)):null;
            await _server._diagnostics.RecordAsync(new(DateTimeOffset.UtcNow,Id,_kind.ToString(),direction.ToString(),cls,op,raw,outcome,detail,
                payload ?? ProjectPayload(raw,direction)),CancellationToken.None);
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
            _session.Cancel();_closed.Cancel();
        }
        public async Task RunAsync()
        {
            await Trace([],"Connected",_socket.RemoteEndPoint?.ToString());
            Task receive=ReceiveAsync(),send=SendAsync(),monitor=MonitorPeerAsync(),dispatch=OpenAndDispatchAsync();
            try { await System.Threading.Tasks.Task.WhenAny(receive,dispatch,send,monitor,_session.Completion); }
            finally
            {
                Cancel();_received.Writer.TryComplete();_outbound.Writer.TryComplete();
                try { _socket.Shutdown(SocketShutdown.Both); } catch(SocketException) { }
                catch(ObjectDisposedException) { }
                _socket.Dispose();
                // All owned tasks are joined. No fire-and-forget handlers or queued mutations survive close.
                try { await System.Threading.Tasks.Task.WhenAll(receive,dispatch,send,monitor); }
                finally
                {
                    while(_received.Reader.TryRead(out var raw)) await Trace(raw,"CanceledBeforeDispatch");
                    while(_outbound.Reader.TryRead(out var raw)) await Trace(raw,"CanceledBeforeSend",direction:PacketDirection.ServerToClient);
                    // A canceled handler may finish before the owner records its commit cause.
                    // Join the owner and bind its terminal evidence to the actual in-flight frame.
                    await _session.Completion;
                    try
                    {
                    if(_session.UncertainCommit is {} fault)
                    {
                        string detail=System.Text.Json.JsonSerializer.Serialize(new
                        {
                            fault.Phase,CommitResult=fault.Result,fault.SessionId,fault.EffectName,
                            Sequence=_dispatchSequence,CommandType=fault.Command.GetType().FullName,
                            Command=System.Text.Json.JsonSerializer.SerializeToElement(fault.Command,fault.Command.GetType()),
                            ExceptionType=fault.Cause.GetType().FullName,Exception=fault.Cause.ToString()
                        });
                        await Trace(_dispatchRaw,"CommitOutcomeUnknown",detail,payload:_dispatchPayload);
                    }
                    }
                    finally
                    {
                        try
                        {
                            if (_server._lifecycle != null)
                                await _server._lifecycle.ClosedAsync(_kind,_session);
                        }
                        finally { await Trace([],"Disconnected"); }
                    }
                }
            }
        }
        private async Task OpenAndDispatchAsync()
        {
            if (_server._lifecycle != null)
                await _server._lifecycle.OpenedAsync(_kind,new(_session,QueueSendAsync,
                    (outcome,detail)=>Trace([],outcome,detail)),_closed.Token);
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
                    var batch=_frames.Push(buffer.AsSpan(0,count));
                    foreach(var frame in batch) await Trace(frame,"Received");
                    for(int i=0;i<batch.Count;i++)
                    {
                        try { await _received.Writer.WriteAsync(batch[i],_closed.Token); }
                        catch(OperationCanceledException)
                        { for(int j=i;j<batch.Count;j++)await Trace(batch[j],"CanceledBeforeEnqueue");throw; }
                        catch(ChannelClosedException)
                        { for(int j=i;j<batch.Count;j++)await Trace(batch[j],"CanceledBeforeEnqueue");throw; }
                    }
                }
            }
            catch(ProtocolException ex) { await Trace(_frames.PendingBytes,"RejectedFraming",ex.Message); }
            // Completing the queue can resume a pending writer inside a cancellation
            // callback, before linked-token notification finishes. It is still close.
            catch(ChannelClosedException) { }
            catch(Exception ex) when(IsClosing && ex is OperationCanceledException or SocketException or ObjectDisposedException or ChannelClosedException) { }
            catch(SocketException ex) { await Trace(_frames.PendingBytes,"SocketError",ex.SocketErrorCode.ToString()); }
            finally
            {
                Cancel();_received.Writer.TryComplete();
                if(_frames.BufferedBytes!=0) await Trace(_frames.PendingBytes,"IncompleteFrameOnClose","Partial TCP frame was not dispatched");
            }
        }
        private async Task DispatchAsync()
        {
            try
            {
                await foreach(var raw in _received.Reader.ReadAllAsync(_closed.Token))
                {
                    FramePayload? payload=null;
                    try
                    {
                        _dispatchRaw=raw;
                        _dispatchPayload=null;
                        var packet=PacketCodec.Decode(raw,_kind,PacketDirection.ClientToServer,_server._options.MaximumFrameBytes);
                        _dispatchSequence=packet.Sequence;
                        _dispatchPayload=payload=ProjectPayload(packet);
                        if(!_server._routes.TryGet(packet.Key,out var handler)) { await Trace(raw,"UnsupportedOpcode","PENDING; no reply sent",payload:payload);continue; }
                        var result=await handler.HandleAsync(packet,new(_session,QueueSendAsync,(outcome,detail)=>Trace(raw,outcome,detail,payload:payload)),_closed.Token);
                        await Trace(raw,result.Outcome,result.Detail,payload:payload);
                    }
                    catch(ProtocolException ex) { await Trace(raw,"RejectedProtocol",ex.Message,payload:payload is {} decoded ? decoded with {ParseError=ex.Message} : null);Cancel();return; }
                    catch(OperationCanceledException) { await Trace(raw,"CanceledDuringDispatch",payload:payload);throw; }
                    catch(ChannelClosedException) when(IsClosing) { await Trace(raw,"CanceledDuringDispatch",payload:payload);return; }
                    catch(Exception) when(_session.UncertainCommit!=null) {return;} // Recorded once after owner cleanup.
                }
            }
            catch(OperationCanceledException) when(IsClosing) { }
            finally { Cancel(); }
        }
        private async ValueTask QueueSendAsync(byte[] raw,CancellationToken token)
        {
            _ = PacketCodec.Decode(raw,_kind,PacketDirection.ServerToClient,_server._options.MaximumFrameBytes);
            try
            {
                if(!_session.Snapshot.Active) throw new OperationCanceledException("Session closed");
                using var linked=CancellationTokenSource.CreateLinkedTokenSource(token,_closed.Token);
                await _outbound.Writer.WriteAsync((byte[])raw.Clone(),linked.Token);
            }
            catch(Exception ex) when(ex is OperationCanceledException or ChannelClosedException)
            {await Trace(raw,"SendEnqueueFailed",ex.GetType().Name,PacketDirection.ServerToClient);throw;}
        }
        private async Task SendAsync()
        {
            try
            {
                await foreach(var raw in _outbound.Reader.ReadAllAsync(_closed.Token))
                {
                    var payload=ProjectPayload(raw,PacketDirection.ServerToClient);
                    if(!_session.Snapshot.Active)
                    {await Trace(raw,"CanceledBeforeSend",direction:PacketDirection.ServerToClient,payload:payload);return;}
                    int sent=0;
                    try
                    {
                        await Trace(raw,"Sending",direction:PacketDirection.ServerToClient,payload:payload);
                        while(sent<raw.Length)
                        {
                            if(!_session.Snapshot.Active)
                            {
                                await Trace(raw,"SendFailed",$"retired owner after Sending; sent={sent}/{raw.Length}",PacketDirection.ServerToClient,payload);
                                return;
                            }
                            int n=await _socket.SendAsync(raw.AsMemory(sent),SocketFlags.None,_closed.Token);
                            if(n==0) throw new IOException("Socket stopped sending"); sent+=n;
                        }
                        await Trace(raw,"Sent",direction:PacketDirection.ServerToClient,payload:payload);
                    }
                    catch(Exception ex) when(ex is OperationCanceledException or SocketException or ObjectDisposedException or IOException)
                    {await Trace(raw,"SendFailed",$"sent={sent}/{raw.Length}; {ex.GetType().Name}",PacketDirection.ServerToClient,payload);throw;}
                }
            }
            catch(Exception ex) when(IsClosing && ex is OperationCanceledException or SocketException or ObjectDisposedException) { }
            catch(SocketException ex) { await Trace([],"SocketError",ex.SocketErrorCode.ToString(),PacketDirection.ServerToClient); }
            finally { Cancel(); }
        }
        private async Task MonitorPeerAsync()
        {
            // A blocked bounded queue must not prevent FIN from canceling in-flight commands.
            using var timer=new PeriodicTimer(TimeSpan.FromMilliseconds(50));
            try
            {
                while(await timer.WaitForNextTickAsync(_closed.Token))
                    if(_socket.Poll(0,SelectMode.SelectRead) && _socket.Available==0) { Cancel();return; }
            }
            catch(Exception ex) when(IsClosing && ex is OperationCanceledException or SocketException or ObjectDisposedException) { }
            finally { Cancel(); }
        }
        public async ValueTask DisposeAsync() { Cancel();_socket.Dispose();await _session.DisposeAsync();_closed.Dispose(); }
    }
}
