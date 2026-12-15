using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace DnfConsole;

/// <summary>
/// 三种运行模式（参考 act4 控制台的“本机 / 局域网 / 公网”三合一）：
/// <list type="bullet">
/// <item>Local：服务端只绑回环，本机玩。</item>
/// <item>Host：本机当服务器，服务端绑 0.0.0.0，局域网和公网（放通端口后）都能连。</item>
/// <item>Remote：本机只开游戏，连别人的/云上的服务器。</item>
/// </list>
/// 客户端被精简启动器固定连 127.0.0.2:7001，服务端频道列表也只发 127.0.0.1，
/// 所以远程模式不改客户端也不改服务端地址：控制台在本机回环上开 TCP 转发，把这些端口原样转到远程服务器。
/// </summary>
internal enum RunMode { Local, Host, Remote }

internal static class NetPorts
{
    /// <summary>服务端对外的全部 TCP 端口：频道 7001、普通频道 10019、自由决斗 10501、排位决斗 10252、深渊 10063（ServerOptions.ConfigureLocalGameChannels 的默认值）。</summary>
    public static readonly int[] All = [7001, 10019, 10501, 10252, 10063];
    /// <summary>客户端会连的回环地址：TCLS 票据给 127.0.0.2，频道列表/切频道给 127.0.0.1。</summary>
    public static readonly IPAddress[] LoopbackTargets = [IPAddress.Parse("127.0.0.1"), IPAddress.Parse("127.0.0.2")];
    public const string FirewallRule = "DNF100 服务端";
    public const string PartyUdpFirewallRule = "DNF100 服务端 UDP";
    /// <summary>组队 NoPack 探测/中继的默认 UDP 端口范围；与服务端 Party 配置默认值一致。</summary>
    public const string PartyUdpPortList = "12311-12312,30000-30499";

    public static string PortList => string.Join(",", All);
}

/// <summary>远程模式的本机转发器：127.0.0.1/127.0.0.2 上的服务端端口 → 远程服务器同端口，原样双向拷贝。</summary>
internal sealed class TcpRelay : IAsyncDisposable
{
    readonly IPAddress _remote;
    readonly Action<string, LogKind> _log;
    readonly List<TcpListener> _listeners = [];
    readonly ConcurrentDictionary<int, (TcpClient A, TcpClient B)> _links = new();
    readonly CancellationTokenSource _stop = new();
    int _nextId;

    public string RemoteText { get; }
    public int Active => _links.Count;
    public long TotalConnections;

    TcpRelay(IPAddress remote, string remoteText, Action<string, LogKind> log) { _remote = remote; RemoteText = remoteText; _log = log; }

