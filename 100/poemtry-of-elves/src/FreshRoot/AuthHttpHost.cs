using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace FreshRoot;

// Launcher auth (2026-11-26, user-settled model): the account itself is
// the identity. The server only recognises a Mid (+password); it does
// not recognise a client. Whoever logs in with account 123456 + password
// 123456 sees 123456's own independent character list -- the list follows
// the account, not a machine or a client.
//
// How it works, without touching client memory (no TCLS, no patches):
//   1. REGISTER (POST /auth/register {account, password}): creates the
//      account with the password hash. An existing account is an error
//      ("账号已存在，请直接登录"). Registering is explicit; login never
//      creates an account.
//   2. LOGIN (POST /auth/login {account, password}): verify only. Unknown
//      account -> "账号不存在，请先注册"; wrong password -> "密码不对".
//      Only an existing account with a matching password succeeds, and
//      the Mid is recorded as one pending login: one-time, cleared
//      when a game session claims it (no expiry).
//   3. The next game session that connects takes the pending Mid as its
//      account (GameServer); if no pending login is waiting it falls back
//      to the single "local" account exactly as before.
// The game packets themselves are unchanged, and the op1 LOGIN path is
// untouched (it still works on its own). An empty password is rejected
// outright (the launcher refuses to start and says so) so an account can
// never end up with an empty password by accident.
public sealed class AuthPending
{
    private readonly object _gate = new();
    private string? _mid;

    public void Set(string mid)
    {
        lock (_gate) { _mid = mid; }
    }

    // Takes the pending Mid if one is waiting; one-time, no expiry.
    public bool TryTake(out string mid)
    {
        lock (_gate)
        {
            mid = "";
            if (_mid is null) return false;
            mid = _mid;
            _mid = null;
            return true;
        }
    }
}

// Minimal HTTP/1.1 server on loopback only. Raw TcpListener (no
// HttpListener, so no URL-ACL / admin requirement): it reads one request
// (headers + Content-Length body), answers one JSON response, closes.
public sealed class AuthHttpHost
{
    public const int Port = 5052;
    private const int MaxHeaderBytes = 16384;
    private const int MaxBodyBytes = 4096;

    private readonly CharStore _store;
    private readonly FileLog _log;
    private readonly AuthPending _pending;
    private TcpListener? _listener;

    public AuthHttpHost(CharStore store, FileLog log, AuthPending pending)
    {
        _store = store;
        _log = log;
        _pending = pending;
    }

