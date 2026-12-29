using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace Citris60.Server;

/// <summary>
/// 与运行中的 Citris60 服务端「本机 GM 控制口」通信（server.ini [network] gm_control_port）。
/// 行协议：UTF-8 JSON + '\n'，应答也是一行 JSON；仅 127.0.0.1。
/// </summary>
internal static class WebGmProxy
{
    public static bool TryRequest(WebGmContext ctx, string jsonLine, out string reply, out string error)
    {
        reply = string.Empty;
        error = string.Empty;
        int port = ctx.GmControlPort;
        if (port <= 0 || port > 65535)
        {
            error = "server.ini 未配置 gm_control_port（在线功能不可用）";
            return false;
        }
        try
        {
            using var tcp = new TcpClient();
            Task connect = tcp.ConnectAsync(IPAddress.Loopback, port);
            if (!connect.Wait(600) || !tcp.Connected)
            {
                error = $"GM 控制口 127.0.0.1:{port} 未监听（游戏服务端未运行/端口被其它程序占用）";
                return false;
            }
            tcp.ReceiveTimeout = 3000;
            tcp.SendTimeout = 2000;
            using var stream = tcp.GetStream();
            byte[] req = Encoding.UTF8.GetBytes(jsonLine + "\n");
            stream.Write(req, 0, req.Length);
            stream.Flush();

            var buf = new List<byte>(256);
            byte[] one = new byte[2048];
            DateTime deadline = DateTime.UtcNow.AddSeconds(3);
            while (buf.Count < 256 * 1024 && DateTime.UtcNow < deadline)
            {
                int n;
                try { n = stream.Read(one, 0, one.Length); }
                catch { break; }
                if (n <= 0) break;
                for (int i = 0; i < n; i++)
                {
                    buf.Add(one[i]);
                    if (one[i] == (byte)'\n')
                    {
                        reply = Encoding.UTF8.GetString(buf.ToArray()).Trim();
                        return reply.Length > 0;
                    }
                }
            }
            reply = Encoding.UTF8.GetString(buf.ToArray()).Trim();
            if (reply.Length == 0) error = "GM 控制口无应答";
            return reply.Length > 0;
        }
        catch (Exception ex)
        {
            error = ex.GetBaseException().Message;
            return false;
        }
    }

    public sealed record OnlineCharacter(long AccountId, long CharacterId, string Name, int Level, string SessionId, bool Enabled);

    public static bool TryListOnline(WebGmContext ctx, out List<OnlineCharacter> list, out string error)
    {
        list = [];
        if (!TryRequest(ctx, "{\"op\":\"list\",\"account_id\":0}", out string reply, out error))
            return false;
        try
        {
            using var doc = JsonDocument.Parse(reply);
            if (!doc.RootElement.TryGetProperty("ok", out var okEl) || !okEl.GetBoolean())
            {
                error = doc.RootElement.TryGetProperty("error", out var errEl) ? errEl.GetString() ?? "服务端拒绝" : "服务端拒绝";
                return false;
            }
            if (doc.RootElement.TryGetProperty("characters", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var c in arr.EnumerateArray())
                {
                    long acc = c.TryGetProperty("account_id", out var a) && a.TryGetInt64(out long av) ? av : 0;
                    long cid = c.TryGetProperty("id", out var id) && id.TryGetInt64(out long idv) ? idv : 0;
                    string name = c.TryGetProperty("name", out var n) ? n.GetString() ?? string.Empty : string.Empty;
                    int lvl = c.TryGetProperty("level", out var l) && l.TryGetInt32(out int lv) ? lv : 0;
                    string sid = c.TryGetProperty("session_id", out var s) ? s.GetString() ?? string.Empty : string.Empty;
                    bool en = c.TryGetProperty("enabled", out var e) && e.ValueKind == JsonValueKind.True;
                    list.Add(new OnlineCharacter(acc, cid, name, lvl, sid, en));
                }
            }
            return true;
        }
        catch (Exception ex)
        {
            error = "解析 GM 控制口应答失败: " + ex.Message;
            return false;
        }
    }

    /// <summary>把 "//xxx" / "/gm xxx" / "!gm xxx" 统一成服务端认的 "/gm xxx" 形式。</summary>
    public static bool NormalizeGmCommand(string raw, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        string t = raw.Trim();
        if (t.StartsWith("//", StringComparison.Ordinal) && t.Length > 2 && t[2] != '/')
        {
            normalized = "/gm " + t[2..].TrimStart();
            return normalized.Length > 4;
        }
        if (t.StartsWith("!gm ", StringComparison.Ordinal)) { normalized = "/gm " + t[4..].Trim(); return true; }
        if (t.StartsWith("/gm ", StringComparison.Ordinal)) { normalized = t; return true; }
        if (t.StartsWith("/gm", StringComparison.Ordinal) && t.Length == 3) return false;
        // 用户输入裸指令（如 "gold 1000"）自动补 "//"
        normalized = "/gm " + t;
        return true;
    }
}
