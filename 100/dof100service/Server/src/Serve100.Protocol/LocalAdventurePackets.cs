using System.Buffers.Binary;
using System.Text;

namespace Serve100.Protocol;

public sealed record LocalAdventureMember(uint Id,string Name,byte Job,byte Grow,byte Awakening,byte Level,
    uint RegisteredId=0,uint Proficiency=0);
public sealed record LocalAdventureView(string Name,uint Level,ulong Experience,IReadOnlyList<LocalAdventureMember> Members,
    ushort Actor,uint Created,uint Honor=0,uint Valor=0,uint Coins=0,IReadOnlyDictionary<uint,uint>? Purchases=null,
    ulong CapsuleExperience=0,uint CapsuleProgress=0,uint Days=0,byte Server=0);

public static class LocalAdventurePackets
{
    public const ushort ProfileOpcode=1331,ProgressOpcode=1337,QueryOpcode=1395,CandidatesOpcode=1468,
        TraitsOpcode=1795,TraitsStateOpcode=1878,
        NameOpcode=1363,NameCheckOpcode=1436,NameConfirmOpcode=1430;
    private const int MemberBytes=52,MaximumMembers=100;
    private static readonly Encoding Text=CreateEncoding();
    private static Encoding CreateEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
    }

    // C1436/C1430：u32 长度 + 名字，其后补零。应答原样回显长度和名字。
    public static string ReadName(ReadOnlySpan<byte> body)
    {
        int size=body.Length<4?-1:BinaryPrimitives.ReadInt32LittleEndian(body);
        if(size is <1 or >16||size>body.Length-4||body[(4+size)..].IndexOfAnyExcept((byte)0)>=0)
            throw new ProtocolException("Invalid adventure group name");
        var gb=Encoding.GetEncoding("GB18030");
        string name=gb.GetString(body.Slice(4,size));
        return gb.GetBytes(name).AsSpan().SequenceEqual(body.Slice(4,size))?name:throw new ProtocolException("Invalid adventure group name");
    }
    public static byte[] NameReply(ReadOnlySpan<byte> body)=>[1,..body[..(4+BinaryPrimitives.ReadInt32LittleEndian(body))]];
    // N1363：u32 长度 + 名字 + u8 1；空名会让客户端弹出命名窗口。
    public static byte[] Name(string name)
    {
        var bytes=Encoding.GetEncoding("GB18030").GetBytes(name);
        var body=new byte[bytes.Length+5];
        BinaryPrimitives.WriteInt32LittleEndian(body,bytes.Length);
        bytes.CopyTo(body.AsSpan(4));
        body[^1]=1;
        return body;
    }

    // C1395 的本角色概览模式为零，其他页签的响应结构不同。
    public static ushort ReadQuery(ReadOnlySpan<byte> body)
    {
        if(body.Length is not (6 or 16)||body[2..].IndexOfAnyExcept((byte)0)>=0)
            throw new ProtocolException("Invalid adventure overview request");
        ushort actor=BinaryPrimitives.ReadUInt16LittleEndian(body);
        if(actor==0)throw new ProtocolException("Missing adventure actor");
        return actor;
    }

    public static (byte Job,byte Grow,byte Awakening) ReadCandidates(ReadOnlySpan<byte> body)
    {
        if(body.Length is not (2 or 8 or 16)||(body[1]&0x80)!=0||body[2..].IndexOfAnyExcept((byte)0)>=0)
            throw new ProtocolException("Invalid adventure class selector");
        return (body[0],(byte)(body[1]&15),(byte)(body[1]>>4));
    }

    // C1469 在职业选择器前附频道组和原生角色号，C1470 只带选择器。
    public static (byte Job,byte Grow,byte Awakening,uint? Character) ReadBook(ReadOnlySpan<byte> body,bool register)
    {
        int length=register?7:2;
        if(body.Length!=length&&body.Length is not (8 or 16)||body[length..].IndexOfAnyExcept((byte)0)>=0)
            throw new ProtocolException("Invalid adventure book size");
        uint? character=null;
        if(register)
        {
            // 本地候选列表下发组 0，原生收藏簿登记样本中的组为 1。
            character=BinaryPrimitives.ReadUInt32LittleEndian(body[1..]);
            if(body[0]!=LocalChannelInformationPackets.ServerGroup&&body[0]!=1||character==0)
                throw new ProtocolException("Invalid adventure book character");
        }
        var (job,grow,awakening)=ReadCandidates(body.Slice(length-2,2));
        if(job>15||grow>5||grow==0&&job is not (9 or 10)||awakening is not (2 or 3))
            throw new ProtocolException("Invalid adventure book class");
        return (job,grow,awakening,character);
    }

    // C1/1795：u32 能力序号（0..3，4 为初始化）+ u32 目标等级（绝对值），其余补零。
    // 成品服样本：序号 0 直接到 6 级、序号 1 直接到 5 级都一次成功。
    public static (int Index,int Level) ReadTraits(ReadOnlySpan<byte> body)
    {
        if(body.Length!=16||body[8..].IndexOfAnyExcept((byte)0)>=0)throw new ProtocolException("Invalid adventure trait request length");
        uint index=BinaryPrimitives.ReadUInt32LittleEndian(body),level=BinaryPrimitives.ReadUInt32LittleEndian(body[4..]);
        if(index>4||index==4!=(level==0)||level>40)throw new ProtocolException("Unsupported adventure trait request");
        return ((int)index,(int)level);
    }

    // S1/1795：01 + u32 能力序号。失败形状没有样本，回全零保持成功标志为 0。
    public static byte[] TraitsReply(int index,bool success=true)
    {
        var body=new byte[16];
        if(!success)return body;
        if(index is <0 or >4)throw new ProtocolException("Missing adventure trait reply data");
        body[0]=1;
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(1),index);
        return body;
    }

    // 冒险团的人物名必须为 30 字节定长字段留出 NUL，角色选择页允许的最长名字可能放不下。
    public static bool CanName(string name)=>Fits(name,16);
    public static bool CanList(string name)=>Fits(name,29);
    private static bool Fits(string name,int maximum)
    {
        if(string.IsNullOrEmpty(name)||name.Any(char.IsControl))return false;
        try{return Text.GetByteCount(name)<=maximum;}
        catch(EncoderFallbackException){return false;}
    }

    public static byte[] Profile(LocalAdventureView view)=>Overview(view,false);
    public static byte[] QueryReply(LocalAdventureView view)=>Overview(view,true);

    // N1337 只刷新当前等级、级内经验和胶囊累计，字段均为更新后的绝对值。
    // 角色号后为 40 字节的数据块。末尾保留原生通知中的十个零字节。
    public static byte[] Progress(ushort actor,uint level,ulong experience,ulong capsuleExperience,uint capsuleProgress)
    {
        if(actor==0||level is 0 or >40||capsuleExperience==0&&capsuleProgress!=0)
            throw new ProtocolException("Invalid adventure progress");
        var body=new byte[56];
        BinaryPrimitives.WriteUInt16LittleEndian(body,actor);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(2),40);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(6),level);
        BinaryPrimitives.WriteUInt64LittleEndian(body.AsSpan(14),experience);
        BinaryPrimitives.WriteUInt64LittleEndian(body.AsSpan(30),capsuleExperience);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(38),capsuleProgress);
        return body;
    }

    private static byte[] Overview(LocalAdventureView view,bool reply)
    {
        // 选角界面还没有选中角色，主动推送的 N1331 用编号 0；查询应答必须有角色。
        if(reply&&view.Actor==0||view.Level is 0 or >40||!Fits(view.Name,16)||view.Members.Count>MaximumMembers
            ||view.Valor>250||view.Honor>9999||view.Coins>10000||view.Purchases?.Count>256
            ||view.CapsuleExperience==0&&view.CapsuleProgress!=0)
            throw new ProtocolException("Invalid adventure profile");
        var block=new byte[view.CapsuleExperience>0?7436:7360];
        BinaryPrimitives.WriteUInt32LittleEndian(block,view.Level);
        BinaryPrimitives.WriteUInt64LittleEndian(block.AsSpan(8),view.Experience);
        BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(20),view.Days);
        // 56..63：熟练度最高的角色的职业、转职和熟练度等级；没有任何熟练度时全 0。
        if(view.Members.Where(m=>m.Proficiency>0).MaxBy(m=>m.Proficiency) is {} master)
        {
            block[56]=master.Job;
            block[57]=master.Grow;
            BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(60),master.Proficiency);
        }
        BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(68),(ushort)view.Members.Count);
        for(int i=0;i<view.Members.Count;i++)
        {
            var member=view.Members[i];
            if(member.Job>127||member.Grow is 0 or >127||member.Level==0||!CanList(member.Name))
                throw new ProtocolException("Invalid adventure roster member");
            var row=block.AsSpan(72+i*MemberBytes,MemberBytes);
            row[0]=member.Job;
            row[1]=member.Grow;
            BinaryPrimitives.WriteUInt32LittleEndian(row[4..],member.Proficiency);
            Text.GetBytes(member.Name,row[12..42]);
            row[42]=view.Server;
            BinaryPrimitives.WriteUInt16LittleEndian(row[44..],member.Awakening);
            BinaryPrimitives.WriteUInt32LittleEndian(row[48..],member.Level);
        }
        BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(5272),view.Valor);
        BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(5280),view.Honor);
        BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(5296),view.Coins);
        if(view.Purchases is {} purchases)
        {
            int at=5312;
            foreach(var (item,count) in purchases.OrderBy(p=>p.Key))
            {
                if(item==0||count==0)throw new ProtocolException("Invalid adventure shop purchase");
                BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(at),item);
                BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(at+4),count);
                at+=8;
            }
        }
        if(view.CapsuleExperience>0)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(block.AsSpan(7424),view.CapsuleExperience);
            BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(7432),view.CapsuleProgress);
        }
        var writer=new PacketWriter();
        if(reply)writer.U8(1);
        return writer.U16(view.Actor).U32(view.Created).U64(0).Block(block).Block(Text.GetBytes(view.Name))
            .U16(0).U32(0).U16(0).U8(0).Bytes();
    }

    // 从 N1331 取某个 (职业,转职) 的 52 字节名册行；块前是 u16 角色、u32 创建日、u64 和 u32 块长。
    public static byte[]? MemberRow(ReadOnlySpan<byte> profile,byte job,byte branch)
    {
        const int block=18;
        if(profile.Length<block+72)return null;
        int count=BinaryPrimitives.ReadUInt16LittleEndian(profile[(block+68)..]);
        for(int i=0;i<count&&block+72+(i+1)*MemberBytes<=profile.Length;i++)
        {
            var row=profile.Slice(block+72+i*MemberBytes,MemberBytes);
            if(row[0]==job&&(row[1]&15)==branch)return row.ToArray();
        }
        return null;
    }

    // C1468 的 52 字节候选行和 N1331 名册行字段位置不同。空列表只有成功与空标志。
    public static byte[] CandidatesReply(IReadOnlyList<LocalAdventureMember> members,byte server=0)
    {
        if(members.Count>MaximumMembers)throw new ProtocolException("Too many adventure candidates");
        if(members.Count==0)return [1,0];
        var body=new byte[4+members.Count*MemberBytes];
        body[0]=body[1]=1;
        body[2]=server;
        body[3]=(byte)members.Count;
        for(int i=0;i<members.Count;i++)
        {
            var member=members[i];
            if(member.Id==0||!CanList(member.Name))throw new ProtocolException("Invalid adventure candidate");
            var row=body.AsSpan(4+i*MemberBytes,MemberBytes);
            BinaryPrimitives.WriteUInt32LittleEndian(row[4..],member.Proficiency);
            BinaryPrimitives.WriteUInt32LittleEndian(row[8..],member.Level);
            BinaryPrimitives.WriteUInt32LittleEndian(row[12..],member.Id);
            Text.GetBytes(member.Name,row[20..50]);
            BinaryPrimitives.WriteUInt16LittleEndian(row[50..],member.Awakening);
        }
        return body;
    }
}