    public async Task RunAsync(CancellationToken ct)
    {
        try
        {
            _listener = new TcpListener(IPAddress.Loopback, Port);
            _listener.Start();
        }
        catch (Exception ex)
        {
            // Fail-soft: the game server must keep running even if the auth
            // port is taken. The launcher will refuse to start and say so,
            // and this line shows why.
            _log.Write($"DIAG auth-http unavailable port={Port}: {ex.Message}");
            return;
        }
        _log.Write($"DIAG auth-http listening 127.0.0.1:{Port} POST /auth/register /auth/login");
        try
        {
            while (!ct.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(ct); }
                catch (OperationCanceledException) { break; }
                catch (ObjectDisposedException) { break; }
                _ = HandleAsync(client, ct);
            }
        }
        catch (Exception ex) { _log.Write($"DIAG auth-http loop error: {ex.Message}"); }
        finally { try { _listener.Stop(); } catch { } }
    }

    public void Stop()
    {
        try { _listener?.Stop(); } catch { }
    }

    private async Task HandleAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        using (var stream = client.GetStream())
        {
            try
            {
                var req = await ReadHttpRequestAsync(stream, ct);
                if (req is null) return;
                var (method, path, body) = req.Value;
                if (method != "POST" || (path != "/auth/login" && path != "/auth/register"))
                {
                    await WriteJsonAsync(stream, 404, new { ok = false, error = "not found" }, ct);
                    return;
                }
                var (status, payload) = path == "/auth/register" ? Register(body) : Login(body);
                await WriteJsonAsync(stream, status, payload, ct);
            }
            catch (Exception ex) { _log.Write($"DIAG auth-http handler error: {ex.Message}"); }
        }
    }

    // POST /auth/register {account, password} -> 200 {ok, account} or
    // 400/409 {ok:false, error}. Explicit registration only: an existing
    // account is an error, it is NOT silently re-created or overwritten.
    private (int Status, object Payload) Register(byte[] body)
    {
        var (account, password, error) = ParseCredentials(body);
        if (error is not null) return (400, new { ok = false, error });
        var (exists, _) = _store.GetAccount(account);
        if (exists)
        {
            _log.Write($"DIAG auth-register account={account} result=already-exists");
            return (409, new { ok = false, error = "账号已存在，请直接登录" });
        }
        _store.CreateAccount(account, password);
        _log.Write($"DIAG auth-register account={account} result=created");
        return (200, new { ok = true, account });
    }

    // POST /auth/login {account, password} -> 200 {ok, account}
    // or 400/401 {ok:false, error}. Verify ONLY: it never creates an
    // account. Unknown account -> register first; wrong password -> error.
    // Only an existing account with a matching password succeeds, and the
    // Mid is recorded as one pending login (one-time, no expiry).
    private (int Status, object Payload) Login(byte[] body)
    {
        var (account, password, error) = ParseCredentials(body);
        if (error is not null) return (400, new { ok = false, error });
        var (exists, storedHash) = _store.GetAccount(account);
        if (!exists)
        {
            _log.Write($"DIAG auth-login account={account} result=unknown-account");
            return (401, new { ok = false, error = "账号不存在，请先注册" });
        }
        if (string.IsNullOrEmpty(storedHash) || !CharStore.CheckPassword(password, storedHash))
        {
            _log.Write($"DIAG auth-login account={account} result=wrong-password");
            return (401, new { ok = false, error = "密码不对" });
        }
        _log.Write($"DIAG auth-login account={account} result=verified");
        _pending.Set(account);
        return (200, new { ok = true, account });
    }

    // Shared {account, password} parsing + validation. Returns
    // (account, password, null) on success, ("", "", error) on failure.
    private static (string Account, string Password, string? Error) ParseCredentials(byte[] body)
    {
        string account, password;
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            account = root.TryGetProperty("account", out var a) && a.ValueKind == JsonValueKind.String
                ? a.GetString() ?? "" : "";
            password = root.TryGetProperty("password", out var p) && p.ValueKind == JsonValueKind.String
                ? p.GetString() ?? "" : "";
        }
        catch (Exception)
        {
            return ("", "", "bad json");
        }
        account = account.Trim();
        if (account.Length < 1 || account.Length > 30 || account.Any(c => c < 0x21 || c > 0x7e))
            return ("", "", "bad account");
        if (string.IsNullOrEmpty(password) || password.Length > 64)
            return ("", "", "password required");
        return (account, password, null);
    }

    private static async Task<(string Method, string Path, byte[] Body)?> ReadHttpRequestAsync(
        NetworkStream stream, CancellationToken ct)
    {
        var raw = new List<byte>();
        var tmp = new byte[4096];
        int headerEnd = -1;
        while (headerEnd < 0)
        {
            if (raw.Count > MaxHeaderBytes) return null;
            int n = await stream.ReadAsync(tmp, ct);
            if (n == 0) return null;
            raw.AddRange(new ArraySegment<byte>(tmp, 0, n));
            headerEnd = FindDoubleCrlf(raw);
        }
        int bodyStart = headerEnd + 4;
        string headers = Encoding.ASCII.GetString(raw.ToArray(), 0, headerEnd);
        var firstLine = headers.Split(new[] { "\r\n" }, StringSplitOptions.None)[0].Split(' ');
        if (firstLine.Length < 2) return null;
        int contentLength = 0;
        foreach (var line in headers.Split(new[] { "\r\n" }, StringSplitOptions.None).Skip(1))
        {
            int c = line.IndexOf(':');
            if (c > 0 && line[..c].Trim().Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                int.TryParse(line[(c + 1)..].Trim(), out contentLength);
        }
        if (contentLength < 0 || contentLength > MaxBodyBytes) return null;
        while (raw.Count - bodyStart < contentLength)
        {
            int n = await stream.ReadAsync(tmp, ct);
            if (n == 0) return null;
            raw.AddRange(new ArraySegment<byte>(tmp, 0, n));
        }
        var body = raw.Skip(bodyStart).Take(contentLength).ToArray();
        return (firstLine[0], firstLine[1], body);
    }

    private static int FindDoubleCrlf(List<byte> buf)
    {
        for (int i = 0; i + 3 < buf.Count; i++)
            if (buf[i] == 13 && buf[i + 1] == 10 && buf[i + 2] == 13 && buf[i + 3] == 10)
                return i;
        return -1;
    }

    private static async Task WriteJsonAsync(NetworkStream stream, int status, object payload, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(payload);
        var body = Encoding.UTF8.GetBytes(json);
        string reason = status switch
        {
            200 => "OK",
            400 => "Bad Request",
            401 => "Unauthorized",
            404 => "Not Found",
            _ => "OK",
        };
        var head = $"HTTP/1.1 {status} {reason}\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head), ct);
        await stream.WriteAsync(body, ct);
    }
}
