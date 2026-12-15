// probe100: native-codec headless client for DNF100 (37.9.13) servers.
// Usage:
//   probe100 replay   <host> <port> <outdir> [skipOps=1928,5,684]
//   probe100 scan     <host> <port> <outdir> <opsFile> [selectIndex=0]
//   probe100 sweep    <host> <port> <outdir> [start=0] [end=65535] [burst=64] [drainMs=900]
//   probe100 session  <host> <port> <outdir> [scriptFile=session-00013.json] [stopOp]
//   probe100 enter    <host> <port> <outdir>            (= session stopped right after 1/1873)
//   probe100 scan2    <host> <port> <outdir> <opsFile>  (enter town first, then probe each op
//                                                         with its captured body / crafted quest
//                                                         body / zero16, recording every reply)
//   probe100 chscan   <chHost> <chPort> <channelId> <outdir> <opsFile>
//   probe100 chreplay <chHost> <chPort> <channelId> <outdir> [skipOps]
// session/enter/scan2 drive a full headless play-through from the recorded conn-00013
// timeline (login -> select -> town -> tutorial dungeon -> quests), so no live game or
// manual play is needed; replies are recorded for protocol diffing against S9A1.
// The ch* modes do the 7001 channel login first (no injected client, no UI),
// resolve the game endpoint from the decrypted channel directory, then behave
// exactly like scan/replay on that endpoint.
// Records every frame (plaintext bodies) to <outdir>/raw.jsonl. Reports contain opcodes/lengths only.
using System.Buffers.Binary;
using System.IO.Compression;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Serve100.Protocol;
using Serve100.Protocol.Native;

var mode = args[0];
string host; int port; string outDir; string[] rest;
if (mode is "chscan" or "chreplay")
{
    var chHost = args[1]; int chPort = int.Parse(args[2]); ushort channelId = ushort.Parse(args[3]);
    outDir = args[4]; rest = args.Skip(5).ToArray();
    (host, port) = ChannelLogin.Resolve(chHost, chPort, channelId);
    Console.WriteLine($"channel login ok -> game {host}:{port} (ch.{channelId})");
    mode = mode == "chscan" ? "scan" : "replay";
}
else { host = args[1]; port = int.Parse(args[2]); outDir = args[3]; rest = args.Skip(4).ToArray(); }
Directory.CreateDirectory(outDir);
var script = JsonSerializer.Deserialize<List<Step>>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "finished_c2s.json")))!;
byte[] Body(int op) => Convert.FromHexString(script.First(s => s.op == op).body);

// Resource loaders for the scripted-session modes. All three files ship next to the exe.
string ResPath(string name) => Path.Combine(AppContext.BaseDirectory, name);
List<Step> LoadScript(string name) =>
    JsonSerializer.Deserialize<List<Step>>(File.ReadAllText(ResPath(name)))!;
Dictionary<string, string> LoadDict(string file = null) =>
    JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(file ?? ResPath("body-dict.json")))!;

// Pick the per-op drain window: entry/scene transitions need the server time to push
// the whole town/scene init burst before the next request is sent.
static int DrainFor(int op) => op is 4 or 16 or 37 or 120 or 1499 or 1873 ? 2500 : 400;

static byte[] Hex(string h) => Convert.FromHexString(h);

// Craft a request body from the 115CN server-source layouts, for quest opcodes whose
// parameter (the quest id) we read live from the 1/4 reply rather than replaying a stale
// capture. Returns null when we have no crafted form for this op.
static byte[] CraftQuest(ushort op, ushort quest) => op switch
{
    // accept(31)/giveup(32): [u16 op][u16 quest][12 zero]  (frame len 29 => 16-byte body)
    31 or 32 => Build16(op, quest, null),
    // trigger(33): [u16 33][u16 quest][u32 value=1][u8 mode=0][7 zero]
    33 => Build16(33, quest, b => { BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(4), 1); }),
    // finish(34): [u16 34][u16 quest] + fixed tail ffff0100ffff000000000000
    34 => Build16(34, quest, b => Hex("ffff0100ffff000000000000").CopyTo(b.AsSpan(4))),
    _ => null,
};
static byte[] Build16(ushort op, ushort quest, Action<byte[]> fill)
{
    var b = new byte[16];
    BinaryPrimitives.WriteUInt16LittleEndian(b, op);
    BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(2), quest);
    fill?.Invoke(b);
    return b;
}

