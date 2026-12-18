using System.Buffers.Binary;

namespace Dnf100.Multiplayer.Raids;

internal static class RaidRewardCards100Wire
{
    internal const ushort FirstNotice=1448, SecondNotice=1449;
    internal const ushort SkipMovie=586, Cards=587, Movie=588, MovieReport=651;
    internal readonly record struct Row(uint Template,uint Quantity,uint Extra);
    internal readonly record struct CardItem(byte Type,int Template,ushort Quantity,bool Flag=false,uint Extra=0,uint Detail=0);
    internal sealed record CardMember(ushort Actor,string Name,byte Status,byte Style,CardItem[] Items);

    internal static byte[] PhaseMovie(int phase,byte channel=67,uint? clearSeconds=null)
    {
        byte stage=checked((byte)(phase-1));
        // The original N588 reader at 2d3e855 consumes a u32 elapsed time
        // after stage. The small values in the native guide captures are seconds.
        byte[] body=[0,stage,0,0,0,0,0,0,0,(byte)(channel==76?0:1)];
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(2),clearSeconds??(channel==76?
            throw new InvalidDataException("Ozma reward presentation needs its committed clear time"):2u));
        return body;
    }

    internal enum MovieAction:byte { Skip, Completed }
    internal static MovieAction? ReadMovieAction(ReadOnlySpan<byte> body)=>body.Length is >=1 and <=16&&
        body[0]<=1&&body[1..].IndexOfAnyExcept((byte)0)<0?(MovieAction)body[0]:null;

    internal static byte[] Limit(int template,int earned,int maximum)
    {
        var body=new byte[14];
        body[0]=1;
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(2),template);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(6),earned);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(10),maximum);
        return body;
    }

    // Original 100 N587 reader 2d40020 and native guide capture r138.
    internal static byte[] WriteCards(byte kind,IReadOnlyList<CardMember> rows)
    {
        if(kind is not (0 or 1 or 3)||rows.Count is <1 or >20||rows.Select(row=>row.Actor).Distinct().Count()!=rows.Count)
            throw new InvalidDataException("Raid reward card roster differs");
        using var buffer=new MemoryStream();
        using var writer=new BinaryWriter(buffer);
        writer.Write(kind);writer.Write((byte)rows.Count);
        foreach(var row in rows)
        {
            if(row.Actor is 0 or ushort.MaxValue||row.Items.Length>byte.MaxValue)
                throw new InvalidDataException("Raid reward card row differs");
            writer.Write(row.Actor);writer.Write(row.Status);
            RaidClient100LobbyPackets.WriteText(writer,row.Name,30);
            writer.Write(row.Style);writer.Write((byte)row.Items.Length);
            foreach(var item in row.Items)
            {
                if(item.Template<=0||item.Quantity==0)throw new InvalidDataException("Raid reward card item differs");
                writer.Write(item.Type);writer.Write(item.Template);writer.Write(item.Quantity);
                writer.Write(item.Flag);writer.Write(item.Extra);writer.Write(item.Detail);
            }
        }
        return buffer.ToArray();
    }

    internal static (byte Kind,int Count,int ItemCount) CardShape(ReadOnlySpan<byte> body)
    {
        if(body.Length<2||body[0] is not (0 or 1 or 3)||body[1]>20)throw new InvalidDataException("Raid reward card header differs");
        int offset=2,items=0;
        for(int i=0;i<body[1];i++)
        {
            if(body.Length-offset<9)throw new InvalidDataException("Raid reward card row is truncated");
            int length=BinaryPrimitives.ReadInt32LittleEndian(body[(offset+3)..]);
            if(length is <1 or >30||body.Length-offset-9<length)throw new InvalidDataException("Raid reward card name width differs");
            int count=body[offset+8+length];
            offset+=9+length+16*count;
            if(offset>body.Length)throw new InvalidDataException("Raid reward card item row is truncated");
            items+=count;
        }
        if(body.Length-offset>=16||body[offset..].IndexOfAnyExcept((byte)0)>=0)
            throw new InvalidDataException("Raid reward card has invalid tail bytes");
        return (body[0],body[1],items);
    }

    // The CN100 readers at 23adb10 and 23adca0 read a u16 row count
    // followed by three u32 values per row. Confirmed by r138's native
    // Sirocco final settlement, before the N574 result state changes.
    internal static Row[] Read(ReadOnlySpan<byte> body)
    {
        if(body.Length<2)throw new InvalidDataException("Native raid card notice lacks its row count");
        int count=BinaryPrimitives.ReadUInt16LittleEndian(body),logical=2+12*count;
        if(body.Length<logical||body.Length-logical>=16||body[logical..].IndexOfAnyExcept((byte)0)>=0)
            throw new InvalidDataException("Native raid card notice has invalid rows or cipher padding");
        var rows=new Row[count];
        for(int i=0;i<count;i++)
        {
            var entry=body.Slice(2+12*i,12);
            rows[i]=new(BinaryPrimitives.ReadUInt32LittleEndian(entry),BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]),
                BinaryPrimitives.ReadUInt32LittleEndian(entry[8..]));
        }
        return rows;
    }
}
