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

    // C2S 1/290：U16 目标编号（按名字添加时为 FFFF）、U8 操作(1)、dstr 角色名，
    // 其后只能是原生块补零。成品服抓包 FFFF 01 09000000 "123123123"。
    public static byte[] ReadAddFriend(ReadOnlySpan<byte> body)
    {
        if(body.Length is <8 or >48)throw new ProtocolException("Add-friend request differs from the native selector");
        int length=System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(body[3..]);
        if(length<1||length>30||body.Length<7+length)throw new ProtocolException("Add-friend name length is outside the native range");
        if(body[(7+length)..].IndexOfAnyExcept((byte)0)>=0)
            throw new ProtocolException("Add-friend name tail is not native padding");
        var name=body.Slice(7,length);
        if(name.IndexOf((byte)0)>=0)throw new ProtocolException("Add-friend name contains a NUL byte");
        return name.ToArray();
    }

    // 100 版 C1396：类型 1 在 0x14217EE7E、0x14221DDEF、0x1425A9882 都发 22+40 字节，
    // 其中最后 32 字节是搜索框文本。0x143FB5067 的类型 2 和 0x143FBB197 的短请求只发 22 字节。
    // 角色编号因人而异，不固定成抓包里的 1。类型 2 是 N9 后的自动追发，不能再推一次 N9；
    // 推荐队伍追发的相同类型 1 由城镇世界按当前连接最近一次查询合并。
    public static bool ReadPartySearch(ReadOnlySpan<byte> body)=>ReadPartySearch(body,out _);
    public static bool ReadPartySearch(ReadOnlySpan<byte> body,out string keyword)
    {
        keyword="";
        if(body.Length<22)throw new ProtocolException("Incomplete party search");
        int size=body[2]==1?62:22;
        if(body.Length<size||body.Length>size+2||body[size..].IndexOfAnyExcept((byte)0)>=0)
            throw new ProtocolException("Invalid party-search tail");
        if(size==22)return false;
        var field=body.Slice(30,32);
        int end=field.IndexOf((byte)0);
        if(end<0||!LocalPartyPackets.TryReadTitle(field[..end],out keyword))
            throw new ProtocolException("Invalid party-search keyword");
        keyword=keyword.Trim();
        return true;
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
