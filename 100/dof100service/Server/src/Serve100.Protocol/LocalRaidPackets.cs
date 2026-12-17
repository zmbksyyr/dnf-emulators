using System.Buffers.Binary;
using System.Text;
using Serve100.Protocol.Native;

namespace Serve100.Protocol;

public sealed record LocalRaidCreateRequest(byte Raid,string Title,byte Option0,byte Option1,byte Option2,ushort Filter);
public sealed record LocalRaidMember(ushort Actor,string Name,byte Job,byte Growth,byte Level);
public sealed record LocalRaidClock(uint StartedAt,int ElapsedSeconds,uint CurrentDungeon=0);

/// <summary>100CN 攻坚队名册、准备状态及奥兹玛引导模式首图的客户端投影。</summary>
public static class LocalRaidPackets
{
    public const ushort QueryOpcode=650,CreateOpcode=656,LeaveOpcode=657,StartOpcode=658,InspectOpcode=1353;
    public const ushort RosterOpcode=578,StateOpcode=574,CountersOpcode=1434;
    public const ushort SearchOpcode=825,SearchResultOpcode=743;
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
    public static byte[] GuideSanity(ushort actor)=>new PacketWriter(17).U32(1).U32(Actor(actor)).U32(100).U32(100).U8(0).Bytes();
    public static byte[] GuideStatus()=>[1,1,..new byte[14]];
    // Second town sync on recruitment channels. The earlier N1330 alone leaves the search menu locked.
    public static IEnumerable<(ushort Opcode,byte[] Body)> ReadyNotices(int channel)
    {
        if(channel is not (67 or 68 or 76 or 78))yield break;
        yield return (1220,new byte[16]);
        if(channel==78)yield return (1762,new byte[16]);
        yield return (1330,GuideStatus());
    }

