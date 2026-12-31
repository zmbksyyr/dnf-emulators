using System.Buffers.Binary;
using System.Text;
using Serve100.Protocol.Native;

namespace Serve100.Protocol;

public sealed record LocalRaidCreateRequest(byte Raid,string Title,byte Option0,byte Option1,byte Option2,ushort Filter);
public sealed record LocalRaidMember(ushort Actor,string Name,byte Job,byte Growth,byte Level);
public sealed record LocalRaidClock(uint StartedAt,int ElapsedSeconds,uint CurrentDungeon=0);

/// <summary>100CN 攻坚队名册、准备状态及奥兹玛引导模式首图的客户端投影。</summary>
public static partial class LocalRaidPackets
{
    public const ushort QueryOpcode=650,CreateOpcode=656,LeaveOpcode=657,StartOpcode=658,InspectOpcode=1353;
    public const ushort RosterOpcode=578,StateOpcode=574,CountersOpcode=1434;
    public const ushort SearchOpcode=825,SearchResultOpcode=743;
    public const ushort SanityReportOpcode=1898,SanityOpcode=2066;
    private const int MaximumTitleBytes=255,MaximumNameBytes=30;
    private static readonly Encoding Text=CreateEncoding();

    private static Encoding CreateEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(54936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
    }

    // 标题后有四个字节。兼容此前保留一字节块填充的请求，不能把非零扩展截成合法参数。
    public static LocalRaidCreateRequest ReadCreate(ReadOnlySpan<byte> body)
    {
        if(body.Length is <10 or >10+MaximumTitleBytes)throw new ProtocolException("Invalid raid creation extent");
        var reader=new PacketReader(body);
        byte raid=reader.U8();
        var bytes=reader.Block(MaximumTitleBytes);
        if(bytes.IsEmpty||reader.Remaining is not (4 or 5)||reader.Remaining==5&&body[^1]!=0)
            throw new ProtocolException("Invalid raid title or option extent");
        string title;
        try{title=Text.GetString(bytes);}
        catch(DecoderFallbackException){throw new ProtocolException("Invalid raid title encoding");}
        ValidateText(title,MaximumTitleBytes);
        return new(raid,title,reader.U8(),reader.U8(),reader.U8(),reader.U8());
    }

    public static byte ReadQuery(ReadOnlySpan<byte> body)
    {
        if(body.Length!=1||body[0]>1)throw new ProtocolException("Invalid raid query mode");
        return body[0];
    }

    public static ushort ReadLeave(ReadOnlySpan<byte> body)
    {
        if(body.Length!=2)throw new ProtocolException("Raid leave requires the actor");
        return Actor(BinaryPrimitives.ReadUInt16LittleEndian(body));
    }

    public static void ReadStart(ReadOnlySpan<byte> body)
    {
        if(!body.IsEmpty)throw new ProtocolException("Raid start requires an empty body");
    }

    public static uint ReadInspect(ReadOnlySpan<byte> body)
    {
        if(body.Length!=5||body[0]!=1)throw new ProtocolException("Raid inspection requires mode one and a key");
        return Key(BinaryPrimitives.ReadUInt32LittleEndian(body[1..]));
    }

