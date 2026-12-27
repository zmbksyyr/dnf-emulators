using System.Text;

namespace Serve100.Protocol;

/// <summary>100 版冒险团好友。角色好友 N273 与冒险团好友 N1364 是两份独立名单。</summary>
public static class LocalAccountFriendPackets
{
    public const ushort Add=1431,Accept=1432,Delete=1433,RefuseCancel=1434,Update=1435,UpdateGroups=1675;
    public const ushort List=1364,Requests=1365,Deleted=1366,Groups=1690;
    public sealed record Edit(string Name="",byte Group=0,string Memo="",string Message="",byte Action=0,
        (byte Icon,string Name)[]? Groups=null);
    public sealed record Row(string Name,string Character,byte Level,byte Job,byte Grow,ushort Channel,
        string Memo,byte Group,uint OfflineSeconds);
    private static readonly Encoding Names=CreateEncoding();
    private static Encoding CreateEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(54936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
    }
    private static string Text(ReadOnlySpan<byte> bytes)
    {
        if(bytes.IndexOfAnyInRange((byte)0,(byte)31)>=0)throw new ProtocolException("Invalid friend text");
        try{return Names.GetString(bytes);}
        catch(DecoderFallbackException){throw new ProtocolException("Invalid friend encoding");}
    }
    private static string Field(ref PacketReader r,int limit)
    {
        if(r.Remaining<4)throw new ProtocolException("Missing friend text");
        return Text(r.Block(limit));
    }
    private static byte Byte(ref PacketReader r)=>r.Remaining>0?r.U8():throw new ProtocolException("Missing friend field");

    public static Edit Read(ushort opcode,ReadOnlySpan<byte> body)
    {
        if(opcode==UpdateGroups)
        {
            if(body.Length<61||body[61..].IndexOfAnyExcept((byte)0)>=0)throw new ProtocolException("Invalid friend groups");
            var groups=new (byte,string)[4];
            for(int i=0;i<4;i++)
            {
                var slot=body.Slice(17+11*i,11);
                int length=slot.IndexOf((byte)0);
                if(length<0)throw new ProtocolException("Invalid friend group name");
                groups[i]=(body[13+i],Text(slot[..length]));
            }
            return new(Groups:groups);
        }
        var r=new PacketReader(body);
        byte action=opcode==RefuseCancel?Byte(ref r):(byte)0;
        string name=Field(ref r,16).Trim();
        if(name.Length==0)throw new ProtocolException("Missing adventure name");
        Edit edit=opcode switch
        {
            Add=>new(name,Message:Field(ref r,40),Group:Byte(ref r),Memo:Field(ref r,40)),
            Accept=>new(name,Byte(ref r),Field(ref r,40)),
            Delete=>new(name),
            RefuseCancel when action is 4 or 5=>new(name,Action:action),
            Update=>new(name,Memo:Field(ref r,40),Group:Byte(ref r)),
            _=>throw new ProtocolException("Invalid friend operation")
        };
        if(edit.Group>4||r.Raw(r.Remaining).IndexOfAnyExcept((byte)0)>=0)throw new ProtocolException("Invalid friend edit");
        return edit;
    }

    public static byte[] Accepted(ushort opcode,string name,Edit edit)
    {
        var w=new PacketWriter().U8(1);
        if(opcode==UpdateGroups)return w.Bytes();
        if(opcode==RefuseCancel)w.U8(edit.Action);
        w.Block(Names.GetBytes(name));
        if(opcode is Add or Accept)w.U8(edit.Group).Block(Names.GetBytes(edit.Memo));
        if(opcode==Update)w.Block(Names.GetBytes(edit.Memo)).U8(edit.Group);
        return w.Bytes();
    }

    public static byte[] GroupList(IEnumerable<(byte Icon,string Name)> groups)
    {
        var w=new PacketWriter();
        foreach(var (icon,name) in groups)w.U8(icon).Block(Names.GetBytes(name));
        return w.Bytes();
    }

    public static byte[] RequestList(IReadOnlyList<(bool Sent,string Name,string Message,uint Expires)> rows)
    {
        var w=new PacketWriter().U8(checked((byte)rows.Count));
        foreach(var row in rows)
            w.U8(row.Sent?(byte)1:(byte)0).Block(Names.GetBytes(row.Name)).Block(Names.GetBytes(row.Message)).U32(row.Expires);
        return w.Bytes();
    }

    public static byte[] FriendList(IReadOnlyList<Row> rows)
    {
        var w=new PacketWriter().U8(checked((byte)rows.Count));
        foreach(var row in rows)
            w.U16(0).U8(LocalChannelInformationPackets.ServerGroup).Block(Names.GetBytes(row.Character))
                .U8(row.Level).U8(row.Job).U8(row.Grow).U16(row.Channel)
                .Block(Names.GetBytes(row.Name)).Block(Names.GetBytes(row.Memo)).U32(row.OfflineSeconds)
                .U8(row.Channel==0?(byte)1:(byte)0).U8(row.Group).U8(0).U32(0);
        return w.Bytes();
    }

    public static byte[] Removed(string name)=>new PacketWriter().Block(Names.GetBytes(name)).Bytes();
}
