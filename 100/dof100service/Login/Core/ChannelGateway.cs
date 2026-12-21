using System.Net;
using System.Net.Sockets;

namespace DnfLogin;

/// <summary>
/// 外网登录的频道入口：客户端的 TCLS 登录入口必须是本机回环，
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