    public static byte[] Created(uint key)=>new PacketWriter(5).U8(1).U32(Key(key)).Bytes();
    public static byte[] QueryAccepted()=>[1];
    public static byte[] Left()=>[1,0];
    public static byte[] Rejected(ushort error=19)=>new PacketWriter(3).U8(0).U16(error).Bytes();
    public static byte[] StartRejected()=>Rejected(2);
    // 成功应答和阶段通告都占两个 8 字节块。保留原生空尾，失败分支仍为错误码。
    public static byte[] StartAccepted()=>[1,..new byte[15]];
    public static byte[] StartNotice()=>[];
    public static byte[] StartingState()=>[1,0xFF,..new byte[14]];
    public static byte[] RunningState()=>[2,0,..new byte[14]];
    public static byte[] Removed(uint key)=>new PacketWriter(8).U32(Key(key)).U32(1).Bytes();
    public static byte[] ClearedState()=>[0,0xFF];
    // CH78 C1898 reports the remaining gauge (99, 97, 96), not the amount lost.
    // 普通攻坚通关 100000593 后全团上限 130，个人三级纹样再加 70。
    public const uint MaximumSanity=130+70;
    public static byte ReadGuideSanity(ReadOnlySpan<byte> body)
    {
        if(body.Length is not (1 or 8)||body[0]>MaximumSanity||body[1..].IndexOfAnyExcept((byte)0)>=0)
            throw new ProtocolException("Invalid Ozma guide sanity report");
        return body[0];
    }
    public static byte[] GuideSanity(ushort actor,uint current=100,uint limit=100)
    {
        if(limit>MaximumSanity||current>limit)throw new ProtocolException("Invalid Ozma guide sanity");
        return new PacketWriter(17).U32(1).U32(Actor(actor)).U32(current).U32(limit).U8(0).Bytes();
    }
    // Native N1330 reads a count and rows of actor U16 + flag U8. Keep the
    // captured padding, but address the selected actor during the opening.
    public static byte[] GuideStatus(ushort actor=1)=>
        new PacketWriter(16).U8(1).U16(Actor(actor)).U8(0).Raw(new byte[12]).Bytes();
    // Second town sync on recruitment channels. The earlier N1330 alone leaves the search menu locked.
    public static IEnumerable<(ushort Opcode,byte[] Body)> ReadyNotices(int channel,byte[]? squads=null)
    {
        // 有存档编成时每个频道都补一次 N1762，团本频道 78 没有存档也要发空编成。
        if(squads is not null&&channel!=78)yield return (1762,squads);
        if(channel is not (45 or 50 or 67 or 68 or 76 or 78))yield break;
        yield return (1220,new byte[16]);
        if(channel==78)yield return (1762,squads??new byte[16]);
        yield return (1330,GuideStatus());
    }

    public static (uint Offset,byte Raid,string Title) ReadSearch(ReadOnlySpan<byte> body)
    {
        if(body.Length<21||body[0]!=0||body[9] is not (2 or 3 or 6 or 7))
            throw new ProtocolException("Invalid raid search");
        var reader=new PacketReader(body[17..]);
        var title=reader.Block(MaximumTitleBytes);
        reader.End();
        string text;
        try{text=Text.GetString(title);}
        catch(DecoderFallbackException){throw new ProtocolException("Invalid raid search text");}
        if(text.Any(char.IsControl))throw new ProtocolException("Invalid raid search title");
        return (BinaryPrimitives.ReadUInt32LittleEndian(body[1..]),body[9],text);
    }

    // Single-player channel. The search row ends after the leader and one role count.
    public static byte[] EmptySearch()=>new byte[12];
    public static byte[] SingleSearch(uint key,LocalRaidCreateRequest request,LocalRaidMember leader,bool started=false)
        =>Header(new PacketWriter().U32(1).U32(1).U32(1),key,request,Member(leader),started)
            .U8(1).U8(0).U32(0).Bytes();
    public static byte[] Roster(uint key,LocalRaidCreateRequest request,LocalRaidMember leader,bool started=false,uint retryAfter=0,byte startedPhase=0)
    {
        var member=Member(leader,retryAfter);
        return Header(new PacketWriter().U32(Key(key)).U32(0),key,request,member,started,startedPhase)
            .U8(1).Raw(member).Bytes();
    }
    private static PacketWriter Header(PacketWriter writer,uint key,LocalRaidCreateRequest request,byte[] member,bool started,byte startedPhase=0)
    {
        var title=EncodeText(request.Title,MaximumTitleBytes);
        return writer.U32(Key(key)).Block(title)
            .U8(request.Raid).U8(started?(byte)2:(byte)0).U8(started?startedPhase:(byte)0xFF).U32(0)
            .U8(request.Option0).U8(request.Option1).U8(request.Option2)
            .U16(0).U8(0).U16(request.Filter).U32(0)
            .Raw(member);
    }

