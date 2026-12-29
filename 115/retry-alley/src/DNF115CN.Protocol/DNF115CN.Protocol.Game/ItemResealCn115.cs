using System;
using System.IO;
using System.Buffers.Binary;

namespace DNF115CN.Protocol.Game;

/// <summary>CN115 56.2.17.0 C874 material-action request and S874 item-result layout. Business coverage is defined by the service.</summary>
public static class ItemResealCn115
{
    public const int LogicalRequestLength = 10;
    public const int ItemCounterOffset = 186;

    // Current UI sends a main-inventory material slot and a tail byte. Dynamic tail modes remain unsupported.
    public sealed record Request(byte InventorySpace, ushort InventorySlot, uint ItemId,
        ushort TailWord, byte TailByte)
    {
        public ushort MaterialSlot => TailWord;
        public bool IsDefaultMaterialMode => TailByte == byte.MaxValue;
    }

    /// <summary>Validate the complete C1/874 frame containing the 16-byte encrypted request.</summary>
    public static bool IsValidRequestFrame(ReadOnlySpan<byte> frame)
    {
        return frame.Length == 29 && frame[0] == 1
            && BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(1, 2)) == 874
            && BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(3, 4)) == (uint)frame.Length;
    }

    public static bool TryRead(ReadOnlySpan<byte> body, out Request? request)
    {
        request = null;
        if (body.Length != LogicalRequestLength && body.Length != 16)
            return false;
        if (body[LogicalRequestLength..].IndexOfAnyExcept((byte)0) >= 0)
            return false;
        request = new Request(body[0], BinaryPrimitives.ReadUInt16LittleEndian(body[1..]),
            BinaryPrimitives.ReadUInt32LittleEndian(body[3..]),
            BinaryPrimitives.ReadUInt16LittleEndian(body[7..]), body[9]);
        return true;
    }

    // 0x1430F1120 maps wire core +186 to native +212. S874 writes the same native byte.
    public static byte ReadCounter(ReadOnlySpan<byte> state)
    {
        if (state.Length != 212) throw new InvalidDataException("Expected CN115 item core");
        return state[ItemCounterOffset];
    }

    public static byte[] ApplyCounter(ReadOnlySpan<byte> state, byte counter)
    {
        _ = ReadCounter(state);
        byte[] updated = state.ToArray();
        updated[ItemCounterOffset] = counter;
        return updated;
    }

    // Native 0x144FB68C0 takes the success discriminator separately, then reads
    // u8 branch (zero), u8 inventory space, u16 slot and u8 item counter.
    public static byte[] ItemResult(byte inventorySpace, ushort slot, byte counter)
    {
        byte[] body = [1, 0, inventorySpace, 0, 0, counter];
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(3), slot);
        return body;
    }

    // S874, nonzero item branch: two uint32 fields. [SERVER_POLICY] use the awarded unit
    // count for the second field; native rendering of that field remains a manual check.
    public static byte[] StackResult(uint item, uint count)
    {
        if (item == 0 || count == 0) throw new ArgumentOutOfRangeException();
        byte[] body = new byte[10];
        body[0] = 1;
        body[1] = 1;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(2), item);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(6), count);
        return body;
    }

    // [SERVER_POLICY] Code zero selects the native generic failure message.
    public static byte[] GenericFailure() => [0, 0, 0];
}