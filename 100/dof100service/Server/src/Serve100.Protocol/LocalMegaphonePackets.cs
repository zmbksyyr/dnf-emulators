using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Serve100.Protocol;

public static class LocalMegaphonePackets
{
    public const ushort LinkedRequest=416,LinkedNotice=358,PlainNotice=118;
    private const int LinkSize=206;
    private static readonly Encoding Gbk=StrictGbk();
    private static Encoding StrictGbk()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
    }
    public static byte[] ChannelRejected()=>[0,0x46,1,0,0,0,0,0,0,0,0,0,0,0,0,0];
    public static byte[] Accepted()=>[1,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0];
    public static bool IsMode(byte mode)=>mode is 11 or 12 or 13 or 61 or 77;
    public static bool TryRead(ReadOnlySpan<byte> body,out ushort slot,out byte[] text)
        =>TryRead(body,false,out slot,out text,out _);

    // C416 shares C17's header. Its last item includes real zero bytes, so the
    // native length probe must select the exact end of the last 206-byte row.
    public static bool TryRead(ReadOnlySpan<byte> body,bool linked,out ushort slot,out byte[] text,out byte[] links)
    {
        slot=0;text=[];links=[];
        if(body.Length<12||!IsMode(body[0])||body[1]!=0||body[2]!=0)return false;
        uint source=BinaryPrimitives.ReadUInt32LittleEndian(body[3..]);
        int count=BinaryPrimitives.ReadInt32LittleEndian(body[7..]);
        if(source is not (>=3 and <=8 or >=65 and <=120)||count is <1 or >256||body.Length<11+count)return false;
        var message=body.Slice(11,count);
        var tail=body[(11+count)..];
        if(linked)
        {
            if(!LinkedText(message,tail))return false;
            links=tail.ToArray();
        }
        else if(tail.Length>15||tail.IndexOfAnyExcept((byte)0)>=0||!Plain(message))return false;
        slot=(ushort)source;text=message.ToArray();return true;
    }

    public static bool LinkedText(ReadOnlySpan<byte> text,ReadOnlySpan<byte> links)
    {
        if(text.Length is <1 or >256||links.IsEmpty||links[0]==0||links.Length!=1+links[0]*LinkSize||text[0]!=0x7f)return false;
        // Initial marker, then pairs of markers around [item names]. Names
        // themselves can contain brackets, for example the [活动] suffix.
        var rest=text[1..];
        for(int i=0;i<links[0];i++)
        {
            int start=rest.IndexOf((byte)0x7f);
            if(start<0)return false;
            rest=rest[(start+1)..];
            int end=rest.IndexOf((byte)0x7f);
            if(end<3||rest[0]!='['||rest[end-1]!=']')return false;
            rest=rest[(end+1)..];
        }
        if(rest.Contains((byte)0x7f))return false;
        Span<byte> visible=stackalloc byte[text.Length];
        text.Replace(visible,(byte)0x7f,(byte)' ');
        return Plain(visible);
    }

    public static (uint Template,uint Quality,byte Reinforcement,ushort Durability) ReadLink(ReadOnlySpan<byte> links,int index)
    {
        var row=links.Slice(1+index*LinkSize,LinkSize);
        return (BinaryPrimitives.ReadUInt32LittleEndian(row[4..]),BinaryPrimitives.ReadUInt32LittleEndian(row[8..]),
            row[12],BinaryPrimitives.ReadUInt16LittleEndian(row[14..]));
    }
    private static bool Plain(ReadOnlySpan<byte> bytes)
    {
        try
        {
            string value=Gbk.GetString(bytes);
            return !string.IsNullOrWhiteSpace(value)&&!value.Any(c=>char.IsControl(c)||c is '<' or '>' or '\u2028' or '\u2029'
                ||char.GetUnicodeCategory(c) is UnicodeCategory.Format or UnicodeCategory.PrivateUse)
                &&bytes.SequenceEqual(Gbk.GetBytes(value));
        }
        catch(ArgumentException){return false;}
    }
    // 服务器自己发的世界喇叭。客户端见到发送人是自己会扣背包里的喇叭，所以用不会分配给角色的编号。
    public const ushort SystemActor=ushort.MaxValue-1;
    public static byte[] System(string text,byte channel)
    {
        var body=new List<byte>(256);
        foreach(var rune in text.EnumerateRunes())
        {
            byte[] bytes;
            try{bytes=Gbk.GetBytes(rune.ToString());}catch(EncoderFallbackException){bytes=[(byte)'?'];}
            if(!Plain([(byte)'a',..bytes]))bytes=[(byte)'?'];
            if(body.Count+bytes.Length>256)break;
            body.AddRange(bytes);
        }
        return Notice(11,SystemActor,channel,LocalChannelInformationPackets.ServerGroup,"系统播报",body.ToArray(),"系统播报");
    }
    /// <summary>服务器主动发的带物品链接世界喇叭（N358）。text 必须已含 \x7f 锚点，links 为 1+206*n 字节。</summary>
    public static byte[] SystemLinked(byte[] text,byte channel,ReadOnlySpan<byte> links)
        =>Notice(11,SystemActor,channel,LocalChannelInformationPackets.ServerGroup,"系统播报",text,"系统播报",links);
    public static byte[] Notice(byte mode,ushort actor,byte channel,byte group,string sender,byte[] text,string adventure,
        ReadOnlySpan<byte> links=default)
    {
        byte[] name=Gbk.GetBytes(sender),team;
        try{team=Gbk.GetBytes(adventure);}catch(EncoderFallbackException){team=[];}
        if(!IsMode(mode)||actor is 0 or ushort.MaxValue||channel==0||name.Length is <1 or >30||!Plain(name)
            ||text.Length is <1 or >256||!(links.IsEmpty?Plain(text):LinkedText(text,links)))throw new ProtocolException("Invalid megaphone");
        if(team.Length is <1 or >30||!Plain(team))team=Gbk.GetBytes("本地冒险团");
        return new PacketWriter().U8(mode).U16(group).U8(channel).U16(actor).Block(name).Block(text).Raw(links).Block(team).Bytes();
    }
}
