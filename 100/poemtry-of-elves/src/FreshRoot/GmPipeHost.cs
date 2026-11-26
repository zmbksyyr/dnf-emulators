using System.Buffers.Binary;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace FreshRoot;

// Local GM named-pipe host (original code; only the wire facts are
// shared with the old server's Formal GM pipe: pipe-name formula,
// 4-byte LE length + UTF-8 JSON frames, camelCase JSON, one request
// per connection, 15 s deadline, current-Windows-user-only ACL).
// The pipe name is derived from the server's store path
// (<root>/state/store.json) with the same formula the old pipe used
// for its database path, so the existing GmTool/GmWeb clients need no
// protocol change -- only the path they paste in.
public sealed class GmPipeHost
{
    private const int MaxRequestBytes = 65536;
    private const int MaxResponseBytes = 8 * 1024 * 1024;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly string _root;
    private readonly GmApplication _app;
    private readonly FileLog _log;
    private readonly CancellationTokenSource _stopped = new();
    private Task? _loop;

    public GmPipeHost(string root, GmApplication app, FileLog log)
    {
        _root = root; _app = app; _log = log;
    }

    // Pipe name: "DNF100-GM-" + first 24 hex of SHA256(UTF8(full
    // store path, uppercased)). Same formula as the old pipe's
    // database-path derivation, with store.json in place of the DB.
    public static string PipeName(string storePath)
    {
        var full = Path.GetFullPath(storePath).ToUpperInvariant();
        return "DNF100-GM-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(full)))[..24];
    }

    public string StorePath => Path.Combine(_root, "state", "store.json");

    public void Start()
    {
        if (!OperatingSystem.IsWindows())
        {
            _log.Write("gm pipe skipped: named pipes are Windows-only (this host is not Windows)");
            return;
        }
        _loop = LoopAsync(_stopped.Token);
    }

    public async Task StopAsync()
    {
        _stopped.Cancel();
        if (_loop is not null)
        {
            try { await _loop; } catch (OperationCanceledException) { }
        }
        _stopped.Dispose();
    }

    private NamedPipeServerStream CreatePipe()
    {
        var sid = WindowsIdentity.GetCurrent().User
            ?? throw new UnauthorizedAccessException("Missing Windows user SID.");
        var security = new PipeSecurity();
        security.SetOwner(sid);
        security.AddAccessRule(new PipeAccessRule(sid, PipeAccessRights.FullControl, AccessControlType.Allow));
        // .NET Core has no NamedPipeServerStream ctor taking a
        // PipeSecurity; the ACL-capable factory is
        // NamedPipeServerStreamAcl.Create.
        return NamedPipeServerStreamAcl.Create(PipeName(StorePath), PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 4096, 4096, security);
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        NamedPipeServerStream pipe;
        try { pipe = CreatePipe(); }
        catch (Exception ex) { _log.Write("gm pipe unavailable: " + ex.Message); return; }
        try
        {
            while (!ct.IsCancellationRequested)
            {
                using (pipe)
                {
                    try
                    {
                        await pipe.WaitForConnectionAsync(ct);
                        await HandleOneAsync(pipe, ct);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
                    catch (Exception ex) when (ex is IOException or OperationCanceledException or UnauthorizedAccessException or JsonException or InvalidDataException)
                    {
                        _log.Write("gm connection closed: " + ex.Message);
                    }
                }
                if (!ct.IsCancellationRequested) pipe = CreatePipe();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) { _log.Write("gm pipe listener stopped: " + ex.Message); }
        finally { pipe.Dispose(); }
    }

    private async Task HandleOneAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        var requestBytes = await ReadFrameAsync(pipe, MaxRequestBytes, deadline.Token);
        var request = JsonSerializer.Deserialize<GmRequest>(requestBytes, Json)
            ?? throw new InvalidDataException("Empty GM request.");
        if (string.IsNullOrWhiteSpace(request.Operation))
            throw new InvalidDataException("GM request needs an operation.");
        GmReply reply;
        try
        {
            var data = _app.Dispatch(request.Operation, request.Payload.Clone());
            _log.Write($"gm {request.Operation} ok");
            reply = new GmReply(true, data, null);
        }
        catch (Exception ex)
        {
            _log.Write($"gm {request.Operation} error={ex.Message}");
            reply = new GmReply(false, null, ex.Message);
        }
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        await WriteFrameAsync(pipe, JsonSerializer.SerializeToUtf8Bytes(reply, Json), MaxResponseBytes, deadline.Token);
    }

    // Frame: 4-byte LE length + UTF-8 JSON body. Requests over 64KB
    // and replies over 8MB are refused, same limits as the old pipe.
    private static async Task<byte[]> ReadFrameAsync(Stream stream, int maxBytes, CancellationToken ct)
    {
        var lenBuf = new byte[4];
        await ReadExactAsync(stream, lenBuf, ct);
        int len = BinaryPrimitives.ReadInt32LittleEndian(lenBuf);
        if (len <= 0 || len > maxBytes)
            throw new InvalidDataException($"GM frame length {len} out of range (max {maxBytes}).");
        var body = new byte[len];
        await ReadExactAsync(stream, body, ct);
        return body;
    }

    private static async Task WriteFrameAsync(Stream stream, byte[] body, int maxBytes, CancellationToken ct)
    {
        if (body.Length > maxBytes)
            throw new InvalidDataException($"GM reply too large: {body.Length} bytes (max {maxBytes}).");
        var lenBuf = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(lenBuf, body.Length);
        await stream.WriteAsync(lenBuf, ct);
        await stream.WriteAsync(body, ct);
        await stream.FlushAsync(ct);
    }

    private static async Task ReadExactAsync(Stream stream, byte[] buf, CancellationToken ct)
    {
        int read = 0;
        while (read < buf.Length)
        {
            int n = await stream.ReadAsync(buf.AsMemory(read), ct);
            if (n == 0) throw new IOException("GM connection closed mid-frame.");
            read += n;
        }
    }

    private sealed record GmRequest(string Operation, JsonElement Payload);
    private sealed record GmReply(bool Success, object? Data, string? Error);
}
