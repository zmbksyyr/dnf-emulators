using System.Buffers.Binary;

namespace Serve100.Protocol;

public sealed record LocalRaidSquadRow(bool IsEventApc,int EventApcId,int CharacterId,int[] Skills);

/// <summary>
/// 小队模式精锐编成的 531 字节记录：0x0D u16 种类、0x0F 四个 u8 是否剧情角色、0x13 四个 i32 剧情角色号、
/// 0x23 四个 i32 角色号（空位和剧情角色为 -1）、0x33 四组各 30 个 i32 技能。前 13 字节样本全 0。
/// </summary>
public static class LocalRaidSquadPackets
{
    public const ushort SaveOpcode=1718,StateOpcode=1762;
    public const int RecordBytes=531,Slots=4,Skills=30;

    public static (int Kind,LocalRaidSquadRow?[] Rows) Read(ReadOnlySpan<byte> body)
    {
        if(body.Length<RecordBytes||body[RecordBytes..].IndexOfAnyExcept((byte)0)>=0)throw new ProtocolException("Invalid raid squad length");
        int kind=BinaryPrimitives.ReadUInt16LittleEndian(body[0x0D..]);
        if(kind is <1 or >3)throw new ProtocolException("Invalid raid squad kind");
        var rows=new LocalRaidSquadRow?[Slots];
        for(int i=0;i<Slots;i++)
        {
            byte flag=body[0x0F+i];
            int apc=BinaryPrimitives.ReadInt32LittleEndian(body[(0x13+4*i)..]),character=BinaryPrimitives.ReadInt32LittleEndian(body[(0x23+4*i)..]);
            if(flag>1||flag==1&&(apc<=0||character>0))throw new ProtocolException("Invalid raid squad member");
            if(flag==0&&character<=0)continue;
            var skills=new int[Skills];
            for(int n=0;n<Skills;n++)skills[n]=BinaryPrimitives.ReadInt32LittleEndian(body[(0x33+4*(i*Skills+n))..]);
            rows[i]=new(flag==1,flag==1?apc:0,flag==1?0:character,skills);
        }
        return (kind,rows);
    }

    /// <summary>N1762：u8 套数 + 每套 531 字节。客户端收到后先清空再装入，因此要带上全部已保存的种类。</summary>
    public static byte[] State(IReadOnlyCollection<(int Kind,LocalRaidSquadRow?[] Rows)> squads)
    {
        if(squads.Count==0)return new byte[16];
        if(squads.Count>3)throw new ProtocolException("Too many raid squads");
        var body=new byte[1+RecordBytes*squads.Count];
        body[0]=(byte)squads.Count;
        int at=1;
        foreach(var (kind,rows) in squads)
        {
            if(kind is <1 or >3||rows.Length!=Slots)throw new ProtocolException("Invalid raid squad");
            var record=body.AsSpan(at,RecordBytes);at+=RecordBytes;
            BinaryPrimitives.WriteUInt16LittleEndian(record[0x0D..],(ushort)kind);
            for(int i=0;i<Slots;i++)
            {
                var row=rows[i];
                BinaryPrimitives.WriteInt32LittleEndian(record[(0x23+4*i)..],row is {IsEventApc:false}?row.CharacterId:-1);
                if(row is null)continue;
                if(row.Skills.Length!=Skills)throw new ProtocolException("Invalid raid squad skills");
                record[0x0F+i]=row.IsEventApc?(byte)1:(byte)0;
                BinaryPrimitives.WriteInt32LittleEndian(record[(0x13+4*i)..],row.EventApcId);
                for(int n=0;n<Skills;n++)BinaryPrimitives.WriteInt32LittleEndian(record[(0x33+4*(i*Skills+n))..],row.Skills[n]);
            }
        }
        return body;
    }
}
