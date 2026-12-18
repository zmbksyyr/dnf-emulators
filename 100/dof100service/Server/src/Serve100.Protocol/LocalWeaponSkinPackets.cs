using System.Buffers.Binary;

namespace Serve100.Protocol;

/// <summary>Only wardrobe page 4 uses single weapon template IDs in both lists and selection.</summary>
public static class LocalWeaponSkinPackets
{
    private const byte Page=4;

    public static (uint Recipe,ushort Slot) ReadMake(ReadOnlySpan<byte> body)
    {
        if(body.Length!=8||body[0]!=Page||body[5]!=0)
            throw new ProtocolException("Invalid weapon skin mould request");
        uint recipe=BinaryPrimitives.ReadUInt32LittleEndian(body[1..]);
        if(recipe is not (1 or 2))throw new ProtocolException("Unknown weapon skin recipe");
        return (recipe,BinaryPrimitives.ReadUInt16LittleEndian(body[6..]));
    }

    public static uint ReadSelect(ReadOnlySpan<byte> body)
    {
        if(body.Length!=44||BinaryPrimitives.ReadUInt32LittleEndian(body)!=Page||body[8..].IndexOfAnyExcept((byte)0)>=0)
            throw new ProtocolException("Invalid weapon skin selection");
        return BinaryPrimitives.ReadUInt32LittleEndian(body[4..]);
    }

    public static byte[] MakeAck(bool success)=>success?[1]:[0,0x17,0];

    public static byte[] SelectAck(bool success,uint weapon)=>success
        ?new PacketWriter(45).U8(1).U32(Page).U32(weapon).Raw(new byte[36]).Bytes()
        :MakeAck(false);

    // 100CN N1545 page 4 (0256E880) reads a U16 count and one U32 per entry.
    public static byte[] Owned(IEnumerable<uint> owned)
    {
        var ids=owned.Take(ushort.MaxValue+1).ToArray();
        if(ids.Length>ushort.MaxValue||ids.Contains(0u)||ids.Distinct().Count()!=ids.Length)
            throw new ProtocolException("Invalid weapon skin list");
        var writer=new PacketWriter().U8(Page).U16((ushort)ids.Length);
        foreach(uint id in ids)writer.U32(id);
        return writer.U16(0).Bytes();
    }

    public static byte[] Selected(uint weapon)=>new PacketWriter(5).U8(Page).U32(weapon).Bytes();
}
