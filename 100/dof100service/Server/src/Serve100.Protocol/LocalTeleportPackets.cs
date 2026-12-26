namespace Serve100.Protocol;

public sealed record LocalTeleportRequest(ushort Slot,uint TemplateId,byte List,uint Town,byte Area,ushort X,ushort Y,byte? NativeMode=null);
public static class LocalTeleportPackets
{
    public const ushort Opcode=237;
    public const ushort AuraOpcode=462;
    public const byte GuildMode=3;
    // Personal move from the aura HUD. Neither an inventory ID nor a party member
    // is selected. Do not accept the other warp producers on this route.
    public static LocalTeleportRequest ReadAura(ReadOnlySpan<byte> body)
    {
        if(body.Length!=25)throw new ProtocolException("Personal teleport must contain 25 bytes");
        var r=new PacketReader(body);
        if(r.U32()!=uint.MaxValue||r.U32()!=uint.MaxValue)throw new ProtocolException("Unknown teleport source");
        var use=new LocalTeleportRequest(9,0,3,r.U32(),r.U8(),r.U16(),r.U16());
        if(use.Town>byte.MaxValue||use.X>=short.MaxValue||use.Y>=short.MaxValue||r.U32()!=5||r.U32()!=0)
            throw new ProtocolException("Invalid personal teleport point or mode");
        r.End();
        return use;
    }
    // SoloTeleportConfirm uses 16B. The potion producer03963383..0396341A appends U8(1).
    public static LocalTeleportRequest Read(ReadOnlySpan<byte> body)
    {
        if(body.Length is not (16 or 17))throw new ProtocolException("Teleport request must contain16 or17 bytes");
        var r=new PacketReader(body);var use=new LocalTeleportRequest(r.U16(),r.U32(),r.U8(),r.U32(),r.U8(),r.U16(),r.U16());
        if(r.Remaining!=0)use=use with {NativeMode=r.U8()};
        r.End();
        // 公会传送（发送点 0x3980731）：格子、道具、背包都是 0，末字节 3。目的地在世界地图上点选。
        if(use is {Slot:0,TemplateId:0,List:0,NativeMode:GuildMode,Town:<=byte.MaxValue,X:<0x7FFF,Y:<0x7FFF})return use;
        if(use.List!=0||use.TemplateId is 0 or >int.MaxValue||use.Town>byte.MaxValue||use.X>short.MaxValue||use.Y>short.MaxValue)
            throw new ProtocolException("Teleport item inventory, destination or coordinate is invalid");
        return use;
    }
    // ACK237's registered callback033C4660 consumes no tail after the common result.
    public static byte[] Accepted()=>[1];
    public static byte[] Rejected()=>[0,0,0];
}
