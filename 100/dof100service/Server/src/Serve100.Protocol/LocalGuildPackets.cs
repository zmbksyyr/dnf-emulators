using System.Text;

namespace Serve100.Protocol;

/// <summary>
/// 37.9.13 国服 100 客户端公会协议（原生加密客户端，映像基址 0x140000000，RVA=文件偏移）。
/// 字段宽度以客户端发包点（0x4FCEB70 起包、0x4FD0F00 写U8、0x4FD0F40 写U32、0x4FD1260 写STR）
/// 与读包点（0x5097F00 读N字节、0x5098BF0 读U16、0x5098090 读U32、0x4FD2A50 读STR）为准；
/// 详见 Docs/Protocols/Guild.md。STR 均为 U32 长度 + GBK(54936) 字节，不含结尾 0。
/// class1 回包第一字节为通用结果：成功 01+正文，失败 00+U16 错误码。
/// </summary>
public static class LocalGuildPackets
{
    // C2S class1
    public const ushort MemberListOpcode=67, CreateCommitOpcode=68, GradeOpcode=126, MemberListNextOpcode=139,
        MemberListAllOpcode=140, MemberListAllNextOpcode=141, InviteOpcode=151, InviteReplyOpcode=152,
        LeaveOpcode=153, NoticeOpcode=154, DelegateOpcode=155, NameCheckOpcode=156, DisbandOpcode=303,
        JoinCheckOpcode=347, ApplyOpcode=348, CancelApplyOpcode=349, ApproveOpcode=350, DenyOpcode=351,
        ApplyListOpcode=352, JoinInfoOpcode=365, PromotionCheckOpcode=731, CreatePermitOpcode=733,
        CreatePermitReplyOpcode=734, CreateCancelOpcode=735, MyCharactersOpcode=736, DetailOpcode=737,
        BoardOpcode=1445, AccountIndexOpcode=1446;
    // S2C：class1 75 = 公会邀请推送（ACK75 消费者 0x33A6CC0 打开窗口 0x52A）
    public const ushort InvitePushOpcode=75;
    // S2C class0
    public const ushort ManagementNoticeOpcode=70, GradeNoticeOpcode=127, MessageNoticeOpcode=141,
        ActorGuildNoticeOpcode=283, MembershipNoticeOpcode=308, CreateInviteNoticeOpcode=672,
        CreateAuthNoticeOpcode=673, CreateCancelNoticeOpcode=674;

    public static readonly ushort[] RequestOpcodes=[MemberListOpcode,CreateCommitOpcode,GradeOpcode,MemberListNextOpcode,
        MemberListAllOpcode,MemberListAllNextOpcode,InviteOpcode,InviteReplyOpcode,LeaveOpcode,NoticeOpcode,DelegateOpcode,
        NameCheckOpcode,DisbandOpcode,JoinCheckOpcode,ApplyOpcode,CancelApplyOpcode,ApproveOpcode,DenyOpcode,ApplyListOpcode,
        JoinInfoOpcode,PromotionCheckOpcode,CreatePermitOpcode,CreatePermitReplyOpcode,CreateCancelOpcode,MyCharactersOpcode,
        DetailOpcode,BoardOpcode,AccountIndexOpcode];

    public const ushort ErrorGeneric=34, ErrorAlreadyMember=33, ErrorGold=31, ErrorState=104, ErrorInvalidName=106,
        ErrorDuplicateName=107, ErrorPromoterMissing=108;
    public const byte OfflineChannel=0xFF, MemberRegion=1;

