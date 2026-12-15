using System.Globalization;
using System.Text;

namespace Serve100.Protocol;

/// <summary>AF044 N1/033F47B0, for the existing local body-codec compatibility entry only.</summary>
public static class LocalChannelInformationPackets
{
    public const ushort Opcode=1;
    public const int CodecMaterialLength=334;
    // 服务器号必须在三处一致：频道目录 op18 的 ServerId、本包 f7、0/2 和 0/3 头部的 ServerGroup。
    // 还必须等于启动器票据里点名的服务器号：ClientHost 票据点的是 0，目录里没有 0 号服务器时，
    // 客户端会卡在“正在自动连接频道服务器”。成品服三处都是 1，是因为它的票据点的是 1。
    public static byte ServerGroup=>0;

    // Native NoPack probe endpoints published on CHANNELINFO: fields 12/13/14
    // are the probe IPv4 string and two UDP ports, field 30001 repeats the
    // address for the second probe list.
    public sealed record UdpHello(string Address,ushort FirstPort,ushort SecondPort);

    public static byte[] Create(ushort channelId,long unixSeconds,ReadOnlySpan<byte> codecMaterial,UdpHello? udp=null)
    {
        if(channelId is 0 or >255||unixSeconds is <=0 or >int.MaxValue||codecMaterial.Length!=CodecMaterialLength)
            throw new ProtocolException("Invalid initial channel information");
        if(udp is not null&&(!System.Net.IPAddress.TryParse(udp.Address,out var probe)||probe.AddressFamily!=System.Net.Sockets.AddressFamily.InterNetwork
            ||probe.Equals(System.Net.IPAddress.Any)||udp.FirstPort==0||udp.SecondPort==0||udp.FirstPort==udp.SecondPort))
            throw new ProtocolException("Invalid native UDP probe endpoint");
        var protobuf=new PacketWriter(512);
        Number(protobuf,2,1);
        Bytes(protobuf,3,codecMaterial);
        Bytes(protobuf,4,Encoding.ASCII.GetBytes("ch."+channelId.ToString(CultureInfo.InvariantCulture)));
        // Unassigned fields retain the native protobuf constructor defaults.
        // In particular field5 starts at zero; it is not an account identity.
        Number(protobuf,7,ServerGroup); // Published server group, distinct from channel ID.
        Number(protobuf,8,channelId);
        Number(protobuf,9,0); // Ordinary controller; native table has four entries.
        Number(protobuf,11,(ulong)unixSeconds);
        // Original empty UDP lists/zero ports use the native 0.0.0.0 fallback.
        // This is the CRC XOR switch, not a body codec or protection switch.
        Number(protobuf,30002,0);
        Number(protobuf,30004,1931);
        Number(protobuf,30005,2120);
        if(udp is not null)
        {
            byte[] address=Encoding.ASCII.GetBytes(udp.Address);
            Bytes(protobuf,12,address);
            Number(protobuf,13,udp.FirstPort);
            Number(protobuf,14,udp.SecondPort);
            Bytes(protobuf,30001,address);
        }
        return new PacketWriter(516).Block(protobuf.Bytes()).Bytes();
    }

    private static void Number(PacketWriter writer,uint field,ulong value)
    {Varint(writer,(ulong)field<<3);Varint(writer,value);}
    private static void Bytes(PacketWriter writer,uint field,ReadOnlySpan<byte> value)
    {Varint(writer,((ulong)field<<3)|2);Varint(writer,(ulong)value.Length);writer.Raw(value);}
    private static void Varint(PacketWriter writer,ulong value)
    {
        while(value>=128){writer.U8((byte)((value&127)|128));value>>=7;}
        writer.U8((byte)value);
    }
}
