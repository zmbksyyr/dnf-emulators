using System.Buffers.Binary;

namespace Serve100.Protocol;

/// <summary>
/// Observed 8-byte item-protection request: list byte, slot U16 and a zero tail.
/// Only the captured list0 equipment-slot operation is interpreted by the Host.
/// </summary>
public sealed record LocalItemProtectionRequest(byte List,ushort Slot);

public static class LocalItemProtectionPackets
{
    public const ushort EquipmentLockOpcode=267,PositionLockOpcode=705,StateChangedOpcode=251;

    public static LocalItemProtectionRequest Read(ReadOnlySpan<byte> body)
    {
        if(body.Length!=8)throw new ProtocolException("Item protection request must be 8 bytes");
        if(body[3..].IndexOfAnyExcept((byte)0)>=0)throw new ProtocolException("Item protection request tail must be zero");
        return new(body[0],BinaryPrimitives.ReadUInt16LittleEndian(body[1..3]));
    }
    public static bool TryRead(ReadOnlySpan<byte> body,out LocalItemProtectionRequest request)
    {
        try{request=Read(body);return true;}
        catch(ProtocolException){request=new(0,0);return false;}
    }

    // Captured S1/267 and S1/705 body: success U8=1, list U8, slot U16, zero U32.
    public static byte[] Accepted(byte list,ushort slot)
        =>new PacketWriter(8).U8(1).U8(list).U16(slot).U32(0).Bytes();
    // Captured S0/251 body after equipment lock: success/state U8=1, list U16,
    // slot U16, lock state U8=1, zero U16. Only this observed set notification is emitted.
    public static byte[] EquipmentLocked(byte list,ushort slot)
        =>new PacketWriter(8).U8(1).U16(list).U16(slot).U8(1).U16(0).Bytes();
}
