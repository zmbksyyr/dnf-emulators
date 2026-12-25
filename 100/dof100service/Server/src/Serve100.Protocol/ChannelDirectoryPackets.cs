using System.Globalization;
using System.Text;

namespace Serve100.Protocol;

public sealed record ChannelDirectoryView(ushort Id,uint Port,uint Capacity=600,uint Load=0);

/// <summary>Plaintext of the local channel opcode18 reply, before channel protection.</summary>
public static class ChannelDirectoryPackets
{
    /// <summary>IPv4 text field width. S9A1's own launcher patches the client to read 16; an unpatched
    /// 37.9.13 client (finished ClientHost runtime) reads the native 32-byte field.</summary>
    public static int AddressWidth { get; set; } = 16;
    public static string AdvertisedAddress { get; set; } = "127.0.0.1";
    /// <summary>客户端大区下拉框（公会认证、加好友等）只列 1..249，0 号服务器不会出现；下拉为空时公会认证静默不发 C733。
    /// 登录仍使用 0 号服务器，这里额外登记一个没有频道的 1 号大区供选择，与公会成员行的 region 相同。</summary>
    public const uint SelectableRegion=LocalGuildPackets.MemberRegion;
    public static byte[] Directory(IReadOnlyList<ChannelDirectoryView> channels)
    {
        if(channels.Count is <1 or >64)throw new ProtocolException("Invalid local channel directory count");
        // 布局：U32 服务器数，随后每个服务器为 U32 ServerId | U32 频道数 | 频道条目。ServerId 与 0/1 f7、0/2 头部共用同一个值。
        var writer=new PacketWriter(checked(20+(32+AddressWidth)*channels.Count)).U32(2).U32(LocalChannelInformationPackets.ServerGroup).U32(checked((uint)channels.Count));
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
        writer.U32(SelectableRegion).U32(0);
        return writer.Bytes();
    }
}
