using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Text.Json;
using System.Text.Json.Nodes;

internal static class LauncherOperations
{
    public static string PackageRoot => Path.GetFullPath(Environment.GetEnvironmentVariable("ARAD_PACKAGE_ROOT") ?? Path.Combine(AppContext.BaseDirectory, ".."));
    public static bool IsGmPath(string path) => path == "/gm" || path.StartsWith("/gm/", StringComparison.Ordinal);
    public static string ConfigPath(string root) => Path.Combine(root, "server", "config", "server.json");
    public static Uri Endpoint(string root)
    {
        int port = 7000;
        if (File.Exists(ConfigPath(root)))
        {
            using var document = JsonDocument.Parse(File.ReadAllText(ConfigPath(root)));
            if (document.RootElement.TryGetProperty("httpPort", out var p)) port = p.GetInt32();
        }
        if (port < 1 || port > 65535) throw new InvalidDataException("HTTP 端口不合法");
        return new Uri($"http://127.0.0.2:{port}/");
    }
    public static void SaveClient(string root, string client) => NormalizeConfig(root, client);
    public static void NormalizeConfig(string root, string client)
    {
        string path = ConfigPath(root);
        if (!File.Exists(path)) throw new FileNotFoundException("缺少本包服务配置", path);
        var value = JsonNode.Parse(File.ReadAllText(path))?.AsObject() ?? throw new InvalidDataException("服务配置无效");
        value["bindAddress"] = "127.0.0.2";
        value["gameBindAddress"] = "127.0.0.2";
        if (!string.IsNullOrEmpty(client)) value["clientDirectory"] = Path.GetFullPath(client);
        string content = value.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        if (File.ReadAllText(path) == content) return;
        File.Copy(path, path + ".previous", true);
        File.WriteAllText(path + ".new", content);
        File.Move(path + ".new", path, true);
    }
    public static int[] Ports(string root)
    {
        var ports = new HashSet<int> { 7000, 7001, 36500, 36501, 36502, 36503, 36504, 36505 };
        void Collect(JsonElement element)
        {
            if (element.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in element.EnumerateArray()) Collect(item);
            }
            else if (element.ValueKind == JsonValueKind.Object)
            {
                foreach (var field in element.EnumerateObject())
                {
                    if (field.Name.EndsWith("Port", StringComparison.OrdinalIgnoreCase)
                        && field.Value.ValueKind == JsonValueKind.Number
                        && field.Value.TryGetInt32(out var port) && port > 0 && port < 65536) ports.Add(port);
                    Collect(field.Value);
                }
            }
        }
        string configPath = ConfigPath(root);
        if (File.Exists(configPath))
        {
            using var config = JsonDocument.Parse(File.ReadAllText(configPath));
            Collect(config.RootElement);
            if (config.RootElement.TryGetProperty("serversFile", out var file) && file.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(file.GetString()))
            {
                string source = file.GetString()!;
                string path = Path.IsPathRooted(source) ? source : Path.Combine(root, "server", source);
                if (!File.Exists(path) && !Path.IsPathRooted(source)) path = Path.Combine(Path.GetDirectoryName(configPath)!, source);
                if (!File.Exists(path)) throw new FileNotFoundException("频道配置不存在，无法确认游戏端口", path);
                using var channels = JsonDocument.Parse(File.ReadAllText(path));
                Collect(channels.RootElement);
            }
        }
        return ports.Order().ToArray();
    }
    public static Task<string> PortSummary(string root, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var listeners = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners();
        return Task.FromResult(string.Join("，", Ports(root).Select(p => $"{p} {(listeners.Any(x => x.Port == p) ? "已监听" : "空闲")}")));
    }
    public static void OpenLogs(string root)
    {
        var logs = Path.Combine(root, "server", "logs");
        Directory.CreateDirectory(logs);
        Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { logs }, UseShellExecute = true });
    }
    public static async Task StopServer(Process process, string root, CancellationToken ct)
    {
        if (process.HasExited) return;
        string expected = Path.GetFullPath(Path.Combine(root, "server", "DNF115CN.Server.exe"));
        if (!string.Equals(process.StartInfo.FileName, expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("仅允许停止本次由启动器启动的服务，外部服务请从原入口停止");
        int httpPort = Endpoint(root).Port;
        var gamePorts = Ports(root).Where(p => p != httpPort).ToHashSet();
        if (IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpConnections().Any(c => c.State == TcpState.Established && gamePorts.Contains(c.LocalEndPoint.Port)))
            throw new InvalidOperationException("检测到游戏连接，请先退出游戏");
        if (process.CloseMainWindow())
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            try { await process.WaitForExitAsync(timeout.Token); return; }
            catch (OperationCanceledException) { ct.ThrowIfCancellationRequested(); }
        }
        process.Kill();
        await process.WaitForExitAsync(ct);
    }
    public static int ClearClientCache(string client)
    {
        if (string.IsNullOrWhiteSpace(client) || !File.Exists(Path.Combine(client, "DNF.exe")))
            throw new InvalidOperationException("请先设置客户端目录");
        if (Process.GetProcessesByName("DNF").Length != 0) throw new InvalidOperationException("请先退出游戏再清理缓存");
        var basePath = Path.GetFullPath(client).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        int removed = 0;
        foreach (var relative in new[] { "WebCache", "cef_cache", "cache/web" })
        {
            string directory = Path.GetFullPath(Path.Combine(basePath, relative));
            if (!directory.StartsWith(basePath, StringComparison.OrdinalIgnoreCase) || !Directory.Exists(directory)) continue;
            bool redirected = false;
            for (string? current = directory; current != null && (current + Path.DirectorySeparatorChar).StartsWith(basePath, StringComparison.OrdinalIgnoreCase);
                 current = Path.GetDirectoryName(current))
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) { redirected = true; break; }
            if (redirected) continue;
            var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
            foreach (string file in Directory.EnumerateFiles(directory, "*", options)) { File.Delete(file); removed++; }
        }
        return removed;
    }
}