// Native class-1 replies normally start with the two-byte result envelope.
// Treat only its accepted (00 00) form as a success; a nonzero code is a rejection,
// so scan2 must keep trying the remaining body variants instead of stopping there.
static bool LooksLikeSuccess(ushort op, byte[] body)
{
    if (body is null || body.Length == 0) return false;
    if (op is 1554 or 1) return body[0] == 1;
    return body.Length >= 2 && body[0] == 0 && body[1] == 0;
}

using var log = new StreamWriter(Path.Combine(outDir, "raw.jsonl")) { AutoFlush = true };
var client = new Client(host, port, log);
await client.HandshakeAsync(Body(1554), Body(1));
await client.DrainAsync(1500);

if (mode == "replay")
{
    var skip = (rest.Length > 0 ? rest[0] : "1928,5,684,1554,1").Split(',').Select(ushort.Parse).ToHashSet();
    foreach (var s in script)
    {
        if (skip.Contains((ushort)s.op)) continue;
        if (!client.Alive) break;
        await client.SendAsync((byte)s.cls, (ushort)s.op, Convert.FromHexString(s.body));
        await client.DrainAsync(s.op is 4 or 120 or 16 ? 2500 : 400);
    }
    await client.DrainAsync(2000);
}
else if (mode == "scan")
{
    // Enter town first using the recorded entry sequence, then probe each opcode.
    foreach (var op in new ushort[] { 8, 4, 120 })
    { await client.SendAsync(1, op, Body(op)); await client.DrainAsync(2500); }
    var ops = File.ReadAllLines(rest[0]).Where(l => l.Trim().Length > 0).Select(l => ushort.Parse(l.Trim())).ToArray();
    var never = new HashSet<ushort> { 3, 6, 7, 1554, 1, 4, 5, 8, 120 }; // exit / delete / return-select / handshake / entry
    foreach (var op in ops)
    {
        if (never.Contains(op)) continue;
        var variants = new List<(string, byte[])> { ("empty", []), ("zero16", new byte[16]) };
        var rec = script.FirstOrDefault(s => s.op == op);
        if (rec != null && rec.body.Length > 0) variants.Add(("recorded", Convert.FromHexString(rec.body)));
        foreach (var (name, body) in variants)
        {
            if (!client.Alive) { log.WriteLine(JsonSerializer.Serialize(new { ev = "dead", op, variant = name })); goto done; }
            log.WriteLine(JsonSerializer.Serialize(new { ev = "probe", conn = client.Id, op, variant = name, seq = client.NextSeq }));
            await client.SendAsync(1, op, body);
            await client.DrainAsync(600);
        }
    }
    done:;
}
else if (mode == "sweep")
{
    // Full-opcode-space discovery sweep. No hand-written opcode list: every opcode in
    // [start, end] is probed automatically. Probes are sent in bursts (many back-to-back,
    // then one drain window) so the response-to-probe correlation is done by the echoed
    // opcode in each reply frame rather than by waiting per-opcode. When a probe kills the
    // session the connection is re-established (relay opens a fresh trusted upstream) and
    // the killer is isolated one-opcode-at-a-time, recorded into skip.txt and never resent.
    int startOp = rest.Length > 0 ? int.Parse(rest[0]) : 0;
    int endOp   = rest.Length > 1 ? int.Parse(rest[1]) : 65535;
    int burst   = Math.Max(1, rest.Length > 2 ? int.Parse(rest[2]) : 64);
    int drainMs = Math.Max(0, rest.Length > 3 ? int.Parse(rest[3]) : 900);

    var never = new HashSet<ushort> { 3, 6, 7, 1554, 1, 4, 5, 8, 120 }; // exit / delete / return-select / handshake / entry
    string skipPath = Path.Combine(outDir, "skip.txt");
    string donePath = Path.Combine(outDir, "done.txt");
    var skip = new HashSet<ushort>(File.Exists(skipPath)
        ? File.ReadAllLines(skipPath).Where(l => l.Trim().Length > 0).Select(ushort.Parse) : Array.Empty<ushort>());
    var done = new HashSet<ushort>(File.Exists(donePath)
        ? File.ReadAllLines(donePath).Where(l => l.Trim().Length > 0).Select(ushort.Parse) : Array.Empty<ushort>());

    var ops = new List<ushort>();
    for (int o = Math.Max(0, startOp); o <= Math.Min(65535, endOp); o++)
    {
        ushort u = (ushort)o;
        if (never.Contains(u) || skip.Contains(u) || done.Contains(u)) continue;
        ops.Add(u);
    }

    void MarkDone(IEnumerable<ushort> batch)
    {
        foreach (var op in batch) done.Add(op);
        File.AppendAllLines(donePath, batch.Select(op => op.ToString()));
    }

    var cur = client;
    foreach (var op in new ushort[] { 8, 4, 120 })
    { await cur.SendAsync(1, op, Body(op)); await cur.DrainAsync(2500); }

    async Task<Client> ReconnectAsync()
    {
        var c = new Client(host, port, log);
        await c.HandshakeAsync(Body(1554), Body(1));
        await c.DrainAsync(1500);
        foreach (var op in new ushort[] { 8, 4, 120 })
        { await c.SendAsync(1, op, Body(op)); await c.DrainAsync(2500); }
        return c;
    }

    int totalFrames = 0;
    int i = 0;
    while (i < ops.Count)
    {
        if (!cur.Alive) cur = await ReconnectAsync();
        var batch = ops.GetRange(i, Math.Min(burst, ops.Count - i));
        foreach (var op in batch)
        {
            log.WriteLine(JsonSerializer.Serialize(new { ev = "probe", conn = cur.Id, op, variant = "empty", seq = cur.NextSeq }));
            await cur.SendAsync(1, op, Array.Empty<byte>());
        }
        await cur.DrainAsync(drainMs);

        if (cur.Alive)
        {
            MarkDone(batch);
        }
        else
        {
            totalFrames += cur.Count;
            log.WriteLine(JsonSerializer.Serialize(new { ev = "dead", batchStart = batch[0], batchEnd = batch[^1], count = batch.Count }));
            cur = await ReconnectAsync();
            var survivors = new List<ushort>();
            int killersFound = 0;
            foreach (var op in batch)
            {
                log.WriteLine(JsonSerializer.Serialize(new { ev = "probe", conn = cur.Id, op, variant = "empty", isolate = true, seq = cur.NextSeq }));
                await cur.SendAsync(1, op, Array.Empty<byte>());
                await cur.DrainAsync(600);
                if (!cur.Alive)
                {
                    killersFound++;
                    skip.Add(op);
                    File.AppendAllText(skipPath, op + Environment.NewLine);
                    log.WriteLine(JsonSerializer.Serialize(new { ev = "skip", op }));
                    totalFrames += cur.Count;
                    cur = await ReconnectAsync();
                }
                else
                {
                    survivors.Add(op);
                }
            }
            MarkDone(survivors);
            // No specific killer found means the death was transient (e.g. burst flood
            // pressure), not an opcode. Shrink the burst so the sweep can still finish.
            if (killersFound == 0) burst = Math.Max(1, burst / 2);
        }
        i += batch.Count;
    }
    totalFrames += cur.Count;
    Console.WriteLine($"sweep done alive={cur.Alive} frames={totalFrames} done={done.Count} skip={skip.Count}");
}
else if (mode is "session" or "enter" or "scan2")
{
    // Load the full recorded play-through (login -> town -> tutorial dungeon -> quests).
    var sess = LoadScript(mode == "session" && rest.Length > 0 && rest[0].EndsWith(".json") ? rest[0] : "session-00013.json");

    // Replay the ordered timeline up to (and including) the frame for stopOp; -1 = whole script.
    // Returns the index after the last frame sent. Verifies the two checkpoints that prove we
    // actually reached town: the 1/4 character-select reply (body[0]==1) and a 1/1873 reply.
    async Task<int> ReplayAsync(int stopOp)
    {
        for (int k = 0; k < sess.Count; k++)
        {
            if (!client.Alive) { log.WriteLine("{\"ev\":\"session-dead\"}"); return k; }
            var s = sess[k];
            client.ClearRx();
            await client.SendAsync((byte)s.cls, (ushort)s.op, Convert.FromHexString(s.body));
            await client.DrainAsync(DrainFor(s.op));
            if (s.op == 4)
            {
                var ok = client.Rx.Any(r => r.op == 4 && r.body.Length > 0 && r.body[0] == 1);
                log.WriteLine(JsonSerializer.Serialize(new { ev = "checkpoint", name = "char-select", op = 4, ok }));
                if (!ok) Console.WriteLine("WARN char-select reply not 01 (char may be unavailable)");
            }
            if (s.op == 1873)
            {
                var ok = client.Rx.Any(r => r.op == 1873);
                log.WriteLine(JsonSerializer.Serialize(new { ev = "checkpoint", name = "town-ready", op = 1873, ok }));
                Console.WriteLine(ok ? "town reached (1/1873 reply seen)" : "WARN no 1/1873 reply — not in town");
            }
            if (stopOp >= 0 && s.op == stopOp) return k + 1;
        }
        return sess.Count;
    }

    if (mode == "enter")
    {
        await ReplayAsync(1873);
        await client.DrainAsync(2000);
    }
    else if (mode == "session")
    {
        int stopOp = -1;
        if (rest.Length > 0 && int.TryParse(rest[^1], out var so)) stopOp = so;
        await ReplayAsync(stopOp);
        await client.DrainAsync(2000);
    }
    else // scan2
    {
        if (rest.Length < 1) throw new Exception("scan2 needs <opsFile>");
        var ops = File.ReadAllLines(ResolveOps(rest[0])).Where(l => l.Trim().Length > 0)
            .Select(l => ushort.Parse(l.Trim())).ToArray();
        var dict = LoadDict(rest.Length > 1 ? ResolveOps(rest[1]) : null);
        var never = new HashSet<ushort> { 3, 6, 7, 1554, 1, 4, 5, 8, 120 }; // handshake/login/entry/exit

        // 1) Enter town using the recorded prefix.
        int entered = await ReplayAsync(1873);
        await client.DrainAsync(1500);
        bool town = client.Rx.Any(r => r.op == 1873) || entered > 0;
        log.WriteLine(JsonSerializer.Serialize(new { ev = "scan2-start", enteredFrames = entered, town }));

        // Read the active quest id from the 1/4 reply (…490C01000000… => quest 0x0C49) so the
        // crafted quest bodies target a quest the character really has.
        ushort quest = 0x0C49;
        var sel = client.Rx.FirstOrDefault(r => r.op == 4 && r.body.Length >= 20);
        if (sel.body != null)
        {
            int at = IndexOf(sel.body, Hex("01000000"), 14);
            if (at >= 2) quest = BinaryPrimitives.ReadUInt16LittleEndian(sel.body.AsSpan(at - 2));
        }
        log.WriteLine(JsonSerializer.Serialize(new { ev = "quest-id", quest }));

        // 2) Probe each op with every body variant we can form, newest session first.
        foreach (var op in ops)
        {
            if (never.Contains(op)) continue;
            var variants = new List<(string, byte[])>();
            if (dict.TryGetValue(op.ToString(), out var dh) && dh.Length > 0) variants.Add(("captured", Hex(dh)));
            var cq = CraftQuest(op, quest);
            if (cq != null) variants.Add(("crafted-quest", cq));
            variants.Add(("zero16", new byte[16]));
            variants.Add(("empty", Array.Empty<byte>()));
            foreach (var (name, body) in variants)
            {
                if (!client.Alive)
                {
                    log.WriteLine(JsonSerializer.Serialize(new { ev = "dead", op, variant = name }));
                    // Re-enter so one bad op does not abort the whole scan.
                    client = new Client(host, port, log);
                    await client.HandshakeAsync(Body(1554), Body(1));
                    await client.DrainAsync(1500);
                    await ReplayAsync(1873);
                    await client.DrainAsync(1000);
                }
                client.ClearRx();
                log.WriteLine(JsonSerializer.Serialize(new { ev = "probe", conn = client.Id, op, variant = name, blen = body.Length, seq = client.NextSeq }));
                await client.SendAsync(1, op, body);
                await client.DrainAsync(600);
                // An error envelope proves the opcode exists, not that the body is right.
                // Keep trying the remaining variants until a success-looking echo arrives.
                if (client.Rx.Any(r => r.op == op && LooksLikeSuccess(op, r.body))) break;
            }
        }
    }
}
Console.WriteLine($"{mode} done alive={client.Alive} frames={client.Count}");

