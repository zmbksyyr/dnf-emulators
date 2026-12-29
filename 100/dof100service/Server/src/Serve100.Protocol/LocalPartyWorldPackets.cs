using System.Buffers.Binary;

namespace Serve100.Protocol;

/// <summary>
/// 100CN town/party wire grammar shared by the world mirror and the party owner.
/// Values follow the native 37.9.13 readers; callers keep channel/group/actor
/// numbers from the real connection and character, never invented identities.
/// </summary>
public static class LocalPartyWorldPackets
{
    public const ushort InviteRequestOpcode=10, InviteAnswerOpcode=11, KickOpcode=14,
        LeaderOpcode=121, VitalsRequestOpcode=166, ChatOpcode=17, PathReportOpcode=2, ReserveLeaveOpcode=683;
    public const ushort InviteNoticeOpcode=7, DeclineNoticeOpcode=8, RosterOpcode=9,
        KickNoticeOpcode=10, EndpointOpcode=11, ChatNoticeOpcode=12, LeaderNoticeOpcode=26,
        VitalsNoticeOpcode=153, ActorRemoveOpcode=6, PositionNoticeOpcode=22,
        AreaNoticeOpcode=23, TownNoticeOpcode=24, UserStateOpcode=3;
    // 0/3 writes the actor's user state (native +32). State 0 is town; 1-3 or
    // 7+ removes the actor's scene entity, so a loaded player freezes if it
    // receives a nonzero self state. The native other-player menu stays closed
    // while the requester's state is 4, so town entry resets it to 0.
    public const byte TownState=0;

    public sealed record PeerRequest(ushort Target,byte Mode,uint Value0,ushort Value1,uint Value2);
    public sealed record PeerAnswer(ushort Source,byte Mode,bool Refused);
    public sealed record PathReport(byte Nat,ushort Port,uint Mtu,string Key);

    // C2S 1/10: mode0/10/12/15 carry 13 bytes, mode1/2/4/13 carry 11, the rest 7.
    // Trailing block padding is not part of the logical body.
    public static PeerRequest ReadPeerRequest(ReadOnlySpan<byte> body)
    {
        if(body.Length<7||body.Length>13)
            throw new ProtocolException("Peer request body length is outside the native range");
        byte mode=body[2];
        int logical=mode is 0 or 10 or 12 or 15?13:mode is 1 or 2 or 4 or 13?11:7;
        if(body.Length<logical||body[logical..].IndexOfAnyExcept((byte)0)>=0)
            throw new ProtocolException("Peer request tail differs from the native zero padding");
        return new(BinaryPrimitives.ReadUInt16LittleEndian(body),mode,
            BinaryPrimitives.ReadUInt32LittleEndian(body[3..]),
            logical==13?BinaryPrimitives.ReadUInt16LittleEndian(body[7..]):(ushort)0,
            logical==13?BinaryPrimitives.ReadUInt32LittleEndian(body[9..]):
            logical==11?BinaryPrimitives.ReadUInt32LittleEndian(body[7..]):0);
    }

    // C2S 1/11: target actor at 0, mode at 2. Refusal is 0x85 at 7 (9 bytes);
    // acceptance leaves every byte from 7 on zero (7+ bytes).
    public static PeerAnswer ReadPeerAnswer(ReadOnlySpan<byte> body)
    {
        if(body.Length is <7 or >9)throw new ProtocolException("Peer answer body length is outside the native range");
        byte mode=body[2];
        // C2S 1/11 carries a U32 choice at offset 3: 0 accepts, nonzero refuses.
        // Legacy/shape variant additionally carries 0x0085 at offset 7.
        uint choice=BinaryPrimitives.ReadUInt32LittleEndian(body[3..]);
        bool marker=body.Length==9&&BinaryPrimitives.ReadUInt16LittleEndian(body[7..])==0x85;
        // 非零 choice 同样不能把损坏的组队尾部当作拒绝而消费未决邀请。
        if(!marker&&(mode is 0 or 2||choice==0)&&body[7..].IndexOfAnyExcept((byte)0)>=0)
            throw new ProtocolException("Peer answer tail is neither acceptance nor the native refusal");
        return new(BinaryPrimitives.ReadUInt16LittleEndian(body),mode,choice!=0||marker);
    }