    public static async Task<IPAddress> ResolveAsync(string host)
    {
        host = host.Trim();
        if (IPAddress.TryParse(host, out var ip)) return ip;
        var all = await Dns.GetHostAddressesAsync(host);
        return all.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork)
            ?? throw new InvalidOperationException($"域名 {host} 没有解析到 IPv4 地址");
    }

    /// <summary>逐个端口试连远程服务器，返回连不上的端口。</summary>
    public static async Task<List<int>> ProbeAsync(IPAddress remote, IEnumerable<int> ports, TimeSpan timeout)
    {
        var tasks = ports.Select(async port =>
        {
            using var c = new TcpClient();
            using var cts = new CancellationTokenSource(timeout);
            try { await c.ConnectAsync(remote, port, cts.Token); return (port, ok: true); }
            catch { return (port, ok: false); }
        }).ToArray();
        return (await Task.WhenAll(tasks)).Where(r => !r.ok).Select(r => r.port).ToList();
    }

    public static TcpRelay Start(IPAddress remote, string remoteText, Action<string, LogKind> log)
    {
        var relay = new TcpRelay(remote, remoteText, log);
        try
        {
            foreach (var local in NetPorts.LoopbackTargets)
                foreach (int port in NetPorts.All)
                {
                    var l = new TcpListener(local, port);
                    l.Server.ExclusiveAddressUse = true;
                    l.Start();
                    relay._listeners.Add(l);
                }
        }
        catch (SocketException e) when (e.SocketErrorCode == SocketError.AddressAlreadyInUse)
        {
            relay._stop.Cancel();
            foreach (var l in relay._listeners) l.Stop();
            throw new InvalidOperationException("本机端口被占用（多半是本机服务端或成品服还在跑），先停掉再用远程模式。");
        }
        foreach (var l in relay._listeners) _ = relay.AcceptLoop(l);
        return relay;
    }

    async Task AcceptLoop(TcpListener listener)
    {
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var client = await listener.AcceptTcpClientAsync(_stop.Token);
                _ = Pipe(client, port);
            }
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or SocketException) { }
    }

    async Task Pipe(TcpClient client, int port)
    {
        int id = Interlocked.Increment(ref _nextId);
        Interlocked.Increment(ref TotalConnections);
        var server = new TcpClient();
        client.NoDelay = server.NoDelay = true;
        _links[id] = (client, server);
        using var life = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        var sw = Stopwatch.StartNew();
        try
        {
            using (var dial = CancellationTokenSource.CreateLinkedTokenSource(life.Token))
            {
                dial.CancelAfter(TimeSpan.FromSeconds(10));
                await server.ConnectAsync(_remote, port, dial.Token);
            }
            _log($"转发: 连上 {RemoteText}:{port}（连接延迟 {sw.ElapsedMilliseconds} ms）", LogKind.Muted);
            var a = client.GetStream(); var b = server.GetStream();
            var up = Copy(a, b, server, life); var down = Copy(b, a, client, life);
            await Task.WhenAny(up, down);
            life.CancelAfter(TimeSpan.FromSeconds(2)); // 一侧结束后给另一侧把剩余数据写完的时间
            await Task.WhenAll(up, down);
        }
        catch (Exception e) when (!_stop.IsCancellationRequested)
        {
            _log($"转发: {RemoteText}:{port} 失败：{e.Message}", LogKind.Warn);
        }
        catch { }
        finally
        {
            _links.TryRemove(id, out _);
            client.Dispose(); server.Dispose();
        }
    }

    static async Task Copy(Stream from, Stream to, TcpClient target, CancellationTokenSource life)
    {
        var buf = new byte[65536];
        try
        {
            int n;
            while ((n = await from.ReadAsync(buf, life.Token)) > 0) await to.WriteAsync(buf.AsMemory(0, n), life.Token);
            try { target.Client.Shutdown(SocketShutdown.Send); } catch { }
        }
        catch { life.Cancel(); }
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        foreach (var l in _listeners) l.Stop();
        foreach (var (a, b) in _links.Values) { a.Dispose(); b.Dispose(); }
        _links.Clear();
        await Task.CompletedTask;
    }
}

