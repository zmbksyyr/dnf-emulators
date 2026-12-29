using System.Buffers.Binary;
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
        LeaveOpcode=153, NoticeOpcode=154, DelegateOpcode=155, NameCheckOpcode=156, MemoOpcode=224,
        CargoPushOpcode=247, CargoPopOpcode=248, CargoMoveOpcode=249, CargoOpcode=261, DisbandOpcode=303,
        RefreshOpcode=339, JoinCheckOpcode=347, ApplyOpcode=348, CancelApplyOpcode=349, ApproveOpcode=350, DenyOpcode=351,
        ApplyListOpcode=352, JoinInfoOpcode=365, PromotionCheckOpcode=731, RecruitmentOpcode=732, CreatePermitOpcode=733,
        CreatePermitReplyOpcode=734, CreateCancelOpcode=735, MyCharactersOpcode=736, DetailOpcode=737,
        AttendanceOpcode=738, PermissionsOpcode=740, GradeNameOpcode=741, BoardOpcode=1445, AccountIndexOpcode=1446,
        MemberGradesOpcode=1447, HongbaoListOpcode=1294, GuildRankingOpcode=1498, GuildRankingSearchOpcode=1499, HallRefreshOpcode=1761, HallActionOpcode=1762,
        SmallGroupOpcode=1774, SmallGroupInfoOpcode=1775,
        HongbaoHistoryOpcode=1296, HongbaoGiveOpcode=1297, HongbaoTakeOpcode=1298;
    public const ushort CreateOpenOpcode=158,CargoHistoryOpcode=262,CargoUpgradeOpcode=265,PointHistoryOpcode=739,RecommendOpcode=754,RepresentativeOpcode=805;
    // S2C class0
    public const ushort JoinedNoticeOpcode=58, LeftNoticeOpcode=59, ManagementNoticeOpcode=70, CreatedNoticeOpcode=71,
        GradeNoticeOpcode=127, AppointmentNoticeOpcode=140, MessageNoticeOpcode=141,
        InvitePushOpcode=147, InviteResultOpcode=148, MasterNoticeOpcode=149, ResetNoticeOpcode=151, MemoNoticeOpcode=197,
        CargoNoticeOpcode=237, ActorGuildNoticeOpcode=283, MembershipNoticeOpcode=308, CreateInviteNoticeOpcode=672,
        CreateAuthNoticeOpcode=673, CreateCancelNoticeOpcode=674,
        NpcInfoNoticeOpcode=1818, NpcInfoAllNoticeOpcode=1819, BenefitInfoNoticeOpcode=1820, BenefitInfoAllNoticeOpcode=1821, TrainerBuffNoticeOpcode=1822,
        SmallGroupNoticeOpcode=1908, SmallGroupMemberNoticeOpcode=1909, SmallGroupListNoticeOpcode=1912, SmallGroupMembersNoticeOpcode=1914,
        HongbaoCountNoticeOpcode=1256;
    // C1774 的动作，N1908/N1909 沿用同一编号。
    public const uint GroupCreate=1, GroupDisband=2, GroupAppoint=3, GroupRename=4, GroupDescribe=5, GroupProtect=6,
        GroupJoin=7, GroupLeave=8, GroupInvite=9, GroupKick=10, GroupList=11;

    public static readonly ushort[] RequestOpcodes=[MemberListOpcode,CreateCommitOpcode,GradeOpcode,MemberListNextOpcode,
        MemberListAllOpcode,MemberListAllNextOpcode,InviteOpcode,InviteReplyOpcode,LeaveOpcode,NoticeOpcode,DelegateOpcode,
        NameCheckOpcode,MemoOpcode,RepresentativeOpcode,CreateOpenOpcode,CargoHistoryOpcode,CargoUpgradeOpcode,PointHistoryOpcode,RecommendOpcode,CargoPushOpcode,CargoPopOpcode,CargoMoveOpcode,CargoOpcode,DisbandOpcode,JoinCheckOpcode,ApplyOpcode,CancelApplyOpcode,ApproveOpcode,DenyOpcode,ApplyListOpcode,
        JoinInfoOpcode,PromotionCheckOpcode,RecruitmentOpcode,CreatePermitOpcode,CreatePermitReplyOpcode,CreateCancelOpcode,MyCharactersOpcode,
        DetailOpcode,AttendanceOpcode,PermissionsOpcode,GradeNameOpcode,BoardOpcode,AccountIndexOpcode,MemberGradesOpcode,RefreshOpcode,
        HallRefreshOpcode,HallActionOpcode,HongbaoListOpcode,GuildRankingOpcode,GuildRankingSearchOpcode,SmallGroupOpcode,SmallGroupInfoOpcode,
        HongbaoHistoryOpcode,HongbaoGiveOpcode,HongbaoTakeOpcode];

    public const ushort ErrorGeneric=34, ErrorAlreadyMember=33, ErrorGold=31, ErrorState=104, ErrorInvalidName=106,
        ErrorDuplicateName=107, ErrorPromoterMissing=108;
    public const byte OfflineChannel=0xFF;
    /// <summary>成员的大区号。客户端按“大区+名字”把成员行绑定到场景人物（0x3FC97D0→0x3FAE070 比较人物+0x4EC），
    /// 必须与 0/2、0/3 头部的大区一致；对不上时找不到本人，公会窗口左侧资料整块保留占位文字。</summary>
    public static byte MemberRegion=>LocalChannelInformationPackets.ServerGroup;
    // 频道名按“频道目录的 ServerId + 频道号”查找（0xE09B7F→0x2E6ED10），频道都登记在 ServerGroup 下；写成空的 1 号大区会查不到。
    private static byte ChannelNameKey=>LocalChannelInformationPackets.ServerGroup;

    private static readonly Encoding NameEncoding=CreateEncoding();
    private static Encoding CreateEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(54936,EncoderFallback.ReplacementFallback,DecoderFallback.ReplacementFallback);
    }
    public static byte[] Encode(string text)=>NameEncoding.GetBytes(text??"");
    public static string Decode(ReadOnlySpan<byte> bytes)=>NameEncoding.GetString(bytes).TrimEnd('\0').Trim();

    // ---------- C2S 解析（尾部 0 填充一律容忍；字段不齐时抛出，供长度探测选正确长度） ----------
    public sealed record CargoMove(ushort From,uint SourceId,ushort To,uint DestinationId);
    public sealed record Request(ushort Opcode,byte Byte0,uint Value,string Text,string Text2,byte Byte1,uint Tags=0,CargoMove? Move=null,
        uint NpcId=0,uint Arg0=0,uint[]? Args=null,SmallGroupRequest? Group=null,
        ushort BagSlot=0,ushort Cell=0,uint Count=0);
    public sealed record SmallGroupRequest(uint Id,bool Private,string Name,string Text,string Password,ushort Target,uint Action);

    public static Request Read(ushort opcode,ReadOnlySpan<byte> body)
    {
        var r=new PacketReader(body);
        switch(opcode)
        {
            // 空正文（客户端补块后可能带若干 0）
            case CreateOpenOpcode: case CargoHistoryOpcode: case CargoUpgradeOpcode: case PointHistoryOpcode: case RecommendOpcode:
            case MemberListNextOpcode: case MemberListAllNextOpcode: case ApplyListOpcode: case CreateCancelOpcode:
            case RefreshOpcode: case HallRefreshOpcode: case MemberGradesOpcode: case DisbandOpcode: case AttendanceOpcode: case CargoOpcode: case HongbaoListOpcode:
                RequireZeroTail(body,0);
                return new(opcode,0,0,"","",0);
            case CargoPushOpcode:
            {
                RequireZeroTail(body,13);
                byte space=r.U8();ushort slot=r.U16();uint item=r.U32(),count=r.U32();ushort cell=r.U16();
                return new(opcode,space,item,"","",0,BagSlot:slot,Cell:cell,Count:count);
            }
            case CargoPopOpcode:
            {
                RequireZeroTail(body,11);
                ushort cell=r.U16();uint item=r.U32(),count=r.U32();byte space=r.U8();
                return new(opcode,space,item,"","",0,Cell:cell,Count:count);
            }
            case CargoMoveOpcode: // 0x3B48A4E
                RequireZeroTail(body,12);
                return new(opcode,0,0,"","",0,Move:new(r.U16(),r.U32(),r.U16(),r.U32()));
            case HallActionOpcode: // C1762: 13B 客户端上下文 + U32 操作 + U32 设施 + U32 参数，总 69B。
            {
                if(body.Length<25)throw new ProtocolException("Truncated guild hall action");
                r.Raw(13);
                uint action=r.U32(),npcId=r.U32(),arg0=r.U32();
                uint[]? args=null;
                if(action==6)
                {
                    if(body.Length<69)throw new ProtocolException("Truncated guild hall trainer slots");
                    args=new uint[12];
                    for(int i=0;i<12;i++)args[i]=BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(21+i*4,4));
                }
                else if(body[25..].IndexOfAnyExcept((byte)0)>=0)throw new ProtocolException("Unexpected guild hall action tail");
                return new(opcode,0,action,"","",0,NpcId:npcId,Arg0:arg0,Args:args);
            }
            case SmallGroupOpcode: // C1774：定长 118B，前 13B 是客户端未初始化的栈头，动作在最后。
            {
                RequireZeroTail(body,118);
                r.Raw(13);uint id=r.U32();r.U8();
                byte privacy=r.U8();r.Raw(4);
                string name=Fixed(r.Raw(30)),text=Fixed(r.Raw(51)),password=Fixed(r.Raw(5));
                uint target=r.U32();r.U8();
                if(target>ushort.MaxValue)throw new ProtocolException("Guild small group target is not a character ID");
                uint action=r.U32();
                // 公开创建且密码为空时，实机 +0x12 可为 00 或 09，不能将任意非零值认作私密。
                bool secret=action==GroupCreate&&password.Length==0?privacy==1:privacy!=0;
                return new(opcode,0,0,"","",0,Group:new(id,secret,name,text,password,(ushort)target,action));
            }
            case HongbaoGiveOpcode: // C1297 0x1F48450：13B 栈头 + U32 红包道具 + U8 份数
            {
                RequireZeroTail(body,18);
                r.Raw(13);uint item=r.U32();
                return new(opcode,r.U8(),item,"","",0);
            }
            case SmallGroupInfoOpcode: // C1775：13B 栈头 + U32 小组 ID
            case HongbaoHistoryOpcode: case HongbaoTakeOpcode: // C1296 0xE1ABB5、C1298 0xE187A5：13B 栈头 + U32 红包 ID
                RequireZeroTail(body,17);
                r.Raw(13);
                return new(opcode,0,r.U32(),"","",0);
            case GuildRankingOpcode: // C1498：2B 参数（实抓 01 00），回已加入公会的排行摘要。
                RequireZeroTail(body,2);
                return new(opcode,0,r.U16(),"","",0);
            case GuildRankingSearchOpcode: // C1499：U8 查询模式、U8 榜单类别、U16 页码（实抓 01 00 01 00）。
            {
                RequireZeroTail(body,4);
                byte queryMode=r.U8(),category=r.U8();ushort page=r.U16();
                return new(opcode,queryMode,page,"","",category);
            }
            case MemberListOpcode:
            case JoinInfoOpcode: case MyCharactersOpcode: case AccountIndexOpcode:
            case JoinCheckOpcode:
                return new(opcode,0,0,"","",0);
            case MemberListAllOpcode: // 0x3FC900D：U32
                RequireZeroTail(body,4);
                return new(opcode,0,r.U32(),"","",0);
            case CreateCommitOpcode: // 0x4B9405F：U32 1
                RequireZeroTail(body,4);
                return new(opcode,0,r.U32(),"","",0);
            case NameCheckOpcode: case PromotionCheckOpcode: case NoticeOpcode: // 单个 STR
                return new(opcode,0,0,Str(ref r,256),"",0);
            case MemoOpcode:
            {
                string memo=Str(ref r,20);
                RequireZeroTail(body,body.Length-r.Remaining);
                return new(opcode,0,0,memo,"",0);
            }
            case PermissionsOpcode: // 0xE14559
                RequireZeroTail(body,5);
                return new(opcode,r.U8(),r.U32(),"","",0);
            case GradeNameOpcode: // 0x4B90287，N70 每个职位名占固定 24 字节，末字节留作 NUL。
            {
                byte grade=r.U8();
                string name=Str(ref r,23);
                RequireZeroTail(body,body.Length-r.Remaining);
                return new(opcode,grade,0,name,"",0);
            }
            case RecruitmentOpcode:
            {
                if(body.Length<14)throw new ProtocolException("Guild recruitment request is truncated");
                uint mask=r.U32();
                string promotion=Str(ref r,255);
                RequireZeroTail(body,body.Length-r.Remaining+6);
                byte web=r.U8();uint tags=r.U32();byte mode=r.U8();
                return new(opcode,web,mask,promotion,"",mode,tags);
            }
            case RepresentativeOpcode: // 03FCA304，大区与名册中的角色名
            case InviteOpcode: case LeaveOpcode: case DelegateOpcode: // U8 region + STR name
            case CreatePermitOpcode: // 0x4B94E77：U8 channel + STR 发起人角色名
            {
                byte region=r.U8();string name=Str(ref r,64);
                RequireZeroTail(body,body.Length-r.Remaining);
                return new(opcode,region,0,name,"",0);
            }
            case GradeOpcode: // 0x3FCA4FF：U8 region + STR name + U8 grade
            {
                byte region=r.U8();string name=Str(ref r,64);
                RequireZeroTail(body,body.Length-r.Remaining+1);
                return new(opcode,region,0,name,"",r.U8());
            }
            case CreatePermitReplyOpcode: case InviteReplyOpcode: // U8 同意(1)/拒绝(0)
                return new(opcode,r.U8(),0,"","",0);
            case ApplyOpcode: // 0xE147AD：STR 公会名 + STR 申请留言
            {string guild=Str(ref r,64);return new(opcode,0,0,guild,Str(ref r,512),0);}
            case CancelApplyOpcode: // 0xDDB55A：U32 公会ID
                RequireZeroTail(body,4);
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
            case BoardOpcode: // U8 mode(2=列表) + U32 标签掩码 + U8 页；0/1 为公会名/会长名搜索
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
    private static string Fixed(ReadOnlySpan<byte> field)
    {
        int end=field.IndexOf((byte)0);
        return NameEncoding.GetString(end<0?field:field[..end]);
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
    public static byte[] CargoMoved(CargoMove move)=>new PacketWriter(5).U8(1).U16(move.From).U16(move.To).Bytes();

    // C1762 ACK 为通用的 1B 成功标记 + U32 操作 + U32 业务结果；0=成功，选项无效=14，升级中=18，等级门槛=19，资源不足=22。
    public static byte[] HallAction(uint action,uint error=0)=>new PacketWriter(9).U8(1).U32(action).U32(error).Bytes();

    // ACK1774：标记 + U32 动作 + U32 错误。错误 3（敏感词）按首字段区分名称、说明和创建。
    public static byte[] SmallGroupResult(uint action,uint error=0)=>new PacketWriter(9).U8(1).U32(action).U32(error).Bytes();
    public sealed record SmallGroupRow(uint Id,byte Limit,bool Private,string Name,string Text,string Leader,ushort LeaderId);
    private static void GroupRow(PacketWriter w,SmallGroupRow row) // 132B
    {
        w.U32(row.Id).U32(0).U8(0).U8(0).U8(row.Limit).U8(row.Private?(byte)1:(byte)0);
        Fixed(w,row.Name,30);Fixed(w,row.Text,51);Fixed(w,row.Leader,31);
        w.U32(row.LeaderId).U8(MemberRegion).Raw(new byte[3]);
    }
    /// <summary>ACK1775：标记 + 95B，row 为空表示小组已不存在。</summary>
    public static byte[] SmallGroupInfo(SmallGroupRow? row)
    {
        var w=new PacketWriter(96).U8(1);
        if(row is null)return w.U32(1).Raw(new byte[91]).Bytes();
        w.U32(0).U32(row.Id).U8(row.Private?(byte)1:(byte)0);
        Fixed(w,row.Name,30);Fixed(w,row.Text,51);
        return w.U32(row.LeaderId).U8(MemberRegion).Bytes();
    }
    public static byte[] SmallGroup(uint action,SmallGroupRow row)
    {
        var w=new PacketWriter(136).U32(action);GroupRow(w,row);return w.Bytes();
    }
    public static byte[] SmallGroupMember(uint id,ushort character,uint action,string name)
    {
        var w=new PacketWriter(45).U32(id).U16(0).U32(character).U8(MemberRegion).U32(action);Fixed(w,name,30);return w.Bytes();
    }
    // N1912：固定 10 行。
    public static byte[] SmallGroupList(IReadOnlyList<SmallGroupRow> rows)
    {
        var w=new PacketWriter(1320);
        foreach(var row in rows)GroupRow(w,row);
        return w.Raw(new byte[(10-rows.Count)*132]).Bytes();
    }
    // N1914：U32 数量 + 固定 1000 行，每行 12B。
    public static byte[] SmallGroupMembers(IReadOnlyList<(uint Group,ushort Character)> rows)
    {
        var w=new PacketWriter(12004).U32((uint)rows.Count);
        foreach(var row in rows)w.U32(row.Group).U32(row.Character).U8(MemberRegion).Raw(new byte[3]);
        return w.Raw(new byte[(1000-rows.Count)*12]).Bytes();
    }

    /// <summary>六项点数顺序：总人数、周活跃、贡献度、公会地下城、冒险团、决斗等级。</summary>
    public sealed record RankingScores(uint Rank,IReadOnlyList<uint> Scores)
    {
        public float Total=>Scores.Sum(value=>(float)value);
    }
    // C1498 排名页：标记后 116B，客户端 0x33C89A0 整块复制。名次是 I32，点数全是 F32（写成整数会显示 0）。
    // +4 当月、+12 上月（大数字）、+20 上上月，各为“名次+总点数”；+28/+76 当月分项，+52/+96 上月分项（LAST RECORD）。
    public static byte[] GuildRanking(uint guildId,RankingScores current,RankingScores last,uint previousRank)
    {
        var w=new PacketWriter(117).U8(1).U32(guildId).U32(current.Rank).F32(current.Total).U32(last.Rank).F32(last.Total)
            .U32(previousRank).F32(0);
        foreach(var row in new[]{current.Scores,last.Scores})
            w.F32(row[0]).F32(row[1]).F32(row[3]).Raw(new byte[12]); // 其后 3 项界面不显示
        foreach(var row in new[]{current.Scores,last.Scores})
            w.F32(row[4]).F32(row[5]).Raw(new byte[8]).F32(row[2]);
        return w.Bytes();
    }
    // 033DA71F、033DA763 读取 U32 数量与 48B 定长流水。
    public sealed record PointHistoryRow(uint At,string Name,byte Action,int Delta,uint Balance);
    public static byte[] PointHistory(IReadOnlyList<PointHistoryRow> rows)
    {
        if(rows.Count>50)throw new ProtocolException("Guild point history exceeds 50 rows");
        var w=new PacketWriter(5+48*rows.Count).U8(1).U32((uint)rows.Count);
        foreach(var row in rows)
        {
            w.U32(row.At);
            Fixed(w,row.Name,30);
            w.U8(row.Action).U8(0).U32(unchecked((uint)row.Delta)).U32(row.Balance).U32(0);
        }
        return w.Bytes();
    }

    // 033CA7A3 读 U32 行数，033CA819 每次取 57B，033CA980 按 +35 查物品模板。
    public sealed record CargoHistoryRow(string Name,byte Action,uint At,uint Item,uint Count);
    public static byte[] CargoHistory(IReadOnlyList<CargoHistoryRow> rows)
    {
        if(rows.Count>50)throw new ProtocolException("Guild cargo history exceeds 50 rows");
        var w=new PacketWriter(5+57*rows.Count).U8(1).U32((uint)rows.Count);
        foreach(var row in rows)
        {
            Fixed(w,row.Name,30);
            w.U8(row.Action).U32(row.At).U32(row.Item).U32(row.Count).Raw(new byte[14]);
        }
        return w.Bytes();
    }
    // 033DB00B..033DB083 顺序为 U8 数量和每行 U32、两条 STR。
    public static byte[] Recommendations(IReadOnlyList<GuildRow> rows)
    {
        if(rows.Count>10)throw new ProtocolException("Guild recommendation list exceeds 10 rows");
        var w=new PacketWriter(2048).U8(1).U8((byte)rows.Count);
        foreach(var row in rows)w.U32(row.Id).S(row.Name,127).S(row.Master,127);
        return w.Bytes();
    }

    public sealed record RankingRow(uint GuildId,uint Rank,uint Score,string Name,string Master,ushort Members,byte GuildClass);
    private static void Fixed(PacketWriter w,string text,int length)
    {
        byte[] value=new byte[length],raw=NameEncoding.GetBytes(text??"");
        raw.AsSpan(0,Math.Min(raw.Length,length)).CopyTo(value);
        w.Raw(value);
    }
    // C1499 榜单查询：1B queryMode、U16 totalPages、U16 count，随后每行 80B。Score 是 F32（客户端 0xDD8FBF 按浮点取整）；
    // GuildClass 在行尾 +76。
    public static byte[] GuildRankingSearch(byte queryMode,ushort totalPages,IReadOnlyList<RankingRow> rows)
    {
        var w=new PacketWriter(16384).U8(1).U8(queryMode).U16(totalPages).U16(checked((ushort)rows.Count));
        foreach(var row in rows)
        {
            w.U32(row.GuildId).U32(row.Rank).F32(row.Score).U32(1).U32(0);
            Fixed(w,row.Name,23);Fixed(w,row.Master,30);
            w.U8(0).U16(row.Members).U8(row.GuildClass).Raw(new byte[3]);
        }
        return w.Bytes();
    }

    public sealed record HallNpcRow(uint NpcId,byte Level,uint UpgradeEndsAt,uint ContractEndsAt);
    public static byte[] NpcInfo(HallNpcRow row)=>new PacketWriter(16).U32(row.NpcId).U32(row.Level)
        .U32(row.UpgradeEndsAt).U32(row.ContractEndsAt).Bytes();
    public static byte[] NpcInfoAll(IReadOnlyList<HallNpcRow> rows)
    {
        if(rows.Count!=8)throw new ProtocolException("Guild hall requires exactly eight facilities");
        var w=new PacketWriter(128);
        foreach(var row in rows)w.U32(row.NpcId).U32(row.Level).U32(row.UpgradeEndsAt).U32(row.ContractEndsAt);
        return w.Bytes();
    }
    // N1820 单条 12B：U32 benefitId、I16 count/value、U16 0、U32 expireAt。
    public sealed record BenefitRow(uint BenefitId,short CountOrValue,uint ExpireAt);
    public static byte[] BenefitInfo(BenefitRow row)=>new PacketWriter(12).U32(row.BenefitId)
        .U16(unchecked((ushort)row.CountOrValue)).U16(0).U32(row.ExpireAt).Bytes();
    // N1821：前40项公共福利、后50项个人福利，各12B，共1080B，空槽为0。
    public static byte[] BenefitInfoAll(IReadOnlyList<BenefitRow> common,IReadOnlyList<BenefitRow> individual)
    {
        var w=new PacketWriter(1080);
        void Section(IReadOnlyList<BenefitRow> rows,int slots)
        {
            int written=0;
            for(int i=0;i<rows.Count&&written<slots;i++)
            {
                if(rows[i].BenefitId==0)continue;
                w.U32(rows[i].BenefitId).U16(unchecked((ushort)rows[i].CountOrValue)).U16(0).U32(rows[i].ExpireAt);
                written++;
            }
            while(written++<slots)w.U32(0).U16(0).U16(0).U32(0);
        }
        Section(common,40);Section(individual,50);
        return w.Bytes();
    }
    public static byte[] EmptyBenefitInfoAll()=>BenefitInfoAll([],[]);
    public static byte[] TrainerBuffInfo(ReadOnlySpan<byte> states)
    {
        if(states.Length!=16)throw new ProtocolException("Trainer buff state snapshot must be 16 bytes");
        return states.ToArray();
    }
    public static byte[] EmptyTrainerBuffInfo()=>new byte[16];

    // S261 和 N237 在 0x33CA1EF、0x34461C7 均以固定 0x99 字节读取一行。
    public static byte[] Cargo(ushort capacity,IReadOnlyList<LocalBagItemView> items)
    {
        var writer=new PacketWriter(6+items.Count*ItemCore.Native).U32(capacity).U16(checked((ushort)items.Count));
        foreach(var item in items.OrderBy(x=>x.Slot))
        {
            var row=LocalAssetsPackets.ItemRow(item);
            if(row.Length!=ItemCore.Native)Array.Resize(ref row,ItemCore.Native);
            writer.Raw(row);
        }
        return writer.Bytes();
    }
    public sealed record HongbaoRow(uint Id,uint Item,string Sender,byte Remaining,bool Finished,uint ExpiresAt);
    // ACK1294 0x1D9F260：U16 人数（买红包时与 30 比）、U32 本角色今日已买点券、U32 本账号今日已领个数、U32 行数，每行 0x2C。
    // 行：U32 ID、U32 道具、名字[30]、U8 剩余份数、U8 1=进“已结束”列表、U32 到期时间（0xE2127E 减当前时间显示）。失败体另有一个 U32。
    public static byte[] HongbaoList(ushort members,uint spentToday,uint takenToday,IReadOnlyList<HongbaoRow> rows)
    {
        var w=new PacketWriter(15+rows.Count*44).U8(1).U16(members).U32(spentToday).U32(takenToday).U32((uint)rows.Count);
        foreach(var row in rows)
        {
            w.U32(row.Id).U32(row.Item);Fixed(w,row.Sender,30);
            w.U8(row.Remaining).U8(row.Finished?(byte)1:(byte)0).U32(row.ExpiresAt);
        }
        return w.Bytes();
    }
    // ACK1296 0x1D9EFD0：U32 行数，每行 0x24：U8 序号、名字[30]、U32 金额、U8（窗口不读）。失败体同 ACK1294。
    public static byte[] HongbaoHistory(IReadOnlyList<(string Name,uint Amount)> rows)
    {
        var w=new PacketWriter(5+rows.Count*36).U8(1).U32((uint)rows.Count);
        for(int i=0;i<rows.Count;i++){w.U8((byte)(i+1));Fixed(w,rows[i].Name,30);w.U32(rows[i].Amount).U8(0);}
        return w.Bytes();
    }
    // ACK1297 0x1D9F6C0：结果 0 成功、4 列表已满 500 个、0x22 不在公会；随后是道具和一个只存不显示的 U32。
    public const uint HongbaoListFull=4;
    public static byte[] HongbaoGiven(uint result,uint item,uint id)=>new PacketWriter(13).U8(1).U32(result).U32(item).U32(id).Bytes();
    // ACK1298 0x1D9F810：结果非 0 提示“该公会红包已领完”；第二个 U32 不读，第三个是金额。
    public static byte[] HongbaoTaken(uint result,uint amount)=>new PacketWriter(13).U8(1).U32(result).U32(0).U32(amount).Bytes();
    // N1256 0x1D9F980：可领个数大于 0 时在聊天栏提示，并用上限 5 减去今日已领。
    public static byte[] HongbaoCount(int claimable,int takenToday)=>new PacketWriter(8).U32((uint)claimable).U32((uint)takenToday).Bytes();
    public static byte[] HongbaoFail(ushort error)=>new PacketWriter(7).U8(0).U16(error).U32(0).Bytes();
    private static PacketWriter S(this PacketWriter w,string text,int maxBytes=256)
    {
        var bytes=Encode(text);
        if(bytes.Length<=maxBytes)return w.Block(bytes);
        NameEncoding.GetEncoder().Convert(text.AsSpan(),bytes.AsSpan(0,maxBytes),true,out _,out int used,out _);
        return w.Block(bytes.AsSpan(0,used));
    }

    public sealed record GuildRow(uint Id,string Name,string Master,string Promotion,byte JoinMode,ushort Members,byte Level,
        uint Tags=0,uint CreatedAt=0,byte GuildClass=0,uint WeeklyVisitors=0,uint Rank=0);
    public sealed record MemberRow(ushort Id,string Name,string Memo,byte Level,byte Job,byte Grow,byte Grade,bool Online,byte Channel,uint OfflineSeconds,bool Representative=false);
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
    private static PacketWriter RichHead(PacketWriter w,GuildRow g)=>w.U32(g.Id).U8(g.JoinMode).U32(g.Tags).U16(g.Members).U32(g.Level);

    // ACK1446 消费者 0xDDF050：U8 公会行数（行同1445但 STR 后只有 U8,U8），U8 映射数 {U32 公会ID, U8 区域, STR 角色名}
    public static byte[] AccountIndex(IReadOnlyList<GuildRow> guilds,IReadOnlyList<(uint GuildId,string Character)> mappings)
    {
        var w=new PacketWriter(8192).U8(1).U8((byte)Math.Min(guilds.Count,255));
        foreach(var g in guilds.Take(255))RichHead(w,g).S(g.Name,64).S(g.Master,64).S(g.Promotion,256).U8(0).U8(0);
        w.U8((byte)Math.Min(mappings.Count,255));
        foreach(var m in mappings.Take(255))w.U32(m.GuildId).U8(MemberRegion).S(m.Character,64);
        return w.Bytes();
    }

    // ACK736 消费者 0x33DA390：U8 数量 {STR 角色名, STR 公会名, U8 申请中}
    public static byte[] MyCharacters(IReadOnlyList<(string Character,string Guild,bool Pending)> rows)
    {
        var w=new PacketWriter(4096).U8(1).U8((byte)Math.Min(rows.Count,255));
        foreach(var r in rows.Take(255))w.S(r.Character,64).S(r.Guild,64).U8(r.Pending?(byte)1:(byte)0);
        return w.Bytes();
    }

    private static byte[] TagIds(uint tags)
        =>Enumerable.Range(0,7).Where(bit=>(tags&(1u<<bit))!=0).Select(bit=>(byte)bit).ToArray();

    // 窗口 302：0x140E16EDE 读人数上限，0x140E16FB0 读创建时间，0x140E1716B/171FC 读品阶和等级。
    private static byte[] DetailTail(PacketWriter w,GuildRow g,int limit,bool invitation)
    {
        w.U32(g.Tags).U32(g.Rank).U32(g.CreatedAt).U32((uint)limit);
        if(!invitation)w.U32(0); // 仅 ACK737 多读一个 U32。
        return w.U8(g.GuildClass).U8(g.Level).Bytes();
    }

    // ACK737 消费者 0x1433DAA90。0x140E17062 显示每周访客数。
    public static byte[] Detail(GuildRow g,int limit)
    {
        var tags=TagIds(g.Tags);
        var w=new PacketWriter(2048).U8(1).U32(g.Id).S(g.Name,64).U16(g.Members).S(g.Master,64).U32(g.WeeklyVisitors)
            .U8((byte)tags.Length).Raw(tags).S(g.Promotion,255).U8(g.JoinMode);
        return DetailTail(w,g,limit,invitation:false);
    }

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

    // ACK153 0x33DA810：U8 种类(1退出/2开除)、STR 公会名、U8 region、STR 被移除者
    public static byte[] Left(byte kind,string member,string guild)=>new PacketWriter(256).U8(1).U8(kind).S(guild,49).U8(MemberRegion).S(member,49).Bytes();

    public static byte[] Created(uint guildId,string guild)=>new PacketWriter(64).U32(guildId).S(guild,49).Bytes();
    public static byte[] Joined(uint guildId,string guild,ushort actor,string name)
        =>new PacketWriter(80).U32(guildId).U32(actor).S(guild,30).S(name,30).Bytes();
    public static byte[] Departed(uint guildId,string guild,ushort actor,string name,byte kind)
        =>new PacketWriter(80).U32(guildId).U32(actor).U8(kind).S(guild,30).S(name,30).U8(MemberRegion).Bytes();
    public static byte[] MasterChanged(string name)=>new PacketWriter(64).S(name,49).Bytes();

    // ACK738 0x33AAD90，今日出勤详情窗口 280。
    public static byte[] Attendance(IReadOnlyList<string> names)
    {
        var w=new PacketWriter(16384).U8(1).U16((ushort)names.Count);
        foreach(string name in names)w.S(name,127);
        return w.Bytes();
    }

    // ACK1447 0x33C9820：本服人数上限 100，首包即可下发全量。
    public static byte[] MemberGrades(uint guildId,IReadOnlyList<(string Name,byte Grade)> rows)
    {
        var w=new PacketWriter(8192).U8(1).U32(guildId).U16((ushort)rows.Count).U16((ushort)rows.Count);
        foreach(var row in rows)w.U8(MemberRegion).S(row.Name,49).U8(row.Grade).U8(0).U8(0);
        return w.Bytes();
    }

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
            // 频道大区后的标志写入名册行 +0x198，非零时 0x140E0AAB1 和 0x1420A7A2F 会在名字旁画双剑。
            // 行：U32 id、STR 名、STR 备注、U16 等级、U8 职业、U8 转职、U8 频道所属大区、U8 双剑、U8 频道、U8、U8、U8 职位、
            // U32 离线秒、4B 名册键、U8 离线可列、STR、U8 离线可列2、U8 region、U8、U8、U32×3、U8、U8
            w.U32(m.Id).S(m.Name,30).S(m.Memo,20).U16(m.Level).U8(m.Job).U8(m.Grow).U8(ChannelNameKey).U8(m.Representative?(byte)1:(byte)0)
                .U8(m.Online?m.Channel:OfflineChannel).U8(0).U8(0).U8(m.Grade).U32(m.Online?0:Math.Max(1u,m.OfflineSeconds))
                .U32(m.Id).U8(listable).Block([]).U8(listable).U8(MemberRegion).U8(0).U8(0).U32(0).U32(0).U32(0).U8(0).U8(0);
        }
        if(cursor)w.U32(0);
        return w.Bytes();
    }

    // N147 0x14343FCC0：客户端以邀请模式打开窗口 302，确认时由 0x140E1470A 分支发送 C152。
    public static byte[] InvitePush(GuildRow g,string inviter,int limit)
    {
        var tags=TagIds(g.Tags);
        var w=new PacketWriter(512).S(g.Name,49).S(inviter,30).S(g.Promotion,255)
            .U32(g.WeeklyVisitors).U16(g.Members).U8((byte)tags.Length).Raw(tags).U32(g.Id).S(g.Master,47);
        return DetailTail(w,g,limit,invitation:true);
    }
    // N148 0x14344BD80：同意或拒绝时均带受邀角色名。
    public static byte[] InviteResult(bool accepted,string name)
        =>new PacketWriter(64).U8(accepted?(byte)1:(byte)0).S(name,49).Bytes();
    public static byte[] Memo(string member,string memo)=>new PacketWriter(64).S(member,30).S(memo,20).Bytes();

    // class0 283（0x3422E20）：U16 actor、U32 公会ID、STR 公会名 —— 写 actor 信息+0x3F0 公会ID
    public static byte[] ActorGuild(ushort actor,uint guildId,string guildName)
        =>new PacketWriter(64).U16(actor).U32(guildId).S(guildName,48).Bytes();

    // class0 308（0x3448130）：U8 有无、U32 id、STR 名、STR 会长、U32、U32 人数、U8 加入方式、STR 宣传语
    public static byte[] Membership(GuildRow? g)
        =>g is null?new byte[16]:new PacketWriter(512).U8(1).U32(g.Id).S(g.Name,64).S(g.Master,64).U32(0).U32(g.Members)
            .U8(g.JoinMode).S(g.Promotion,255).Bytes();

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
        string Master,string Promotion,IReadOnlyList<(uint Permissions,string Name)> Grades,int MemberLimit,byte JoinMode,uint Tags=0,bool IsMaster=true,
        byte GuildClass=0,uint GuildPoints=0,uint TodayExperience=0,uint PublicFunds=0,uint GuildCrystal=0,uint CreatedAt=0,
        byte PromotionState=0,byte CurrentChannel=0);
    public static byte[] ManagementState(Management m)
    {
        // 成品服实抓 18:12:05/18:14:26 的 N70 对照：首串后的 U8 是 品阶*10+等级
        // （初级Lv1=1、初级Lv10=10、中级Lv1=11），成员数后的 U8 为 0x32；真正的会长标记
        // 在公告串之后第一字节。STR(0x400) 是空的主页字段，随后才是会长名(0x11)、在线数、宣传语。
        var w=new PacketWriter(4096).S(m.Name,48).U8(checked((byte)(m.GuildClass*10+m.Level))).U8(0).U16(m.Members).U8(0x32).S(m.Notice,255)
            .U8(m.IsMaster?(byte)1:(byte)0).U8(0).U8(0).U32(0).U32(0).S("",1024).S(m.Master,16).U16(m.Online).S(m.Promotion,255);
        for(int grade=0;grade<6;grade++)
        {
            (uint Permissions,string Name) row=grade<m.Grades.Count?m.Grades[grade]:(0u,"");
            byte[] name=new byte[24];
            NameEncoding.GetEncoder().Convert(row.Name.AsSpan(),name.AsSpan(0,23),true,out _,out _,out _);
            w.U32(row.Permissions).Raw(name);
        }
        // 公会频道是 U32 大区键 + U32 频道号，客户端 3FC6590 在频道目录里查；查不到时频道按钮变灰、去大厅（城镇 8）也不发请求。
        // 福利为空；随后是公会点、若干大厅展示字段、推荐/标签，以及本版的新尾。
        w.U8(0).U32(m.GuildPoints).U8(0).U32(0).U8(1).U32(ChannelNameKey).U32(m.CurrentChannel).U32(0).U32(0).U16(0).U8(0).U8(0)
            .U32(m.Tags).U8(m.JoinMode);
        // U32 创建时间、U32 品阶、U32 等级、U64 经验、U32 今日经验、U32 公共资金、U32 公会结晶、U8 升级中标记。
        w.U32(m.CreatedAt).U32(m.GuildClass).U32(m.Level).U64(m.Experience).U32(m.TodayExperience)
            // 3447592/E1F821：0 无事、1 弹“公会晋阶”、2 升级提示、4 正在晋阶。弹窗打开时客户端会再发 C1761，1 只能发一次。
            .U32(m.PublicFunds).U32(m.GuildCrystal).U8(m.PromotionState);
        return w.Bytes();
    }
}