    public static (uint Offset,byte Raid,string Title) ReadSearch(ReadOnlySpan<byte> body)
    {
        if(body.Length<21||body[0]!=0||body[9] is not (6 or 7))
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
    public static byte[] SingleSearch(uint key,LocalRaidCreateRequest request,LocalRaidMember leader)
        =>Header(new PacketWriter().U32(1).U32(1).U32(1),key,request,Member(leader),false)
            .U8(1).U8(0).U32(0).Bytes();
    public static byte[] Roster(uint key,LocalRaidCreateRequest request,LocalRaidMember leader,bool started=false)
    {
        var member=Member(leader);
        return Header(new PacketWriter().U32(Key(key)).U32(0),key,request,member,started)
            .U8(1).Raw(member).Bytes();
    }
    private static PacketWriter Header(PacketWriter writer,uint key,LocalRaidCreateRequest request,byte[] member,bool started)
    {
        var title=EncodeText(request.Title,MaximumTitleBytes);
        return writer.U32(Key(key)).Block(title)
            .U8(request.Raid).U8(started?(byte)2:(byte)0).U8(started?(byte)0:(byte)0xFF).U32(0)
            .U8(request.Option0).U8(request.Option1).U8(request.Option2)
            .U16(0).U8(0).U16(request.Filter).U32(0)
            .Raw(member);
    }

    public static byte[] Inspection(uint key,LocalRaidMember leader)=>
        new PacketWriter().U8(1).U8(1).U32(Key(key)).U8(1).Raw(Member(leader)).U8(0).Bytes();

    // 100CN 每行 70 + 名字字节数，转职含觉醒高位。仅投影创建后的首队、无附属信息分支。
    private static byte[] Member(LocalRaidMember member)
    {
        var name=EncodeText(member.Name,MaximumNameBytes);
        return new PacketWriter(70+name.Length).U16(Actor(member.Actor)).U8(0).Block(name)
            .U8(member.Job).U8(member.Growth).U8(1).U8(0).U32(0).U8(0xFF).U8(0).U8(member.Level)
            .Raw(new byte[16]).U16(ushort.MaxValue).Raw(new byte[34]).Bytes();
    }

    // 当前只有未开团的零次数分支，三项通知与选角同源，保留尚未拆明的尾字段。
    private static byte[] LoginNotice(ushort opcode)=>NativeFinishedTemplates.AfterSelect.Single(p=>p.Opcode==opcode).Body;
    public static byte[] Counters()=>LoginNotice(CountersOpcode);

    public static IEnumerable<(ushort Opcode,byte[] Body)> QueryNotifications(ushort? actor,bool ready=false,uint carriedCount=0)
    {
        // N585 每行是角色、可支付标记和有符号 16 位范围的持有量，无队时发空表。
        var costs=new PacketWriter(9).U32(actor.HasValue?1u:0u);
        if(actor is ushort id)costs.U16(Actor(id)).U8(ready?(byte)1:(byte)0).U16((ushort)Math.Min(carriedCount,32767u));
        yield return (585,costs.Bytes());
        yield return (CountersOpcode,Counters());
        yield return (1448,LoginNotice(1448));
        yield return (1449,LoginNotice(1449));
        yield return (1615,new byte[2]);
    }

    private const uint GuideEntrance=400001551,TimedDungeon=400001554;
    private const int GuideSeconds=3600,TimerSeconds=300;

    // 开场、首图入场和定时刷新共享同一时间基准。N574 运行态位于首个阶段时钟和理智值之间。
    public static IEnumerable<(ushort Opcode,byte[] Body)> OzmaNotices(LocalRaidClock clock,LocalRaidMember leader,
        bool opening=false,bool includeParticipants=false,bool includeStatus=false)
    {
        if(clock.StartedAt==0||clock.StartedAt>int.MaxValue-GuideSeconds||clock.ElapsedSeconds is <0 or >GuideSeconds
            ||clock.CurrentDungeon is not (0 or GuideEntrance)||includeParticipants&&clock.CurrentDungeon==0
            ||opening&&clock.CurrentDungeon!=0)
            throw new ProtocolException("Invalid Ozma guide clock or dungeon");
        ushort actor=Actor(leader.Actor);
        var notices=new List<(ushort Opcode,byte[] Body)>(8);
        if(includeParticipants)
            notices.Add((571,new PacketWriter(9).U8(1).U32(clock.CurrentDungeon).U8(1).U8(1).U16(actor).Bytes()));
        int elapsed=clock.ElapsedSeconds;
        int next=Math.Min(GuideSeconds,(elapsed/TimerSeconds+1)*TimerSeconds);
        bool unlocked=elapsed>=TimerSeconds;
        // 100CN N583 的计时器序号是 U8，N584 只有阶段和剩余秒数。
        notices.Add((583,new PacketWriter(13).U8(unlocked?(byte)2:(byte)1).U32(TimedDungeon)
            .U32(clock.StartedAt+(uint)next).I32(next-elapsed).Bytes()));
        if(opening)notices.Add((570,OzmaSymbols()));
        notices.Add((572,OzmaBoard(clock.CurrentDungeon,unlocked)));
        notices.Add((584,new PacketWriter(5).U8(0).I32(GuideSeconds-elapsed).Bytes()));
        if(opening)notices.Add((StateOpcode,RunningState()));
        // 引导模式初始理智为 100。N2066 角色字段为 32 位，末尾为耗尽标记。
        notices.Add((2066,GuideSanity(actor)));
        if(opening)
        {
            // N1615 奥兹玛单人绑定组 11，一条角色名记录。
            var name=EncodeText(leader.Name,MaximumNameBytes);
            notices.Add((1615,new PacketWriter().U16(1).U32(11).U16(1).Block(name).U32(0).Bytes()));
        }
        if(opening||includeStatus)notices.Add((1330,GuideStatus()));
        return notices;
    }

    private static byte[] OzmaBoard(uint current,bool unlocked)
    {
        ReadOnlySpan<uint> dungeons=[
            100000593,100000594,100000595,100000596,100000598,100000599,100000600,100000601,
            100000603,100000604,100000605,100000606,GuideEntrance,400001552,400001553,TimedDungeon];
        var board=new PacketWriter(86).U8(0).U8((byte)dungeons.Length);
        foreach(uint dungeon in dungeons)
        {
            bool open=dungeon is 100000593 or 100000594 or 100000595 or GuideEntrance||dungeon==TimedDungeon&&unlocked;
            board.U32(dungeon).U8(open?(byte)0:(byte)2);
        }
        return board.U32(current).Bytes();
    }

    private static byte[] OzmaSymbols()
    {
        // 开场地图共有 100 个符号，只有 107、129 在初始化时置位。
        ReadOnlySpan<(int First,int Last)> ranges=[
            (51,71),(102,107),(121,126),(129,129),(140,140),(201,223),(227,242),(245,264),(300,305)];
        var symbols=new PacketWriter(801).U8(100);
        foreach(var (first,last) in ranges)
            for(int id=first;id<=last;id++)symbols.I32(id).I32(id is 107 or 129?1:0);
        return symbols.Bytes();
    }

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
