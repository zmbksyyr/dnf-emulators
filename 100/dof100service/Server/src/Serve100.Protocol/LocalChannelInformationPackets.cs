using System.Globalization;
using System.Text;

namespace Serve100.Protocol;

/// <summary>AF044 N1/033F47B0, for the existing local body-codec compatibility entry only.</summary>
public static class LocalChannelInformationPackets
{
    public const ushort Opcode=1;
    public const int CodecMaterialLength=334;

    public static byte[] Create(ushort channelId,long unixSeconds,ReadOnlySpan<byte> codecMaterial)
    {
        if(channelId is 0 or >255||unixSeconds is <=0 or >int.MaxValue||codecMaterial.Length!=CodecMaterialLength)
            throw new ProtocolException("Invalid initial channel information");
        var protobuf=new PacketWriter(512);
        Number(protobuf,2,1);
        Bytes(protobuf,3,codecMaterial);
        Bytes(protobuf,4,Encoding.ASCII.GetBytes("ch."+channelId.ToString(CultureInfo.InvariantCulture)));
        // Unassigned fields retain the native protobuf constructor defaults.
        // In particular field5 starts at zero; it is not an account identity.
        Number(protobuf,7,0); // Published server group, distinct from channel ID.
        Number(protobuf,8,channelId);
        Number(protobuf,9,0); // Ordinary controller; native table has four entries.
        Number(protobuf,11,(ulong)unixSeconds);
        // Original empty UDP lists/zero ports use the native 0.0.0.0 fallback.
        // This is the CRC XOR switch, not a body codec or protection switch.
        Number(protobuf,30002,0);
        Number(protobuf,30004,1931);
        Number(protobuf,30005,2120);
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
