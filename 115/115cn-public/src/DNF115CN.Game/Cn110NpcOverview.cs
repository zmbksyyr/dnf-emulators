#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

// CN110 RVA17456a0 and14f0f20. Keep the baseline protocol assembly unchanged.
public static class Cn110NpcOverview
{
    public static NpcBuyCn115.Request Parse(ReadOnlySpan<byte> body)
    {
        if (body.Length != 24 || body[16] is not (0 or 3 or 4 or 9 or 16)) return NpcBuyCn115.Parse(body);
        if (body.Slice(21).IndexOfAnyExcept((byte)0) >= 0) throw new InvalidDataException("Invalid overview request padding");
        var request = new NpcBuyCn115.Request(BinaryPrimitives.ReadUInt32LittleEndian(body),
            BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(4)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(8)),
            BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(12)), body[16], BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(17)));
        if (request.Item == 0 || request.Value == 0 || request.Shop == 0 || (request.Mode != 4 && request.Npc == 0)) throw new InvalidDataException("Empty overview purchase");
        return request;
    }

    // S21 reports this purchase's stackable quantity, not the merged inventory total.
    // Clone the response row so persistence and later bag snapshots retain their total.
    public static byte[] ReplyItem(byte[] state, uint count, bool equipment)
    {
        if (state.Length != 212 || count == 0) throw new InvalidDataException("Invalid purchased item reply");
        if (equipment) return state;
        var result = (byte[])state.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(6), count);
        return result;
    }
}
