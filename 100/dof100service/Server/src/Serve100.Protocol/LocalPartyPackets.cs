using System.Text;

namespace Serve100.Protocol;

/// <summary>Original N9 grammar for one known local member; no auxiliary or foreign members.</summary>
public static class LocalPartyPackets
{
    public sealed record RosterSettings(byte KindRaw,byte TitleStyle,byte Capacity,byte Difficulty,byte DetailRaw8,byte OptionsRaw)
    {
        // 半团本类型（5 魔界、7 流放、8 黑鸦）与模式；普通队为 0。
        public byte SemiRaidType {get;init;}
        public ushort SemiRaidMode {get;init;}
        public string Title {get;init;}="";
    }
    public sealed record RosterMember(byte Slot,ushort Actor);

    // N9 0x1434237EC 只在预设为 0 时读取 dstr，宽字符缓冲区容量为 64（含结尾）。
    private static readonly Encoding PartyEncoding=CreateEncoding();
    private static Encoding CreateEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(54936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
    }
    public static bool TryReadTitle(ReadOnlySpan<byte> bytes,out string title)
    {
        title="";
        if(bytes.Length>128)return false;
        try
        {
            title=PartyEncoding.GetString(bytes);
            return title.Length<64&&!title.Any(char.IsControl)&&PartyEncoding.GetBytes(title).AsSpan().SequenceEqual(bytes);
        }
        catch(ArgumentException){return false;}
    }

    // 100CN 0/9 snapshot. The single-member vectors already sent for ordinary
    // and Oculus parties are the n=1 case of this layout (57+13n bytes for a
    // non-zero title preset, 61+titleBytes+13n for title style 0 which keeps the U32
    // length). Member rows are 13 bytes; the leader slot sits after the member
    // list, and title/member counts stay bounded to the native four slots.
    public static byte[] Roster(ushort partyIndex,byte group,byte channel,RosterSettings settings,
        IReadOnlyList<RosterMember> members,byte leaderSlot)
    {
        if(members.Count is <1 or >4)throw new ProtocolException("Party roster requires one to four native members");
        if(settings.TitleStyle>7||settings.Capacity is <1 or >4||settings.Difficulty>5||settings.DetailRaw8>1||(settings.OptionsRaw&~7)!=0
            ||settings.SemiRaidType is not (0 or 5 or 6 or 7 or 8)||settings.SemiRaidType is 0 or 6&&settings.SemiRaidMode!=0
            ||settings.SemiRaidType==6&&settings.Capacity!=4)
            throw new ProtocolException("Party roster settings are outside the supported native range");
        if(members.Any(m=>m.Slot>=16||m.Actor is 0 or ushort.MaxValue)
            ||members.Select(m=>m.Slot).Distinct().Count()!=members.Count
            ||members.Select(m=>m.Actor).Distinct().Count()!=members.Count
            ||members.All(m=>m.Slot!=leaderSlot))
            throw new ProtocolException("Party roster members must have unique slots and a known leader");
        var writer=new PacketWriter(128+128).U16(1).U16(9999).U16(partyIndex).U8(group).U8(channel)
            .U8(0).U8(0).U8(0).U8(0).U8(settings.KindRaw).U8(settings.TitleStyle);
        if(settings.TitleStyle==0)writer.Block(PartyEncoding.GetBytes(settings.Title));
        writer.U8(0).U8(settings.Capacity).U32(0).U8(settings.Difficulty).U16(0).U8(settings.DetailRaw8)
            .U8(settings.SemiRaidType).U16(settings.SemiRaidMode).U8(0).U8(0).U8(0).U8(0).U32(0).U8(0).U8(0).U8(0).U8(0).U8(0)
            .U8(checked((byte)members.Count));
        foreach(var member in members.OrderBy(m=>m.Slot))writer.U8(member.Slot).U16(member.Actor).Raw(new byte[10]);
        // Extra-member count, reserved byte (kept at the verified S9A1 value),
        // leader slot, flags (semi-raid type/mode repeat at +8/+9) and effect trailer.
        return writer.U8(0).U8(0).U8(leaderSlot).Raw(new byte[5]).U8(settings.SemiRaidType).U16(settings.SemiRaidMode).U32(0).U8(0).Bytes();
    }

    // Party-search directory: one 0/9 snapshot listing every registered party,
    // as the TW reference CGameManager::SendPartyList does. The 100 client reads
    // the second header word as a snapshot marker when it is not 9999: it first
    // hides every cached party (+0x9C=-1), re-indexes the parties in this packet
    // and then refreshes the open party-search windows. An empty snapshot hides
    // all parties. Records are the Roster bodies without their 4-byte header.
    public const ushort DirectorySnapshotWord=1;
    public static byte[] Directory(IReadOnlyList<byte[]> rosters)
    {
        if(rosters.Count>ushort.MaxValue)throw new ProtocolException("Party directory exceeds the native count");
        var writer=new PacketWriter(4+rosters.Sum(r=>Math.Max(0,r.Length-4))).U16((ushort)rosters.Count).U16(DirectorySnapshotWord);
        foreach(var roster in rosters)
        {
            if(roster.Length<=4||roster[0]!=1||roster[1]!=0||roster[2]!=0x0F||roster[3]!=0x27)
                throw new ProtocolException("Party directory entries must be single-record incremental rosters");
            writer.Raw(roster.AsSpan(4));
        }
        return writer.Bytes();
    }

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

    public static byte[] Self(LocalOculusPartySelfView view,string title="")
    {
        if(view is null || view.SelfSlot!=0 || view.SemiRaidType is not (0 or 5 or 6 or 7 or 8))
            throw new ProtocolException("Native N9 requires one known slot0 member and ordinary, Evildom, Oculus, Exile or Black Purgatory type");
        var header=view.HeaderRaw;var detail=view.DetailRaw;var member=view.MemberRaw;var post=view.PostRaw;
        var writer=new PacketWriter(74+128).U16(1).U16(view.HeaderWordRaw).U16(view.PartyIndex)
            .U8(view.ChannelGroup).U8(view.ChannelIndex).U8(header.Raw2).U8(0).U8(header.Raw4).U8(header.Raw5)
            .U8(detail.Raw0).U8(view.TitleStyleRaw);
        if(view.TitleStyleRaw==0)writer.Block(PartyEncoding.GetBytes(title));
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
