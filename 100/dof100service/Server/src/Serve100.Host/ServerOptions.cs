using System.Net;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed class ServerOptions
{
    public string Address { get; set; } = "127.0.0.1";
    public int ChannelPort { get; set; } = 7001;
    public int GamePort { get; set; } = 10019;
    public int MaximumConnections { get; set; } = 16;
    public int ReceiveChunkBytes { get; set; } = 8192;
    public int MaximumFrameBytes { get; set; } = WireRules.MaximumFrameBytes;
    public int ReceiveQueueCapacity { get; set; } = 16;
    public int SendQueueCapacity { get; set; } = 8;
    public int SessionQueueCapacity { get; set; } = 16;
    public void Validate()
    {
        if (!IPAddress.TryParse(Address,out var ip) || !IPAddress.IsLoopback(ip)) throw new InvalidOperationException("Local entry binds loopback only");
        if (ChannelPort is < 0 or > 65535 || GamePort is < 0 or > 65535
            || (ChannelPort == GamePort && ChannelPort != 0)) throw new InvalidOperationException("Use distinct channel/game ports");
        if (MaximumConnections is < 1 or > 128 || ReceiveChunkBytes is < 1 or > 65536
            || MaximumFrameBytes is < 16 or > WireRules.MaximumFrameBytes
            || ReceiveQueueCapacity is < 1 or > 1024 || SendQueueCapacity is < 1 or > 1024 || SessionQueueCapacity is < 1 or > 1024)
            throw new InvalidOperationException("Invalid bounded transport capacity");
    }
}
