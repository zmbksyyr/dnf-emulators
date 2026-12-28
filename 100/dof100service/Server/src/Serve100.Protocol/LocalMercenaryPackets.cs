using System.Buffers.Binary;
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
            case 1833 when body.Length==104:
            case 1834 or 1835 when body.Length==8:
                reader.I32();
                return reader.I32();
            // C1798 编队：u32 队号 + 69 字节队伍行；C1793 开战：72 字节，首字段区域；C1794 结束：u32。
            case 1798 when body.Length>=73:
                int slot=reader.I32();
                return slot is >=0 and <6?slot:throw new ProtocolException("Invalid squad party slot");
            // C1799 编队改名：u32 队号、i32 名字字节数、GB18030 名字。
            case 1799 when body.Length>=9:return reader.I32();
            // C1802 佣兵使用成长胶囊：u8 区、u32 角色、u32 佣兵、i32 份数；C1836 只有前三段。
            case 1802 when body.Length>=13:
                reader.U8();reader.U32();reader.U32();
                return reader.I32();
            case 1836 when body.Length>=9:
                // 未选角色时允许 0 或 0xFFFFFFFF。选人由业务层按两个无符号编号判断。
                reader.U8();reader.U32();reader.U32();
                return 0;
            // C1804 关闭加百利商店：空体（典藏），成品服空体回 fail1 → 无摊位。
            case 1804 when body.IsEmpty:return 0;
            // C1803 加百利购买：u32 商品模板号。
            case 1803 when body.Length>=4:return reader.I32();
            case 1793 when body.Length>=68:return reader.I32();
            case 1794 when body.Length>=4:return reader.I32();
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
            1802 or 1836 or 1804 or 1803 or 1491=>[1],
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

    public static byte[] Counters(int capsules,int goldRecruits,bool freeRecruit)
        =>new PacketWriter(11).I32(capsules).I32(goldRecruits).U8(1).U8(freeRecruit?(byte)1:(byte)0).U8(1).Bytes();

    // N1878：i32 剩余 SP + 四项能力等级各 u16。
    public static byte[] TraitState(int remaining,IReadOnlyList<int> levels)
    {
        if(remaining<0||levels.Count!=4||levels.Any(level=>level is <0 or >short.MaxValue))
            throw new ProtocolException("Invalid adventure trait state");
        var writer=new PacketWriter(12).I32(remaining);
        foreach(int level in levels)writer.U16((ushort)level);
        return writer.Bytes();
    }

    /// <summary>N1881 与 N1969 用到的当日属性：今日限定区域、八个普通区域、十四个讨伐地下城。</summary>
    public sealed record DailyAttributes(int LimitedRegion,IReadOnlyList<byte[]> Normal,IReadOnlyList<byte[]> Conquest);

    public readonly record struct Member(int Id,int Grade,byte Job,byte Branch,int Level,int Power,
        int Experience,int ClaimedLevel,string Name="",int ReadyAt=0);

    public sealed record ConquestRow(int Area,int Position,int Dungeon,bool Cleared,byte[] Attributes,
        int Started,int Ends,int Online,int Last,int Score,bool Ready,byte[] Seats,
        uint Reward,uint Quantity,int Rubies,uint Box);
    public sealed record ConquestView(int Area,IReadOnlyList<ConquestRow> Rows,IReadOnlyDictionary<int,int> Claims);

    public static (ushort Op,byte[] Body)[] State(
        IEnumerable<Member> roles,
        int capsules,int goldRecruits,bool freeRecruit,
        IEnumerable<Member> characters,
        long now,DailyAttributes daily,IReadOnlyDictionary<int,byte[]>? parties=null,ConquestView? conquest=null)
    {
        var players=characters.ToArray();
        var mercenaries=roles.OrderBy(x=>x.Id).ToArray();
        var members=new PacketWriter().I32(0).I32(players.Length);
        foreach(var p in players)WriteMember(members,p,true);
        var roster=new PacketWriter().I32(0).I32(mercenaries.Length);
        foreach(var r in mercenaries)WriteMember(roster,r,false);
        var partyRows=new PacketWriter().I32(6);
        for(int i=0;i<6;i++)
        {
            byte[] row=parties?.GetValueOrDefault(i)??new byte[69];
            if(row.Length!=69)throw new ProtocolException("Invalid squad party row");
            partyRows.I32(i).Raw(row);
        }
        return
        [
            (1880,members.Bytes()),(1882,roster.Bytes()),(1879,partyRows.Bytes()),
            (1883,Counters(capsules,goldRecruits,freeRecruit)),(1969,Conquest(now,daily.Conquest,conquest)),
            (1970,ConquestCounts(conquest))
        ];
    }

    // N1881：i32 今日限定区域、i32 限定已通关次数、i32 普通开放到、i32 困难开放到、i32 8，
    // 然后每区 i32 区域、i32 普通最高层、i32 困难最高层、三个属性。
    public static byte[] Regions(DailyAttributes daily,IReadOnlyDictionary<int,int>? floors=null)
    {
        if(daily.Normal.Count!=8||daily.Normal.Any(row=>row.Length!=3))throw new ProtocolException("Invalid region attributes");
        int Highest(int key)=>floors?.GetValueOrDefault(key)??0;
        int Open(int start)
        {
            int count=0;
            while(count<7&&Highest(start+count)==50)count++;
            return start+count;
        }
        var regions=new PacketWriter(140).I32(daily.LimitedRegion).I32(0).I32(Open(1)).I32(Open(10001)).I32(8);
        for(int i=1;i<=8;i++)regions.I32(i).I32(Highest(i)).I32(Highest(10000+i)).Raw(daily.Normal[i-1]);
        return regions.Bytes();
    }

    public static byte[] Gabriel(int opens,uint item,int purchased,int price)
    {
        int count=item==0?0:1;
        var packet=new PacketWriter().I32(count).I32(opens).I32(count);
        if(item!=0)packet.U32(item).I32(purchased).I32(price);
        return packet.Bytes();
    }

    // N1880 / N1882 共用 69 字节行。+49 为累计经验，+61 为已领取的最高等级。
    private static void WriteMember(PacketWriter writer,Member member,bool hero)
    {
        byte[] encoded;
        try{encoded=TextEncoding.GetBytes(member.Name);}
        catch(EncoderFallbackException){throw new ProtocolException("Invalid adventure character name");}
        if(encoded.Length>30)throw new ProtocolException("Adventure character name too long");
        writer.U8(hero?(byte)1:(byte)0).I32(hero?member.Id:0).I32(hero?0:member.Id)
            .Raw(encoded).Raw(new byte[30-encoded.Length]).I32(member.Grade).U8(member.Job).U8(member.Branch)
            .I32(member.Level).I32(member.Experience).I32(member.Power).I32(0).I32(member.ClaimedLevel).I32(member.ReadyAt);
    }

    private static byte[] ConquestCounts(ConquestView? view)
    {
        var writer=new PacketWriter(2048);
        foreach(int group in new[]{30001,30007,30008,30014})writer.I32(group).I32(view?.Claims.GetValueOrDefault(group)??0);
        return writer.Raw(new byte[2016]).Bytes();
    }

    // N1969 每区 4008 字节。上半区每行 200 字节，下半区保留。出战属性固定到派遣日。
    private static byte[] Conquest(long now,IReadOnlyList<byte[]> attributes,ConquestView? view)
    {
        if(attributes.Count!=14||attributes.Any(row=>row.Length is <3 or >5))throw new ProtocolException("Invalid conquest attributes");
        var writer=new PacketWriter().I32(view?.Area??0);
        for(int region=1;region<=2;region++)
        {
            writer.I32(region).I32(0);
            for(int i=1;i<=7;i++)
            {
                var row=attributes[7*(region-1)+i-1];
                writer.I64(0).I32(30000+7*(region-1)+i).I32(0).I64(now).I64(now).Raw(new byte[16]);
                foreach(byte attribute in row)writer.I32(attribute);
                writer.Raw(new byte[152-4*row.Length]);
            }
            writer.Raw(new byte[13*200]);
        }
        var data=writer.Bytes();
        if(view==null)return data;
        foreach(var stage in view.Rows)
        {
            int offset=4+(stage.Area-1)*4008+8+stage.Position*200;
            void Put(int index,int value)=>BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(offset+index),value);
            Put(8,stage.Dungeon);
            Put(28,1);
            Put(40,stage.Cleared?1:0);
            if(stage.Seats.Length==0)continue;
            Put(0,1);
            Put(12,stage.Started);
            Put(16,stage.Ends);
            Put(20,stage.Online);
            Put(24,stage.Last);
            Put(32,stage.Score);
            for(int i=0;i<stage.Attributes.Length;i++)Put(48+i*4,stage.Attributes[i]);
            Put(68,stage.Ready?2:1);
            stage.Seats.CopyTo(data,offset+72);
            if(!stage.Ready)continue;
            Put(176,(int)stage.Reward);
            Put(180,10316361);
            Put(184,(int)stage.Box);
            Put(188,(int)stage.Quantity);
            Put(192,stage.Rubies);
            Put(196,1);
        }
        return data;
    }
}