    public static byte[] Inspection(uint key,LocalRaidMember leader)=>
        new PacketWriter().U8(1).U8(1).U32(Key(key)).U8(1).Raw(Member(leader)).U8(0).Bytes();

    // 100CN 每行 70 + 名字字节数，转职含觉醒高位。仅投影创建后的首队、无附属信息分支。
    private static byte[] Member(LocalRaidMember member,uint retryAfter=0)
    {
        var name=EncodeText(member.Name,MaximumNameBytes);
        return new PacketWriter(70+name.Length).U16(Actor(member.Actor)).U8(0).Block(name)
            .U8(member.Job).U8(member.Growth).U8(1).U8(0).U32(0).U8(0xFF).U8(0).U8(member.Level)
            .Raw(new byte[16]).U16(ushort.MaxValue).U32(retryAfter).Raw(new byte[30]).Bytes();
    }

    // 当前只有未开团的零次数分支，三项通知与选角同源，保留尚未拆明的尾字段。
    private static byte[] LoginNotice(ushort opcode)=>NativeFinishedTemplates.AfterSelect.Single(p=>p.Opcode==opcode).Body;
    public static byte[] Counters()=>LoginNotice(CountersOpcode);

    // 0330、0426：单人开战后 N1615 增加当前角色的一行；6/11 为引导类别，不是频道或角色编号。
    public static byte[] CurrentGuideBinding(bool siroco,string name)=>
        new PacketWriter().U16(1).U32(siroco?6u:11u).U16(1).Block(EncodeText(name,MaximumNameBytes)).U32(0).Bytes();

    public static IEnumerable<(ushort Opcode,byte[] Body)> QueryNotifications(ushort? actor,bool ready=false,uint carriedCount=0,
        byte[]? guideBinding=null)
    {
        // N585 每行是角色、可支付标记和有符号 16 位范围的持有量，无队时发空表。
        var costs=new PacketWriter(9).U32(actor.HasValue?1u:0u);
        if(actor is ushort id)costs.U16(Actor(id)).U8(ready?(byte)1:(byte)0).U16((ushort)Math.Min(carriedCount,32767u));
        yield return (585,costs.Bytes());
        foreach(var row in QueryStatusNotifications(guideBinding))yield return row;
    }

    public static IEnumerable<(ushort Opcode,byte[] Body)> QueryStatusNotifications(byte[]? guideBinding=null)
    {
        yield return (CountersOpcode,Counters());
        yield return (1448,LoginNotice(1448));
        yield return (1449,LoginNotice(1449));
        yield return (1615,guideBinding??new byte[2]);
    }

    private const uint GuideEntrance=400001551,TimedDungeon=400001554;
    private const int GuideSeconds=3600,TimerSeconds=300;

    public static IEnumerable<(ushort Opcode,byte[] Body)> OzmaNotices(LocalRaidClock clock,LocalRaidMember leader,
        bool opening=false,bool includeParticipants=false,bool includeStatus=false)
        =>OzmaNotices(clock,leader,LocalOzmaProgress.Initial,opening,includeParticipants,includeStatus);

    private static ushort Actor(ushort value)=>value is 0 or ushort.MaxValue
        ?throw new ProtocolException("Invalid raid actor"):value;
    private static uint Key(uint value)=>(value&0xFFFF) is 0 or ushort.MaxValue
        ?throw new ProtocolException("Invalid local raid number"):value;

    private static void ValidateText(string text,int maximum)
    {
        if(string.IsNullOrWhiteSpace(text)||text.Length>maximum||text.Any(char.IsControl))
            throw new ProtocolException("Invalid raid text");
    }

    private static byte[] EncodeText(string text,int maximum)
    {
        ValidateText(text,maximum);
        byte[] bytes;
        try{bytes=Text.GetBytes(text);}
        catch(EncoderFallbackException){throw new ProtocolException("Unencodable raid text");}
        if(bytes.Length>maximum)throw new ProtocolException("Raid text exceeds its encoded bound");
        return bytes;
    }
}
