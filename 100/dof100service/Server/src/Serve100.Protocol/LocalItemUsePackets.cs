using System.Buffers.Binary;

namespace Serve100.Protocol;

public sealed record LocalItemUseRequest(uint List,uint Parameter3,uint Parameter4);

/// <summary>Native100 command20 protobuf envelope; only the ordinary inventory is admitted.</summary>
public static class LocalItemUsePackets
{
    // Native list0 ordinary consumables and shortcut sources use the same U16 slot.
    public static bool ConsumableSlot(ushort slot)=>slot is >=3 and <=8 or >=65 and <=120;

    public static LocalItemUseRequest ReadOrdinary(ReadOnlySpan<byte> body)
    {
        if(body.Length is <10 or >22 || BinaryPrimitives.ReadUInt32LittleEndian(body)!=body.Length-4)
            throw new ProtocolException("Item use protobuf length is invalid");
        int at=4;
        uint list=Field(body,ref at,0x10),slot=Field(body,ref at,0x18),argument=Field(body,ref at,0x20);
        if(at!=body.Length || list!=0)throw new ProtocolException("Item use inventory or protobuf fields are unsupported");
        return new(list,slot,argument);
    }

    private static uint Field(ReadOnlySpan<byte> body,ref int at,byte tag)
    {
        if(at>=body.Length || body[at++]!=tag)throw new ProtocolException("Item use protobuf field is invalid");
        uint value=0;
        for(int shift=0;shift<=28;shift+=7)
        {
            if(at>=body.Length)throw new ProtocolException("Item use protobuf value is truncated");
            byte part=body[at++];
            if(shift==28 && part>15)throw new ProtocolException("Item use protobuf value overflows UInt32");
            value|=(uint)(part&127)<<shift;
            if((part&128)==0)return value;
        }
        throw new ProtocolException("Item use protobuf value is invalid");
    }

    public static byte[] OrdinaryRejected()
    {
        // ACK20 always reads U32 length + protobuf, including on failure. Field1 selects
        // the inventory whose pending use is released; field2=0 takes the generic rejection.
        byte[] payload=new LocalGameplayProto().UInt(1,0).UInt(2,0).Bytes();
        return new PacketWriter().U8(0).U16(0).U32((uint)payload.Length).Raw(payload).Bytes();
    }
}
