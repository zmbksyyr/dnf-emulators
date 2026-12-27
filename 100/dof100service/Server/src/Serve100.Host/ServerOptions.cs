using System.Net;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed class ServerOptions
{
    public string Address { get; set; } = "127.0.0.1";
    // Extra loopback addresses that mirror every listener (the finished 37.9.13 ClientHost ticket targets 127.0.0.2).
    public string[] AliasAddresses { get; set; } = [];
    public bool RemoteAccess { get; set; }
    // 下发给客户端的游戏服地址（频道列表/切频道）。外网开服填公网 IP。
    public string AdvertisedAddress { get; set; } = "127.0.0.1";
    // 原生选角在确认转普通线后，会从已缓存的目录随机挑选可用频道，
    // 但排除 127.0.0.1。仅使用 TcpServer 已镜像到相同端口的本机地址。
    public string GameChannelAddress => NativeGameCodec && !RemoteAccess && Address=="127.0.0.1"
        && AdvertisedAddress=="127.0.0.1" && AliasAddresses.Contains("127.0.0.2")
        ? "127.0.0.2" : AdvertisedAddress;
    // 外网登录 HTTP 端口（/api/register、/api/login）。0 = 关闭，单机走固定令牌的 local 账号；>0 = 多账号，游戏登录必须带 HTTP 发的令牌。
    public int HttpPort { get; set; }
    // 登录时账号不存在就自动注册。
    public bool AutoRegister { get; set; } = true;
    public int TicketLifetimeHours { get; set; } = 12;
    // 开服模式的来源 IP 白名单（单个 IPv4 或 CIDR，如 1.2.3.4、192.168.1.0/24）。空 = 不限制；回环来源始终放行。
    public string[] AllowedRemoteAddresses { get; set; } = [];
    public bool BindsAnyAddress => IPAddress.TryParse(Address,out var ip) && ip.Equals(IPAddress.Any);
    // Channel directory IPv4 field width: 16 for the S9A1-patched client, 32 for the native 37.9.13 reader.
    public int ChannelAddressWidth { get; set; } = 16;
    // Unpatched client: encrypt/decrypt game bodies with the native opcode%14 codec (Serve100.Protocol.Native).
    public bool NativeGameCodec { get; set; }
    public int ChannelPort { get; set; } = 7001;
    public int GamePort { get; set; } = 10019;
    public Dictionary<int,int> AdditionalGameChannels { get; set; } = [];
    public int MaximumConnections { get; set; } = 16;
    public int ReceiveChunkBytes { get; set; } = 8192;
    public int MaximumFrameBytes { get; set; } = WireRules.MaximumFrameBytes;
    public int ReceiveQueueCapacity { get; set; } = 16;
    public int SendQueueCapacity { get; set; } = 8;
    public int SessionQueueCapacity { get; set; } = 16;
    public void ConfigureLocalGameChannels()=>ConfigureLocalGameChannels(includeRaids:false);
    public void ConfigureLocalGameChannels(bool includeRaids,bool includeTowns=false,bool includeCatalog=false)
    {
        // Old local.json files use the source-script identity. Preserve their
        // configured port while publishing the byte-sized native identity.
        if(AdditionalGameChannels.TryGetValue(501,out int legacyFreePort))
        {
            if(AdditionalGameChannels.ContainsKey(LocalChannelCatalog.FreeDuelId))
                throw new InvalidOperationException("Configure only one free-duel endpoint: remove legacy channel 501 when channel 251 is present");
            AdditionalGameChannels.Remove(501);
            AdditionalGameChannels.Add(LocalChannelCatalog.FreeDuelId,legacyFreePort);
        }
        AdditionalGameChannels.TryAdd(LocalChannelCatalog.FreeDuelId,GamePort==0?0:10501);
        AdditionalGameChannels.TryAdd(LocalChannelCatalog.RankedDuelId,GamePort==0?0:10252);
        // Full native catalog publishes Oculus at its captured script identity 65;
        // the legacy 63 identity stays available only in the small compatibility set.
        if(!includeCatalog||LocalChannelCatalog.NativeCatalogIds.Contains(LocalChannelCatalog.OculusId))
            AdditionalGameChannels.TryAdd(LocalChannelCatalog.OculusId,GamePort==0?0:10063);
        if(includeRaids)
        {
            AdditionalGameChannels.TryAdd(LocalChannelCatalog.SirocoId,GamePort==0?0:10067);
            AdditionalGameChannels.TryAdd(LocalChannelCatalog.OzmaId,GamePort==0?0:10078);
            AdditionalGameChannels.TryAdd(LocalChannelCatalog.SirocoGuideId,GamePort==0?0:10068);
            AdditionalGameChannels.TryAdd(LocalChannelCatalog.OzmaGroupId,GamePort==0?0:10076);
        }
        if(includeTowns)
        {
            AdditionalGameChannels.TryAdd(LocalChannelCatalog.CapitalId,GamePort==0?0:10008);
            AdditionalGameChannels.TryAdd(LocalChannelCatalog.CentralParkId,GamePort==0?0:10024);
            AdditionalGameChannels.TryAdd(LocalChannelCatalog.HarlemId,GamePort==0?0:10150);
            AdditionalGameChannels.TryAdd(LocalChannelCatalog.WeiyangId,GamePort==0?0:10069);
        }
        if(includeCatalog)
            foreach(ushort id in LocalChannelCatalog.NativeCatalogIds)
                if(id!=LocalChannelCatalog.TownId)
                    AdditionalGameChannels.TryAdd(id,GamePort==0?0:LocalChannelCatalog.DefaultPort(id));
        Validate();
    }
    public void Validate()
    {
        if (!IPAddress.TryParse(Address,out var ip)) throw new InvalidOperationException("Server:Address must be an IP address");
        if (!RemoteAccess && !IPAddress.IsLoopback(ip)) throw new InvalidOperationException("Local entry binds loopback only (set Server:RemoteAccess=true to open LAN/public access)");
        if (!IPAddress.TryParse(AdvertisedAddress,out var advertised) || advertised.AddressFamily!=System.Net.Sockets.AddressFamily.InterNetwork || advertised.Equals(IPAddress.Any))
            throw new InvalidOperationException("Server:AdvertisedAddress must be a concrete IPv4 address");
        if (!RemoteAccess && !IPAddress.IsLoopback(advertised)) throw new InvalidOperationException("Server:AdvertisedAddress other than loopback requires Server:RemoteAccess=true");
        if (AllowedRemoteAddresses.Any(a=>!RemoteAddressFilter.TryParse(a,out _))) throw new InvalidOperationException("Server:AllowedRemoteAddresses entries must be IPv4 or IPv4/CIDR");
        if (ChannelAddressWidth is not (16 or 32)) throw new InvalidOperationException("ChannelAddressWidth must be 16 or 32");
        if (AliasAddresses.Any(a=>!IPAddress.TryParse(a,out var alias) || !IPAddress.IsLoopback(alias))) throw new InvalidOperationException("Alias addresses must be loopback");
        if (ChannelPort is < 0 or > 65535 || GamePort is < 0 or > 65535
            || (ChannelPort == GamePort && ChannelPort != 0)) throw new InvalidOperationException("Use distinct channel/game ports");
        if(HttpPort is <0 or >65535 || TicketLifetimeHours is <1 or >168) throw new InvalidOperationException("Invalid Server:HttpPort or Server:TicketLifetimeHours");
        if(HttpPort!=0 && (HttpPort==ChannelPort || HttpPort==GamePort || AdditionalGameChannels.ContainsValue(HttpPort))) throw new InvalidOperationException("Server:HttpPort must differ from game/channel ports");
        if(AdditionalGameChannels.Count>64 || AdditionalGameChannels.Any(c=>c.Key is <=0 or >65535 or 19 || c.Value is <0 or >65535))
            throw new InvalidOperationException("Invalid additional game channel endpoints");
        var ports=AdditionalGameChannels.Values.Append(ChannelPort).Append(GamePort).Where(p=>p!=0).ToArray();
        if(ports.Distinct().Count()!=ports.Length)throw new InvalidOperationException("Each channel needs a distinct endpoint");
        if (MaximumConnections is < 1 or > 128 || ReceiveChunkBytes is < 1 or > 65536
            || MaximumFrameBytes is < 16 or > WireRules.MaximumFrameBytes
            || ReceiveQueueCapacity is < 1 or > 1024 || SendQueueCapacity is < 1 or > 1024 || SessionQueueCapacity is < 1 or > 1024)
            throw new InvalidOperationException("Invalid bounded transport capacity");
    }
}
