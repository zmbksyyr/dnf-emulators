using System.Buffers.Binary;
using System.Text;
using Serve100.Protocol.Native;

namespace Serve100.Protocol;

public sealed record LocalRaidCreateRequest(byte Raid,string Title,byte Option0,byte Option1,byte Option2,ushort Filter);
public sealed record LocalRaidMember(ushort Actor,string Name,byte Job,byte Growth,byte Level);

/// <summary>100CN 单人建团准备阶段。组队身份和已支持的攻坚模式由调用方核对。</summary>
public static class LocalRaidPackets
{
    public const ushort QueryOpcode=650,CreateOpcode=656,LeaveOpcode=657,StartOpcode=658,InspectOpcode=1353;
    public const ushort RosterOpcode=578,StateOpcode=574,CountersOpcode=1434;
    private const int MaximumTitleBytes=255,MaximumNameBytes=30;
    private static readonly Encoding Text=CreateEncoding();

    private static Encoding CreateEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(54936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
    }

    // 100CN 标题后只有三个原始选项和两字节尾字段。探针必须保留尾零且不能补读截断的字段。
    public static LocalRaidCreateRequest ReadCreate(ReadOnlySpan<byte> body)
    {
        if(body.Length is <11 or >10+MaximumTitleBytes)throw new ProtocolException("Invalid raid creation extent");
        var reader=new PacketReader(body);
        byte raid=reader.U8();
        var bytes=reader.Block(MaximumTitleBytes);
        if(bytes.IsEmpty||reader.Remaining!=5)throw new ProtocolException("Invalid raid title or option extent");
        string title;
        try{title=Text.GetString(bytes);}
        catch(DecoderFallbackException){throw new ProtocolException("Invalid raid title encoding");}
        ValidateText(title,MaximumTitleBytes);
        return new(raid,title,reader.U8(),reader.U8(),reader.U8(),reader.U16());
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
    public static byte[] Removed(uint key)=>new PacketWriter(8).U32(Key(key)).U32(1).Bytes();
    public static byte[] ClearedState()=>[0,0xFF];

    // N578 action=0 的队长记录和名册首行必须使用同一份成员快照。
    public static byte[] Roster(uint key,LocalRaidCreateRequest request,LocalRaidMember leader)
    {
        var title=EncodeText(request.Title,MaximumTitleBytes);
        var member=Member(leader);
        return new PacketWriter().U32(Key(key)).U32(0).U32(key).Block(title)
            .U8(request.Raid).U8(0).U8(0xFF).U32(0)
            .U8(request.Option0).U8(request.Option1).U8(request.Option2)
            .U16(0).U8(0).U16(request.Filter).U32(0)
            .Raw(member).U8(1).Raw(member).Bytes();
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

    public static IEnumerable<(ushort Opcode,byte[] Body)> QueryNotifications(ushort? actor)
    {
        // N585 当前只接未满足入场条件的分支。无队时发空表，不能把发起人补成成员。
        var costs=new PacketWriter(9).U32(actor.HasValue?1u:0u);
        if(actor is ushort id)costs.U16(Actor(id)).U8(0).U16(0);
        yield return (585,costs.Bytes());
        yield return (CountersOpcode,Counters());
        yield return (1448,LoginNotice(1448));
        yield return (1449,LoginNotice(1449));
        yield return (1615,new byte[2]);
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
