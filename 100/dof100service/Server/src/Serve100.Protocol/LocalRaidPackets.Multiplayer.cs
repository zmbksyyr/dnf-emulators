using System.Buffers.Binary;
using System.Text;

namespace Serve100.Protocol;

public sealed record LocalRaidSeat(LocalRaidMember Member,byte Squad=0,byte Slot=0,bool LeadsSquad=false,
    byte Clears=0,byte PreyPosition=0,byte SanityLevel=0,byte HpLevel=0,byte DamageLevel=0,
    uint Current=0,uint Maximum=0,byte Transformed=0);
public sealed record LocalRaidListing(uint Key,LocalRaidCreateRequest Request,LocalRaidSeat Leader,
    byte State=0,byte Phase=0);

public static partial class LocalRaidPackets
{
    public const ushort WaitingOpcode=659,RejoinOpcode=660,ManageOpcode=661,ModifyOpcode=662,ApplyOpcode=814;
    public const ushort ListOpcode=577,WaitingListOpcode=579,WaitingChangeOpcode=580,ApplicantOpcode=745;
    private const int RecruitmentTitleBytes=64;
    private static readonly Encoding RecruitmentText=RecruitmentEncoding();

    private static Encoding RecruitmentEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
    }

    // 普通招募使用 CP936。先校验完整逻辑长度，再容许原生帧的零填充，不把字段截断视作零。
    private static void RecruitmentExtent(ReadOnlySpan<byte> body,int length,int padding=15)
    {
        if(body.Length<length||body.Length-length>padding||body[length..].IndexOfAnyExcept((byte)0)>=0)
            throw new ProtocolException("Invalid recruitment packet extent");
    }

    private static string RecruitmentTitle(ReadOnlySpan<byte> body,int prefix,int options,out int end,bool search=false)
    {
        if(body.Length<prefix+4)throw new ProtocolException("Missing recruitment title size");
        uint length=BinaryPrimitives.ReadUInt32LittleEndian(body[prefix..]);
        if(length>RecruitmentTitleBytes||length==0&&!search)throw new ProtocolException("Invalid recruitment title size");
        end=prefix+4+(int)length;
        RecruitmentExtent(body,end+options);
        string title;
        try{title=RecruitmentText.GetString(body.Slice(prefix+4,(int)length));}
        catch(DecoderFallbackException){throw new ProtocolException("Invalid recruitment title encoding");}
        if(title.Any(char.IsControl)||!search&&string.IsNullOrWhiteSpace(title))
            throw new ProtocolException("Invalid recruitment title");
        return title;
    }

    private static byte[] RecruitmentBytes(string value,int limit)
    {
        ValidateText(value,limit);
        byte[] bytes;
        try{bytes=RecruitmentText.GetBytes(value);}
        catch(EncoderFallbackException){throw new ProtocolException("Invalid recruitment text encoding");}
        if(bytes.Length>limit)throw new ProtocolException("Recruitment text exceeds its encoded bound");
        return bytes;
    }

    private static byte RecruitmentType(byte type)=>type<=7?type:throw new ProtocolException("Invalid raid type");
    private static byte Roles(ushort roles)=>roles is >=1 and <=7?(byte)roles:throw new ProtocolException("Invalid recruitment roles");

    public static LocalRaidCreateRequest ReadRecruitmentCreate(ReadOnlySpan<byte> body)
    {
        string title=RecruitmentTitle(body,1,4,out int end);
        var options=body[end..];
        return new(RecruitmentType(body[0]),title,options[0],options[1],options[2],Roles(options[3]));
    }

    // C825 普通频道的第 9 字节是职业筛选掩码，标题长度从偏移 13 开始。关窗不回 N743。
    public static (uint Offset,byte RecruitRoles,string Title)? ReadRecruitmentSearch(ReadOnlySpan<byte> body)
    {
        if(!body.IsEmpty&&body[0]==1){RecruitmentExtent(body,1);return null;}
        if(body.Length<17||body[0]!=0||body[9]>7)throw new ProtocolException("Invalid recruitment search");
        return (BinaryPrimitives.ReadUInt32LittleEndian(body[1..]),body[9],RecruitmentTitle(body,13,0,out _,true));
    }

    public static byte ReadWaiting(ReadOnlySpan<byte> body)
    {
        RecruitmentExtent(body,2);
        if(body[0]!=0)throw new ProtocolException("Invalid raid waiting mode");
        return RecruitmentType(body[1]);
    }

    public static uint ReadRejoin(ReadOnlySpan<byte> body)
    {
        RecruitmentExtent(body,4);
        return Key(BinaryPrimitives.ReadUInt32LittleEndian(body));
    }

    public static (uint Operation,uint Actor,uint Argument) ReadManagement(ReadOnlySpan<byte> body)
    {
        RecruitmentExtent(body,12);
        var reader=new PacketReader(body);
        return (reader.U32(),reader.U32(),reader.U32());
    }

    public static (byte Type,string Title,byte RecruitRoles) ReadModification(ReadOnlySpan<byte> body)
    {
        string title=RecruitmentTitle(body,1,1,out int end);
        return (RecruitmentType(body[0]),title,Roles(body[end]));
    }

    public static (byte Mode,uint Key) ReadInformation(ReadOnlySpan<byte> body)
    {
        RecruitmentExtent(body,5);
        if(body[0]>2)throw new ProtocolException("Invalid raid information mode");
        return (body[0],BinaryPrimitives.ReadUInt32LittleEndian(body[1..]));
    }

    public static (uint[] Keys,bool Withdraw) ReadApplication(ReadOnlySpan<byte> body)
    {
        if(body.IsEmpty||body[0] is <1 or >20)throw new ProtocolException("Invalid raid application count");
        int length=8+5*body[0];
        RecruitmentExtent(body,length,(8-length%8)%8);
        if(body[length-1]>1)throw new ProtocolException("Invalid raid application mode");
        var keys=new uint[body[0]];
        for(int i=0;i<keys.Length;i++)
        {
            // 每行按频道、团号、组号、附加字节排列。末尾还有 u32、u16 和撤回标志。
            var row=body[(1+5*i)..];
            // 本地 CHANNELINFO 的组号为 0，完整组号与频道在目录中匹配。
            if(row[0]==0)throw new ProtocolException("Missing raid application channel");
            uint key=Key(((uint)row[3]<<24)|((uint)row[0]<<16)|BinaryPrimitives.ReadUInt16LittleEndian(row[1..]));
            if(keys.AsSpan(0,i).Contains(key))throw new ProtocolException("Duplicate raid application");
            keys[i]=key;
        }
        return (keys,body[length-1]==1);
    }

    public static (ushort Actor,uint Token) ReadRaidInvitation(ReadOnlySpan<byte> body)
    {
        RecruitmentExtent(body,13);
        if(body[2]!=10)throw new ProtocolException("Invalid raid invitation mode");
        return (Actor(BinaryPrimitives.ReadUInt16LittleEndian(body)),BinaryPrimitives.ReadUInt32LittleEndian(body[3..]));
    }

    // 直接邀请的拒绝码为 0x85。申请列表的接受/拒绝复用 token=0/1，须由挂起的申请区分。
    public static (ushort Actor,uint Token,bool Declined) ReadRaidDecision(ReadOnlySpan<byte> body)
    {
        bool declined=body.Length>=9&&BinaryPrimitives.ReadUInt16LittleEndian(body[7..])==0x85;
        RecruitmentExtent(body,declined?9:7);
        if(body[2]!=10)throw new ProtocolException("Invalid raid decision mode");
        return (Actor(BinaryPrimitives.ReadUInt16LittleEndian(body)),BinaryPrimitives.ReadUInt32LittleEndian(body[3..]),declined);
    }

    public static byte[] RaidPeerNotice(ushort actor,uint token,bool invite)=>
        new PacketWriter(13).U16(Actor(actor)).U8(10).U32(token).Raw(invite?new byte[6]:[]).Bytes();
    public static byte[] RaidDecisionAccepted(ushort actor)=>new PacketWriter(4).U8(1).U16(Actor(actor)).U8(10).Bytes();
    public static byte[] RaidPeerRejected()=>[0,19,0,10];

    public static byte[] Applicant(LocalRaidMember member,byte group,byte channel,uint coins=0,bool removed=false)
    {
        byte[] name=RecruitmentBytes(member.Name,MaximumNameBytes);
        var body=new byte[78];
        BinaryPrimitives.WriteUInt16LittleEndian(body,Actor(member.Actor));
        body[4]=channel;
        body[5]=group;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(6),coins);
        body[16]=member.Level;
        body[18]=member.Job;
        body[19]=member.Growth;
        // 名字只占 29 字节，CP936 双字节字符不可从中间截断。
        if(name.Length<=29)name.CopyTo(body,20);
        else RecruitmentText.GetEncoder().Convert(member.Name.AsSpan(),body.AsSpan(20,29),true,out _,out _,out _);
        if(removed)body[51]=1;
        return body;
    }

    public static (ushort Opcode,byte[] Body)[] RejoinNotices(uint key,byte type,byte group,byte channel)=>
    [
        (823,new PacketWriter(7).U32(Key(key)).U16(0).U8(0).Bytes()),
        (2034,new PacketWriter(15).U32(key).U32(RecruitmentType(type)).U16(0).U8(group).U32(channel).Bytes())
    ];

    public static byte[] Waiting(IReadOnlyList<(ushort Actor,byte Type)> members)
    {
        if(members.Count>1000||members.DistinctBy(m=>m.Actor).Count()!=members.Count)
            throw new ProtocolException("Invalid raid waiting list");
        var writer=new PacketWriter().U16((ushort)members.Count);
        foreach(var row in members)writer.U16(Actor(row.Actor)).U8(RecruitmentType(row.Type)).U16(0).U8(0);
        return writer.Bytes();
    }

    public static byte[] WaitingChanged(ushort actor,byte type,bool added)
    {
        var writer=new PacketWriter(7).U8(added?(byte)0:(byte)1).U16(Actor(actor));
        if(added)writer.U8(RecruitmentType(type)).U16(0).U8(0);
        return writer.Bytes();
    }

    public static byte[] EntryCosts(IReadOnlyList<(ushort Actor,short Count)> members)
    {
        var writer=new PacketWriter().I32(members.Count);
        foreach(var row in members)writer.U16(Actor(row.Actor)).U8(row.Count>0?(byte)1:(byte)0).U16((ushort)row.Count);
        return writer.Bytes();
    }

    // N577 每行多一个尾标记。N578 的操作 2 和 3 分别仅含记录和成员表。
    public static byte[] Records(IReadOnlyList<LocalRaidListing> records)
    {
        if(records.Count>1000||records.DistinctBy(r=>r.Key).Count()!=records.Count)
            throw new ProtocolException("Invalid raid directory");
        var writer=new PacketWriter().I32(records.Count);
        foreach(var record in records)WriteListing(writer,record).U8(0);
        return writer.Bytes();
    }
    public static byte[] Updated(LocalRaidListing record)=>
        WriteListing(new PacketWriter().U32(record.Key).U32(2),record).Bytes();
    public static byte[] Members(uint key,IReadOnlyList<LocalRaidSeat> members)=>
        WriteSeats(new PacketWriter().U32(Key(key)).U32(3),members).Bytes();

    public static byte[] SearchResults(uint total,uint offset,IReadOnlyList<(LocalRaidListing Raid,int Members)> page)
    {
        if(offset>total||page.Count>33||page.Count>total-offset)throw new ProtocolException("Invalid raid search page");
        var writer=new PacketWriter().U32(total).U32(offset).I32(page.Count);
        foreach(var (raid,count) in page)
        {
            if(count is <1 or >20)throw new ProtocolException("Invalid raid search member count");
            WriteListing(writer,raid).U8((byte)count).Raw(new byte[5*count]);
        }
        return writer.Bytes();
    }

    public static byte[] Information(byte mode,LocalRaidListing record,IReadOnlyList<LocalRaidSeat> members)
    {
        if(mode>2)throw new ProtocolException("Invalid raid information mode");
        var writer=new PacketWriter().U8(1).U8(mode).U32(Key(record.Key));
        if(mode!=1)WriteListing(writer,record);
        if(mode!=0)WriteSeats(writer,members);
        return writer.Bytes();
    }
    public static byte[] InformationFailure(byte mode,uint key)=>
        new PacketWriter(8).U8(0).U16(21).U8(mode).U32(key).Bytes();

    private static PacketWriter WriteListing(PacketWriter writer,LocalRaidListing record)
    {
        var request=record.Request;
        var flags=new byte[12];
        if(request.Raid==6)flags[1]=request.Option1;
        flags[8]=Roles(request.Filter);
        writer.U32(Key(record.Key)).Block(RecruitmentBytes(request.Title,RecruitmentTitleBytes))
            .U8(RecruitmentType(request.Raid)).U8(record.State).U8(record.Phase).U32(0).Raw(flags);
        WriteSeat(writer,record.Leader);
        return writer;
    }

    private static PacketWriter WriteSeats(PacketWriter writer,IReadOnlyList<LocalRaidSeat> members)
    {
        if(members.Count is <1 or >20||members.DistinctBy(m=>m.Member.Actor).Count()!=members.Count)
            throw new ProtocolException("Invalid raid membership");
        writer.U8((byte)members.Count);
        foreach(var seat in members)WriteSeat(writer,seat);
        return writer;
    }

    // 100 版每人固定部分 70 字节，含通关数、队长标记、刻印和理智。与引导单人名册字段不同。
    private static void WriteSeat(PacketWriter writer,LocalRaidSeat seat)
    {
        if(seat.Squad>4)throw new ProtocolException("Invalid raid squad");
        var member=seat.Member;
        writer.U16(Actor(member.Actor)).U8(0).Block(RecruitmentBytes(member.Name,MaximumNameBytes))
            .U8(member.Job).U8(member.Growth).U8(seat.Squad).U8(seat.Slot)
            .U32(0).U16(0).U8(seat.Clears).U32(0).U16(0).U32(seat.LeadsSquad?1u:0u).U8(0)
            .U32(0).U8(seat.PreyPosition).U16(0).U32(0).U32(0)
            .U16(0).U32(0).U8(0).U16(0).U8(0).U32(0)
            .U8(seat.SanityLevel).U8(seat.HpLevel).U8(seat.DamageLevel)
            .U32(seat.Current).U32(seat.Maximum).U8(seat.Transformed);
    }
}
