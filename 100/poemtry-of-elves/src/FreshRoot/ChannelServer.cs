using System.Buffers.Binary;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace FreshRoot;

// 7001 channel directory. 11-byte envelope: [0]=124, [1]=type,
// [2:6]=total length LE, [10]=1, [11:]=body.
// Types: RequestScript=9, Script=10, RequestKey=11, Key=12,
// RequestDirectory=17, Directory=18.
// Key = yyyyMMdd + "000006". Script/Directory replies are protected:
// zero-pad plaintext to a multiple of 16, AES-ECB encrypt, then zlib compress.
public sealed class ChannelServer
{
    private readonly AppConfig _cfg;
    private readonly ChannelTable _table;
    private readonly FileLog _log;
    private readonly Func<ChanDef, uint> _online;

    // S100 sends the Script plaintext GBK-encoded (its msg 10 body holds the
    // GBK bytes for 魔界大战 etc.). Provider is registered in Program.Main.
    private static readonly Encoding Gbk = Encoding.GetEncoding("GBK");

    public ChannelServer(AppConfig cfg, ChannelTable table, FileLog log, Func<ChanDef, uint> online)
    {
        _cfg = cfg; _table = table; _log = log; _online = online;
    }

    public static byte[] Envelope(byte type, byte[] body)
    {
        var frame = new byte[11 + body.Length];
        frame[0] = 124;
        frame[1] = type;
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(2), frame.Length);
        frame[10] = 1;
        body.CopyTo(frame, 11);
        return frame;
    }

    public static byte[] Protect(byte[] plain, string key) =>
        Wire.ZlibCompress(Wire.AesEcbEncryptZeroPadded(plain, key));

    public static byte[] Unprotect(byte[] blob, string key)
    {
        var decrypted = Wire.AesEcbDecryptZeroPadded(Wire.ZlibDecompress(blob), key);
        return decrypted;
    }

    public async Task RunAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(ct); }
            catch (OperationCanceledException) { break; }
            _ = HandleAsync(client, ct);
        }
    }

    private async Task HandleAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            var stream = client.GetStream();
            var key = DateTime.Now.ToString("yyyyMMdd") + "000006";
            var remote = client.Client.RemoteEndPoint?.ToString() ?? "?";
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    var head = new byte[11];
                    await stream.ReadExactlyAsync(head, ct);
                    int total = BinaryPrimitives.ReadInt32LittleEndian(head.AsSpan(2));
                    if (head[0] != 0 || total < 11 || total > 4096) throw new InvalidDataException("channel packet bounds");
                    var body = new byte[total - 11];
                    if (body.Length > 0) await stream.ReadExactlyAsync(body, ct);
                    byte type = head[1];
                    _log.LogOp("C2S", "channel", type, body.Length, "from=" + remote);
                    var replies = new List<byte[]>();
                    bool closeAfterReply = false;
                    switch (type)
                    {
                        case 11: // RequestKey
                            // S100's Key reply is 36 bytes: 4 zero bytes + the
                            // 14-byte key at offset 4, zero-padded to 32
                            // (decompile RequestKey branch: Envelope(Key,
                            // w.Z(4).Fixed(key, 32).Bytes()); log body=36).
                            // Sending only the 14-byte key leaves the client
                            // reading the key at the wrong offset, so it
                            // cannot decrypt op10/op18 and reconnects.
                            var keyBody = new byte[36];
                            Encoding.ASCII.GetBytes(key).CopyTo(keyBody, 4);
                            replies.Add(Envelope(12, keyBody));
                            break;
                        case 9: // RequestScript
                            replies.Add(Envelope(10, Protect(Gbk.GetBytes(_table.ScriptText + "\0"), key)));
                            break;
                        case 17: // RequestDirectory
                            // S100 sends ONLY op18 in reply to op17 (its
                            // ChannelHandler has a stage machine: op11->1,
                            // op9->2, op17->3 only if stage was 2, and it
                            // returns/closes the channel only when stage==3).
                            // An earlier "fix" sent op10 again after op17,
                            // but that was a misread of the interleaved S100
                            // log: the second op10 in the log is just the
                            // client-side record of the SAME op10 sent in
                            // reply to op9 (line 972 vs line 7). S100 never
                            // sends op10 after op17, and the extra op10 made
                            // the client report "接收频道信息失败".
                            // The real gap: this client skips op9 (it has the
                            // Script cached from the S100 server), so stage
                            // never reaches 3 and the server never closes the
                            // channel. The client waits for the server to
                            // close the channel after op18 as the signal to
                            // move to the game port; when it does not, the
                            // client closes it itself and retries. So close
                            // the channel here, after op18, regardless of
                            // whether op9 happened.
                            var plain = _table.BuildDirectoryPlain(_cfg.PublicAddress, _online);
                            replies.Add(Envelope(18, Protect(plain, key)));
                            _log.Write("DIAG channel op17 sent op18, closing channel to=" + remote);
                            closeAfterReply = true;
                            break;
                        default:
                            _log.Write("channel unknown type=" + type + " from=" + remote);
                            return;
                    }
                    foreach (var reply in replies)
                    {
                        _log.LogOp("S2C", "channel", reply[1], reply.Length - 11, "to=" + remote);
                        await stream.WriteAsync(reply, ct);
                    }
                    if (closeAfterReply) return;
                }
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or InvalidDataException)
            {
                _log.Write("channel session closed " + remote + " " + ex.Message);
            }
        }
    }
}