    private static readonly Encoding NameEncoding=CreateEncoding();
    private static Encoding CreateEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(54936,EncoderFallback.ReplacementFallback,DecoderFallback.ReplacementFallback);
    }
    public static byte[] Encode(string text)=>NameEncoding.GetBytes(text??"");
    public static string Decode(ReadOnlySpan<byte> bytes)=>NameEncoding.GetString(bytes).TrimEnd('\0').Trim();

    // ---------- C2S 解析（尾部 0 填充一律容忍；字段不齐时抛出，供长度探测选正确长度） ----------
    public sealed record Request(ushort Opcode,byte Byte0,uint Value,string Text,string Text2,byte Byte1);

    public static Request Read(ushort opcode,ReadOnlySpan<byte> body)
    {
        var r=new PacketReader(body);
        switch(opcode)
        {
            // 空正文（客户端补块后可能带若干 0）
            case MemberListNextOpcode: case MemberListAllNextOpcode: case ApplyListOpcode: case CreateCancelOpcode:
                RequireZeroTail(body,0);
                return new(opcode,0,0,"","",0);
            case MemberListOpcode: case DisbandOpcode:
            case JoinInfoOpcode: case MyCharactersOpcode: case AccountIndexOpcode:
            case JoinCheckOpcode:
                return new(opcode,0,0,"","",0);
            case MemberListAllOpcode: // 0x3FC900D：U32
                RequireZeroTail(body,4);
                return new(opcode,0,r.U32(),"","",0);
            case CreateCommitOpcode: // 0x4B9405F：U32 1
                return new(opcode,0,r.U32(),"","",0);
            case NameCheckOpcode: case PromotionCheckOpcode: case NoticeOpcode: // 单个 STR
                return new(opcode,0,0,Str(ref r,256),"",0);
            case InviteOpcode: case LeaveOpcode: case DelegateOpcode: // U8 region + STR name
            {byte region=r.U8();return new(opcode,region,0,Str(ref r,64),"",0);}
            case GradeOpcode: // 0x3FCA4FF：U8 region + STR name + U8 grade
            {byte region=r.U8();string name=Str(ref r,64);return new(opcode,region,0,name,"",r.U8());}
            case CreatePermitOpcode: // 0x4B94E77：U8 channel + STR 发起人角色名
            {byte channel=r.U8();return new(opcode,channel,0,Str(ref r,64),"",0);}
            case CreatePermitReplyOpcode: case InviteReplyOpcode: // U8 同意(1)/拒绝(0)
                return new(opcode,r.U8(),0,"","",0);
            case ApplyOpcode: // 0xE147AD：STR 公会名 + STR 申请留言
            {string guild=Str(ref r,64);return new(opcode,0,0,guild,Str(ref r,512),0);}
            case CancelApplyOpcode: // 0xDDB55A：U32 公会ID
                return new(opcode,0,r.U32(),"","",0);
            case ApproveOpcode: // 0x4BEEF47：U32 角色ID + U8 region
            {RequireZeroTail(body,5);uint id=r.U32();return new(opcode,r.U8(),id,"","",0);}
            case DenyOpcode: // 0x4BEEDD8：U32 角色ID + U32 region
            {
                RequireZeroTail(body,8);
                uint id=r.U32(),region=r.U32();
                if(region>byte.MaxValue)throw new ProtocolException("Guild applicant region does not fit the roster key");
                return new(opcode,(byte)region,id,"","",0);
            }
            case DetailOpcode: // 0x276A7D5：STR 公会名 + U32
            {
                string name=Str(ref r,64);
                RequireZeroTail(body,body.Length-r.Remaining+4);
                return new(opcode,0,r.U32(),name,"",0);
            }
            case BoardOpcode: // 0xDE46F4：U8 mode(2=列表) + U32 页 + U8 分类；其他 mode 为 STR 搜索词
            {
                if(body.Length<5)throw new ProtocolException("Truncated guild board request");
                byte mode=r.U8();
                if(mode==2){RequireZeroTail(body,6);return new(opcode,mode,r.U32(),"","",r.U8());}
                string text=Str(ref r,64);
                RequireZeroTail(body,body.Length-r.Remaining);
                return new(opcode,mode,0,text,"",0);
            }
            default: throw new ProtocolException("Unregistered guild opcode");
        }
    }
    private static void RequireZeroTail(ReadOnlySpan<byte> body,int length)
    {
        if(body.Length<length||body[length..].IndexOfAnyExcept((byte)0)>=0)
            throw new ProtocolException("Guild request fields are truncated or have a nonzero tail");
    }
    private static string Str(ref PacketReader r,int maximum)=>Decode(r.Block(maximum));
    public static bool TryRead(ushort opcode,ReadOnlySpan<byte> body)
    {
        try{Read(opcode,body);return true;}catch(ProtocolException){return false;}
    }

    // ---------- S2C 构造 ----------
    public static byte[] Ok(byte[]? payload=null)
    {
        var w=new PacketWriter(1+(payload?.Length??0)).U8(1);if(payload is not null)w.Raw(payload);return w.Bytes();
    }
    public static byte[] Fail(ushort error)=>new PacketWriter(3).U8(0).U16(error).Bytes();
    private static PacketWriter S(this PacketWriter w,string text,int maxBytes=256)
    {
        var bytes=Encode(text);if(bytes.Length>maxBytes)bytes=bytes[..maxBytes];return w.Block(bytes);
    }

    public sealed record GuildRow(uint Id,string Name,string Master,string Promotion,byte JoinMode,ushort Members,byte Level);
    public sealed record MemberRow(ushort Id,string Name,string Memo,byte Level,byte Job,byte Grow,byte Grade,bool Online,byte Channel,uint OfflineSeconds);
    public sealed record ApplicantRow(ushort Id,string Name,byte Job,byte Grow,byte Level,string Message);

    // ACK1445 消费者 0xDE4B60：U32 总数、U8 页、U8 行数；行 = U32 id、U8 加入方式、U32 倾向掩码、U16 人数、
    // U32（低字节=等级）、STR 名、STR 会长、STR 宣传语、U32、U8、U8。
    public static byte[] BoardList(int total,int page,IReadOnlyList<GuildRow> rows)
    {
        if(page is <0 or >byte.MaxValue||rows.Count>30||total<rows.Count)throw new ProtocolException("Invalid guild board page");
        var w=new PacketWriter(16384).U8(1).U32((uint)total).U8((byte)page).U8((byte)rows.Count);
        foreach(var g in rows)
            RichHead(w,g).S(g.Name,64).S(g.Master,64).S(g.Promotion,256).U32(0).U8(0).U8(0);
        return w.Bytes();
    }
    private static PacketWriter RichHead(PacketWriter w,GuildRow g)=>w.U32(g.Id).U8(g.JoinMode).U32(0).U16(g.Members).U32(g.Level);

    // ACK1446 消费者 0xDDF050：U8 公会行数（行同1445但 STR 后只有 U8,U8），U8 映射数 {U32 公会ID, U8 区域, STR 角色名}
    public static byte[] AccountIndex(IReadOnlyList<GuildRow> guilds,IReadOnlyList<(uint GuildId,string Character)> mappings)
    {
        var w=new PacketWriter(8192).U8(1).U8((byte)Math.Min(guilds.Count,255));
        foreach(var g in guilds.Take(255))RichHead(w,g).S(g.Name,64).S(g.Master,64).S(g.Promotion,256).U8(0).U8(0);
        w.U8((byte)Math.Min(mappings.Count,255));
        foreach(var m in mappings.Take(255))w.U32(m.GuildId).U8(0).S(m.Character,64);
        return w.Bytes();
    }

    // ACK736 消费者 0x33DA390：U8 数量 {STR 角色名, STR 公会名, U8 申请中}
    public static byte[] MyCharacters(IReadOnlyList<(string Character,string Guild,bool Pending)> rows)
    {
        var w=new PacketWriter(4096).U8(1).U8((byte)Math.Min(rows.Count,255));
        foreach(var r in rows.Take(255))w.S(r.Character,64).S(r.Guild,64).U8(r.Pending?(byte)1:(byte)0);
        return w.Bytes();
    }

    // ACK737 消费者 0x33DAA90：U32 id、STR 名、U16 人数、STR 会长、U32 等级、U8 倾向数+字节、STR 宣传语、U8 加入方式、U32 上限、U32、U32
    public static byte[] Detail(GuildRow g,int limit)
        =>new PacketWriter(2048).U8(1).U32(g.Id).S(g.Name,64).U16(g.Members).S(g.Master,64).U32(g.Level).U8(0)
            .S(g.Promotion,256).U8(g.JoinMode).U32((uint)limit).U32(0).U32(0).Bytes();

    // ACK347 消费者 0x33BCF20：STR 名、STR 会长、U32 人数、U32 上限、U8 加入方式
    public static byte[] JoinCheck(GuildRow? g,int limit)
        =>g is null?new PacketWriter(16).U8(1).U32(0).U32(0).U32(0).U32(0).U8(0).Bytes()
            :new PacketWriter(512).U8(1).S(g.Name,64).S(g.Master,64).U32(g.Members).U32((uint)limit).U8(g.JoinMode).Bytes();

    // ACK348 消费者 0x33D74D0：U32 id、STR 名、STR 会长、U32 人数、U8 加入方式
    public static byte[] Applied(GuildRow g)
        =>new PacketWriter(512).U8(1).U32(g.Id).S(g.Name,64).S(g.Master,64).U32(g.Members).U8(g.JoinMode).Bytes();

    // ACK350/351：U32 角色ID + U8 region
    public static byte[] Decided(uint character,byte region)=>new PacketWriter(6).U8(1).U32(character).U8(region).Bytes();

    // ACK352 消费者 0x33CB690：U32 数量 {U32 id、STR 名、U8 职业、U8 转职、U8 等级、U8、STR 留言、U32、U8 已读、U8 region}
    public static byte[] ApplyList(IReadOnlyList<ApplicantRow> rows)
    {
        // 数量为 U32，申请数不受在会人数限制。按整帧上限写入，不能截断留言或静默漏行。
        int budget=WireRules.MaximumFrameBytes-WireRules.HeaderSize(TransportKind.Game,PacketDirection.ServerToClient);
        var w=new PacketWriter(budget).U8(1).U32((uint)rows.Count);
        foreach(var a in rows)w.U32(a.Id).S(a.Name,64).U8(a.Job).U8(a.Grow).U8(a.Level).U8(0).S(a.Message,512).U32(0).U8(0).U8(MemberRegion);
        return w.Bytes();
    }

    // ACK153 消费者 0x33DA810：U8 种类(1退出/2开除)、STR 被移除者、U8、STR 公会名
    public static byte[] Left(byte kind,string member,string guild)=>new PacketWriter(256).U8(1).U8(kind).S(member,48).U8(0).S(guild,48).Bytes();

    // ACK126 消费者 0x33DEA00：U8 0、U8 region、STR 名、U8 职位
    public static byte[] GradeChanged(byte region,string name,byte grade)=>new PacketWriter(128).U8(1).U8(0).U8(region).S(name,64).U8(grade).Bytes();

    // ACK67/139/140/141 共用消费者 0x33C9AA0：U32 公会ID（须等于本角色 actor+0x3F0 公会ID）、
    // [67/140] STR 公会名 + U16 人数、U16 行数、行若干、[140/141] 4 字节游标。
    public static byte[] MemberList(ushort opcode,uint guildId,string guildName,IReadOnlyList<MemberRow> rows)
    {
        bool identity=opcode is MemberListOpcode or MemberListAllOpcode;
        bool cursor=opcode is MemberListAllOpcode or MemberListAllNextOpcode;
        var w=new PacketWriter(32768).U8(1).U32(guildId);
        // 读取器 0x4FD2A50 在长度≥缓冲上限时不消费字节，必须严格小于上限（名字 0x1F、备注 0x15）。
        if(identity)w.S(guildName,30).U16((ushort)rows.Count);
        w.U16((ushort)rows.Count);
        foreach(var m in rows)
        {
            byte listable=m.Online?(byte)0:(byte)1;
            // 行：U32 id、STR 名、STR 备注、U16 等级、U8 职业、U8 转职、U8 key1、U8 key2、U8 频道、U8、U8、U8 职位、
            // U32 离线秒、4B 名册键、U8 离线可列、STR、U8 离线可列2、U8 region、U8、U8、U32×3、U8、U8
            w.U32(m.Id).S(m.Name,30).S(m.Memo,20).U16(m.Level).U8(m.Job).U8(m.Grow).U8(MemberRegion).U8(MemberRegion)
                .U8(m.Online?m.Channel:OfflineChannel).U8(0).U8(0).U8(m.Grade).U32(m.Online?0:Math.Max(1u,m.OfflineSeconds))
                .U32(m.Id).U8(listable).Block([]).U8(listable).U8(MemberRegion).U8(0).U8(0).U32(0).U32(0).U32(0).U8(0).U8(0);
        }
        if(cursor)w.U32(0);
        return w.Bytes();
    }

    // class1 75 公会邀请推送：01、U16 邀请人 actor、U32 公会ID、STR 邀请人名（0x33A6CC0）
    public static byte[] InvitePush(ushort inviterActor,uint guildId,string inviter)
        =>new PacketWriter(64).U8(1).U16(inviterActor).U32(guildId).S(inviter,30).Bytes();

    // class0 283（0x3422E20）：U16 actor、U32 公会ID、STR 公会名 —— 写 actor 信息+0x3F0 公会ID
    public static byte[] ActorGuild(ushort actor,uint guildId,string guildName)
        =>new PacketWriter(64).U16(actor).U32(guildId).S(guildName,48).Bytes();

    // class0 308（0x3448130）：U8 有无、U32 id、STR 名、STR 会长、U32、U32 人数、U8 加入方式、STR 宣传语
    public static byte[] Membership(GuildRow? g)
        =>g is null?new byte[16]:new PacketWriter(512).U8(1).U32(g.Id).S(g.Name,64).S(g.Master,64).U32(0).U32(g.Members)
            .U8(g.JoinMode).S(g.Promotion,256).Bytes();

    // class0 127（0x34477E0）：U8 本人职位，非成员 100
    public static byte[] Grade(byte grade)=>[grade];
    // class0 141（0x3447B30）：STR 公告
    public static byte[] Message(string text)=>new PacketWriter(512).S(text,255).Bytes();
    // class0 672（0x344C0C0）：STR 创建人、U8 频道、STR 公会名、STR 宣传语 —— 打开窗口 0x116
    public static byte[] CreateInvite(string creator,byte channel,string guild,string promotion)
        =>new PacketWriter(512).S(creator,30).U8(channel).S(guild,48).S(promotion,256).Bytes();
    // class0 673（0x344BCC0）：U8 1=发起人同意（窗口进入状态1，可发 C68）、0=拒绝、其他=复位
    public static byte[] CreateAuth(byte state)=>[state];

    // class0 70（0x34469A0）公会管理状态。
    public sealed record Management(string Name,ushort Members,ushort Online,string Notice,byte Level,uint Experience,
        string Master,string Promotion,IReadOnlyList<(uint Permissions,string Name)> Grades,int MemberLimit,byte JoinMode);
    public static byte[] ManagementState(Management m)
    {
        var w=new PacketWriter(4096).S(m.Name,48).U8(1).U8(0).U16(m.Members).U8(0).S(m.Notice,255)
            .U8(m.Level).U8(0).U8(0).U32(m.Experience).U32(0).S(m.Master,64).S(m.Master,30).U16(m.Online).S(m.Promotion,255);
        for(int grade=0;grade<6;grade++)
        {
            (uint Permissions,string Name) row=grade<m.Grades.Count?m.Grades[grade]:(0u,"");
            byte[] name=new byte[24];var encoded=Encode(row.Name);encoded.AsSpan(0,Math.Min(encoded.Length,23)).CopyTo(name);
            w.U32(row.Permissions).Raw(name);
        }
        // 福利行：6=人数上限
        w.U8(1).U8(6).U32(0).U8(0).U32((uint)m.MemberLimit);
        // mileage、U8、U32、U8、推荐区域、推荐频道、光环标记、光环框、U16、U8 联盟招募、U8、U32 倾向、U8 加入方式
        w.U32(0).U8(0).U32(0).U8(0).U32(0).U32(0).U32(0).U32(0).U16(0).U8(0).U8(0).U32(0).U8(m.JoinMode);
        // 本版新增尾：U32 时间、U32、U32、8B、U32、U32、U32、U8
        w.U32(0).U32(0).U32(0).Raw(new byte[8]).U32(0).U32(0).U32(0).U8(0);
        return w.Bytes();
    }
}
