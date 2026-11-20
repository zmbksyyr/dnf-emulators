// Channel selector TCP server (port 7001).
// Per-connection state machine: msg 11 -> 12, msg 9 -> 10, msg 17 -> 18.
// Own implementation of the protocol proven by the working 11-16 server.

using System.Net;
using System.Net.Sockets;
using DnfServer.Protocol;

namespace DnfServer.Host;

public sealed class ChannelSelectorServer
{
    private readonly IPAddress _bind;
    private readonly int _port;
    private readonly uint _groupId;
    private readonly string _gameIp;
    private readonly byte[] _script;
    private readonly byte[] _channelListPlain;
    private TcpListener? _listener;

    public ChannelSelectorServer(IPAddress bind, int port, uint groupId, string gameIp)
    {
        _bind = bind;
        _port = port;
        _groupId = groupId;
        _gameIp = gameIp;
        _script = ChannelCatalog.BuildChannelScript();
        _channelListPlain = ChannelCatalog.BuildChannelList(gameIp);
    }

    public async Task RunAsync(CancellationToken ct)
    {
        _listener = new TcpListener(_bind, _port);
        _listener.Start();
        Console.WriteLine($"[selector] listening on {_bind}:{_port} group={_groupId} gameIp={_gameIp} channels={ChannelCatalog.Channels.Length}");
        try
        {
            while (!ct.IsCancellationRequested)
            {
                TcpClient client = await _listener.AcceptTcpClientAsync(ct);
                _ = HandleConnectionAsync(client, ct);
            }
        }
        catch (OperationCanceledException)
        {
            // shutdown
        }
        finally
        {
            _listener.Stop();
        }
    }

    private async Task HandleConnectionAsync(TcpClient client, CancellationToken ct)
    {
        string remote = client.Client.RemoteEndPoint?.ToString() ?? "?";
        Console.WriteLine($"[selector] connect {remote}");
        var state = new SelectorSession();
        try
        {
            using NetworkStream stream = client.GetStream();
            var headerBuf = new byte[ChannelFrame.HeaderSize];
            while (!ct.IsCancellationRequested)
            {
                await ReadExactAsync(stream, headerBuf, ct);
                if (!ChannelFrame.TryParseHeader(headerBuf, out byte classification, out byte msgNo, out uint totalLength, out uint checkSum, out byte ack))
                    break;
                if (totalLength < ChannelFrame.HeaderSize || totalLength > 1 << 20)
                {
                    Console.WriteLine($"[selector] {remote} bad sLength {totalLength}; closing");
                    break;
                }
                int bodyLen = (int)totalLength - ChannelFrame.HeaderSize;
                byte[] body = bodyLen > 0 ? new byte[bodyLen] : Array.Empty<byte>();
                if (bodyLen > 0)
                    await ReadExactAsync(stream, body, ct);
                Console.WriteLine($"[selector] {remote} RX msg=0x{msgNo:X2} total={totalLength} body={bodyLen}");
                byte[]? response = state.Handle(msgNo, body, _groupId, _script, _channelListPlain);
                if (response == null)
                    break;
                await stream.WriteAsync(response, ct);
                Console.WriteLine($"[selector] {remote} TX msg=0x{response[1]:X2} total={response.Length}");
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or OperationCanceledException)
        {
            Console.WriteLine($"[selector] {remote} disconnect ({ex.GetType().Name}: {ex.Message})");
        }
        finally
        {
            client.Close();
        }
    }

    private static async Task ReadExactAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        int read = 0;
        while (read < buffer.Length)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(read, buffer.Length - read), ct);
            if (n == 0)
                throw new IOException("connection closed");
            read += n;
        }
    }

    // One selector connection: holds the per-session date key and connect state.
    private sealed class SelectorSession
    {
        private readonly byte[] _key = ChannelCrypto.DateKey();
        private bool _connected;

        public byte[]? Handle(byte msgNo, byte[] body, uint groupId, byte[] script, byte[] channelListPlain)
        {
            switch (msgNo)
            {
                case 11: // CS_CONNECT, 32-byte challenge
                    if (body.Length != 32)
                        throw new InvalidDataException($"CS_CONNECT body must be 32 bytes, got {body.Length}");
                    byte[] keyBody = new byte[36];
                    _key.CopyTo(keyBody, 4);
                    _connected = true;
                    return ChannelFrame.Encode(12, keyBody);
                case 9: // CS_GET_SCRIPT, empty body
                    RequireConnected();
                    if (body.Length != 0)
                        throw new InvalidDataException($"CS_GET_SCRIPT body must be empty, got {body.Length}");
                    return ChannelFrame.Encode(10, ChannelCrypto.EncryptPayload(script, _key));
                case 17: // CS_ASK_CHANNEL_INFO_NEW, 24 bytes, groupId at offset 20
                    RequireConnected();
                    if (body.Length != 24)
                        throw new InvalidDataException($"CS_ASK_CHANNEL_INFO_NEW body must be 24 bytes, got {body.Length}");
                    uint requested = WireFrame.ReadUInt32LE(body, 20);
                    if (requested != groupId)
                        throw new InvalidDataException($"requested group {requested} != hosted {groupId}");
                    return ChannelFrame.Encode(18, ChannelCrypto.EncryptPayload(channelListPlain, _key));
                default:
                    Console.WriteLine($"[selector] unverified channel opcode 0x{msgNo:X2}; closing");
                    return null;
            }
        }

        private void RequireConnected()
        {
            if (!_connected)
                throw new InvalidDataException("channel request arrived before CS_CONNECT.");
        }
    }
}
