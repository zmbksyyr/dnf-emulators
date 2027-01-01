using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MokeGM;

// The browser stays on the GM service's configured loopback origin. Only OpenSSH
// and its interactive password helper handle the server password.
internal sealed class GmLink : IDisposable
{
    private readonly Process _ssh;
    private volatile string? _reason;
    private bool _started;
    private bool _disposed;
    internal sealed class ConnectionFailure(string reason) : Exception(reason);

    private GmLink(ProcessStartInfo info)
    {
        _ssh = new Process { StartInfo = info };
        _ssh.ErrorDataReceived += (_, e) => {
            // Never log the SSH command line, server identity or diagnostic output.
            string line = e.Data ?? "";
            if (line.Contains("Permission denied", StringComparison.OrdinalIgnoreCase))
                _reason ??= "服务器认证未通过或已取消。请重新打开 GM 并输入服务器登录密码。";
            else if (line.Contains("askpass", StringComparison.OrdinalIgnoreCase))
                _reason ??= "无法打开服务器密码窗口，请检查 Git 安装中的 git-askpass.exe。";
            else if (line.Contains("host key", StringComparison.OrdinalIgnoreCase) || line.Contains("IDENTIFICATION HAS CHANGED"))
                _reason ??= "服务器主机公钥与记录不符，已停止连接。请先核实服务器身份。";
            else if (line.Contains("Address already in use", StringComparison.OrdinalIgnoreCase))
                _reason ??= "GM 本机端口已被占用。请关闭旧的连接窗口后重新打开 GM。";
            else if (line.Contains("open failed", StringComparison.OrdinalIgnoreCase))
                _reason ??= "已连接服务器，但远端 GM 服务没有响应。请检查 GMService。";
            else if (line.Contains("Connection timed out", StringComparison.OrdinalIgnoreCase) || line.Contains("Connection refused", StringComparison.OrdinalIgnoreCase))
                _reason ??= "服务器 SSH 连接超时或被拒绝。请检查服务器与网络。";
        };
    }