internal static class NetInfo
{
    /// <summary>本机可用的局域网 IPv4（排除回环、虚拟网卡的 169.254）。</summary>
    public static List<string> LanAddresses() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Select(a => a.Address)
            .Where(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a) && !a.ToString().StartsWith("169.254."))
            .Select(a => a.ToString()).Distinct().ToList();

    /// <summary>查公网 IP（只在用户点按钮时调用）。依次试几个公开的回显服务。</summary>
    public static async Task<string?> PublicAddressAsync()
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(6) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("DnfConsole");
        foreach (var url in new[] { "https://api.ipify.org", "https://ifconfig.me/ip", "https://myip.ipip.net/s" })
        {
            try
            {
                var text = (await http.GetStringAsync(url)).Trim();
                if (IPAddress.TryParse(text, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork) return text;
            }
            catch { }
        }
        return null;
    }

    /// <summary>Windows 防火墙入站放行服务端端口（控制台以管理员运行）。规则已存在时先删再加，保证端口列表最新。</summary>
    public static async Task<(bool Ok, string Output)> OpenFirewallAsync()
    {
        await RunNetsh($"advfirewall firewall delete rule name=\"{NetPorts.FirewallRule}\"");
        await RunNetsh($"advfirewall firewall delete rule name=\"{NetPorts.PartyUdpFirewallRule}\"");
        var tcp=await RunNetsh($"advfirewall firewall add rule name=\"{NetPorts.FirewallRule}\" dir=in action=allow protocol=TCP localport={NetPorts.PortList} profile=any");
        var udp=await RunNetsh($"advfirewall firewall add rule name=\"{NetPorts.PartyUdpFirewallRule}\" dir=in action=allow protocol=UDP localport={NetPorts.PartyUdpPortList} profile=any");
        return (tcp.Item1&&udp.Item1,(tcp.Item2+" "+udp.Item2).Trim());
    }

    static async Task<(bool, string)> RunNetsh(string args)
    {
        var psi = new ProcessStartInfo("netsh.exe", args)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.GetEncoding(936),
        };
        using var p = Process.Start(psi)!;
        string o = await p.StandardOutput.ReadToEndAsync() + await p.StandardError.ReadToEndAsync();
        await p.WaitForExitAsync();
        return (p.ExitCode == 0, o.Trim());
    }
}

/// <summary>
/// 外网登录的频道入口（照 115 的 ChannelGateway）：客户端的 TCLS 登录入口必须是本机回环，
/// 这里在 127.0.0.2 上开一个 4 位端口，把 7001 频道流原样转到云服；游戏端口由服务端下发公网地址，客户端直连。
/// </summary>
internal sealed class ChannelGateway : IDisposable
{
    public static readonly IPAddress LocalAddress = IPAddress.Parse("127.0.0.2");
    readonly TcpListener _listener;
    readonly CancellationTokenSource _stop = new();
    readonly string _host;
    readonly int _port;
    readonly Action<string> _log;
    public int LocalPort { get; }

    public ChannelGateway(string host, int port, Action<string> log)
    {
        _host = host; _port = port; _log = log;
        // TCLS 登录桩只接受 4 位端口；优先 7001，被占用就在 7002~9999 里找空闲的。
        foreach (int candidate in new[] { 7001 }.Concat(Enumerable.Range(7002, 2998)))
        {
            var l = new TcpListener(LocalAddress, candidate);
            try { l.Start(); _listener = l; LocalPort = candidate; break; }
            catch (SocketException) { }
        }
        if (_listener is null) throw new InvalidOperationException("本机 7001~9999 没有空闲端口给频道转发");
        _ = AcceptLoop();
    }

    async Task AcceptLoop()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                _ = Forward(client);
            }
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or SocketException) { }
    }

    async Task Forward(TcpClient client)
    {
        using (client)
        using (var upstream = new TcpClient())
        {
            try
            {
                using var life = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                using (var dial = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token))
                {
                    dial.CancelAfter(TimeSpan.FromSeconds(10));
                    await upstream.ConnectAsync(_host, _port, dial.Token);
                }
                client.NoDelay = upstream.NoDelay = true;
                _log($"频道转发：已连上 {_host}:{_port}");
                var a = client.GetStream(); var b = upstream.GetStream();
                var up = Pump(a, b, upstream.Client, life.Token); var down = Pump(b, a, client.Client, life.Token);
                var first = await Task.WhenAny(up, down);
                if (first.IsFaulted) life.Cancel();
                await Task.WhenAll(up, down);
            }
            catch (Exception e) when (!_stop.IsCancellationRequested) { _log($"频道转发失败：{e.Message}"); }
            catch { }
        }
    }

    static async Task Pump(NetworkStream from, NetworkStream to, Socket target, CancellationToken token)
    {
        var buf = new byte[32768];
        int n;
        while ((n = await from.ReadAsync(buf, token)) > 0) await to.WriteAsync(buf.AsMemory(0, n), token);
        try { target.Shutdown(SocketShutdown.Send); } catch { }
    }

    public void Dispose() { _stop.Cancel(); _listener.Stop(); }
}