// scan2 opsFile may be an absolute/relative path or a bundled name (ops-missing.txt).
static string ResolveOps(string p) =>
    File.Exists(p) ? p : Path.Combine(AppContext.BaseDirectory, p);

static int IndexOf(byte[] hay, byte[] needle, int start)
{
    for (int i = Math.Max(0, start); i + needle.Length <= hay.Length; i++)
    {
        bool m = true;
        for (int j = 0; j < needle.Length; j++) if (hay[i + j] != needle[j]) { m = false; break; }
        if (m) return i;
    }
    return -1;
}

record Step(int cls, int op, int len, string body);

// 7001 channel login, mirrored from Serve100's own (client-compatible) channel server.
// Replays the handshake op11/op9/op17 verbatim (op17 carries the account identity),
// reads the AES key the server echoes in op12, decrypts the op18 directory, and returns
// the chosen channel's game endpoint. No game client is touched; this is our own socket.
static class ChannelLogin
{
    // Captured handshake bodies (handshake material + account "cain"); the key is NOT here —
    // the server generates it from its own date and echoes it in op12, which we read live.
    const string Op11 = "f2f7f142f7dea0499f6bf6129fe6184fb76651875835f147e7940427c0d0aca3";
    const string Op17 = "6361696e0001010101010101010101010101010101000000";

