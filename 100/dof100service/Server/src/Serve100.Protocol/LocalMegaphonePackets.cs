using System.Buffers.Binary;
using System.Text;

namespace Serve100.Protocol;

public static class LocalMegaphonePackets
{
    private static readonly Encoding Gbk=StrictGbk();
    private static Encoding StrictGbk()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
    }
    public static byte[] ChannelRejected()=>[0,0x46,1,0,0,0,0,0,0,0,0,0,0,0,0,0];
    public static byte[] Accepted()=>[1,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0];
    public static bool IsMode(byte mode)=>mode is 11 or 12 or 13 or 61;
    public static bool TryRead(ReadOnlySpan<byte> body,out ushort slot,out byte[] text)
    {
        slot=0;text=[];
        if(body.Length is <12 or >282||!IsMode(body[0])||body[1]!=0||body[2]!=0)return false;
        uint source=BinaryPrimitives.ReadUInt32LittleEndian(body[3..]);
        int count=BinaryPrimitives.ReadInt32LittleEndian(body[7..]);
        if(source is not (>=3 and <=8 or >=65 and <=120)||count is <1 or >256||body.Length<11+count
            ||body.Length-11-count>15||body[(11+count)..].IndexOfAnyExcept((byte)0)>=0)return false;
        var message=body.Slice(11,count);
        if(!Plain(message))return false;
        slot=(ushort)source;text=message.ToArray();return true;
    }
    private static bool Plain(ReadOnlySpan<byte> bytes)
    {
        try
        {
            string value=Gbk.GetString(bytes);
            return !string.IsNullOrWhiteSpace(value)&&!value.Any(c=>char.IsControl(c)||c is '<' or '>' or '\u2028' or '\u2029'
                ||char.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.Format or System.Globalization.UnicodeCategory.PrivateUse)
                &&bytes.SequenceEqual(Gbk.GetBytes(value));
        }
        catch(ArgumentException){return false;}
    }
    public static byte[] Notice(byte mode,ushort actor,byte channel,byte group,string sender,byte[] text,string adventure)
    {
        byte[] name=Gbk.GetBytes(sender),team;
        try{team=Gbk.GetBytes(adventure);}catch(EncoderFallbackException){team=[];}
        if(!IsMode(mode)||actor is 0 or ushort.MaxValue||channel==0||name.Length is <1 or >30||!Plain(name)
            ||text.Length is <1 or >256||!Plain(text))throw new ProtocolException("Invalid megaphone");
        if(team.Length is <1 or >30||!Plain(team))team=Gbk.GetBytes("本地冒险团");
        return new PacketWriter().U8(mode).U16(group).U8(channel).U16(actor).Block(name).Block(text).Block(team).Bytes();
    }
}
