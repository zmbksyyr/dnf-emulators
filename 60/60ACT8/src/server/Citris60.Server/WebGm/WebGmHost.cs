using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace Citris60.Server;

/// <summary>
/// 2026-12-19 内置网页版 GM（独立进程入口，与原版 60ACT8 服务端同 exe）：
///   60ACT8.Server.exe --webgm --data-dir &lt;runtime&gt; [--port 5052] [--web-root &lt;GM\webroot&gt;] [--bots-dir &lt;目录&gt;] [--no-browser] [--rebuild-catalog]
/// 设计参考 S1A5-GMweb（Java）的"离线直写 SQLite + 在线走服务端 GM 控制口 + PVF 物品目录"思路，本工具为独立 C# 实现，不复制其代码。
/// --bots-dir 缺省时：若 &lt;exeDir&gt;\ACT12_Server 存在（原版假人引擎目录）则用之，否则用 &lt;exeDir&gt;\bots（现有假人 INI 副本）。
/// 默认仅监听 127.0.0.1、无鉴权（本机工具）。
/// 2026-12-28（6号DBDS1227 云服务器部署）：可传 --bind 0.0.0.0 --token &lt;口令&gt; 开启远程模式——
///   访问 / 或 /api/* 需带口令（Header: X-ACT8-Token、Cookie: act8gm_token、或 GET /?token=口令 换取 Cookie 后跳回首页）。
///   不传 --token 时保持旧行为（无鉴权，仅建议 127.0.0.1 使用）。
/// </summary>
internal static class WebGmHost
{
    public static int Run(string[] args)
    {
        string exeDir = RuntimeConfig.ServerExecutableDirectory();
        string dataDir = Path.Combine(exeDir, "runtime");
        int port = 5052;
        bool noBrowser = false;
        bool rebuildCatalog = false;
        string? webRootArg = null;
        string bindArg = "127.0.0.1";
        string tokenArg = string.Empty;

        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i].ToLowerInvariant();
            if (a == "--data-dir" && i + 1 < args.Length) dataDir = Path.GetFullPath(args[++i]);
            else if ((a == "--port" || a == "--web-port") && i + 1 < args.Length && int.TryParse(args[i + 1], out int p) && p is > 0 and <= 65535) { port = p; i++; }
            else if (a == "--web-root" && i + 1 < args.Length) webRootArg = Path.GetFullPath(args[++i]);
            else if (a == "--no-browser") noBrowser = true;
            else if (a == "--rebuild-catalog") rebuildCatalog = true;
            else if (a == "--bind" && i + 1 < args.Length) bindArg = args[++i].Trim();
            else if (a == "--token" && i + 1 < args.Length) tokenArg = args[++i].Trim();
        }

        var config = new ServerConfig();
        try
        {
            RuntimeConfig.LoadServerSettings(config, dataDir);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[webgm] 读取 {Path.Combine(dataDir, "server.ini")} 失败: {ex.Message}");
            return 1;
        }

        string? webRoot = ResolveWebRoot(exeDir, webRootArg);
        if (webRoot is null)
        {
            Console.Error.WriteLine("[webgm] 未找到前端目录：请确认 GM\\webroot\\index.html 存在（或传 --web-root）");
            return 1;
        }

        string gmDir = Path.GetDirectoryName(webRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) ?? exeDir;
        string cachePath = Path.Combine(gmDir, "cache", "catalog.json");

        var ctx = new WebGmContext
        {
            DataDir = dataDir,
            DbPath = config.DatabasePath,
            PvfPath = config.PvfPath,
            ClientDir = config.ClientDir,
            GmControlPort = config.GmControlPort,
            CorePort = config.Port,
            WebRoot = webRoot,
            CatalogCachePath = cachePath,
            WebPort = port,
            Config = config,
        };

        try
        {
            ctx.Catalog = WebGmCatalog.LoadOrBuild(ctx, rebuildCatalog, msg => Console.WriteLine(msg));
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("[webgm] 物品目录加载失败: " + ex.Message);
            return 1;
        }

        IPAddress bindAddr = IPAddress.Loopback;
        if (!string.IsNullOrEmpty(bindArg) && bindArg != "127.0.0.1" && bindArg != "localhost")
        {
            if (bindArg is "0.0.0.0" or "*" or "+" or "any") bindAddr = IPAddress.Any;
            else if (!IPAddress.TryParse(bindArg, out bindAddr))
            {
                Console.Error.WriteLine($"[webgm] --bind 无效地址：{bindArg}");
                return 1;
            }
        }
        bool remoteMode = !Equals(bindAddr, IPAddress.Loopback);
        var listener = new TcpListener(bindAddr, port);
        try
        {
            listener.Start();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[webgm] 无法监听 {bindAddr}:{port}：{ex.Message}");
            return 1;
        }
        if (remoteMode && tokenArg.Length == 0)
            Console.Error.WriteLine("[webgm] 警告：远程模式（非 127.0.0.1）未设置 --token，任何人都能访问网页GM！请加 --token <口令>。");

        var api = new WebGmApi(ctx);
        string url = remoteMode ? $"http://{bindArg}:{port}/" : $"http://127.0.0.1:{port}/";
        Console.WriteLine("============================================================");
        Console.WriteLine($" ACT8 网页 GM 已启动: {url}");
        Console.WriteLine($" 监听地址 : {bindAddr}:{port}（{(tokenArg.Length > 0 ? "访问口令已启用" : "无口令")}）");
        Console.WriteLine($" 数据目录 : {dataDir}");
        Console.WriteLine($" 存档库   : {ctx.DbPath}");
        Console.WriteLine($" PVF      : {ctx.PvfPath}");
        Console.WriteLine($" 物品目录 : {ctx.Catalog.Count} 件（缓存 {cachePath}）");
        Console.WriteLine($" 在线控制 : 127.0.0.1:{ctx.GmControlPort}（服务端在跑时可用）");
        Console.WriteLine(" 关闭本窗口或按 Ctrl+C 即可停止网页 GM（不影响游戏服务端）");
        Console.WriteLine("============================================================");

        if (!noBrowser)
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
            catch { /* 打不开浏览器就手动访问 */ }
        }

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
        try
        {
            while (!cts.IsCancellationRequested)
            {
                TcpClient client;
                try { client = listener.AcceptTcpClient(); }
                catch { if (cts.IsCancellationRequested) break; continue; }
                _ = Task.Run(() => HandleClient(client, api, ctx.WebRoot, tokenArg));
            }
        }
        finally
        {
            try { listener.Stop(); } catch { }
        }
        return 0;
    }

    private static string? ResolveWebRoot(string exeDir, string? explicitArg)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrEmpty(explicitArg)) candidates.Add(explicitArg);
        candidates.Add(Path.GetFullPath(Path.Combine(exeDir, "..", "GM", "webroot")));
        candidates.Add(Path.Combine(exeDir, "WebGM", "wwwroot"));
        candidates.Add(Path.Combine(exeDir, "GM", "webroot"));
        foreach (string c in candidates)
        {
            if (File.Exists(Path.Combine(c, "index.html")))
                return Path.GetFullPath(c);
        }
        return null;
    }

    private static void HandleClient(TcpClient tcp, WebGmApi api, string webRoot, string token)
    {
        try
        {
            tcp.ReceiveTimeout = 8000;
            tcp.SendTimeout = 15000;
            using var stream = tcp.GetStream();
            var head = new List<byte>(1024);
            var one = new byte[1];
            while (head.Count < 32768)
            {
                int n = stream.Read(one, 0, 1);
                if (n <= 0) return;
                head.Add(one[0]);
                int c = head.Count;
                if (c >= 4 && head[c - 4] == 13 && head[c - 3] == 10 && head[c - 2] == 13 && head[c - 1] == 10) break;
            }
            string headerText = Encoding.ASCII.GetString(head.ToArray());
            string[] lines = headerText.Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length == 0) return;
            string[] parts = lines[0].Split(' ');
            if (parts.Length < 2) return;
            string method = parts[0].ToUpperInvariant();
            string target = parts[1];

            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            int contentLength = 0;
            for (int i = 1; i < lines.Length; i++)
            {
                int colon = lines[i].IndexOf(':');
                if (colon <= 0) continue;
                string hn = lines[i][..colon].Trim();
                string hv = lines[i][(colon + 1)..].Trim();
                headers[hn] = hv;
                if (hn.Equals("Content-Length", StringComparison.OrdinalIgnoreCase) && int.TryParse(hv, out int len))
                    contentLength = Math.Clamp(len, 0, 4 * 1024 * 1024);
            }
            byte[] bodyBytes = new byte[contentLength];
            int read = 0;
            while (read < contentLength)
            {
                int n = stream.Read(bodyBytes, read, contentLength - read);
                if (n <= 0) break;
                read += n;
            }
            string body = Encoding.UTF8.GetString(bodyBytes, 0, read);

            string path = target;
            string query = string.Empty;
            int q = target.IndexOf('?');
            if (q >= 0) { path = target[..q]; query = target[(q + 1)..]; }
            path = Uri.UnescapeDataString(path);

            // 2026-12-28 远程访问口令：--token 非空时启用
            if (!string.IsNullOrEmpty(token))
            {
                string qToken = QueryParam(query, "token");
                bool isApi = path.StartsWith("/api/", StringComparison.Ordinal);
                // GET 页面带 ?token=口令 → 写 Cookie 并 302 跳回同一路径（去掉 token 参数），之后 app.js 同源请求自动带 Cookie
                if (!isApi && (method == "GET" || method == "HEAD") && TokenEquals(qToken, token))
                {
                    string rest = RemoveQueryParam(query, "token");
                    string loc = path + (rest.Length > 0 ? "?" + rest : string.Empty);
                    WriteResponse(stream, 302, "text/plain; charset=utf-8", Array.Empty<byte>(), method == "HEAD",
                        $"Location: {loc}\r\nSet-Cookie: act8gm_token={token}; Path=/; HttpOnly; SameSite=Lax\r\n");
                    return;
                }
                bool authorized = TokenEquals(HeaderValue(headers, "x-act8-token"), token)
                    || TokenEquals(CookieValue(HeaderValue(headers, "cookie"), "act8gm_token"), token)
                    || TokenEquals(qToken, token);
                if (!authorized)
                {
                    if (isApi)
                    {
                        WriteResponse(stream, 401, "application/json; charset=utf-8",
                            Encoding.UTF8.GetBytes("{\"ok\":false,\"error\":\"unauthorized: 缺少或错误的访问口令（X-ACT8-Token / Cookie）\"}"));
                    }
                    else
                    {
                        byte[] page = Encoding.UTF8.GetBytes(AuthPage());
                        WriteResponse(stream, 401, "text/html; charset=utf-8", page, method == "HEAD");
                    }
                    return;
                }
            }

            if (path.StartsWith("/api/", StringComparison.Ordinal))
            {
                string json = api.Handle(method, path, query, body);
                WriteResponse(stream, 200, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(json));
                return;
            }

            if (method != "GET" && method != "HEAD")
            {
                WriteResponse(stream, 405, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("Method Not Allowed"));
                return;
            }
            if (path == "/") path = "/index.html";
            string safe = path.TrimStart('/').Replace('/', Path.DirectorySeparatorChar);
            if (safe.Contains("..", StringComparison.Ordinal))
            {
                WriteResponse(stream, 400, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("Bad Request"));
                return;
            }
            string file = Path.GetFullPath(Path.Combine(webRoot, safe));
            string rootFull = Path.GetFullPath(webRoot);
            if (!file.StartsWith(rootFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !File.Exists(file))
            {
                WriteResponse(stream, 404, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("Not Found"));
                return;
            }
            WriteResponse(stream, 200, MimeFor(file), File.ReadAllBytes(file), method == "HEAD");
        }
        catch
        {
            // 单连接异常不影响服务
        }
        finally
        {
            try { tcp.Close(); } catch { }
        }
    }

    private static bool TokenEquals(string? a, string b)
        => !string.IsNullOrEmpty(a) && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));

    private static string HeaderValue(Dictionary<string, string> headers, string name)
        => headers.TryGetValue(name, out string? v) ? v : string.Empty;

    private static string CookieValue(string cookieHeader, string name)
    {
        if (string.IsNullOrEmpty(cookieHeader)) return string.Empty;
        foreach (string part in cookieHeader.Split(';'))
        {
            int eq = part.IndexOf('=');
            if (eq <= 0) continue;
            if (part[..eq].Trim().Equals(name, StringComparison.Ordinal))
                return part[(eq + 1)..].Trim();
        }
        return string.Empty;
    }

    private static string QueryParam(string query, string key)
    {
        if (string.IsNullOrEmpty(query)) return string.Empty;
        foreach (string part in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = part.IndexOf('=');
            string k = eq >= 0 ? part[..eq] : part;
            if (!k.Equals(key, StringComparison.OrdinalIgnoreCase)) continue;
            return eq >= 0 ? Uri.UnescapeDataString(part[(eq + 1)..].Replace('+', ' ')) : string.Empty;
        }
        return string.Empty;
    }

    private static string RemoveQueryParam(string query, string key)
    {
        if (string.IsNullOrEmpty(query)) return string.Empty;
        var keep = new List<string>();
        foreach (string part in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = part.IndexOf('=');
            string k = eq >= 0 ? part[..eq] : part;
            if (!k.Equals(key, StringComparison.OrdinalIgnoreCase)) keep.Add(part);
        }
        return string.Join("&", keep);
    }

    private static string AuthPage()
        => "<!doctype html><html><head><meta charset=\"utf-8\"><title>60ACT8 网页GM · 输入访问口令</title>" +
           "<style>body{background:#080e1a;color:#e8f0fc;font-family:Microsoft YaHei,sans-serif;display:flex;align-items:center;justify-content:center;height:100vh;margin:0}" +
           "form{background:#0f1c33;border:1px solid #2a436a;border-radius:12px;padding:28px 34px;width:340px}" +
           "h2{margin:0 0 14px;font-size:18px}p{color:#8a9cb6;font-size:12px;line-height:1.7;margin:10px 0 0}" +
           "input{width:100%;box-sizing:border-box;padding:9px 10px;margin:6px 0 12px;background:#081120;border:1px solid #2a436a;border-radius:6px;color:#e8f0fc}" +
           "button{width:100%;padding:9px;background:#2f6fd0;color:#fff;border:0;border-radius:6px;font-size:14px;cursor:pointer}</style></head>" +
           "<body><form method=\"get\" action=\"/\"><h2>60ACT8 网页 GM</h2>" +
           "<div>访问口令（由服主在万能一键登录器【设置】里设置 / 生成）</div>" +
           "<input type=\"password\" name=\"token\" autofocus autocomplete=\"off\"><button type=\"submit\">进入 GM 平台</button>" +
           "<p>也可以直接点万能一键登录器的【一键打开GM】，会自动带口令跳转，无需手输。</p></form></body></html>";

    private static string MimeFor(string file) => Path.GetExtension(file).ToLowerInvariant() switch
    {
        ".html" or ".htm" => "text/html; charset=utf-8",
        ".css" => "text/css; charset=utf-8",
        ".js" => "application/javascript; charset=utf-8",
        ".json" => "application/json; charset=utf-8",
        ".svg" => "image/svg+xml",
        ".png" => "image/png",
        ".ico" => "image/x-icon",
        ".txt" => "text/plain; charset=utf-8",
        _ => "application/octet-stream",
    };

    private static void WriteResponse(NetworkStream stream, int status, string contentType, byte[] body, bool headOnly = false, string? extraHeaders = null)
    {
        string reason = status switch { 200 => "OK", 302 => "Found", 400 => "Bad Request", 401 => "Unauthorized", 404 => "Not Found", 405 => "Method Not Allowed", _ => "OK" };
        string head = $"HTTP/1.1 {status} {reason}\r\nContent-Type: {contentType}\r\nContent-Length: {body.Length}\r\nCache-Control: no-store\r\n{(extraHeaders ?? string.Empty)}Connection: close\r\n\r\n";
        byte[] hb = Encoding.ASCII.GetBytes(head);
        stream.Write(hb, 0, hb.Length);
        if (!headOnly && body.Length > 0) stream.Write(body, 0, body.Length);
        stream.Flush();
    }
}
