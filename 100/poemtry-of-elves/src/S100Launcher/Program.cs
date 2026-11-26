// 登录器 (S100Launcher): starts the S100-patched DNF client and connects it to FreshRoot.
// The project/file name stays S100Launcher; the user-facing name is 登录器.
// Reference: client38-launcher/Program.cs (Client38 --launch mode).
// Differences from Client38 (deliberate, because the target binary is different):
//   - No SHA256 gate: Client38 --plain-experimental only accepts the original S4
//     client's hash (27414D0F...); the S100 client (E1C4D283...) is rejected by design.
//   - No in-memory patches: Client38's TCLS Patch / Guard / LatePatch sites are
//     S4-client RVAs and expected bytes; they do not match the S100-patched binary
//     (Patch() returns false -> "No matching callsites", exit 2 -> client never starts).
//     The S100 client is already patched for the S100 (plaintext+CRC) protocol by
//     ClientPatch, so no patching is needed or valid here.
//   - Same start arguments and environment shape as Client38 --launch, but the
//     channel host/port/account are CONFIGURABLE (2026-11-26, chain A fix):
//     resolved from client-launch.local.json (ServerAddress/ChannelPort/Account,
//     written by DNFLogin) with DNF_MID env override for the account, falling
//     back to 127.0.0.1:7001 + "local" when the file/fields are missing.
//     Previously all three were hardcoded (args "99?127.0.0.1?7001?...",
//     DNF100_CHANNEL_HOST/PORT=127.0.0.1/7001, DNF100_LOCAL_ACCOUNT=local).
// Usage (登录器): S100Launcher.exe [client directory] [--server <ip>]
//   Default client directory: D:\BaiduNetdiskDownload\DNF100\100CN最后一个版本\DNF_SEASON4_OB_V34.1.6.0
//   --server <ip> overrides the server IP from client-launch.local.json.
//   Server IP (game server, 7001/10019) is resolved in this order:
//   --server > client-launch.local.json ServerAddress > prompt on the
//   console (Enter = 127.0.0.1) when nothing is configured. The resolved
//   IP is written back to client-launch.local.json so the client connects
//   to it too. The 5052 auth endpoint is loopback-only by design: the
//   launcher always talks to it on 127.0.0.1, NOT on the selected server
//   IP. Do not mix the two up.
// Register mode (creates the account on the server, exits, never starts
// the game): S100Launcher.exe --register [client directory] [--server <ip>]
//   Credentials come from client-launch.local.json (Account/Password);
//   anything missing is asked for on the console (password without echo).
// Self-test (no client started, runs on Linux too):
//   S100Launcher.exe --self-test-server-config [client directory]
//     Resolves the server config for the directory and prints it.
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

class Program
{
    static string? LogPath;
    static void Log(string s)
    {
        Console.WriteLine(s);
        try { if (LogPath != null) File.AppendAllText(LogPath, DateTime.Now.ToString("HH:mm:ss") + " " + s + Environment.NewLine); } catch { }
    }
    static void LogErr(string s)
    {
        Console.Error.WriteLine(s);
        try { if (LogPath != null) File.AppendAllText(LogPath, DateTime.Now.ToString("HH:mm:ss") + " ERR " + s + Environment.NewLine); } catch { }
    }

    [DllImport("ntdll")]
    static extern int NtQueryInformationProcess(IntPtr h, int kind, IntPtr[] data, int size, out int length);

    static int Parent(Process p)
    {
        var data = new IntPtr[6];
        return NtQueryInformationProcess(p.Handle, 0, data, IntPtr.Size * 6, out _) == 0 ? data[5].ToInt32() : -1;
    }

