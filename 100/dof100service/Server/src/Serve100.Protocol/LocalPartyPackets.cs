namespace Serve100.Protocol;

/// <summary>Original N9 grammar for one known local member; no auxiliary or foreign members.</summary>
public static class LocalPartyPackets
{
    // Observed native self-leave C13 is four zero bytes. Preserve the raw
    // value; nonzero forms are not authority to remove another member.
    public static uint ReadLeave(ReadOnlySpan<byte> body)
    {
        if(body.Length!=4)throw new ProtocolException("Party leave requires exactly four bytes");
        return System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(body);
    }
    // ACK13/033B1030 has no success tail; failure uses the shared U16 error.
    public static byte[] LeaveReply(bool accepted)=>accepted?[1]:[0,0,0];
    public static byte[] Self(ushort characterId,byte group=0,byte channel=0)
    {
        if(characterId==0)throw new ProtocolException("Native self party requires a current character");
        return Self(new LocalOculusPartySelfView(9999,characterId,group,channel,0,characterId,0,0,0,0,0,
            new(0,0,0),new(0,0,4,0,0,0,0,0,0,0,0,0,0,0,0),
            new(0,0,0,0,0,0,0),new(0,0,0,0,0,0,0,0,0)));
    }

    public static byte[] Remove(ushort characterId,byte group=0,byte channel=0)
    {
        if(characterId==0)throw new ProtocolException("Native party removal requires a current character");
        // Kind3 skips both the detail/member body and the pair/extra-member tail.
        // The two common header bytes still precede that branch.
        return new PacketWriter(12).U16(1).U16(9999).U16(characterId).U8(group).U8(channel).U8(0).U8(3).U16(0).Bytes();
    }

    public static byte[] Self(LocalOculusPartySelfView view)
    {
        if(view is null || view.SelfSlot!=0 || view.SemiRaidType is not (0 or 6))
            throw new ProtocolException("Native N9 requires one known slot0 member and ordinary or Oculus type");
        var header=view.HeaderRaw;var detail=view.DetailRaw;var member=view.MemberRaw;var post=view.PostRaw;
        var writer=new PacketWriter(74).U16(1).U16(view.HeaderWordRaw).U16(view.PartyIndex)
            .U8(view.ChannelGroup).U8(view.ChannelIndex).U8(header.Raw2).U8(0).U8(header.Raw4).U8(header.Raw5)
            .U8(detail.Raw0).U8(view.TitleStyleRaw);
        if(view.TitleStyleRaw==0)writer.U32(0);
        return writer.U8(detail.Raw5A).U8(detail.Raw3)
            .U32(view.DungeonIndex).U8(view.Difficulty).U16(detail.Raw6).U8(detail.Raw8)
            .U8(view.SemiRaidType).U16(view.SemiRaidMode).U8(detail.Raw64).U8(detail.Raw6D)
            .U8(detail.Raw6E).U8(detail.Raw77).U32(detail.Raw7C).U8(detail.Raw228).U8(detail.Raw22C)
            .U8(detail.Raw230).U8(detail.Raw239).U8(detail.Raw78)
            .U8(1).U8(view.SelfSlot).U16(view.SelfUid).U8(member.RawC5).U8(member.RawBySlotB8)
            .U8(member.RawByOrdinalC0).U8(member.RawA7).U8(member.RawBySlotA0).U8(member.Raw90).U32(member.RawU32)
            .U8(0).U8(post.Raw5A).U8(post.Raw50).U8(post.ResetDungeonFlag).U8(post.Raw64)
            .U8(post.Raw6D).U8(post.Raw6E).U8(post.Raw77).U8(view.SemiRaidType).U8(post.Raw239).U8(post.Raw78)
            .U32(0).U8(0).Bytes();
    }
}
