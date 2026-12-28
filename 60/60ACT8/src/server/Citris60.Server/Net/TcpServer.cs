using System.Net;
using System.Net.Sockets;

namespace Citris60.Server;

/// <summary>
/// TCP 监听服务与连接读写辅助工具（对应 C++ net/tcp.h 与 net/tcp.cpp）。
/// </summary>
public sealed class TcpServer : IDisposable
{
    private Socket? _listen;
    private int _port;
    // s331：ACT8 一次登录会连多条 TCP（探活/频道/入口），accept 日志限流为 60 秒一条聚合。
    private static long _lastAcceptLogMs;
    private static int _acceptLogSuppressed;

    public bool Running => Volatile.Read(ref _listen) is not null;
    public ushort Port => (ushort)Volatile.Read(ref _port);

    public bool Start(string host, ushort port)
    {
        Stop();

        if (!TryParseIpv4Literal(host, out IPAddress? ip) || ip is null)
        {
            DnfLog.Err("tcp", $"invalid listen address: {host}");
            return false;
        }

        Socket? listenSocket = null;
        try
        {
            listenSocket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp)
            {
                ExclusiveAddressUse = true,
            };

            listenSocket.Bind(new IPEndPoint(ip, port));
            listenSocket.Listen(8);

            if (listenSocket.LocalEndPoint is not IPEndPoint boundEp)
            {
                Close(listenSocket);
                return false;
            }

            Volatile.Write(ref _port, boundEp.Port);
            listenSocket.Blocking = false;
            Volatile.Write(ref _listen, listenSocket);
            DnfLog.Info("tcp", $"listening on {host}:{Port}");
            return true;
        }
        catch (SocketException ex)
        {
            DnfLog.Err("tcp", $"bind/listen failed on {host}:{port} (wsa={(int)ex.SocketErrorCode})");
            Close(listenSocket);
            Volatile.Write(ref _port, 0);
            return false;
        }
        catch
        {
            Close(listenSocket);
            Volatile.Write(ref _port, 0);
            return false;
        }
    }

    public void Stop()
    {
        Volatile.Write(ref _port, 0);
        Socket? listenSocket = Interlocked.Exchange(ref _listen, null);
        if (listenSocket is not null)
        {
            try
            {
                listenSocket.Shutdown(SocketShutdown.Both);
            }
            catch
            {
                // 监听套接字未建立连接时 Shutdown 可能抛出异常，按 Winsock closesocket 语义继续关闭
            }
            Close(listenSocket);
        }
    }

    public Socket? Accept()
    {
        while (Running)
        {
            Socket? listenSocket = Volatile.Read(ref _listen);
            if (listenSocket is null)
                break;

            bool ready;
            try
            {
                ready = listenSocket.Poll(100_000, SelectMode.SelectRead);
            }
            catch
            {
                break;
            }

            if (!Running)
                break;
            if (!ready)
                continue;

            Socket? client = null;
            try
            {
                client = listenSocket.Accept();
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.WouldBlock)
            {
                continue;
            }
            catch
            {
                break;
            }

            try
            {
                client.Blocking = true;
                client.SendTimeout = 30000;

                long acceptNow = Environment.TickCount64;
                long acceptLast = Interlocked.Read(ref _lastAcceptLogMs);
                if (acceptNow - acceptLast >= 60_000 &&
                    Interlocked.CompareExchange(ref _lastAcceptLogMs, acceptNow, acceptLast) == acceptLast)
                {
                    int acceptSup = Interlocked.Exchange(ref _acceptLogSuppressed, 0);
                    if (client.RemoteEndPoint is IPEndPoint peer)
                        DnfLog.Info("tcp", $"client connected from {peer.Address}:{peer.Port} (+{acceptSup} suppressed in 60s)");
                    else
                        DnfLog.Info("tcp", $"client connected (+{acceptSup} suppressed in 60s)");
                }
                else
                {
                    Interlocked.Increment(ref _acceptLogSuppressed);
                }

                return client;
            }
            catch
            {
                Close(client);
            }
        }

        return null;
    }

    public static bool SendAll(Socket? s, byte[] data) =>
        SendAll(s, data.AsSpan());

    public static bool SendAll(Socket? s, byte[] data, int length) =>
        SendAll(s, data.AsSpan(0, length));

    public static bool SendAll(Socket? s, ReadOnlySpan<byte> data)
    {
        if (s is null)
            return false;

        ulong started = (ulong)Environment.TickCount64;
        int sent = 0;
        long handleId = GetSocketHandleId(s);

        while (sent < data.Length)
        {
            int n;
            try
            {
                n = s.Send(data[sent..], SocketFlags.None);
            }
            catch (SocketException ex)
            {
                ulong failElapsed = (ulong)Environment.TickCount64 - started;
                DnfLog.Warn("tcp", $"send failed socket={handleId} bytes={data.Length} sent={sent} elapsed_ms={failElapsed} wsa={(int)ex.SocketErrorCode} tick={started}");
                return false;
            }
            catch
            {
                ulong failElapsed = (ulong)Environment.TickCount64 - started;
                DnfLog.Warn("tcp", $"send failed socket={handleId} bytes={data.Length} sent={sent} elapsed_ms={failElapsed} wsa=-1 tick={started}");
                return false;
            }

            if (n <= 0)
            {
                ulong failElapsed = (ulong)Environment.TickCount64 - started;
                DnfLog.Warn("tcp", $"send failed socket={handleId} bytes={data.Length} sent={sent} elapsed_ms={failElapsed} wsa=0 tick={started}");
                return false;
            }

            sent += n;
        }

        ulong elapsed = (ulong)Environment.TickCount64 - started;
        if (elapsed >= 100)
        {
            DnfLog.Warn("tcp", $"slow send socket={handleId} bytes={data.Length} elapsed_ms={elapsed} tick={started}");
        }

        return true;
    }

    public static bool RecvSome(Socket? s, List<byte> output)
    {
        if (s is null || output is null)
            return false;

        Span<byte> chunk = stackalloc byte[4096];
        int n;
        try
        {
            n = s.Receive(chunk, SocketFlags.None);
        }
        catch
        {
            return false;
        }

        if (n <= 0)
            return false;

        output.EnsureCapacity(output.Count + n);
        for (int i = 0; i < n; i++)
            output.Add(chunk[i]);
        return true;
    }

    public static int PollReadable(Socket? s, int timeoutMicroseconds)
    {
        if (s is null)
            return -1;
        try
        {
            return s.Poll(timeoutMicroseconds, SelectMode.SelectRead) ? 1 : 0;
        }
        catch
        {
            return -1;
        }
    }

    public static int Peek(Socket? s, Span<byte> buffer)
    {
        if (s is null)
            return -1;
        try
        {
            return s.Receive(buffer, SocketFlags.Peek);
        }
        catch
        {
            return -1;
        }
    }

    public static void ShutdownBoth(Socket? s)
    {
        if (s is null)
            return;
        try
        {
            s.Shutdown(SocketShutdown.Both);
        }
        catch
        {
            // 忽略半关闭异常
        }
    }

    public static void ShutdownSend(Socket? s)
    {
        if (s is null)
            return;
        try
        {
            s.Shutdown(SocketShutdown.Send);
        }
        catch
        {
            // 忽略半关闭异常
        }
    }

    public static void Close(Socket? s)
    {
        if (s is null)
            return;
        try
        {
            s.Close();
        }
        catch
        {
            // 忽略关闭异常
        }
    }

    public void Dispose() => Stop();

    internal static bool TryParseIpv4Literal(string? host, out IPAddress? address)
    {
        address = null;
        if (string.IsNullOrWhiteSpace(host))
            return false;

        // 严格对应 inet_pton(AF_INET, host, ...)：要求标准四段点分十进制 IPv4
        int dots = 0;
        foreach (char ch in host)
        {
            if (ch == '.')
                dots++;
            else if (ch is < '0' or > '9')
                return false;
        }

        if (dots != 3)
            return false;

        if (!IPAddress.TryParse(host, out IPAddress? parsed) ||
            parsed.AddressFamily != AddressFamily.InterNetwork)
        {
            return false;
        }

        address = parsed;
        return true;
    }

    private static long GetSocketHandleId(Socket s)
    {
        try
        {
            return s.Handle.ToInt64();
        }
        catch
        {
            return 0;
        }
    }
}
