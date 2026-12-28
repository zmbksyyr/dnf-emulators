namespace Citris60.Server;

/// <summary>
/// 原生 Citris 入口握手协议处理器（处理 11 / 5 / 9 / 17 / 1 号入口帧，对应 C++ proto/entrance.h 与 proto/entrance.cpp）。
/// </summary>
public sealed class EntranceHandler
{
    private static ReadOnlySpan<byte> LocalToken =>
    [
        (byte)'d', (byte)'n', (byte)'f', (byte)'2', (byte)'0', (byte)'0', (byte)'8', (byte)'-',
        (byte)'l', (byte)'o', (byte)'c', (byte)'a', (byte)'l', 0, 0, 0,
    ];

    private readonly ChannelList _channels;
    private readonly WireMode _mode;
    private readonly byte[] _key = new byte[32];
    private bool _keyReady;
    private byte[] _channelScript = [];

    public bool KeyReady => _keyReady;

    public EntranceHandler(ChannelList channels, WireMode mode)
    {
        ArgumentNullException.ThrowIfNull(channels);
        _channels = channels;
        _mode = mode;
    }

    public static bool IsEntrance(ushort protocolId) =>
        protocolId is 11 or 5 or 9 or 1 or 17;

    public void SetChannelScript(byte[] script)
    {
        _channelScript = script is null ? [] : [.. script];
    }

    private byte[] Wrap(byte[] plain)
    {
        if (_mode == WireMode.Encrypted)
        {
            byte[] encrypted = Aes128Ecb.EncryptPadded(plain, _key);
            if (encrypted.Length == 0)
            {
                DnfLog.Warn("entrance", "aes stage failed; sending raw");
                encrypted = plain;
            }

            byte[] compressed = ZStream.Deflate(encrypted);
            if (compressed.Length == 0)
            {
                DnfLog.Warn("entrance", "deflate stage failed; sending aes only");
                return encrypted;
            }

            return compressed;
        }

        return plain;
    }

    public bool Handle(WireFrame request, out byte[] reply)
    {
        reply = [];
        if (request is null)
            return false;

        switch (request.ProtocolId)
        {
            case 11:
            {
                for (int i = 0; i < 32; i++)
                    _key[i] = (byte)(0x10 + i);
                _keyReady = true;

                var payload = new ByteBuffer(36);
                payload.U32(0);
                payload.Append(_key);
                reply = payload.Raw();
                DnfLog.Info("entrance", "key exchange ok");
                return true;
            }

            case 5:
            {
                var payload = new ByteBuffer(32);
                payload.U32(_channelScript.Length == 0 ? 1u : 0u);
                payload.Append(LocalToken);
                payload.AppendZeros(12);
                reply = Aes128Ecb.EncryptPadded(payload.Raw(), _key);
                return true;
            }

            case 9:
            {
                reply = Wrap(_channelScript);
                DnfLog.Info("entrance", $"channel script sent (proto 9, {_channelScript.Length} bytes raw)");
                return true;
            }

            case 17:
            {
                byte[] table = _channels.BuildGroupTable(0, (uint)_channels.ChannelIds.Count);
                reply = Wrap(table);
                int rowCount = table.Length >= 6 ? (table.Length - 6) / 48 : 0;
                DnfLog.Info("entrance", $"group table sent (proto 17 -> 18, {rowCount} rows)");
                return true;
            }

            case 1:
            {
                reply = Wrap(_channels.Encode());
                DnfLog.Info("entrance", $"server table sent ({ChannelList.GroupCount} groups)");
                return true;
            }

            default:
                return false;
        }
    }
}