    // ACK11 成功体 `01 + U16 actor + 00`（同 115cn）。37.9.13 消费者 033DC6C0 在 body[3]==1 时
    // 进入交易管理器（03B57010/03B570B0）并打开交易窗口——那是交易应答，不是组队应答；
    // 组队接受必须保持 body[3]!=1，否则组队成功瞬间弹出交易界面、商城提示"交易阶段"。
    public static byte[] AnswerAccepted(ushort source,byte mode)
    {
        _=mode;
        byte[] body=new byte[4];body[0]=1;
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1),source);
        return body;
    }
    // 0344C1E0/N7 reads only the common header for type 2. S11 reads the source
    // and type before the trade-only branch at 033DC73F.
    public static byte[] DuelInvitation(ushort source)=>new PacketWriter(7).U16(source).U8(2).U32(0).Bytes();
    public static byte[] DuelInvitationAnswered(ushort source)=>new PacketWriter(4).U8(1).U16(source).U8(2).Bytes();

    public static byte[] AnswerRejected(byte mode)=>[0,19,0,mode];
    public static byte[] CommandRejected()=>[0,19,0];
    // REPLY 10/11 失败体 `00 + U16 错误 + U8 请求种类`（37.9.13 ACK10 消费者 033D8000 由分派读 U16 错误、
    // 再读 1 字节种类；台服 PEER_ERR3 为 U8 错误）。种类决定提示文案：0 组队、1 交易……
    // 写错种类会把交易失败提示成“对方无法加入队伍”。
    public static byte[] PeerRejected(ushort error,byte kind)=>[0,(byte)error,(byte)(error>>8),kind];
    public static byte[] CommandAccepted()=>[1];

    // 0x144CEC4B5 / 0x144CEC59E 发单字节开关，0x143398C50 按开关和角色编号更新队伍。
    public static bool ReadReserveLeave(ReadOnlySpan<byte> body)=>body switch
    {
        [0]=>false,[1]=>true,_=>throw new ProtocolException("Invalid party reservation flag")
    };
    public static byte[] ReserveLeaveAck(bool enabled,ushort actor)
        =>new PacketWriter(4).U8(1).U8(enabled?(byte)1:(byte)0).U16(actor).Bytes();

    // 0/7 mode0 party invitation: actor, mode, context, fatigue, stamina%,
    // level, tail. The 37.9.13 reader maps +9 to both HP and stamina percent
    // and +11 to the actor level; +7 is shown as fatigue.
    public static byte[] Invite(ushort sourceActor,uint context,ushort fatigue,ushort stamina,ushort level,uint tail)
    {
        byte[] body=new byte[17];
        BinaryPrimitives.WriteUInt16LittleEndian(body,sourceActor);
        body[2]=0;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(3),context);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(7),fatigue);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(9),stamina);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(11),level);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(13),tail);
        return body;
    }
    // 0/7 mode15：末尾是 N9 中的实际队伍编号，无队伍才发 FFFF。
    public static byte[] MenuNotice(ushort target,uint value0,ushort? partyId)
    {
        byte[] body=new byte[9];
        BinaryPrimitives.WriteUInt16LittleEndian(body,target);
        body[2]=15;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(3),value0);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(7),partyId??ushort.MaxValue);
        return body;
    }
    // 0/3 user state: U8 count, then U16 actor + U8 state per row.
    public static byte[] UserState(ushort actor,byte state)
    {
        byte[] body=new byte[4];body[0]=1;
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1),actor);
        body[3]=state;
        return body;
    }
    public static byte[] Decline(ushort actor)
    {
        byte[] body=new byte[7];BinaryPrimitives.WriteUInt16LittleEndian(body,actor);return body;
    }
    public static byte[] KickNotice(byte slot)=>[slot,0];
    public static byte[] LeaderSlot(byte slot)=>[slot];

    // 0/11 per-pair endpoint table: count + 22 bytes per peer. Port is network
    // order; IPv4 is written twice; NAT flag 1 selects the server relay.
    public static byte[] Endpoints(IReadOnlyList<LocalPartyEndpointRow> rows)
    {
        if(rows.Count is <1 or >3)throw new ProtocolException("Party endpoint table requires one to three peers");
        byte[] body=new byte[1+22*rows.Count];body[0]=checked((byte)rows.Count);
        for(int i=0;i<rows.Count;i++)
        {
            var row=rows[i];int at=1+22*i;
            if(row.Actor is 0 or ushort.MaxValue||row.Port==0||row.RoutingKey==0||row.Mtu is not (512 or 1024 or 1280 or 1472)||row.Percent>100)
                throw new ProtocolException("Party endpoint row is incomplete");
            var address=row.Address.GetAddressBytes();
            if(address.Length!=4||row.Address.Equals(System.Net.IPAddress.Any))
                throw new ProtocolException("Party endpoint needs a concrete IPv4 address");
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(at),row.Actor);
            address.CopyTo(body,at+2);address.CopyTo(body,at+6);
            BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(at+10),row.Port);
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(at+12),row.RoutingKey);
            body[at+16]=1;
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(at+17),row.Mtu);
            body[at+21]=row.Percent;
        }
        return body;
    }

    // 0/153 party vitals: count + actor, percent, secondary, slot, status.
    public static byte[] Vitals(IReadOnlyList<LocalPartyVitalRow> rows)
    {
        if(rows.Count is <1 or >4)throw new ProtocolException("Party vitals require one to four members");
        byte[] body=new byte[1+6*rows.Count];body[0]=checked((byte)rows.Count);
        for(int i=0;i<rows.Count;i++)
        {
            var row=rows[i];int at=1+6*i;
            if(row.Actor is 0 or ushort.MaxValue||row.Slot>3||row.Percent>100||row.Status>1)
                throw new ProtocolException("Party vital row is outside the native range");
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(at),row.Actor);
            body[at+2]=row.Percent;body[at+3]=row.Secondary;body[at+4]=row.Slot;body[at+5]=row.Status;
        }
        return body;
    }

    public const byte ChannelChatMode=5,PartyAlternateMode=9,UpgradeRoomChatMode=53;
    public const ushort LinkedChatNoticeOpcode=356;
    public static bool IsChatMode(byte mode)=>mode is 0 or 2 or 3 or PartyAlternateMode or ChannelChatMode or GuildChatMode or GuildChatLegacyMode or SmallGroupChatMode or UpgradeRoomChatMode;

    // C17/C416: mode U8, target U16, slot U32, dstr text, [item links].
    public static (byte Mode,byte[] Text,uint Room) ReadChat(ReadOnlySpan<byte> body)
    {
        if(body.IsEmpty)throw new ProtocolException("Chat request length is outside the native range");
        byte mode=body[0];
        if(!IsChatMode(mode))throw new ProtocolException("Chat mode is unsupported by the local world");
        if(mode!=UpgradeRoomChatMode)return (mode,ChatText(body).ToArray(),0);
        // 0x1420D42F4：直播聊天带房间号、正文、角色名和一个标记。转发时姓名取自会话。
        var reader=new PacketReader(body[1..]);
        if(reader.U16()!=0)throw new ProtocolException("Invalid upgrade chat target");
        uint room=reader.U32();
        var text=reader.Block(256);
        reader.Block(30);
        reader.U8();
        if(text.IsEmpty||text.Contains((byte)0)||reader.Raw(reader.Remaining).IndexOfAnyExcept((byte)0)>=0)
            throw new ProtocolException("Invalid upgrade chat message");
        return (mode,text.ToArray(),room);
    }
    public static (byte Mode,byte[] Text,byte[] Links) ReadLinkedChat(ReadOnlySpan<byte> body)
    {
        if(body.Length<12||!IsChatMode(body[0])||body[0]==UpgradeRoomChatMode)throw new ProtocolException("Invalid linked chat header");
        int length=BinaryPrimitives.ReadInt32LittleEndian(body[7..]);
        if(length is <1 or >256||11+length>body.Length)throw new ProtocolException("Invalid linked chat text");
        var text=body.Slice(11,length);
        var links=body[(11+length)..];
        if(!LocalMegaphonePackets.LinkedText(text,links))throw new ProtocolException("Invalid linked chat items");
        return (body[0],text.ToArray(),links.ToArray());
    }

    // C17 uses the same slot and length fields for each ordinary horn.
    public static bool IsMegaphoneRequest(ReadOnlySpan<byte> body)
    {
        if(body.IsEmpty||!LocalMegaphonePackets.IsMode(body[0]))return false;
        _=ChatText(body);
        return BinaryPrimitives.ReadUInt32LittleEndian(body[3..])<=short.MaxValue;
    }
    // Native generic A17 failure in 3060 ACTIVE-SCAN, also used by the roster.
    public static byte[] ChatUnavailable()=>[0,1,0,0,0,0,0,0,0,0,0,0,0,0,0,0];

    private static ReadOnlySpan<byte> ChatText(ReadOnlySpan<byte> body)
    {
        if(body.Length<12||body.Length>512)throw new ProtocolException("Chat request length is outside the native range");
        int length=BinaryPrimitives.ReadInt32LittleEndian(body[7..]);
        if(length is <1 or >256||11+length>body.Length)throw new ProtocolException("Chat text length is outside the native range");
        var text=body.Slice(11,length);
        if(text.IndexOf((byte)0)>=0||body[(11+length)..].IndexOfAnyExcept((byte)0)>=0)
            throw new ProtocolException("Chat text or tail contains a non-native byte");
        return text;
    }

    // 公会频道聊天：90CN 轮回实测为 6，旧版为 4（同版客户端两值都按公会频道处理）。
    public const byte GuildChatMode=6, GuildChatLegacyMode=4;
    // 小组聊天：C17 类型 73（发送检查 0x408ec35），回 N1910 定长 313B（0x344dca0）：
    // U32 未用、U16 角色、U16 0、U8 0、U8 大区、名字[30]、称号[17]、正文[256]。
    public const byte SmallGroupChatMode=73;
    public const ushort SmallGroupChatNoticeOpcode=1910;
    public static byte[] SmallGroupMessage(ushort actor,ReadOnlySpan<byte> name,ReadOnlySpan<byte> text)
    {
        var body=new byte[313];
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),actor);
        body[9]=LocalGuildPackets.MemberRegion;
        name.CopyTo(body.AsSpan(10,29));
        text[..Math.Min(text.Length,255)].CopyTo(body.AsSpan(57));
        return body;
    }
    // 本人回显的第二个字符串为空。转发给其他玩家仍需要发送者姓名。
    public static byte[] ChatEcho(byte mode,ushort actor,byte group,ReadOnlySpan<byte> text,ReadOnlySpan<byte> links=default)
    {
        if(mode is not (2 or 3 or PartyAlternateMode)||actor is 0 or ushort.MaxValue||text.Length is <1 or >256)
            throw new ProtocolException("Chat echo is outside the native range");
        return new PacketWriter().U8(mode).U16(actor).U8(group).Block(text).Raw(links).U32(0).Bytes();
    }
    // N12 0x143449060 / N356 0x14406BF30: mode, actor, group, text, [links], name.
    public static byte[] Chat(byte mode,ushort actor,byte group,ReadOnlySpan<byte> text,ReadOnlySpan<byte> name,ReadOnlySpan<byte> links=default)
    {
        if(!IsChatMode(mode)||actor is 0 or ushort.MaxValue||text.Length is <1 or >256||name.Length is <1 or >30)
            throw new ProtocolException("Chat notice is outside the native range");
        return new PacketWriter().U8(mode).U16(actor).U8(group).Block(text).Raw(links).Block(name).Bytes();
    }

    // C2S 1/2 path report: 32 bytes, NAT type, two IPv4 fields, BE port at 9,
    // MTU at 11, 12-byte key string at 19, zero at 31.
    public static PathReport ReadPathReport(ReadOnlySpan<byte> body)
    {
        if(body.Length!=32||body[31]!=0)throw new ProtocolException("Path report must be the native 32-byte body");
        uint mtu=BinaryPrimitives.ReadUInt32LittleEndian(body[11..]);
        if(mtu is not (512 or 1024 or 1280 or 1472))throw new ProtocolException("Path report MTU is unsupported");
        int length=BinaryPrimitives.ReadInt32LittleEndian(body[15..]);
        if(length is <0 or >12||19+length>31)throw new ProtocolException("Path report key length is outside the native range");
        if(body[(19+length)..31].IndexOfAnyExcept((byte)0)>=0||body.Slice(19,length).IndexOf((byte)0)>=0)
            throw new ProtocolException("Path report key bytes or tail are not native");
        return new(body[0],BinaryPrimitives.ReadUInt16BigEndian(body[9..]),mtu,
            System.Text.Encoding.ASCII.GetString(body.Slice(19,length)));
    }
    public static byte[] PathReportAccepted()
    {
        byte[] body=new byte[16];body[0]=1;return body;
    }

    // C2S 1/14 kick and 1/121 leader transfer carry a slot byte; padded bytes
    // must be zero. The client sends one byte on the wire; block padding is cut
    // by the native probe.
    public static byte ReadSlot(ReadOnlySpan<byte> body)
    {
        if(body.Length is <1 or >4||body[0]>=4||body[1..].IndexOfAnyExcept((byte)0)>=0)
            throw new ProtocolException("Party slot command requires one slot below four and zero padding");
        return body[0];
    }
    public static void ReadEmpty(ReadOnlySpan<byte> body)
    {
        if(body.Length>3||body.IndexOfAnyExcept((byte)0)>=0)
            throw new ProtocolException("Party refresh requires an empty body");
    }
}

public sealed record LocalPartyEndpointRow(ushort Actor,System.Net.IPAddress Address,ushort Port,uint RoutingKey,uint Mtu,byte Percent);
public sealed record LocalPartyVitalRow(ushort Actor,byte Percent,byte Secondary,byte Slot,byte Status);
