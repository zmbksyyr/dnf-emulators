using System.Buffers.Binary;

namespace Serve100.Protocol;

/// <summary>已穿戴的护石：Mode1 装备行和 N14 列表 3 使用。Sockets 为存档的八字节。</summary>
public sealed record LocalTalismanView(ushort Slot,uint Template,byte[] Sockets);

public enum LocalTalismanOp { Socket,Unsocket,Compound,AutoCompound,Refine,Retune,Exchange,Upgrade }
public sealed record LocalTalismanRequest(LocalTalismanOp Op)
{
    public byte Family {get;init;}
    public byte Mode {get;init;}
    public bool IncludeOwn {get;init;}
    public int Rarity {get;init;}
    public ushort[] Slots {get;init;}=[];
    public uint Template {get;init;}
    public uint Target {get;init;}
    public ushort? ToolSlot {get;init;}
    public uint Tool {get;init;}
}

/// <summary>
/// 护石符文栏（列表 46）与工坊请求。列表 46 的行来自成品服 20261222-002751 / 012611：
/// 153 字节，U16 槽、U32 模板、U32 数量恒为 1，护石孔位在 +114 起三个字节，符文全零。
/// 存档的八字节孔位对应行内 +112..119。
/// ACK 字段顺序已对照 100 客户端各处理函数；请求字段来自客户端发送函数，未有抓包样本。
/// </summary>
public static class LocalTalismanPackets
{
    public const byte List=46;
    public const int RowWidth=153,SocketOffset=112,SocketBytes=8;
    public static readonly ushort[] Opcodes=[1650,1651,1652,1766,1817,1818,1819,1820];

    public static LocalTalismanRequest Read(ushort opcode,ReadOnlySpan<byte> body)
    {
        int length=opcode switch {1650=>39,1651=>8,1652=>2,1766 or 1818=>21,1817=>20,1819=>19,1820=>24,
            _=>throw new ProtocolException("Unknown talisman operation")};
        // 原生请求补零到加密块，长度超出一个块的不是本请求。
        if(body.Length<length||body.Length>length+15||body[length..].IndexOfAnyExcept((byte)0)>=0)
            throw new ProtocolException("Invalid talisman request length or padding");
        body=body[..length];
        static ushort U16(ReadOnlySpan<byte> b,int at)=>BinaryPrimitives.ReadUInt16LittleEndian(b[at..]);
        static uint U32(ReadOnlySpan<byte> b,int at)=>BinaryPrimitives.ReadUInt32LittleEndian(b[at..]);
        static ushort Slot(ReadOnlySpan<byte> b,int at)
        {
            uint slot=U32(b,at);
            return slot<=short.MaxValue?(ushort)slot:throw new ProtocolException("Invalid talisman slot");
        }
        LocalTalismanRequest result;
        switch(opcode)
        {
            case 1650:
                if(U32(body,15)!=3)throw new ProtocolException("Rune compound requires three sources");
                uint tool=U32(body,33);
                bool paid=tool is not (0 or uint.MaxValue);
                result=new(LocalTalismanOp.Compound){Family=body[13],Mode=body[14],Rarity=(int)U32(body,19),
                    Slots=[U16(body,23),U16(body,25),U16(body,27)],Tool=paid?tool:0,ToolSlot=paid?U16(body,37):null};
                break;
            case 1651:result=new(LocalTalismanOp.Socket){Slots=[U16(body,0),U16(body,2)],Template=U32(body,4)};break;
            case 1652:result=new(LocalTalismanOp.Unsocket){Slots=[U16(body,0)]};break;
            case 1766:result=new(LocalTalismanOp.Refine){ToolSlot=Slot(body,13),Slots=[Slot(body,17)]};break;
            case 1817:
                if(body[15]>1)throw new ProtocolException("Invalid automatic rune compound flag");
                result=new(LocalTalismanOp.AutoCompound){Family=body[13],Mode=body[14],IncludeOwn=body[15]==1,Rarity=(int)U32(body,16)};
                break;
            case 1818:result=new(LocalTalismanOp.Retune){Slots=[U16(body,13)],Template=U32(body,15),ToolSlot=U16(body,19)};break;
            case 1819:result=new(LocalTalismanOp.Exchange){Slots=[U16(body,13)],Template=U32(body,15)};break;
            default:
                if(body[13]!=0)throw new ProtocolException("Invalid rune upgrade family");
                result=new(LocalTalismanOp.Upgrade){Slots=[U16(body,14)],Template=U32(body,16),Target=U32(body,20)};
                break;
        }
        if(result.Family>2||result.Mode>1||result.Rarity is <0 or >3||result.Slots.Distinct().Count()!=result.Slots.Length)
            throw new ProtocolException("Invalid talisman request fields");
        return result;
    }

    public static byte[] Row(ushort slot,uint template,ReadOnlySpan<byte> sockets)
    {
        var row=new byte[RowWidth];
        BinaryPrimitives.WriteUInt16LittleEndian(row,slot);
        BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(2),template);
        BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(6),1);
        if(sockets.Length is not (0 or SocketBytes))throw new ProtocolException("Invalid talisman sockets");
        sockets.CopyTo(row.AsSpan(SocketOffset));
        return row;
    }
    public static byte[] Inventory(IReadOnlyCollection<byte[]> rows)
    {
        if(rows.Count>329||rows.Any(r=>r.Length!=RowWidth))throw new ProtocolException("Invalid talisman inventory");
        var writer=new PacketWriter(3+RowWidth*rows.Count).U8(List).U16((ushort)rows.Count);
        foreach(var row in rows)writer.Raw(row);
        return writer.Bytes();
    }
    // N14 列表 3 只更新一格护石；空格沿用穿戴清空行 FFFFFFFF。
    public static byte[] Worn(ushort slot,LocalTalismanView? stone)
    {
        var row=stone is null?Row(slot,uint.MaxValue,[]):Row(slot,stone.Template,stone.Sockets);
        if(stone is null)row.AsSpan(6,4).Clear();
        return new PacketWriter(3+RowWidth).U8(3).U16(1).Raw(row).Bytes();
    }

    public static byte[] BoxOpened(ushort source,byte[] row)=>new PacketWriter(7+RowWidth).U8(1).U16(source).Raw(row).U32(0).Bytes();
    public static byte[] Socketed(ushort socket,uint template)=>new PacketWriter(7).U8(1).U16(socket).U32(template).Bytes();
    public static byte[] Unsocketed(ushort socket)=>new PacketWriter(3).U8(1).U16(socket).Bytes();
    public static byte[] Compounded(ushort slot,uint template,bool upgraded)
        =>new PacketWriter(8).U8(1).U16(slot).U32(template).U8(upgraded?(byte)1:(byte)0).Bytes();
    public static byte[] AutoCompounded(IReadOnlyCollection<(ushort Slot,uint Template,bool Upgraded)> results)
    {
        var writer=new PacketWriter(2+8*results.Count).U8(1).U8(checked((byte)results.Count));
        foreach(var item in results)writer.U16(item.Slot).U32(item.Template).U8(item.Upgraded?(byte)1:(byte)0).U8(0);
        return writer.Bytes();
    }
    public static byte[] Refined(ushort slot,uint template)=>new PacketWriter(13).U8(1).U32(template).U32(slot).U32(0).Bytes();
    public static byte[] Retuned()=>[1];
    public static byte[] Upgraded(ushort slot,uint template)=>Socketed(slot,template);
    public static byte[] Rejected(ushort opcode)=>new PacketWriter(3).U8(0).U16(opcode is 1651 or 1652?(ushort)23:(ushort)20).Bytes();
}
