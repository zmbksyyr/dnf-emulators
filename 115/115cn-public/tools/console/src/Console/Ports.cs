using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Dnf115;

/// <summary>
/// 开服前把端口都试绑一遍。Hyper-V、WSL、Docker 会让 Windows 保留一段端口，没有程序在监听也绑不上（10013），
/// 服务端要加载完数据才会发现，然后直接退出。频道端口由服务端的频道目录告诉客户端，绑不上的换成空闲端口即可。
/// </summary>
internal static class Ports
{
    const int First = 10011, Last = 11274;

    /// <summary>能绑上返回 null。只绑不监听：监听会弹 Windows 防火墙提示。</summary>
    public static SocketError? Probe(IPAddress address, int port)
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        try { socket.Bind(new IPEndPoint(address, port)); return null; }
        catch (SocketException e) { return e.SocketErrorCode; }
    }

    /// <summary>把目录里绑不上的频道端口换掉，返回换了哪些。能绑上的一个都不动。</summary>
    public static List<(int From, int To)> Remap(JsonArray servers, Func<int, bool> free, IEnumerable<int> reserved)
    {
        var channels = servers.SelectMany(s => s!["channels"]!.AsArray()).Select(c => c!).ToList();
        var used = channels.Select(c => (int)c["gamePort"]!).Concat(reserved).ToHashSet();
        var moved = new List<(int, int)>();
        int next = Last;
        foreach (var channel in channels)
        {
            int port = (int)channel["gamePort"]!;
            if (free(port)) continue;
            do next++; while (next <= 30000 && (used.Contains(next) || !free(next)));
            if (next > 30000) throw new Trouble("没有可用的频道端口", "Windows 保留了太多端口。请重启电脑后再试。", "重试");
            channel["gamePort"] = next;
            moved.Add((port, next));
        }
        return moved;
    }

    /// <summary>这次开服换到默认范围以外的端口，没有就是空串。</summary>
    public static string Extra(string serversFile)
    {
        if (!File.Exists(serversFile)) return "";
        return Text(JsonNode.Parse(File.ReadAllText(serversFile))!.AsArray().SelectMany(s => s!["channels"]!.AsArray())
            .Select(c => (int)c!["gamePort"]!).Where(p => p is < First or > Last));
    }

    /// <summary>1,2,3,7 → 1-3、7</summary>
    public static string Text(IEnumerable<int> ports)
    {
        var parts = new List<(int A, int B)>();
        foreach (int p in ports.Order())
            if (parts.Count > 0 && parts[^1].B + 1 == p) parts[^1] = (parts[^1].A, p); else parts.Add((p, p));
        return string.Join("、", parts.Select(r => r.A == r.B ? $"{r.A}" : $"{r.A}-{r.B}"));
    }
}

internal sealed partial class Core
{
    /// <summary>要放行的端口，含这次临时换的。</summary>
    public string OpenPorts => Ports.Extra(P.DerivedServers) is { Length: > 0 } extra ? PortsText.Replace("10011-11274", "10011-11274、" + extra) : PortsText;

    static void CheckFixedPort(IPAddress address, int port)
    {
        if (Ports.Probe(address, port) is not { } error) return;
        throw error == SocketError.AccessDenied
            ? new Trouble("端口被系统保留", $"Windows 不让使用 {port} 端口，常见于开了 Hyper-V、WSL、Docker 或安卓模拟器。请重启电脑后再试。", "重试")
            : new Trouble("端口无法使用", $"{port} 端口绑定失败（{error}）。请关闭占用它的程序后重试。", "重试");
    }

    /// <summary>检查所有端口；有频道端口绑不上时写一份换过端口的频道目录，并让这次的配置用它。</summary>
    void PlanPorts(JsonNode json, IPAddress bind, IPAddress game)
    {
        CheckFixedPort(bind, ChannelPort); CheckFixedPort(bind, LoginPort); CheckFixedPort(game, RelayPort);
        if (!bind.Equals(game)) CheckFixedPort(bind, RelayPort);
        File.Delete(P.DerivedServers);
        string? file = (string?)json["serversFile"];
        var servers = (string.IsNullOrWhiteSpace(file) ? json["servers"]
            : JsonNode.Parse(File.ReadAllText(Path.Combine(Path.GetDirectoryName(P.ServerConfig)!, file)), null,
                new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }))!.AsArray();
        var moved = Ports.Remap(servers, p => Ports.Probe(game, p) == null, [ChannelPort, LoginPort, RelayPort]);
        if (moved.Count == 0) return;
        File.WriteAllText(P.DerivedServers, servers.ToJsonString());
        json["serversFile"] = Path.GetFileName(P.DerivedServers);
        Emit($"频道端口 {Ports.Text(moved.Select(m => m.From))} 被系统保留或占用，这次改用 {Ports.Text(moved.Select(m => m.To))}。", LogKind.Warn);
    }
}
