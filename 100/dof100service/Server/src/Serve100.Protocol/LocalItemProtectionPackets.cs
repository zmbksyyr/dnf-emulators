using System.Buffers.Binary;

namespace Serve100.Protocol;

/// <summary>
/// C267/C705/C706 use 8 bytes and C268 uses 16. Each starts with a list byte and a
/// U16 slot followed by a zero tail.
/// </summary>
public sealed record LocalItemProtectionRequest(byte List,ushort Slot);
// 0 clears the native equipment lock, 1 sets it, 2 is the timed unlock-pending state.
public sealed record LocalItemProtectionState(byte List,ushort Slot,byte State);

public static class LocalItemProtectionPackets
{
    public const ushort EquipmentLockOpcode=267,PositionLockOpcode=705,StateChangedOpcode=251,EquipmentUnlockedOpcode=268,PositionUnlockOpcode=706;

    public static LocalItemProtectionRequest Read(ReadOnlySpan<byte> body)=>Read(body,8);
    public static LocalItemProtectionRequest ReadUnlock(ReadOnlySpan<byte> body)=>Read(body,16);
    private static LocalItemProtectionRequest Read(ReadOnlySpan<byte> body,int size)
    {
        if(body.Length!=size)throw new ProtocolException($"Item protection request must be {size} bytes");
        if(body[3..].IndexOfAnyExcept((byte)0)>=0)throw new ProtocolException("Item protection request tail must be zero");
        return new(body[0],BinaryPrimitives.ReadUInt16LittleEndian(body[1..3]));
    }
    public static bool TryRead(ReadOnlySpan<byte> body,out LocalItemProtectionRequest request,bool unlockOnly=false)
    {
        try{request=unlockOnly?ReadUnlock(body):Read(body);return true;}
        catch(ProtocolException){request=new(0,0);return false;}
    }

    // Captured S1/267 and S1/705 body: success U8=1, list U8, slot U16, zero U32.
    // S1/706 is read as the same list/slot pair and clears the client's position-lock flag.
    // S1/268 uses the same prefix, with the final U32 carrying remaining unlock seconds.
    public static byte[] Accepted(byte list,ushort slot)=>Unlocked(list,slot,0);
    public static byte[] Unlocked(byte list,ushort slot,uint remainingSeconds)
        =>new PacketWriter(8).U8(1).U8(list).U16(slot).U32(remainingSeconds).Bytes();
    // N251 is a count-prefixed batch. The matched client reads U16 count, then for
    // each row U8 list, U16 slot, U8 state and (only for state 2) U32 seconds.
    public static byte[] States(IReadOnlyList<LocalItemProtectionState> rows)
    {
        if(rows.Count>ushort.MaxValue||rows.Any(row=>row.State>2))throw new ProtocolException("Invalid item protection state batch");
        int meaningful=2+rows.Sum(row=>row.State==2?8:4);
        int padded=(meaningful+7)&~7;
        var writer=new PacketWriter(padded).U16(checked((ushort)rows.Count));
        foreach(var row in rows)
        {
            writer.U8(row.List).U16(row.Slot).U8(row.State);
            if(row.State==2)writer.U32(0);
        }
        // The matched client only consumes the declared rows; official bodies
        // keep a trailing two-byte zero to their observed eight-byte minimum.
        for(int written=meaningful;written<padded;written++)writer.U8(0);
        return writer.Bytes();
    }
    // Exact captured single-row N251 body after equipment lock.
    public static byte[] EquipmentLocked(byte list,ushort slot)
        =>States([new(list,slot,1)]);
}
