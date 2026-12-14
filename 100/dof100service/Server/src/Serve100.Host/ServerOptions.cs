using System.Net;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed class ServerOptions
{
    public string Address { get; set; } = "127.0.0.1";
    // Extra loopback addresses that mirror every listener (the finished 37.9.13 ClientHost ticket targets 127.0.0.2).
    public string[] AliasAddresses { get; set; } = [];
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
    public void ConfigureLocalGameChannels()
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
        AdditionalGameChannels.TryAdd(LocalChannelCatalog.OculusId,GamePort==0?0:10063);
        Validate();
    }
    public void Validate()
    {
        if (!IPAddress.TryParse(Address,out var ip) || !IPAddress.IsLoopback(ip)) throw new InvalidOperationException("Local entry binds loopback only");
        if (ChannelAddressWidth is not (16 or 32)) throw new InvalidOperationException("ChannelAddressWidth must be 16 or 32");
        if (AliasAddresses.Any(a=>!IPAddress.TryParse(a,out var alias) || !IPAddress.IsLoopback(alias))) throw new InvalidOperationException("Alias addresses must be loopback");
        if (ChannelPort is < 0 or > 65535 || GamePort is < 0 or > 65535
            || (ChannelPort == GamePort && ChannelPort != 0)) throw new InvalidOperationException("Use distinct channel/game ports");
        if(AdditionalGameChannels.Count>16 || AdditionalGameChannels.Any(c=>c.Key is <=0 or >65535 or 19 || c.Value is <0 or >65535))
            throw new InvalidOperationException("Invalid additional game channel endpoints");
        var ports=AdditionalGameChannels.Values.Append(ChannelPort).Append(GamePort).Where(p=>p!=0).ToArray();
        if(ports.Distinct().Count()!=ports.Length)throw new InvalidOperationException("Each channel needs a distinct endpoint");
        if (MaximumConnections is < 1 or > 128 || ReceiveChunkBytes is < 1 or > 65536
            || MaximumFrameBytes is < 16 or > WireRules.MaximumFrameBytes
            || ReceiveQueueCapacity is < 1 or > 1024 || SendQueueCapacity is < 1 or > 1024 || SessionQueueCapacity is < 1 or > 1024)
            throw new InvalidOperationException("Invalid bounded transport capacity");
    }
}
