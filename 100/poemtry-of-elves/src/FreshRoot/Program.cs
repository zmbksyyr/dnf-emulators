using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace FreshRoot;

// FreshRoot entry: original CLI, commands run/start/stop/status/preflight/
// initialize-db/validate-db/create-account, --root <dir>.
// Lifecycle: run = foreground; start = detached child (setsid on Linux);
// stop = kill pid file; status = pid alive + ports.
// Nothing here is copied from any reference implementation.
public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        try
        {
            string root = Directory.GetCurrentDirectory();
            int ri = Array.IndexOf(args, "--root");
            if (ri >= 0)
            {
                if (ri + 1 >= args.Length) throw new ArgumentException("--root requires a directory");
                root = Path.GetFullPath(args[ri + 1]);
            }
            Directory.CreateDirectory(root);
            var log = new FileLog(root);
            var cmd = args.FirstOrDefault() ?? "status";
            var cfg = AppConfig.Load(root, log);
            // --game-ip <ip> overrides the advertised public address
            // (config.json publicAddress). Listeners already bind
            // IPAddress.Any, so this only changes what the server tells
            // clients to connect to (channel directory + op1 login body).
            int gi = Array.IndexOf(args, "--game-ip");
            if (gi >= 0)
            {
                if (gi + 1 >= args.Length) throw new ArgumentException("--game-ip requires an IP address");
                var ipText = args[gi + 1].Trim();
                if (!IPAddress.TryParse(ipText, out _)) throw new ArgumentException($"--game-ip invalid IP address: {args[gi + 1]}");
                cfg.PublicAddress = ipText;
                log.Write("config game-ip override public=" + cfg.PublicAddress);
            }
            switch (cmd)
            {
                case "run": return await RunAsync(root, cfg, log);
                case "start": return Start(root, log);
                case "stop": return Stop(root, log);
                case "status": return Status(root, cfg, log);
                case "preflight": return Preflight(root, cfg, log);
                case "initialize-db":
                {
                    var store = new CharStore(cfg, log, root);
                    var (ok, detail) = store.InitializeDb();
                    log.Write("initialize-db " + (ok ? "PASS " : "FAIL ") + detail + " backend=" + store.Backend);
                    return ok ? 0 : 1;
                }
                case "validate-db":
                {
                    var store = new CharStore(cfg, log, root);
                    var (ok, detail) = store.ValidateDb();
                    log.Write("validate-db " + (ok ? "PASS " : "FAIL ") + detail + " backend=" + store.Backend);
                    return ok ? 0 : 1;
                }
                case "create-account":
                {
                    var rest = args.Where(a => a != "--root" && a != root).ToArray();
                    if (rest.Length < 3) { Console.WriteLine("usage: create-account <account> <password> [--root <dir>]"); return 1; }
                    var store = new CharStore(cfg, log, root);
                    store.CreateAccount(rest[1], rest[2]);
                    log.Write($"create-account {rest[1]} backend={store.Backend}");
                    return 0;
                }
                default:
                    Console.WriteLine("Commands: run | start | stop | status | preflight | initialize-db | validate-db | create-account <account> <password>");
                    Console.WriteLine("Options: --root <dir>  --game-ip <ip>  (overrides config.json publicAddress for run)");
                    return 1;
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }

    private static string PidPath(string root) => Path.Combine(root, "state", "server.pid");
    private static string ReadyPath(string root) => Path.Combine(root, "state", "ready");

    private static async Task<int> RunAsync(string root, AppConfig cfg, FileLog log)
    {
        Directory.CreateDirectory(Path.Combine(root, "state"));
        File.WriteAllText(PidPath(root), Environment.ProcessId.ToString());
        var store = new CharStore(cfg, log, root);
        var table = ChannelTable.Load(Path.Combine(root, cfg.ChannelScriptPath), log);
        log.Write($"freshroot starting backend={store.Backend} channels={table.Channels.Count} endpoints={table.Endpoints.Count} channelPort={cfg.ChannelPort} gamePort={cfg.GamePort} public={cfg.PublicAddress}");
        var channelListener = new TcpListener(IPAddress.Any, cfg.ChannelPort);
        channelListener.Start();
        // The Directory advertises 187 channels on 187 ports (first 10019,
        // rest 20000..20207); the client auto-picks one (it picked CH. 13)
        // and a refused connect (10061) makes it retry the whole channel
        // handshake forever. S100 listens on every channel port, so do the
        // same: one listener per endpoint port, plus the configured game
        // port (in the probe it is 10119, not an endpoint port). All of
        // them feed the same GameServer; each connection gets its own
        // GameSession, so sharing one instance is safe.
        var gamePorts = table.Endpoints.Select(e => e.Port).Append(cfg.GamePort).Distinct().OrderBy(p => p).ToArray();
        var gameListeners = new List<TcpListener>();
        foreach (var port in gamePorts)
        {
            try
            {
                var l = new TcpListener(IPAddress.Any, port);
                l.Start();
                gameListeners.Add(l);
            }
            catch (Exception ex)
            {
                log.Write($"DIAG game listener port={port} failed: {ex.Message}");
            }
        }
        log.Write($"freshroot game listeners={gameListeners.Count} ports={string.Join(",", gameListeners.Select(l => ((IPEndPoint)l.LocalEndpoint).Port))}");
        File.WriteAllText(ReadyPath(root), DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString());
        log.Write("freshroot ready");
        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
        var channel = new ChannelServer(cfg, table, log, _ => 0);
        // Launcher auth: the launcher POSTs {account, password} to
        // 127.0.0.1:5052 before starting the client; the next game
        // session takes that Mid as its account (GameServer). The pending
        // login is shared here so both sides see the same registry.
        var pending = new AuthPending();
        var game = new GameServer(cfg, store, log, pending);
        var authHost = new AuthHttpHost(store, log, pending);
        var authTask = authHost.RunAsync(cts.Token);
        // GM named pipe (phase 1). Windows-only; on Linux it logs and
        // skips. Start before the listeners so a GM client can query
        // status while the game server is up.
        var gmApp = new GmApplication(store, game, log);
        var gmHost = new GmPipeHost(root, gmApp, log);
        gmHost.Start();
        var t1 = channel.RunAsync(channelListener, cts.Token);
        var gameTasks = gameListeners.Select(l => game.RunAsync(l, cts.Token)).ToArray();
        try { await Task.WhenAll(new[] { t1, authTask }.Concat(gameTasks)); } catch (OperationCanceledException) { }
        authHost.Stop();
        await gmHost.StopAsync();
        channelListener.Stop();
        foreach (var l in gameListeners) l.Stop();
        try { File.Delete(ReadyPath(root)); } catch { }
        log.Write("freshroot stopped");
        return 0;
    }

    private static int Start(string root, FileLog log)
    {
        var exe = Environment.ProcessPath!;
        var psi = new ProcessStartInfo
        {
            FileName = "setsid",
            Arguments = $"\"{exe}\" run --root \"{root}\"",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        try
        {
            var p = Process.Start(psi);
            log.Write("start spawned pid=" + (p?.Id.ToString() ?? "?"));
            return 0;
        }
        catch
        {
            var psi2 = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = $"run --root \"{root}\"",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            Process.Start(psi2);
            log.Write("start spawned (no setsid fallback)");
            return 0;
        }
    }

    private static int Stop(string root, FileLog log)
    {
        var path = PidPath(root);
        if (!File.Exists(path)) { log.Write("stop: no pid file"); return 1; }
        if (!int.TryParse(File.ReadAllText(path).Trim(), out var pid)) { log.Write("stop: bad pid file"); return 1; }
        try
        {
            var p = Process.GetProcessById(pid);
            p.Kill(entireProcessTree: true);
            log.Write("stop killed pid=" + pid);
        }
        catch (Exception ex) { log.Write("stop: " + ex.Message); return 1; }
        try { File.Delete(path); } catch { }
        try { File.Delete(ReadyPath(root)); } catch { }
        return 0;
    }

    private static int Status(string root, AppConfig cfg, FileLog log)
    {
        var path = PidPath(root);
        bool alive = false;
        if (File.Exists(path) && int.TryParse(File.ReadAllText(path).Trim(), out var pid))
        {
            try { var p = Process.GetProcessById(pid); alive = !p.HasExited; } catch { alive = false; }
        }
        bool ready = File.Exists(ReadyPath(root));
        log.Write($"status alive={alive} ready={ready} channelPort={cfg.ChannelPort} gamePort={cfg.GamePort} log={log.Path}");
        Console.WriteLine(JsonSerializer.Serialize(new { alive, ready }));
        return alive ? 0 : 1;
    }

    private static int Preflight(string root, AppConfig cfg, FileLog log)
    {
        int fails = 0;
        void Check(string name, bool ok, string detail)
        {
            log.Write($"preflight {name} {(ok ? "PASS" : "FAIL")} {detail}");
            if (!ok) fails++;
        }
        var table = ChannelTable.Load(Path.Combine(root, cfg.ChannelScriptPath), log);
        Check("config", true, $"channel={cfg.ChannelPort} game={cfg.GamePort} public={cfg.PublicAddress}");
        Check("channel-script", table.Channels.Count > 0, $"channels={table.Channels.Count} endpoints={table.Endpoints.Count}");
        Check("channel-port-free", PortFree(cfg.ChannelPort), "port " + cfg.ChannelPort);
        Check("game-port-free", PortFree(cfg.GamePort), "port " + cfg.GamePort);
        var store = new CharStore(cfg, log, root);
        Check("postgres", store.PostgresUp, "backend=" + store.Backend + (store.PostgresUp ? "" : " (file fallback active; initialize-db needs a real Postgres)"));
        return fails == 0 ? 0 : 1;
    }

    private static bool PortFree(int port)
    {
        try
        {
            var l = new TcpListener(IPAddress.Any, port);
            l.Start();
            l.Stop();
            return true;
        }
        catch { return false; }
    }
}