    private static string RequireFile(string file)
    {
        var f = new FileInfo(file);
        if (!f.Exists || f.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new ConnectionFailure($"请检查 GM 的配套文件 {f.Name}。");
        for (var p = f.Directory; p != null; p = p.Parent)
            if (p.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new InvalidDataException();
        return f.FullName;
    }

    internal static ProcessStartInfo? Plan(Uri home, string app, string data)
    {
        var config = Path.Combine(app, "gm-ssh.json");
        if (!File.Exists(config)) return null;
        if (home.Host != "127.0.0.1" || home.Scheme != Uri.UriSchemeHttp || home.AbsolutePath != "/console/")
            throw new ConnectionFailure("远端模式需要使用 GM 的 HTTP 本机回环入口。");
        string pin = RequireFile(Path.Combine(app, "mo90.known_hosts"));
        if (new FileInfo(RequireFile(config)).Length > 4096 || new FileInfo(pin).Length > 4096) throw new InvalidDataException();
        using var json = JsonDocument.Parse(File.ReadAllText(config));
        var root = json.RootElement;
        if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 2 ||
            !root.TryGetProperty("gitRoot", out var path) || path.ValueKind != JsonValueKind.String ||
            !root.TryGetProperty("user", out var login) || login.ValueKind != JsonValueKind.String)
            throw new ConnectionFailure("请检查 gm-ssh.json，仅需配置 gitRoot 和 user。");
        string user = login.GetString()!, relative = path.GetString()!;
        if (!Regex.IsMatch(user, @"\A[a-zA-Z_][a-zA-Z0-9_-]{0,31}\z") || string.IsNullOrWhiteSpace(relative) ||
            Path.IsPathRooted(relative) || relative.IndexOfAny([':', '\r', '\n', '\0']) >= 0) throw new InvalidDataException();
        var git = Path.GetFullPath(relative, app);
        string client = RequireFile(Path.Combine(git, "usr", "bin", "ssh.exe"));
        string ask = RequireFile(Path.Combine(git, "mingw64", "bin", "git-askpass.exe"));
        var entry = Regex.Split(File.ReadAllText(pin).Trim(), @"\s+");
        if (entry.Length != 3 || !IPAddress.TryParse(entry[0], out var host) || host.AddressFamily != AddressFamily.InterNetwork ||
            host.ToString() != entry[0] || IPAddress.IsLoopback(host) || entry[1] != "ssh-ed25519" ||
            !Regex.IsMatch(entry[2], @"\A[A-Za-z0-9+/]{64,128}={0,2}\z"))
            throw new ConnectionFailure("请检查 mo90.known_hosts 中的服务器地址和 Ed25519 主机公钥。");
        var p = new ProcessStartInfo(client) {
            WorkingDirectory = app, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (string arg in new[] { "-F", "none", "-N", "-T", "-o", "UserKnownHostsFile=./mo90.known_hosts",
            "-o", "GlobalKnownHostsFile=none", "-o", "StrictHostKeyChecking=yes", "-o", "UpdateHostKeys=no",
            "-o", "IdentitiesOnly=yes", "-o", "PubkeyAuthentication=no", "-o", "PreferredAuthentications=password",
            "-o", "NumberOfPasswordPrompts=1", "-o", "ServerAliveInterval=30", "-o", "ServerAliveCountMax=3",
            "-o", "ConnectTimeout=15", "-o", "ExitOnForwardFailure=yes", "-L",
            $"127.0.0.1:{home.Port}:127.0.0.1:{home.Port}", $"{user}@{host}" }) p.ArgumentList.Add(arg);
        p.Environment.Remove("SSH_AUTH_SOCK");
        foreach (string key in new[] { "HOME", "USERPROFILE", "TEMP", "TMP", "TMPDIR", "XDG_CACHE_HOME", "XDG_CONFIG_HOME", "APPDATA", "LOCALAPPDATA" })
            p.Environment[key] = data;
        p.Environment["SSH_ASKPASS"] = ask.Replace('\\', '/');
        p.Environment["SSH_ASKPASS_REQUIRE"] = "force";
        p.Environment["LC_ALL"] = "C";
        return p;
    }

    internal static GmLink? Create(Uri home)
    {
        var plan = Plan(home, AppContext.BaseDirectory, AppLog.Root);
        return plan == null ? null : new GmLink(plan);
    }

    internal async Task ConnectAsync(Uri home, CancellationToken token)
    {
        if (Listening(home.Port)) throw new ConnectionFailure($"本机 {home.Port} 端口已在使用。请先关闭旧的连接窗口，再重新打开 GM。");
        _started = _ssh.Start();
        if (!_started) throw new ConnectionFailure("无法启动 SSH 连接。");
        _ssh.BeginErrorReadLine();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromMinutes(2));
        try {
            while (!Listening(home.Port)) {
                ThrowIfClosed();
                await Task.Delay(180, deadline.Token);
            }
            ThrowIfClosed();
            using var http = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false, UseCookies = false })
                { Timeout = TimeSpan.FromSeconds(12) };
            using var response = await http.GetAsync(home, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            ThrowIfClosed();
            if (!response.IsSuccessStatusCode) throw new ConnectionFailure($"GM 管理页返回 HTTP {(int)response.StatusCode}，请检查 GMService。");
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) {
            throw new ConnectionFailure(_reason ?? "等待服务器认证或 GM 管理页超时。请重新打开 GM。");
        }
        catch (HttpRequestException) {
            throw new ConnectionFailure(_reason ?? "已建立转发，但管理页连接失败。请确认远端 GMService 已启动。");
        }
    }

    private static bool Listening(int port) => IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners()
        .Any(a => a.Port == port && (a.Address.Equals(IPAddress.Loopback) || a.Address.Equals(IPAddress.Any)));
    private void ThrowIfClosed()
    {
        if (!_ssh.HasExited) return;
        _ssh.WaitForExit();
        throw new ConnectionFailure(_reason ?? "SSH 连接已结束。请检查服务器连接和认证信息。");
    }
    internal Task WaitForDisconnectAsync(CancellationToken token) => _ssh.WaitForExitAsync(token);
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { if (_started && !_ssh.HasExited) _ssh.Kill(entireProcessTree: true); }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException) { AppLog.Write(e.GetType().Name); }
        finally { _ssh.Dispose(); }
    }
}
