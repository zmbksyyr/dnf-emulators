// capjson: decode a finished-server capture (.bin from loopback_sniff) into time-ordered jsonl
// in probe100's raw.jsonl format. 0/1 contents are never written.
using System.Buffers.Binary; using System.IO.Compression; using System.Text.Json; using Serve100.Protocol; using Serve100.Protocol.Native;
var d = File.ReadAllBytes(args[0]); using var w = new StreamWriter(args[1]);
var buf = new[] { new MemoryStream(), new MemoryStream() }; var pos = new long[2]; Cn115CipherDispatch disp = null;
int i = 0;
while (i < d.Length)
{
    int dr = d[i]; int l = BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(i + 9)); i += 13;
    var ms = buf[dr]; ms.Seek(0, SeekOrigin.End); ms.Write(d, i, l); i += l;
    int h = dr == 0 ? 13 : 16; var b = ms.ToArray(); long p = pos[dr];
    while (p + h <= b.Length)
    {
        int n = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan((int)p + 3)); if (n < h || p + n > b.Length) break;
        Emit(dr, b[(int)p..(int)(p + n)], h); p += n;
    }
    pos[dr] = p;
}
void Emit(int dr, byte[] f, int h)
{
    byte cls = f[0]; ushort op = BinaryPrimitives.ReadUInt16LittleEndian(f.AsSpan(1)); var body = f[h..];
    ushort seq = BinaryPrimitives.ReadUInt16LittleEndian(f.AsSpan(11));
    int block = Cn115CipherDispatch.Slots[Cn115CipherDispatch.SelectAlgo(op)].BlockSize;
    bool compressed = dr == 1 && f.Length > 15 && f[15] == 1;
    if (dr == 1 && cls == 0 && op == 1 && disp == null)
    {
        var z = ChannelInfoCipher.Decrypt(body); var pb = new MemoryStream();
        using (var zs = new ZLibStream(new MemoryStream(z), CompressionMode.Decompress)) zs.CopyTo(pb);
        disp = new Cn115CipherDispatch(Material(pb.ToArray()));
        Log(dr, cls, op, [], f, seq, body.Length, block, 0, null, null, false); return;
    }
    byte[] dec = body;
    bool decryptOk = true;
    if (disp != null && body.Length > 0)
    {
        if (body.Length % block == 0) dec = disp.Decrypt(op, body);
        else decryptOk = false;
    }
    int plainLen = dec.Length;
    bool inflateOk = true;
    if (compressed) { try { var o = new MemoryStream(); using (var zs = new ZLibStream(new MemoryStream(dec), CompressionMode.Decompress)) zs.CopyTo(o); dec = o.ToArray(); } catch { inflateOk = false; } }
    Log(dr, cls, op, dec, f, seq, body.Length, block, plainLen, decryptOk, inflateOk, compressed);
}
static byte[] Material(byte[] body)
{
    int k = 4; ulong V() { ulong v = 0; for (int s = 0; ; s += 7) { byte b = body[k++]; v |= (ulong)(b & 127) << s; if (b < 128) return v; } }
    while (k < body.Length) { ulong key = V(); if ((key & 7) == 0) V(); else { int n = (int)V(); if (key >> 3 == 3) return body[k..(k + n)]; k += n; } }
    throw new Exception("no material");
}
void Log(int dr, byte cls, ushort op, byte[] b, byte[] frame, ushort seq, int wireBodyLen, int block,
    int plainLen, bool? decryptOk, bool? inflateOk, bool compressed)
{
    bool material = dr == 1 && cls == 0 && op == 1;
    var fields = new Dictionary<string, object>
    {
        ["dir"] = dr == 0 ? "c2s" : "s2c",
        ["cls"] = (int)cls,
        ["op"] = (int)op,
        ["seq"] = (int)seq,
        ["frameLen"] = frame.Length,
        ["headerLen"] = dr == 0 ? 13 : 16,
        ["wireBodyLen"] = wireBodyLen,
        ["block"] = block,
        ["plainLen"] = plainLen,
        ["paddedLen"] = plainLen,
        ["inputLen"] = null,
        ["paddingLen"] = null,
        ["trueLen"] = null,
        ["len"] = b.Length,
        ["z"] = compressed,
        ["decryptOk"] = decryptOk,
        ["inflateOk"] = inflateOk,
        ["hex"] = material ? "" : Convert.ToHexString(b),
        ["raw"] = material ? null : Convert.ToHexString(frame)
    };
    w.WriteLine(JsonSerializer.Serialize(fields));
}
