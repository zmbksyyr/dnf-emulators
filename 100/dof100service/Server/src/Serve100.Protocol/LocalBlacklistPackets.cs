using System.Buffers.Binary;

namespace Serve100.Protocol;

/// <summary>
/// 黑名单（按冒险团屏蔽）。C118 添加、C119 移除：dstr 名字(≤30)、U8 区、dstr 冒险团名(≤16)；
/// C1530 改备注：dstr 冒险团名、dstr 备注(≤40)，客户端自己先改界面，不等应答；
/// C120 进城时查询整表：U8 1、U16 行数、每行带 3 字节加入日期。空表沿用原来的 C120 应答。
/// </summary>
public static class LocalBlacklistPackets
{
    public const ushort AddOpcode=118,RemoveOpcode=119,ListOpcode=120,NoteOpcode=1530;
    public const int NameMaximumBytes=30,GroupMaximumBytes=16,NoteMaximumBytes=40;
    public const byte Failure=20;
    public sealed record Row(byte[] Name,byte Job,byte GrowType,byte Region,byte[] Group,byte[] Note,DateOnly Added);
    public sealed record Request(byte[] Name,byte Region,byte[] Group);

    private static byte[] Text(ReadOnlySpan<byte> body,ref int at,int maximum)
    {
        if(at+4>body.Length)throw new ProtocolException("Blacklist text is missing");
        int length=BinaryPrimitives.ReadInt32LittleEndian(body[at..]);
        if(length<0||length>maximum||at+4+length>body.Length)throw new ProtocolException("Blacklist text is outside the native range");
        var text=body.Slice(at+4,length);
        if(text.IndexOfAnyInRange((byte)0,(byte)31)>=0)throw new ProtocolException("Blacklist text contains control bytes");
        at+=4+length;return text.ToArray();
    }
    private static void End(ReadOnlySpan<byte> body,int at)
    {
        if(body[at..].IndexOfAnyExcept((byte)0)>=0)throw new ProtocolException("Blacklist request tail is not native padding");
    }
    public static Request ReadEdit(ReadOnlySpan<byte> body)
    {
        int at=0;var name=Text(body,ref at,NameMaximumBytes);
        if(at>=body.Length)throw new ProtocolException("Blacklist region is missing");
        byte region=body[at++];var group=Text(body,ref at,GroupMaximumBytes);End(body,at);
        if(name.Length==0&&group.Length==0)throw new ProtocolException("Blacklist request names nobody");
        return new(name,region,group);
    }
    public static (byte[] Group,byte[] Note) ReadNote(ReadOnlySpan<byte> body)
    {
        int at=0;var group=Text(body,ref at,GroupMaximumBytes);var note=Text(body,ref at,NoteMaximumBytes);End(body,at);
        // 客户端把备注当格式串显示。
        if(group.Length==0||note.AsSpan().IndexOf((byte)'%')>=0)throw new ProtocolException("Blacklist note is outside the native range");
        return (group,note);
    }
    private static PacketWriter Write(PacketWriter writer,Row row,bool dated)
    {
        if(row.Name.Length is <1 or >NameMaximumBytes||row.Group.Length is <1 or >GroupMaximumBytes||row.Note.Length>NoteMaximumBytes)
            throw new ProtocolException("Blacklist row is outside the native range");
        writer.Block(row.Name);
        if(dated)writer.U8(checked((byte)(row.Added.Year-1900))).U8((byte)(row.Added.Month-1)).U8((byte)row.Added.Day);
        return writer.U8(row.Job).U8(row.GrowType).U8(row.Region).Block(row.Group).Block(row.Note);
    }
    public static byte[] List(IReadOnlyList<Row> rows)
    {
        var writer=new PacketWriter().U8(1).U16(checked((ushort)rows.Count));
        foreach(var row in rows)Write(writer,row,true);
        return writer.Bytes();
    }
    public static byte[] Added(Row row)=>Write(new PacketWriter().U8(1),row,false).Bytes();
    public static byte[] Removed(ReadOnlySpan<byte> group)=>new PacketWriter().U8(1).U32(1).Block(group).Bytes();
    public static byte[] Rejected()=>[0,Failure,0];
}
