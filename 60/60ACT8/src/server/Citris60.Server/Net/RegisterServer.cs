using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace Citris60.Server;

/// <summary>
/// 玩家版登录器注册口（server.ini [network] register_port，默认 7003；0 = 关闭）。
/// 一行 UTF-8 JSON 请求：{"op":"register","account":"xxx","password":"yyy"}
/// 一行 JSON 应答：{"ok":true,"account_id":N,"account":"xxx","message":"注册成功"} 或 {"ok":false,"error":"..."}
/// 只接受 op=register；新账号为普通玩家（gm_enabled=0、cera=0），写入 accounts 表后即出现在服务端后台与 WebGM「账号与角色」。
/// 同一 IP 10 分钟内最多 10 次注册请求（防刷号）；单请求最大 1024 字节，5 秒超时。
/// </summary>
public sealed class RegisterServer
{
    const int MaxRequestBytes = 1024;
    const int MaxPerIp = 10;
    static readonly TimeSpan Window = TimeSpan.FromMinutes(10);

    readonly Func<string, string, (long Id, string Error)> _register;
    readonly object _rateLock = new();
    readonly Dictionary<string, List<DateTime>> _rate = new(StringComparer.Ordinal);
    TcpListener? _listener;
    Thread? _acceptThread;
    volatile bool _running;

    public int Port { get; private set; }
    public bool Running => _running;

    public RegisterServer(Func<string, string, (long Id, string Error)> register)
    {
        _register = register ?? throw new ArgumentNullException(nameof(register));
    }

    public bool Start(string host, ushort port)
    {
        try
        {
            IPAddress ip = host == "0.0.0.0" ? IPAddress.Any : IPAddress.Parse(host);
            var listener = new TcpListener(ip, port);
            listener.Start();
            _listener = listener;
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            _running = true;
            _acceptThread = new Thread(AcceptLoop) { IsBackground = true, Name = "RegisterAccept" };
            _acceptThread.Start();
            return true;
        }
        catch (Exception ex)
        {
            DnfLog.Err("register", $"player register listener failed host={host} port={port}: {ex.Message}");
            return false;
        }
    }

    public void Stop()
    {
        _running = false;
        try { _listener?.Stop(); } catch { }
        var t = _acceptThread;
        if (t is not null && t.IsAlive && Thread.CurrentThread != t)
            try { t.Join(1000); } catch { }
        _acceptThread = null;
        _listener = null;
    }

    void AcceptLoop()
    {
        while (_running)
        {
            TcpClient client;
            try { client = _listener!.AcceptTcpClient(); }
            catch { if (!_running) break; continue; }
            ThreadPool.QueueUserWorkItem(_ => HandleClient(client));
        }
    }

    static string IpOf(TcpClient client)
    {
        try { return ((IPEndPoint)client.Client.RemoteEndPoint!).Address.ToString(); }
        catch { return "?"; }
    }

    bool AllowAttempt(string ip)
    {
        DateTime now = DateTime.UtcNow;
        lock (_rateLock)
        {
            if (!_rate.TryGetValue(ip, out var list)) { list = new List<DateTime>(); _rate[ip] = list; }
            list.RemoveAll(t => now - t > Window);
            if (list.Count >= MaxPerIp) return false;
            list.Add(now);
            if (_rate.Count > 4096)
            {
                var stale = new List<string>();
                foreach (var kv in _rate)
                    if (kv.Value.Count == 0 || now - kv.Value[^1] > Window) stale.Add(kv.Key);
                foreach (var k in stale) _rate.Remove(k);
            }
            return true;
        }
    }

    static void Reply(NetworkStream ns, object payload)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload) + "\n");
        ns.Write(bytes, 0, bytes.Length);
        ns.Flush();
    }

    void HandleClient(TcpClient client)
    {
        string ip = IpOf(client);
        try
        {
            using (client)
            {
                client.ReceiveTimeout = 5000;
                client.SendTimeout = 5000;
                NetworkStream ns = client.GetStream();
                var buf = new MemoryStream();
                var one = new byte[1];
                while (buf.Length < MaxRequestBytes)
                {
                    int n = ns.Read(one, 0, 1);
                    if (n <= 0) break;
                    if (one[0] == (byte)'\n') break;
                    buf.WriteByte(one[0]);
                }
                string line = Encoding.UTF8.GetString(buf.ToArray()).Trim();
                if (line.Length == 0)
                {
                    Reply(ns, new { ok = false, error = "空请求" });
                    return;
                }
                string account = "", password = "", op = "";
                try
                {
                    using JsonDocument doc = JsonDocument.Parse(line);
                    if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new JsonException("not object");
                    if (doc.RootElement.TryGetProperty("op", out var opEl) && opEl.ValueKind == JsonValueKind.String) op = opEl.GetString() ?? "";
                    if (doc.RootElement.TryGetProperty("account", out var accEl) && accEl.ValueKind == JsonValueKind.String) account = accEl.GetString() ?? "";
                    if (doc.RootElement.TryGetProperty("password", out var pwdEl) && pwdEl.ValueKind == JsonValueKind.String) password = pwdEl.GetString() ?? "";
                }
                catch
                {
                    Reply(ns, new { ok = false, error = "请求格式错误" });
                    return;
                }
                if (!string.Equals(op, "register", StringComparison.OrdinalIgnoreCase))
                {
                    Reply(ns, new { ok = false, error = "不支持的请求" });
                    return;
                }
                account = account.Trim();
                if (!AllowAttempt(ip))
                {
                    DnfLog.Warn("register", $"player register rate-limited from={ip}");
                    Reply(ns, new { ok = false, error = "注册请求过于频繁，请稍后再试" });
                    return;
                }
                (long id, string err) = _register(account, password ?? "");
                if (id <= 0)
                {
                    DnfLog.Info("register", $"player register account={account} from={ip} ok=0 reason={err}");
                    Reply(ns, new { ok = false, error = err ?? "注册失败" });
                    return;
                }
                DnfLog.Info("register", $"player register account={account} id={id} from={ip} ok=1");
                Reply(ns, new { ok = true, account_id = id, account, message = "注册成功" });
            }
        }
        catch (Exception ex)
        {
            DnfLog.Warn("register", $"player register client error from={ip}: {ex.Message}");
        }
    }
}