    // Resolved channel server + account. Defaults preserve the old behaviour
    // exactly (127.0.0.1:7001, account "local") when no config is present.
    // Password comes from client-launch.local.json ("Password"); it is never
    // logged. An empty password means the user has not filled it in yet.
    sealed record ServerConfig(string Host, int Port, string Account, string Password)
    {
        public string LaunchArgs => $"99?{Host}?{Port}?0?de509f65e9ccaae621cb7278fc2b8e6c?01?1?0?0?0?0?1?9n2b1c8r3w7y?0?0?19847";
    }

    static bool ValidHost(string host)
    {
        if (string.IsNullOrWhiteSpace(host) || host.Length > 253) return false;
        if (IPAddress.TryParse(host, out _)) return true;
        // Hostname: letters/digits/dots/hyphens, must contain a dot or be localhost.
        if (host is "localhost") return true;
        return host.All(c => char.IsLetterOrDigit(c) || c is '.' or '-') && host.Contains('.')
            && !host.StartsWith('.') && !host.EndsWith('.') && !host.Contains("..");
    }

    // Server IP (game server, 7001/10019) resolution order:
    //   1. --server <ip> on the command line (cliServer),
    //   2. client-launch.local.json ServerAddress,
    //   3. prompt on the console when nothing is configured (allowPrompt;
    //      Enter = 127.0.0.1), otherwise the 127.0.0.1 default.
    // The resolved IP is logged with its source (DIAG server-ip) so the
    // final choice is always visible. Callers write it back to the config
    // file with SaveServerAddress (not done here: the self-test is
    // read-only). The 5052 auth endpoint is NOT governed by this IP: it
    // only listens on 127.0.0.1 and the launcher always talks to it there.
    static ServerConfig ResolveServerConfig(string dir, string? cliServer = null, bool allowPrompt = false)
    {
        string host = "127.0.0.1";
        string source = "default";
        int port = 7001;
        string? account = null;
        string password = "";
        string cfgPath = Path.Combine(dir, "client-launch.local.json");
        bool configHasServer = false;
        try
        {
            if (File.Exists(cfgPath))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(cfgPath));
                var root = doc.RootElement;
                if (root.TryGetProperty("ServerAddress", out var h) && h.ValueKind == JsonValueKind.String)
                {
                    string v = h.GetString()!.Trim();
                    if (ValidHost(v)) { host = v; source = "config"; configHasServer = true; }
                    else Log($"DIAG server-config bad ServerAddress '{v}' in {cfgPath}; ignoring");
                }
                if (root.TryGetProperty("ChannelPort", out var p) && p.ValueKind == JsonValueKind.Number
                    && p.TryGetInt32(out int pv) && pv >= 1 && pv <= 65535)
                    port = pv;
                if (root.TryGetProperty("Account", out var a) && a.ValueKind == JsonValueKind.String)
                    account = a.GetString();
                if (root.TryGetProperty("Password", out var pw) && pw.ValueKind == JsonValueKind.String)
                    password = pw.GetString() ?? "";
                Log($"DIAG server-config file={cfgPath} host={host} port={port} password={(password.Length > 0 ? "set" : "empty")}");
            }
            else
            {
                Log($"DIAG server-config no {cfgPath}; defaults host={host} port={port}");
            }
        }
        catch (Exception e)
        {
            Log($"DIAG server-config read failed ({e.Message}); defaults host={host} port={port}");
        }
        // --server wins over the config file.
        if (!string.IsNullOrWhiteSpace(cliServer))
        {
            string v = cliServer.Trim();
            if (ValidHost(v)) { host = v; source = "cli"; }
            else Log($"DIAG --server '{v}' is not a valid host/IP; ignoring");
        }
        // Nothing configured anywhere: ask the user (interactive modes
        // only). Enter accepts the 127.0.0.1 default.
        else if (!configHasServer && allowPrompt)
        {
            string prompted = PromptForServer();
            if (!string.IsNullOrEmpty(prompted)) { host = prompted; source = "prompt"; }
        }
        // Account: DNF_MID env (set by DNFLogin / Start-Client-mid.ps1) wins,
        // then the config file's Account field, then "local".
        // The 100CN plugin requires 1-64 chars; anything else falls back.
        string envMid = (Environment.GetEnvironmentVariable("DNF_MID") ?? "").Trim();
        string acc = !string.IsNullOrWhiteSpace(envMid) ? envMid
            : !string.IsNullOrWhiteSpace(account) ? account!.Trim() : "local";
        if (acc.Length < 1 || acc.Length > 64)
        {
            Log($"DIAG server-config account length {acc.Length} out of 1-64; using local");
            acc = "local";
        }
        Log($"DIAG server-ip {host} source={source}");
        Log($"DIAG server-config resolved host={host} port={port} account={acc} password={(password.Length > 0 ? "set" : "empty")}");
        return new ServerConfig(host, port, acc, password);
    }

    // Ask the user for the game server IP on the console. Empty input
    // accepts 127.0.0.1. Up to 3 tries, then the default. Returns "" only
    // when there is no console to read from (then the caller keeps the
    // default).
    static string PromptForServer()
    {
        try
        {
            for (int i = 0; i < 3; i++)
            {
                Console.Write("Server IP (Enter = 127.0.0.1): ");
                string? line = Console.ReadLine();
                if (line is null) return "";
                string v = line.Trim();
                if (v.Length == 0) return "127.0.0.1";
                if (ValidHost(v)) return v;
                Console.WriteLine($"'{v}' is not a valid IP/hostname, try again.");
            }
            Console.WriteLine("Using default 127.0.0.1.");
            return "127.0.0.1";
        }
        catch
        {
            return "";
        }
    }

    // Write the resolved server IP back to client-launch.local.json
    // (ServerAddress), preserving every other field. Only writes when the
    // file is missing or holds a different IP, so a config that already
    // matches is left untouched. A malformed file is never clobbered.
    static void SaveServerAddress(string dir, string host)
    {
        string cfgPath = Path.Combine(dir, "client-launch.local.json");
        try
        {
            string json;
            if (File.Exists(cfgPath))
            {
                string text = File.ReadAllText(cfgPath);
                using var doc = JsonDocument.Parse(text);
                if (doc.RootElement.TryGetProperty("ServerAddress", out var cur)
                    && cur.ValueKind == JsonValueKind.String
                    && string.Equals(cur.GetString()?.Trim(), host, StringComparison.OrdinalIgnoreCase))
                    return; // already matches; leave the file alone
                using var ms = new MemoryStream();
                using (var writer = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
                {
                    writer.WriteStartObject();
                    foreach (var prop in doc.RootElement.EnumerateObject())
                    {
                        if (prop.NameEquals("ServerAddress")) continue;
                        prop.WriteTo(writer);
                    }
                    writer.WriteString("ServerAddress", host);
                    writer.WriteEndObject();
                }
                json = Encoding.UTF8.GetString(ms.ToArray());
            }
            else
            {
                json = JsonSerializer.Serialize(new { ServerAddress = host }, new JsonSerializerOptions { WriteIndented = true });
            }
            File.WriteAllText(cfgPath, json);
            Log($"DIAG server-config wrote ServerAddress={host} to {cfgPath}");
        }
        catch (Exception e)
        {
            Log($"DIAG server-config write-back failed ({e.Message}); continuing with host={host}");
        }
    }

    // Extract --server <ip> from the args. Returns (overrideIp, positional)
    // where positional is args with the --server pair removed, so the mode /
    // directory parsing below sees only positional arguments.
    static (string? OverrideIp, string[] Positional) ParseServerArg(string[] args)
    {
        string? cliServer = null;
        var positional = new List<string>();
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--server")
            {
                if (i + 1 < args.Length && !args[i + 1].StartsWith("--"))
                {
                    cliServer = args[i + 1];
                    i++;
                }
                else
                {
                    Log("DIAG --server needs an IP value; ignoring");
                }
            }
            else positional.Add(args[i]);
        }
        return (cliServer, positional.ToArray());
    }

    // TCP probe of the channel port before starting the client: if the server
    // is not listening, starting the client just lands on a dead channel.
    // Returns true when a connection succeeds within the timeout.
    static bool ProbeChannel(string host, int port, int timeoutMs = 3000)
    {
        try
        {
            using var c = new TcpClient();
            if (!c.ConnectAsync(host, port).Wait(timeoutMs)) return false;
            return c.Connected;
        }
        catch { return false; }
    }

    // Auth endpoint address. The server's /auth/* HTTP interface ONLY
    // listens on 127.0.0.1 (loopback) by design, so the launcher always
    // talks to it there -- NOT on the selected game server IP. The game
    // server IP (7001/10019, ServerConfig.Host) is a different thing;
    // do not mix the two up.
    const string AuthHost = "127.0.0.1";
    const int AuthPort = 5052;

    // Launcher auth: POST {account, password} as JSON to the server's
    // loopback auth endpoint (127.0.0.1:5052) BEFORE starting the client.
    // The server verifies (or, for register, creates) the account and, on
    // login, remembers the Mid for 60s; the game session that connects
    // next becomes that account. The launcher only talks to the server
    // over HTTP here: no TCLS, no client process memory access, no
    // patching. Returns false with a reason in `error` when the server
    // refuses or is unreachable; the caller must then refuse to start
    // the client.
    // The POST is sent over a raw TcpClient, NOT HttpClient: the endpoint
    // is loopback-only, so no proxy must ever be involved, and a plain
    // socket is deterministic (HttpClient would honour system proxy
    // settings and could route a loopback request through a proxy).
    static bool PostAuth(string endpoint, string account, string password, out string error)
    {
        error = "";
        try
        {
            string json = JsonSerializer.Serialize(new { account, password });
            byte[] body = Encoding.UTF8.GetBytes(json);
            using var client = new TcpClient();
            // NoDelay + a single write: the request is tiny; sending it in
            // one segment avoids Nagle/delayed-ACK stalls on loopback.
            client.NoDelay = true;
            if (!client.ConnectAsync(AuthHost, AuthPort).Wait(5000) || !client.Connected)
            {
                error = $"auth {endpoint} unreachable: connect to {AuthHost}:{AuthPort} failed";
                return false;
            }
            using var stream = client.GetStream();
            stream.ReadTimeout = 5000;
            string head = $"POST /auth/{endpoint} HTTP/1.1\r\nHost: {AuthHost}:{AuthPort}\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n";
            byte[] request = Encoding.ASCII.GetBytes(head).Concat(body).ToArray();
            stream.Write(request, 0, request.Length);
            stream.Flush();
            using var ms = new MemoryStream();
            var tmp = new byte[4096];
            int n;
            while ((n = stream.Read(tmp, 0, tmp.Length)) > 0)
                ms.Write(tmp, 0, n);
            string resp = Encoding.UTF8.GetString(ms.ToArray());
            int sep = resp.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            if (sep < 0) { error = $"auth {endpoint} bad response"; return false; }
            int eol = resp.IndexOf("\r\n", StringComparison.Ordinal);
            if (eol < 0) { error = $"auth {endpoint} bad response"; return false; }
            var parts = resp[..eol].Split(' ');
            if (parts.Length < 2 || !int.TryParse(parts[1], out int status))
            { error = $"auth {endpoint} bad response"; return false; }
            string respBody = resp[(sep + 4)..];
            if (status < 200 || status >= 300)
            {
                error = $"auth {endpoint} failed HTTP {status}: {respBody}";
                return false;
            }
            using var doc = JsonDocument.Parse(respBody);
            if (!doc.RootElement.TryGetProperty("ok", out var ok) || !ok.GetBoolean())
            {
                string err = doc.RootElement.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String
                    ? e.GetString() ?? "unknown" : "unknown";
                error = $"auth {endpoint} rejected: {err}";
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            error = $"auth {endpoint} unreachable: {ex.Message}";
            return false;
        }
    }

    static bool AuthLogin(string account, string password, out string error)
        => PostAuth("login", account, password, out error);

    static bool AuthRegister(string account, string password, out string error)
        => PostAuth("register", account, password, out error);

    // Read a password from the console without echoing it.
    static string ReadPassword()
    {
        try
        {
            var sb = new StringBuilder();
            while (true)
            {
                var key = Console.ReadKey(intercept: true);
                if (key.Key == ConsoleKey.Enter) break;
                if (key.Key == ConsoleKey.Backspace)
                {
                    if (sb.Length > 0) sb.Length--;
                    continue;
                }
                if (!char.IsControl(key.KeyChar)) sb.Append(key.KeyChar);
            }
            return sb.ToString();
        }
        catch
        {
            // No console (piped input): fall back to a plain line read.
            return Console.ReadLine() ?? "";
        }
    }

    // Credentials for --register: Account + Password from
    // client-launch.local.json; anything missing is asked for on the
    // console (password without echo). Does NOT apply the DNF_MID env
    // override: registering is explicit, from the file or the user.
    static (string Account, string Password) ResolveRegisterCredentials(string dir)
    {
        string account = "";
        string password = "";
        string cfgPath = Path.Combine(dir, "client-launch.local.json");
        try
        {
            if (File.Exists(cfgPath))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(cfgPath));
                var root = doc.RootElement;
                if (root.TryGetProperty("Account", out var a) && a.ValueKind == JsonValueKind.String)
                    account = a.GetString()?.Trim() ?? "";
                if (root.TryGetProperty("Password", out var p) && p.ValueKind == JsonValueKind.String)
                    password = p.GetString() ?? "";
            }
        }
        catch (Exception e) { Console.WriteLine($"DIAG register config read failed ({e.Message})"); }
        if (string.IsNullOrWhiteSpace(account))
        {
            Console.Write("Account (Mid): ");
            account = (Console.ReadLine() ?? "").Trim();
        }
        if (string.IsNullOrEmpty(password))
        {
            Console.Write("Password: ");
            password = ReadPassword();
            Console.WriteLine();
        }
        return (account, password);
    }

    static int Main(string[] args)
    {
        try
        {
            // --server <ip> may appear anywhere in the args; it overrides
            // the server IP from client-launch.local.json. Strip it out
            // first so the mode / directory parsing below sees only
            // positional arguments.
            var (cliServer, rest) = ParseServerArg(args);
            args = rest;

            // Self-test: resolve + print the server config, start nothing.
            // Read-only: no prompting, no config write-back.
            if (args.Length >= 1 && args[0] == "--self-test-server-config")
            {
                string dir = args.Length >= 2
                    ? Path.GetFullPath(args[1])
                    : @"D:\BaiduNetdiskDownload\DNF100\100CN最后一个版本\DNF_SEASON4_OB_V34.1.6.0";
                var cfg = ResolveServerConfig(dir, cliServer, allowPrompt: false);
                Console.WriteLine($"DIAG server-config host={cfg.Host} port={cfg.Port} account={cfg.Account}");
                Console.WriteLine($"DIAG launch-args {cfg.LaunchArgs}");
                Console.WriteLine($"DIAG env DNF100_CHANNEL_HOST={cfg.Host} DNF100_CHANNEL_PORT={cfg.Port} DNF100_LOCAL_ACCOUNT={cfg.Account}");
                bool ok = ProbeChannel(cfg.Host, cfg.Port);
                Console.WriteLine($"DIAG probe host={cfg.Host} port={cfg.Port} ok={ok}");
                bool authOk = AuthLogin(cfg.Account, cfg.Password, out string stAuthErr);
                Console.WriteLine($"DIAG auth-login account={cfg.Account} ok={authOk}" + (authOk ? "" : $" err={stAuthErr}"));
                return 0;
            }

            // Register mode: create the account on the server, then exit
            // (never starts the game). Credentials come from
            // client-launch.local.json; anything missing is asked for on
            // the console (password without echo). The resolved server IP
            // is written back to the config so it stays in sync.
            if (args.Length >= 1 && args[0] == "--register")
            {
                string regDir = args.Length >= 2
                    ? Path.GetFullPath(args[1])
                    : @"D:\BaiduNetdiskDownload\DNF100\100CN最后一个版本\DNF_SEASON4_OB_V34.1.6.0";
                var regCfg = ResolveServerConfig(regDir, cliServer, allowPrompt: true);
                SaveServerAddress(regDir, regCfg.Host);
                var (regAccount, regPassword) = ResolveRegisterCredentials(regDir);
                if (string.IsNullOrWhiteSpace(regAccount))
                {
                    Console.WriteLine("DIAG register account is empty; abort.");
                    return 1;
                }
                if (string.IsNullOrEmpty(regPassword))
                {
                    Console.WriteLine("DIAG register password is empty; abort.");
                    return 1;
                }
                bool regOk = AuthRegister(regAccount, regPassword, out string regErr);
                Console.WriteLine(regOk
                    ? $"DIAG register account={regAccount} ok=True"
                    : $"DIAG register account={regAccount} failed: {regErr}");
                return regOk ? 0 : 1;
            }

            string dir2 = args.Length >= 1
                ? Path.GetFullPath(args[0])
                : @"D:\BaiduNetdiskDownload\DNF100\100CN最后一个版本\DNF_SEASON4_OB_V34.1.6.0";
            LogPath = Path.Combine(dir2, "S100Launcher.log");
            try { File.AppendAllText(LogPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " 登录器 start" + Environment.NewLine); } catch { }
            string exe = Path.Combine(dir2, "DNF.exe");
            if (!File.Exists(exe))
            {
                LogErr($"Client not found: {exe}");
                return 1;
            }

            // Refuse to run alongside an already-running client from the same path.
            foreach (var p in Process.GetProcessesByName("DNF"))
            {
                using (p)
                {
                    if (string.Equals(p.MainModule?.FileName, exe, StringComparison.OrdinalIgnoreCase))
                        throw new Exception("Client already running; leave it untouched. Close it before testing.");
                }
            }

            // Channel host/port/account come from client-launch.local.json
            // (DNFLogin writes ServerAddress/ChannelPort), DNF_MID env wins
            // for the account; defaults keep the old 127.0.0.1:7001/local.
            // The server IP follows --server > config > console prompt and
            // is written back to the config so the client connects to it.
            var cfg2 = ResolveServerConfig(dir2, cliServer, allowPrompt: true);
            SaveServerAddress(dir2, cfg2.Host);

            // Probe the channel before starting the client.
            if (!ProbeChannel(cfg2.Host, cfg2.Port))
            {
                LogErr($"DIAG probe host={cfg2.Host} port={cfg2.Port} ok=False; server channel not listening. Start the server first (or check the server IP in client-launch.local.json).");
                return 2;
            }
            Log($"DIAG probe host={cfg2.Host} port={cfg2.Port} ok=True");

            // Authenticate the account with the server before starting the
            // client (launcher auth). The server records the Mid for 60s;
            // the game session that connects next becomes that account.
            // Refuse to start on failure: without a verified account the
            // client would land on the shared "local" account.
            if (!AuthLogin(cfg2.Account, cfg2.Password, out string authErr))
            {
                LogErr($"DIAG auth-login account={cfg2.Account} failed: {authErr}; refusing to start the client.");
                return 4;
            }
            Log($"DIAG auth-login account={cfg2.Account} ok=True");

            // The S100 client refuses to start unless DNF100_SERVER_ROOT is set to
            // an absolute path (its plugin fails startup with
            // "DNF100_SERVER_ROOT must be absolute", exit 0x7E).
            // It MUST be passed via the child's environment block (si.Environment)
            // with UseShellExecute=false: a non-elevated launcher that sets it in
            // its own process loses it when DNF.exe elevates via UAC (the elevated
            // child gets a fresh environment). Hence this launcher itself runs
            // elevated (requireAdministrator manifest) so CreateProcess passes the
            // block through.
            // The client ALSO checks that its own directory is the sibling of the
            // server root named DNF_SEASON4_OB_V34.1.6.0 ("Client root mismatch"
            // if it is not). So the server root is the FreshRoot directory that
            // sits next to this client folder, computed RELATIVE to the client
            // dir (not hardcoded) so the whole package can be moved / sent to
            // other people and still work.
            string? parent = Path.GetDirectoryName(dir2);
            string serverRoot = parent is null
                ? @"D:\BaiduNetdiskDownload\DNF100\100CN最后一个版本\FreshRoot"
                : Path.Combine(parent, "FreshRoot");
            // Launch arguments carry the configured channel host/port (same
            // shape as Client38 --launch, host/port no longer hardcoded).
            var si = new ProcessStartInfo(exe, cfg2.LaunchArgs)
            {
                WorkingDirectory = dir2,
                UseShellExecute = false
            };
            si.Environment["DNF100_SERVER_ROOT"] = serverRoot;
            si.Environment["DNF100_CLIENT_ROOT"] = dir2;
            si.Environment["DNF100_PACKAGE1"] = dir2;
            si.Environment["DNF100_CHANNEL_HOST"] = cfg2.Host;
            si.Environment["DNF100_CHANNEL_PORT"] = cfg2.Port.ToString();
            si.Environment["DNF100_LOCAL_ACCOUNT"] = cfg2.Account;
            si.Environment["AMIOKWSDOLN16HCHF9YWS530KM5D78QA"] = "06B07E94";

            using var root = Process.Start(si)!;
            Log($"ROOT_PID={root.Id}");

            // The S4 client spawns a child DNF.exe (the game); the unpacked S100
            // client may run directly as the root process. Accept either: any DNF
            // process that is the root or a descendant of it, from the same exe.
            var owned = new Dictionary<int, Process> { { root.Id, root } };
            var timer = Stopwatch.StartNew();
            long nextScan = 0;
            while (timer.ElapsedMilliseconds < 30000)
            {
                if (timer.ElapsedMilliseconds >= nextScan)
                {
                    foreach (var child in Process.GetProcessesByName("DNF"))
                    {
                        if (owned.ContainsKey(child.Id)) { child.Dispose(); continue; }
                        try
                        {
                            if (owned.ContainsKey(Parent(child)) && string.Equals(child.MainModule?.FileName, exe, StringComparison.OrdinalIgnoreCase))
                            {
                                owned.Add(child.Id, child);
                                Log($"OWNED_CHILD_PID={child.Id}");
                            }
                            else child.Dispose();
                        }
                        catch { child.Dispose(); }
                    }
                    nextScan = timer.ElapsedMilliseconds + 20;
                }

                foreach (var item in owned.Values)
                {
                    if (item.HasExited) continue;
                    // Found a live client process. No patching: the S100 client is
                    // already patched for the protocol. Watch it briefly, then report.
                    Log("Monitoring client process for 15 seconds");
                    var watch = Stopwatch.StartNew();
                    while (!item.HasExited && watch.ElapsedMilliseconds < 15000)
                        Thread.Sleep(100);
                    if (item.HasExited)
                    {
                        Log($"CLIENT_EXIT={item.ExitCode:X8}");
                        return 3;
                    }
                    Log($"CLIENT_ALIVE PID={item.Id} TITLE={item.MainWindowTitle}");
                    return 0;
                }
                Thread.Sleep(1);
            }
            LogErr("No client process found; the client did not start.");
            return 2;
        }
        catch (Exception e)
        {
            LogErr(e.Message);
            return 1;
        }
    }
}