    public static (string host, int port) Resolve(string chHost, int chPort, ushort channelId)
    {
        using var tcp = new TcpClient(); tcp.NoDelay = true; tcp.Connect(chHost, chPort);
        using var ns = tcp.GetStream();
        // The real client sends the three handshake frames as one 89-byte segment; coalesce to match.
        var hs = new List<byte>();
        hs.AddRange(PacketCodec.EncodeChannel(PacketDirection.ClientToServer, 11, Convert.FromHexString(Op11)));
        hs.AddRange(PacketCodec.EncodeChannel(PacketDirection.ClientToServer, 9, []));
        hs.AddRange(PacketCodec.EncodeChannel(PacketDirection.ClientToServer, 17, Convert.FromHexString(Op17)));
        ns.Write(hs.ToArray());

        var buf = new byte[1 << 20]; int have = 0; string key = null; byte[] dir = null;
        ns.ReadTimeout = 8000;
        while (dir == null)
        {
            int n = ns.Read(buf, have, buf.Length - have);
            if (n <= 0) throw new Exception("channel closed before directory");
            have += n; int pos = 0;
            while (have - pos >= 11)
            {
                int len = BinaryPrimitives.ReadInt32LittleEndian(buf.AsSpan(pos + 2));
                if (len < 11 || have - pos < len) break;
                byte op = buf[pos + 1]; var body = buf.AsSpan(pos + 11, len - 11).ToArray();
                if (op == 12) key = Encoding.ASCII.GetString(body, 4, Math.Min(16, body.Length - 4)).TrimEnd('\0');
                else if (op == 18) { if (key == null) throw new Exception("op18 before op12 key"); dir = ChannelProtection.Unprotect(body, key); }
                pos += len;
            }
            Buffer.BlockCopy(buf, pos, buf, 0, have - pos); have -= pos;
        }
        return PickChannel(dir, channelId);
    }

