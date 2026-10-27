namespace Serve100.Protocol;

public sealed record LocalTeleportRequest(ushort Slot,uint TemplateId,byte List,uint Town,byte Area,ushort X,ushort Y,byte? NativeMode=null);
public static class LocalTeleportPackets
{
    public const ushort Opcode=237;
    // SoloTeleportConfirm uses 16B. The potion producer03963383..0396341A appends U8(1).
    public static LocalTeleportRequest Read(ReadOnlySpan<byte> body)
    {
        if(body.Length is not (16 or 17))throw new ProtocolException("Teleport request must contain16 or17 bytes");
        var r=new PacketReader(body);var use=new LocalTeleportRequest(r.U16(),r.U32(),r.U8(),r.U32(),r.U8(),r.U16(),r.U16());
        if(r.Remaining!=0)use=use with {NativeMode=r.U8()};
        r.End();
        if(use.List!=0||use.TemplateId is 0 or >int.MaxValue||use.Town>byte.MaxValue||use.X>short.MaxValue||use.Y>short.MaxValue)
            throw new ProtocolException("Teleport item inventory, destination or coordinate is invalid");
        return use;
    }
    // ACK237's registered callback033C4660 consumes no tail after the common result.
    public static byte[] Accepted()=>[1];
    public static byte[] Rejected()=>[0,0,0];
}
