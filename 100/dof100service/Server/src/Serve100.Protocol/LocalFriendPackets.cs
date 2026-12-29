using System.Buffers.Binary;

namespace Serve100.Protocol;

/// <summary>
/// 37.9.13 国服 100 客户端的好友与悄悄话线格式。全部字段以客户端读包函数为准
/// （映像 dnf-37913.img，基址 0x140000000，下列地址均为 RVA；读包原语
/// U8=0x5097F00、U16=0x5098BF0、U32=0x5098090、dstr=0x4FD2A50）：
/// <list type="bullet">
/// <item>0/273 处理器 0x34344E0：U32 子类型 0~4 → 0 整表替换(0x4023000，静默)、1 追加行(0x4021060，
/// 每行提示“已添加”)、2 删除(0x4021950，每行提示“已删除”)。</item>
/// <item>好友行读取 0x40244E0：U8 区(≥0xFA 拒收)、U16 频道(0=离线)、dstr 名字、U8 等级、U32 职业、
/// U8 转职、U8 隐藏标记(+0x3A，非 0 时好友窗口不列出)、U32、U8、U8、U32。</item>
/// <item>0/274 处理器 0x341D2F0：U16 频道、U8 区、dstr 名字、U8、U8、U32；频道 0 提示退出游戏，否则提示进入频道。</item>
/// <item>0/65 处理器 0x3420510：U8 模式、U8 状态、(模式 6 时再读 2×U8)、dstr 名字、U8 标记、dstr 正文、
/// dstr 附加(恒读)、(模式 0x26 时再读 dstr)。模式 1(悄悄话)状态 0 显示正文，0x15 与其余非零值提示
/// 字符串 0x148(带名字)，0x4D 黑名单，0x36/0x5A 其它提示。</item>
/// <item>ACK290 0x33B5FC0 / ACK291 0x33C19A0：成功分支不读体；失败体 00 + U16 错误码，
/// ACK290 错误 4=好友已满(0x327)、7、0x15(0xADA5)；ACK291 仅 0x15 有提示。</item>
/// </list>
/// </summary>
public static class LocalFriendPackets
{
    public const ushort FriendListOpcode=273,FriendPresenceOpcode=274,WhisperNoticeOpcode=65,DeleteFriendOpcode=291;
    public const ushort FollowChannelOpcode=798;
    public const byte WhisperMode=1,WhisperSentMode=7,ConversationMode=38;
    public const ushort LinkedWhisperNoticeOpcode=357;
    public const byte WhisperOffline=0x15,WhisperBlocked=0x4D;
    public const byte FriendErrorFull=4,FriendErrorNotFound=0x15;
    public const int NameMaximumBytes=30;

    public sealed record FriendRow(byte Region,ushort Channel,byte[] Name,byte Level,uint Job,byte GrowType);
    public sealed record WhisperRequest(ushort TargetId,byte[] Text,byte[] TargetName,byte Mode=WhisperMode,byte Region=0)
    {
        public byte[] Links {get;init;}=[];
        public bool Conversation=>Mode is ConversationMode or 42;
    }
    public static bool IsWhisperMode(byte mode)=>mode is WhisperMode or ConversationMode or 42 or 43 or 68 or 70;

    private static PacketWriter Row(PacketWriter writer,FriendRow row)
    {
        if(row.Region>=0xFA||row.Name.Length is <1 or >NameMaximumBytes)throw new ProtocolException("Friend row is outside the native range");
        return writer.U8(row.Region).U16(row.Channel).Block(row.Name).U8(row.Level).U32(row.Job).U8(row.GrowType)
            .U8(0).U32(0).U8(0).U8(0).U32(0);
    }

    /// <summary>0/273 子类型 0：整表替换，客户端不弹提示。</summary>
    public static byte[] FriendList(IReadOnlyList<FriendRow> rows)
    {
        var writer=new PacketWriter().U32(0).U32((uint)rows.Count);
        foreach(var row in rows)Row(writer,row);
        return writer.Bytes();
    }

    /// <summary>0/273 子类型 1：追加一行，客户端提示“已被添加到好友名单”。</summary>
    public static byte[] FriendAdded(FriendRow row)=>Row(new PacketWriter().U32(1).U32(1),row).Bytes();

    /// <summary>0/273 子类型 2：按区+名字删除，客户端提示“已从好友名单删除”。</summary>
    public static byte[] FriendDeleted(byte region,ReadOnlySpan<byte> name)
    {
        if(name.Length is <1 or >NameMaximumBytes)throw new ProtocolException("Friend name is outside the native range");
        return new PacketWriter().U32(2).U32(1).U8(region).Block(name).Bytes();
    }

