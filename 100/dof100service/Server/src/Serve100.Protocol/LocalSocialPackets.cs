namespace Serve100.Protocol;

/// <summary>
/// Native social/guild window wire grammar. The finished server only answers the
/// guild-window requests; social-open, add-friend and party-search are accepted
/// without a server reply and must not receive invented acknowledgements.
/// </summary>
public static class LocalSocialPackets
{
    public const ushort SocialOpenOpcode=1676,AddFriendOpcode=290,PartySearchOpcode=1396,
        GuildBoardRequestOpcode=1445,GuildBoardDetailOpcode=1446,GuildBoardLegacyOpcode=365,
        GuildBoardNoticeOpcode=308;
    public const int GuildBodyBytes=16;

    public static void ReadSocialOpen(ReadOnlySpan<byte> body)
    {
        if(!body.IsEmpty)throw new ProtocolException("Social window request must be empty");
    }

    // C2S 1/290: response selector FF FF, mode 01, name length, three zero bytes,
    // then the ASCII/GBK character name. Length is bounded by the native 16B form.
    public static byte[] ReadAddFriend(ReadOnlySpan<byte> body)
    {
        if(body.Length is <8 or >48||body[0]!=0xFF||body[1]!=0xFF||body[2]!=1
            ||body[4]!=0||body[5]!=0||body[6]!=0)
            throw new ProtocolException("Add-friend request differs from the native selector");
        int length=body[3];
        if(length<1||length>40||body.Length<7+length)throw new ProtocolException("Add-friend name length is outside the native range");
        if(body[(7+length)..].IndexOfAnyExcept((byte)0)>=0)
            throw new ProtocolException("Add-friend name tail is not native padding");
        var name=body.Slice(7,length);
        if(name.IndexOf((byte)0)>=0)throw new ProtocolException("Add-friend name contains a NUL byte");
        return name.ToArray();
    }

    // C2S 1/1396: the native party-search request is a fixed 64-byte query body.
    // The finished server records it without any S2C response; the local server
    // keeps the same silence.
    public static void ReadPartySearch(ReadOnlySpan<byte> body)
    {
        // Native padding is trimmed by TcpServer to the first candidate length;
        // the observed 64-byte query carries non-zero content through byte 29.
        if(body.Length is <30 or >64||body[0]!=1||body[2]!=1)
            throw new ProtocolException("Party-search request differs from the native query");
    }

    // C2S 1/1445: fixed 16-byte guild-board query. Only the leading selector byte
    // is known to vary; the remaining bytes stay zero in the observed forms.
    public static void ReadGuildBoardRequest(ReadOnlySpan<byte> body)
    {
        // The client pads the 16-byte capture form to its block size. Depending
        // on the cipher slot, TcpServer presents a shorter prefix that ends in
        // zero padding; only the leading selector byte is non-zero in the form.
        if(body.Length is <1 or >GuildBodyBytes||body[1..].IndexOfAnyExcept((byte)0)>=0)
            throw new ProtocolException("Guild-board request differs from the native form");
    }

    public static void ReadGuildBoardDetail(ReadOnlySpan<byte> body)
    {
        if(!body.IsEmpty)throw new ProtocolException("Guild-board detail request must be empty");
    }

    public static void ReadGuildBoardLegacy(ReadOnlySpan<byte> body)
    {
        if(!body.IsEmpty)throw new ProtocolException("Guild-board legacy request must be empty");
    }

    // The finished server answers 1/1445 and 1/1446 with 01 followed by fifteen
    // zero bytes, then pushes the empty 0/308 board status for 1/365.
    public static byte[] GuildAccepted()
    {
        byte[] body=new byte[GuildBodyBytes];body[0]=1;return body;
    }
    public static byte[] EmptyGuildBoard()
    {
        return new byte[GuildBodyBytes];
    }
}
