using System.Buffers.Binary;
using System.Text;

namespace Serve100.Protocol;

/// <summary>已领过奖励的角色行。Id 只要求非零。</summary>
public sealed record LocalWeeklyMissionRow(uint Id,string Name);

// 活动 2615“每周任务”。全部来自客户端反编译，没有成品服字节；说明见 Docs/Modules/WeeklyMission.md。
// 请求 C1917 共 21 字节：前 13 字节未初始化、I32 固定 0、I32 档位 0..4。
// 应答 13 字节：成功标志 U8、I32 0（弹出“奖励已发送”）、其余为零。
// 状态 N2110 共 225 字节：点数 I32、当前角色五档已领 U8×5、8 组任务（任务号、进度、零）、3 组角色行 40 字节。
public static class LocalWeeklyMissionPackets
{
    public const ushort ClaimOpcode=1917,StateOpcode=2110;
    public const int ClaimLength=21,StateLength=225,Grades=5,Missions=8,Rows=3;
    private static readonly Encoding NameEncoding=CreateEncoding();
    private static Encoding CreateEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(54936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
    }
    public static int ReadClaim(ReadOnlySpan<byte> body)
        =>body.Length==ClaimLength&&BinaryPrimitives.ReadInt32LittleEndian(body[13..])==0
            &&BinaryPrimitives.ReadInt32LittleEndian(body[17..]) is >=0 and <Grades and var grade?grade
            :throw new ProtocolException("Invalid weekly mission claim request");
    public static byte[] Claimed(bool success)
    {
        var body=new byte[13];body[0]=success?(byte)1:(byte)0;return body;
    }
    public static byte[] State(int points,byte grades,IReadOnlyList<int> progress,IReadOnlyList<LocalWeeklyMissionRow> rows)
    {
        if(progress.Count!=Missions||rows.Count>Rows||rows.Any(row=>row.Id==0))throw new ProtocolException("Weekly mission state shape is invalid");
        var writer=new PacketWriter(StateLength).I32(points);
        for(int i=0;i<Grades;i++)writer.U8((byte)(grades>>i&1));
        for(int i=0;i<Missions;i++)writer.I32(i+1).I32(progress[i]).I32(0);
        for(int i=0;i<Rows;i++)
        {
            var name=new byte[32];
            if(i<rows.Count)
            {
                byte[] text;
                try{text=NameEncoding.GetBytes(rows[i].Name);}
                catch(EncoderFallbackException){throw new ProtocolException("Weekly mission character name is not encodable");}
                if(text.Length is 0 or >31)throw new ProtocolException("Weekly mission character name length is invalid");
                text.CopyTo(name,0);
            }
            writer.I32(0).U32(i<rows.Count?rows[i].Id:0).Raw(name);
        }
        return writer.Bytes();
    }
}