    static (string, int) PickChannel(byte[] dir, ushort id)
    {
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(dir.AsSpan(8));
        int off = 12;
        for (uint i = 0; i < count; i++)
        {
            string name = Encoding.ASCII.GetString(dir, off, 20).Split('\0')[0]; off += 20;
            off += 8; // capacity, load
            string addr = Encoding.ASCII.GetString(dir, off, 32).Split('\0')[0]; off += 32;
            uint port = BinaryPrimitives.ReadUInt32LittleEndian(dir.AsSpan(off)); off += 4;
            if (name == "#ch." + id) return (addr, checked((int)port));
        }
        throw new Exception($"channel {id} not in directory");
    }
}

sealed class Client
{
    static int _nextId;
    public int Id { get; } = ++_nextId;
    readonly TcpClient _tcp = new(); readonly NetworkStream _ns; readonly StreamWriter _log;
    readonly byte[] _buf = new byte[1 << 22]; int _have; ushort _seq; Cn115CipherDispatch? _disp;
    public bool Alive { get; private set; } = true; public int Count;
    // Server replies decoded since the last ClearRx(), so the driver can verify checkpoints.
    public readonly List<(byte cls, ushort op, byte[] body, ushort seq)> Rx = new();
    public ushort NextSeq => _seq;
    public void ClearRx() => Rx.Clear();
    public Client(string host, int port, StreamWriter log) { _tcp.Connect(host, port); _ns = _tcp.GetStream(); _log = log; }

