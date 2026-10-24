namespace Serve100.Protocol;

public static class LocalAuraSkinPackets
{
    public const ushort Opcode=857;
    public static (ushort Source,ushort Target) Read(ReadOnlySpan<byte> body)
    {
        var r=new PacketReader(body);ushort source=r.U16(),target=r.U16();r.End();
        if((source is not (>=3 and <=8 or >=65 and <=344)&&!(source==ushort.MaxValue&&target==33))||target is not (11 or 33))
            throw new ProtocolException("Skin-slot request exceeds native inventory bounds");
        return(source,target);
    }
    // Native033B44E0 receives common result/error, then reads target U16 in both paths.
    public static byte[] Accepted(ushort target)=>new PacketWriter(3).U8(1).U16(target).Bytes();
    public static byte[] Rejected(ushort target)=>new PacketWriter(5).U8(0).U16(0).U16(target).Bytes();
}
