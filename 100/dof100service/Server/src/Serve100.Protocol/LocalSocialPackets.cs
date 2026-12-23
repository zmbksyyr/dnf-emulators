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

    // C2S 1/1396：U16 自己的角色编号、U8 类型，后面是查询条件。客户端有三种写法：
    // 类型 1 共 62 字节（02390970），类型 2 共 22 字节（03A8D980），其余类型由 03A92A00 写出。
    // 角色编号因人而异，不能固定成抓包里的 1。返回 true 表示要回队伍目录；类型 2 会在客户端
    // 收到 0/9 之后自动发出，再回目录会来回循环，所以只应答。
    public static bool ReadPartySearch(ReadOnlySpan<byte> body)
    {
        if(body.Length is 0 or >64)throw new ProtocolException("Party-search request differs from the native query");
        return body.Length>2&&body[2]==1;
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