    public async Task HandshakeAsync(byte[] hello1554, byte[] login)
    {
        // Wait for 0/1 (material).
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (_disp == null && DateTime.UtcNow < deadline && Alive) await ReadOnceAsync(500);
        if (_disp == null) throw new Exception("no 0/1 material");
        await SendAsync(1, 1554, hello1554); await DrainAsync(800);
        await SendAsync(1, 1, login);
    }

    public async Task SendAsync(byte cls, ushort op, byte[] plain)
    {
        int block = Cn115CipherDispatch.Slots[Cn115CipherDispatch.SelectAlgo(op)].BlockSize;
        int padded = plain.Length == 0 ? 0 : (plain.Length + block - 1) / block * block;
        var p = new byte[padded]; plain.CopyTo(p, 0);
        byte[] enc = padded == 0 ? [] : _disp!.Encrypt(op, p);
        var frame = new byte[13 + enc.Length];
        frame[0] = cls; BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(1), op);
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(3), frame.Length);
        ushort seq = _seq;
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(11), seq);
        var crcIn = new byte[2 + p.Length]; BinaryPrimitives.WriteUInt16LittleEndian(crcIn, _seq); p.CopyTo(crcIn, 2);
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(7), PacketCodec.Checksum(crcIn));
        enc.CopyTo(frame, 13); _seq++;
        bool sent = true;
        try { await _ns.WriteAsync(frame); } catch { Alive = false; sent = false; }
        LogFrame("c2s", cls, op, seq, frame, 13, enc.Length, block, p, p.Length, plain.Length, padded, false, true, true, sent);
    }

    public async Task DrainAsync(int quietMs)
    {
        var end = DateTime.UtcNow.AddMilliseconds(quietMs * 6);
        while (Alive && DateTime.UtcNow < end) { if (!await ReadOnceAsync(quietMs)) break; }
    }

    async Task<bool> ReadOnceAsync(int timeoutMs)
    {
        using var cts = new CancellationTokenSource(timeoutMs);
        int n;
        try { n = await _ns.ReadAsync(_buf.AsMemory(_have), cts.Token); }
        catch (OperationCanceledException) { return false; }
        catch { Alive = false; _log.WriteLine("{\"ev\":\"socket-error\"}"); return false; }
        if (n == 0) { Alive = false; _log.WriteLine("{\"ev\":\"closed\"}"); return false; }
        _have += n;
        int pos = 0;
        while (_have - pos >= 16)
        {
            int len = BinaryPrimitives.ReadInt32LittleEndian(_buf.AsSpan(pos + 3));
            if (len < 16 || _have - pos < len) break;
            Frame(_buf.AsSpan(pos, len).ToArray()); pos += len;
        }
        Buffer.BlockCopy(_buf, pos, _buf, 0, _have - pos); _have -= pos;
        return true;
    }

    void Frame(byte[] f)
    {
        byte cls = f[0]; ushort op = BinaryPrimitives.ReadUInt16LittleEndian(f.AsSpan(1));
        ushort seq = BinaryPrimitives.ReadUInt16LittleEndian(f.AsSpan(11));
        var body = f.AsSpan(16).ToArray();
        int block = Cn115CipherDispatch.Slots[Cn115CipherDispatch.SelectAlgo(op)].BlockSize;
        bool compressed = f[15] == 1;
        if (cls == 0 && op == 1 && _disp == null)
        {
            var z = ChannelInfoCipher.Decrypt(body);
            var pb = new MemoryStream(); using (var zs = new ZLibStream(new MemoryStream(z), CompressionMode.Decompress)) zs.CopyTo(pb);
            var plain = pb.ToArray(); _disp = new Cn115CipherDispatch(Material(plain));
            LogFrame("s2c", cls, op, seq, f, 16, body.Length, block, new byte[0], 0, null, null, compressed, null, null, null); return; // never record 0/1 contents (material)
        }
        byte[] dec = body;
        bool decryptOk = true;
        if (_disp != null && body.Length > 0)
        {
            if (body.Length % block == 0) dec = _disp.Decrypt(op, body);
            else decryptOk = false;
        }
        int plainLen = dec.Length;
        bool inflateOk = true;
        if (compressed)
        {
            try { var o = new MemoryStream(); using (var zs = new ZLibStream(new MemoryStream(dec), CompressionMode.Decompress)) zs.CopyTo(o); dec = o.ToArray(); } catch { inflateOk = false; }
        }
        LogFrame("s2c", cls, op, seq, f, 16, body.Length, block, dec, plainLen, null, plainLen, compressed, decryptOk, inflateOk, null);
    }

    static byte[] Material(byte[] body)
    {
        int k = 4;
        ulong V() { ulong v = 0; for (int s = 0; ; s += 7) { byte b = body[k++]; v |= (ulong)(b & 127) << s; if (b < 128) return v; } }
        while (k < body.Length) { ulong key = V(); if ((key & 7) == 0) V(); else { int n = (int)V(); if (key >> 3 == 3) return body[k..(k + n)]; k += n; } }
        throw new Exception("no material");
    }

    void LogFrame(string dir, byte cls, ushort op, ushort seq, byte[] frame, int headerLen,
        int wireBodyLen, int block, byte[] decoded, int plainLen, int? inputLen, int? paddedLen,
        bool z, bool? decryptOk, bool? inflateOk, bool? sent)
    {
        Count++;
        if (dir == "s2c") Rx.Add((cls, op, decoded, seq));
        bool material = dir == "s2c" && cls == 0 && op == 1;
        var fields = new Dictionary<string, object>
        {
            ["t"] = DateTime.UtcNow.ToString("HH:mm:ss.fff"),
            ["conn"] = Id,
            ["dir"] = dir,
            ["cls"] = (int)cls,
            ["op"] = (int)op,
            ["seq"] = (int)seq,
            ["frameLen"] = frame.Length,
            ["headerLen"] = headerLen,
            ["wireBodyLen"] = wireBodyLen,
            ["block"] = block,
            ["plainLen"] = plainLen,
            ["paddedLen"] = paddedLen,
            ["inputLen"] = inputLen,
            ["paddingLen"] = (inputLen.HasValue && paddedLen.HasValue) ? paddedLen.Value - inputLen.Value : null,
            // Semantic content length is not inferable from the wire. Fill it from a
            // per-op rule or a regression fixture; never derive it by trimming zeros.
            ["trueLen"] = null,
            ["z"] = z,
            ["decryptOk"] = decryptOk,
            ["inflateOk"] = inflateOk,
            ["sent"] = sent,
            ["len"] = decoded.Length,
            ["hex"] = material ? "" : Convert.ToHexString(decoded),
            ["raw"] = material ? null : Convert.ToHexString(frame)
        };
        _log.WriteLine(JsonSerializer.Serialize(fields));
    }
}
