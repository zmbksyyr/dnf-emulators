using System.Net;

namespace Serve100.Host;

/// <summary>
/// 开服组队/城镇互见配置。默认只在原生 codec 的本地账号模式下启用；单机旧兼容
/// 路径完全不受影响。Relay 端口池按“每对有序成员一个 UDP 端口”占用。
/// </summary>
public sealed class LocalPartyOptions
{
    public bool Enabled { get; set; } = true;
    // 关闭后仍保留城镇互见/队伍名册，但不绑定 UDP 中继与探测端口（用于防火墙未放通 UDP 的临时部署）。
    public bool EnableUdp { get; set; } = true;
    // 留空=同一频道内所有城镇区域都可互见；填写后仅这些 "town/area" 公开显示。
    public string[] PublicAreas { get; set; } = [];
    // 留空时跟随 Server:Address / Server:AdvertisedAddress。
    public string RelayBindAddress { get; set; } = "";
    public string RelayAdvertisedAddress { get; set; } = "";
    public int RelayPortBase { get; set; } = 30000;
    public int RelayPortCount { get; set; } = 500;
    public int ProbeFirstPort { get; set; } = 12311;
    public int ProbeSecondPort { get; set; } = 12312;
    public int InvitationSeconds { get; set; } = 30;
    // 真实客户端一般 TCP/UDP 同公网 IP；若网络环境不同源可关闭，但会放宽中继防滥用。
    public bool RequireSameSourceAddress { get; set; } = true;
    // ACK1 偏移5的 NoPack 路由键。组队中继要求每连接非零且互异；
    // 仅在原生 codec 的城镇频道生成新键，其他频道保留旧固定值。
    public bool DynamicRoutingKey { get; set; } = true;

    public IPAddress BindAddress(ServerOptions server)
    {
        string text = string.IsNullOrWhiteSpace(RelayBindAddress) ? server.Address : RelayBindAddress;
        return IPAddress.TryParse(text, out var ip) ? ip : throw new InvalidOperationException("Invalid Party:RelayBindAddress");
    }
    public IPAddress AdvertisedAddress(ServerOptions server)
    {
        string text = string.IsNullOrWhiteSpace(RelayAdvertisedAddress) ? server.AdvertisedAddress : RelayAdvertisedAddress;
        return IPAddress.TryParse(text, out var ip) && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !ip.Equals(IPAddress.Any)
            ? ip : throw new InvalidOperationException("Party:RelayAdvertisedAddress must be a concrete IPv4 address");
    }
    public void Validate(ServerOptions server)
    {
        if (RelayPortBase is < 1 or > 65535 || RelayPortCount is < 12 or > 1024 || RelayPortBase + RelayPortCount > 65536)
            throw new InvalidOperationException("Party relay port range is invalid");
        if (ProbeFirstPort is < 1 or > 65535 || ProbeSecondPort is < 1 or > 65535 || ProbeFirstPort == ProbeSecondPort)
            throw new InvalidOperationException("Party probe ports are invalid");
        if (InvitationSeconds is < 1 or > 300) throw new InvalidOperationException("Party:InvitationSeconds must be 1..300");
        var bind = BindAddress(server);
        if (bind.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
            throw new InvalidOperationException("Party relay bind must be IPv4");
        var advertise = AdvertisedAddress(server);
        if (!server.RemoteAccess && !IPAddress.IsLoopback(advertise))
            throw new InvalidOperationException("Non-loopback Party relay advertisement requires Server:RemoteAccess=true");
        // Relay/probe ranges must not overlap the fixed game/channel/HTTP ports.
        var fixedPorts = new HashSet<int>(server.AdditionalGameChannels.Values.Append(server.ChannelPort).Append(server.GamePort).Append(server.HttpPort).Where(p => p != 0));
        if (fixedPorts.Any(p => p >= RelayPortBase && p < RelayPortBase + RelayPortCount)
            || fixedPorts.Contains(ProbeFirstPort) || fixedPorts.Contains(ProbeSecondPort))
            throw new InvalidOperationException("Party relay/probe ports overlap a game or HTTP listener");
        if (PublicAreas.Any(a => string.IsNullOrWhiteSpace(a) || a.Split('/') is not { Length: 2 }))
            throw new InvalidOperationException("Party:PublicAreas entries must be town/area pairs");
    }
}
