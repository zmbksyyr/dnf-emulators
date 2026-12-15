using System.Globalization;
using System.Text;

namespace Serve100.Protocol;

public sealed record ChannelDirectoryView(ushort Id,uint Port,uint Capacity=500,uint Load=0);

/// <summary>Plaintext of the local channel opcode18 reply, before channel protection.</summary>
public static class ChannelDirectoryPackets
{
    /// <summary>IPv4 text field width. S9A1's own launcher patches the client to read 16; an unpatched
    /// 37.9.13 client (finished ClientHost runtime) reads the native 32-byte field.</summary>
    public static int AddressWidth { get; set; } = 16;
    /// <summary>下发给客户端的游戏服地址（频道列表与切频道回包）。单机为 127.0.0.1；外网开服填公网 IP，客户端直连游戏端口。</summary>
    public static string AdvertisedAddress { get; set; } = "127.0.0.1";
    public static byte[] Directory(IReadOnlyList<ChannelDirectoryView> channels)
    {
        if(channels.Count is <1 or >32)throw new ProtocolException("Invalid local channel directory count");
        // 布局：U32 服务器数 | U32 ServerId | U32 频道数 | 频道条目。ServerId 与 0/1 f7、0/2 头部共用同一个值。
        var writer=new PacketWriter(checked(12+(32+AddressWidth)*channels.Count)).U32(1).U32(LocalChannelInformationPackets.ServerGroup).U32(checked((uint)channels.Count));
        var ids=new HashSet<ushort>();
        foreach(var channel in channels)
        {
            if(channel.Id==0 || !ids.Add(channel.Id) || channel.Port is <1 or >65535 || channel.Load>channel.Capacity)
                throw new ProtocolException("Invalid local channel directory entry");
            var name=new byte[20];
            Encoding.ASCII.GetBytes("#ch."+channel.Id.ToString(CultureInfo.InvariantCulture)).CopyTo(name,0);
            var address=new byte[AddressWidth];Encoding.ASCII.GetBytes(AdvertisedAddress).CopyTo(address,0);
            writer.Raw(name).U32(channel.Capacity).U32(channel.Load).Raw(address).U32(channel.Port);
        }
        return writer.Bytes();
    }
}
