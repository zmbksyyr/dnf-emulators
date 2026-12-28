using System.Text;

namespace Serve100.Protocol;

public static class LocalWeeklyPanelPackets
{
    static LocalWeeklyPanelPackets()=>Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    private static Encoding Text=>Encoding.GetEncoding(54936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
    public static string[] Read(ushort opcode,ReadOnlySpan<byte> body)
    {
        if(opcode==781&&body.Length==1||opcode==783&&body.Length==5)return [];
        if(opcode!=782||body.Length<3||body[1]>28||body[2] is <1 or >14)throw new ProtocolException("Weekly request");
        var reader=new PacketReader(body[3..]);
        var names=new string[body[2]];
        for(int n=0;n<names.Length;n++)
        {
            var raw=reader.Block(29);
            if(raw.IsEmpty||raw.Contains((byte)0))throw new ProtocolException("Weekly character");
            try{names[n]=Text.GetString(raw);}
            catch(DecoderFallbackException){throw new ProtocolException("Weekly encoding");}
            if(!Text.GetBytes(names[n]).AsSpan().SequenceEqual(raw))throw new ProtocolException("Weekly name");
        }
        reader.End();
        return names;
    }
    private static PacketWriter Name(PacketWriter output,string name)
    {
        byte[] bytes=Text.GetBytes(name);
        if(bytes.Length is <1 or >29||name.Contains('\0'))throw new ProtocolException("Weekly roster");
        return output.I32(bytes.Length).Raw(bytes);
    }
    public static byte[] Roster(byte region,IReadOnlyList<(string Name,bool Current,byte Level,byte Job,byte Growth)> members)
    {
        var w=new PacketWriter().U8(region).U8(checked((byte)members.Count));
        foreach(var row in members)
            Name(w,row.Name).U8(row.Current?(byte)1:(byte)0).U16(row.Level).U8(row.Job)
                .U8(row.Job is 9 or 10?(byte)1:(byte)(row.Growth&15)).U8((byte)((row.Growth>>4)&7)).U8(0);
        return w.Bytes();
    }
    // N706 03451DE0 固定读 0xfc 字节。周、日为 28 个 int，末尾 28 个可用标记。
    public static byte[] Counts(byte region,IReadOnlyList<(string Name,(byte Column,int Week,int Day)[] Columns)> members)
    {
        var w=new PacketWriter().U8(region).U8(checked((byte)members.Count));
        foreach(var row in members)
        {
            Name(w,row.Name);
            var weeks=new int[28];var days=new int[28];var enabled=new byte[28];
            foreach(var (index,week,day) in row.Columns){weeks[index]=week;days[index]=day;enabled[index]=1;}
            foreach(int value in weeks)w.I32(value);
            foreach(int value in days)w.I32(value);
            w.Raw(enabled);
        }
        return w.Bytes();
    }
}