    /// <summary>0/274 好友上线/换频道(channel≠0)或下线(channel=0)。</summary>
    public static byte[] FriendPresence(ushort channel,byte region,ReadOnlySpan<byte> name)
    {
        if(name.Length is <1 or >NameMaximumBytes)throw new ProtocolException("Friend name is outside the native range");
        return new PacketWriter().U16(channel).U8(region).Block(name).U8(0).U8(0).U32(0).Bytes();
    }

    /// <summary>N65 对话窗在末尾另读对方名。N357 (0x14406C260) 的物品链接在正文之后，无对方名字段。</summary>
    public static byte[] Whisper(byte mode,byte status,ReadOnlySpan<byte> name,byte flag,ReadOnlySpan<byte> text,
        ReadOnlySpan<byte> peer=default,ReadOnlySpan<byte> links=default)
    {
        if(mode==6||name.Length is <1 or >NameMaximumBytes||text.Length>256||peer.Length>NameMaximumBytes)
            throw new ProtocolException("Whisper fields exceed the native range");
        var writer=new PacketWriter().U8(mode).U8(status).Block(name).U8(flag).Block(text).Raw(links).U32(0);
        if(mode==ConversationMode&&links.IsEmpty)writer.Block(peer.IsEmpty?name:peer);
        return writer.Bytes();
    }

    /// <summary>ACK 失败体：00 + U16 错误码。</summary>
    public static byte[] Failure(ushort error)=>[0,(byte)error,(byte)(error>>8)];

    // 频道跟随只查询目标的真实频道。前面的区来自菜单，末尾两字节来自目标的频道目录。
    public static (byte Region,byte[] Name) ReadFollowChannel(ReadOnlySpan<byte> body)
    {
        if(!TryBlock(body,1,NameMaximumBytes,out var name,out int end)||name.Length==0||end!=body.Length||body[0]>=250)
            throw new ProtocolException("Invalid channel follow target");
        return (body[0],name);
    }

    public static byte[] ChannelFound(byte region,ReadOnlySpan<byte> name,byte group,byte channel)
        =>new PacketWriter().U8(1).U8(region).Block(name).U8(group).U8(channel).Bytes();

    private static bool TryBlock(ReadOnlySpan<byte> body,int offset,int maximum,out byte[] value,out int next)
    {
        value=[];next=offset;
        if(offset<0||offset+4>body.Length)return false;
        int length=BinaryPrimitives.ReadInt32LittleEndian(body[offset..]);
        if(length<0||length>maximum||offset+4+length>body.Length)return false;
        var slice=body.Slice(offset+4,length);
        if(slice.IndexOf((byte)0)>=0)return false;
        value=slice.ToArray();next=offset+4+length;return true;
    }

    /// <summary>
    /// C17/C416 (0x14408F6A1、0x144C05C01)：U8 模式、U16 目标、U32、dstr 正文、dstr 目标名、
    /// U8 区。C416 再写 U8 数量及每件 206 字节的物品信息。
    /// </summary>
    public static WhisperRequest ReadWhisper(ReadOnlySpan<byte> body,bool linked=false)
    {
        if(body.Length<16||!IsWhisperMode(body[0]))throw new ProtocolException("Whisper request is outside the native range");
        if(!TryBlock(body,7,256,out var text,out int next)||text.Length==0)throw new ProtocolException("Whisper text is outside the native range");
        if(!TryBlock(body,next,NameMaximumBytes,out var name,out next)||name.Length==0)throw new ProtocolException("Whisper target name is outside the native range");
        byte region=next<body.Length?body[next++]:(byte)0;
        var tail=body[next..];
        if(linked?!LocalMegaphonePackets.LinkedText(text,tail):tail.Length>15||tail.IndexOfAnyExcept((byte)0)>=0)
            throw new ProtocolException("Whisper request tail is invalid");
        return new(BinaryPrimitives.ReadUInt16LittleEndian(body[1..]),text,name,body[0],region){Links=linked?tail.ToArray():[]};
    }

    /// <summary>
    /// C2S 1/291 删除好友：U8 操作 + dstr 名字（90CN 同号请求）；兼容与 1/290 相同的 U16+U8+dstr 形式。
    /// </summary>
    public static byte[] ReadDeleteFriend(ReadOnlySpan<byte> body)
    {
        foreach(int offset in new[]{1,3})
            if(TryBlock(body,offset,NameMaximumBytes,out var name,out int next)&&name.Length>0&&body[next..].IndexOfAnyExcept((byte)0)<0)
                return name;
        throw new ProtocolException("Delete-friend request differs from the native form");
    }
}
