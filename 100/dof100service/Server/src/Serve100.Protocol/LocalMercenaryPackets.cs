using System.Text;

namespace Serve100.Protocol;

public static class LocalMercenaryPackets
{
    private static readonly Encoding TextEncoding=CreateEncoding();
    private static Encoding CreateEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(54936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
    }

    public static int Read(ushort op,ReadOnlySpan<byte> body)
    {
        var reader=new PacketReader(body);
        switch(op)
        {
            case 1800 when body.Length==1:return reader.U8();
            case 1801 when body.Length==4:return reader.I32();
            case 1805 when body.IsEmpty:return 0;
            case 1795:
            {
                // 原生请求补零到 16 字节；有效内容为 I32 项目号 + U8 点数。
                if(body.Length>16||body.Length>5&&body[5..].IndexOfAnyExcept((byte)0)>=0)
                    throw new ProtocolException("Unexpected adventure trait request shape");
                Span<byte> padded=stackalloc byte[5];body[..Math.Min(5,body.Length)].CopyTo(padded);
                int index=System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(padded);
                byte points=padded[4];
                if(index is >=0 and <4&&points is >=1 and <=40||index==4&&points==0)return index<<8|points;
                throw new ProtocolException("Unexpected adventure trait request values");
            }
            case 1406 when body.Length==9:
                byte shop=reader.U8();
                uint item=reader.U32();
                int quantity=reader.I32();
                return shop==3 && item==10316361?quantity:-1;
            default:throw new ProtocolException("Unexpected mercenary request shape");
        }
    }

    public static byte[] Reply(ushort op,bool success,int addedTokens=0)
    {
        if(!success)return [0,1,0];
        return op switch
        {
            1805 when addedTokens>=0=>new PacketWriter(5).U8(1).I32(addedTokens).Bytes(),
            1800 or 1406=>[1],
            1795=>[1,(byte)(addedTokens>>8)],
            _=>throw new ProtocolException("Missing mercenary reply data")
        };
    }

    public static byte[] Recruited(IEnumerable<(int Id,int Grade,byte Job,byte Branch,bool Duplicate)> draws)
    {
        var rows=draws.ToArray();
        if(rows.Length is not (1 or 11))throw new ProtocolException("Invalid mercenary result count");
        var writer=new PacketWriter(5+17*rows.Length).U8(1).I32(rows.Length);
        foreach(var row in rows)
            writer.I32(row.Id).I32(row.Grade).I32(row.Job).I32(row.Branch).U8(row.Duplicate?(byte)1:(byte)0);
        return writer.Bytes();
    }

    // S0/1878：I32 剩余点数 + 四项等级各 U8，原生补零。
    public static byte[] Traits(int remaining,IReadOnlyList<int>? traits)
    {
        var writer=new PacketWriter(12).I32(remaining);
        for(int i=0;i<4;i++)writer.U8((byte)Math.Clamp(traits is {Count:4}?traits[i]:0,0,255));
        return writer.I32(0).Bytes();
    }

    public static byte[] Counters(int capsules,int goldRecruits,bool freeRecruit)
        =>new PacketWriter(11).I32(capsules).I32(goldRecruits).U8(1).U8(freeRecruit?(byte)1:(byte)0).U8(1).Bytes();

    public static (ushort Op,byte[] Body)[] State(
        IEnumerable<(int Id,int Grade,byte Job,byte Branch,int Level,int Power)> roles,
        int capsules,int goldRecruits,bool freeRecruit,
        IEnumerable<(int Id,string Name,byte Job,byte Branch,int Grade,int Level,int Power)> characters,
        long now,bool extended,int traitPoints=4,IReadOnlyList<int>? traits=null)
    {
        var players=characters.ToArray();
        var mercenaries=roles.OrderBy(x=>x.Id).ToArray();
        var members=new PacketWriter().I32(0).I32(players.Length);
        foreach(var p in players)WriteMember(members,p.Id,0,p.Name,p.Grade,p.Job,p.Branch,p.Level,p.Power);
        var roster=new PacketWriter().I32(0).I32(mercenaries.Length);
        foreach(var r in mercenaries)WriteMember(roster,0,r.Id,"",r.Grade,r.Job,r.Branch,r.Level,r.Power);
        var parties=new PacketWriter().I32(6);
        for(int i=0;i<6;i++)parties.I32(i).Raw(new byte[69]);
        List<(ushort Op,byte[] Body)> result=
        [
            (1880,members.Bytes()),(1882,roster.Bytes()),(1879,parties.Bytes()),
            (1883,Counters(capsules,goldRecruits,freeRecruit)),(1969,IdleConquest(now)),
            (1970,new PacketWriter().I64(30001).I64(30007).I64(30008).I64(30014).Raw(new byte[2016]).Bytes())
        ];
        if(extended)
        {
            result.Add((1878,Traits(traitPoints,traits)));
            var regions=new PacketWriter().I32(7).I32(0).I32(1).I32(10001).I32(8);
            for(int i=1;i<=8;i++)regions.I32(i).Raw(new byte[11]);
            result.Add((1881,regions.Bytes()));
        }
        return result.ToArray();
    }

    private static void WriteMember(PacketWriter writer,int character,int mercenary,string name,
        int grade,byte job,byte branch,int level,int power)
    {
        byte[] encoded;
        try{encoded=TextEncoding.GetBytes(name);}
        catch(EncoderFallbackException){throw new ProtocolException("Invalid adventure character name");}
        if(encoded.Length>30)throw new ProtocolException("Adventure character name too long");
        writer.U8(character==0?(byte)0:(byte)1).I32(character).I32(mercenary)
            .Raw(encoded).Raw(new byte[30-encoded.Length]).I32(grade).U8(job).U8(branch)
            .I32(level).I32(0).I32(power).Raw(new byte[12]);
    }

    // Two regions, each with twenty fixed-width slots. Only the seven available dungeons
    // in each region have identities. No ongoing runs, rewards or completed stages.
    private static byte[] IdleConquest(long now)
    {
        var writer=new PacketWriter().I32(0);
        for(int region=1;region<=2;region++)
        {
            writer.I32(region).I32(0);
            for(int i=1;i<=7;i++)
                writer.I64(0).I32(30000+7*(region-1)+i).I32(0).I64(now).I64(now).Raw(new byte[168]);
            writer.Raw(new byte[13*200]);
        }
        return writer.Bytes();
    }
}
