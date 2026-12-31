using System.Buffers.Binary;
using System.Collections.Immutable;

namespace Serve100.Protocol;

public sealed record LocalDiscardRow(uint Action,ushort Slot,uint Template,uint Count);
public sealed record LocalDiscardRequest(uint List,uint Context,byte State,ImmutableArray<LocalDiscardRow> Rows);

/// <summary>Native C18 length-delimited protobuf. This is not the reference finalized16 view.</summary>
public static class LocalInventoryDiscardPackets
{
    public static LocalDiscardRequest Read(ReadOnlySpan<byte> body)
    {
        if(body.Length is <5 or >4096)throw new ProtocolException("Invalid inventory discard protobuf length");
        uint declared=BinaryPrimitives.ReadUInt32LittleEndian(body);
        if(declared is <1 or >4092 || declared>(uint)(body.Length-5))
            throw new ProtocolException("Invalid inventory discard protobuf length");
        int total=5+(int)declared;
        // Native frames pad the protobuf tail to an eight-byte boundary.
        if(total!=body.Length && body[total..].IndexOfAnyExcept((byte)0)>=0)
            throw new ProtocolException("Invalid inventory discard protobuf length");
        var message=body[4..(total-1)];int offset=0;uint list=0,context=0;bool hasList=false,hasContext=false;
        var rows=ImmutableArray.CreateBuilder<LocalDiscardRow>();
        while(offset<message.Length)
        {
            uint tag=Varint(message,ref offset);
            if(tag==16 && !hasList){list=Varint(message,ref offset);hasList=true;}
            else if(tag==32 && !hasContext){context=Varint(message,ref offset);hasContext=true;}
            else if(tag==26 && rows.Count<64)
            {
                uint size=Varint(message,ref offset);
                if(size>(uint)(message.Length-offset))throw new ProtocolException("Truncated inventory discard entry");
                var entry=message.Slice(offset,(int)size);offset+=(int)size;
                uint[] values=new uint[4];int seen=0,at=0;
                while(at<entry.Length)
                {
                    uint field=Varint(entry,ref at);
                    if(field is not (8 or 16 or 24 or 32))throw new ProtocolException("Unknown inventory discard entry field");
                    int index=(int)(field/8)-1,bit=1<<index;
                    if((seen&bit)!=0)throw new ProtocolException("Duplicate inventory discard entry field");
                    values[index]=Varint(entry,ref at);seen|=bit;
                }
                if(seen!=15 || values[1]>ushort.MaxValue)throw new ProtocolException("Incomplete inventory discard entry");
                rows.Add(new(values[0],(ushort)values[1],values[2],values[3]));
            }
            else throw new ProtocolException("Unknown or repeated inventory discard field");
        }
        if(!hasList || !hasContext || rows.Count==0)throw new ProtocolException("Inventory discard requires complete nonempty entries");
        return new(list,context,body[total-1],rows.ToImmutable());
    }
    // AF044 ACK18 ->33A49B0: protobuf field1=list, field2 entries of
    // slot/count/action, field3=result. The consumer deletes count units,
    // not an absolute remaining quantity. A complete N13 follows this ACK.
    public static byte[] Accepted(IReadOnlyList<LocalDiscardRow> rows)
    {
        if(rows.Count is <1 or >64 || rows.Any(r=>r.Action!=1 || r.Count==0))throw new ProtocolException("Invalid committed discard projection");
        return AcceptedRows(rows);
    }
    // IRDCharacter::useSkill uses the same RETURN consumer with operation2.
    // Equipment effects (operation3, or5 for the crystal contract) echo their own
    // operation and may debit any of the six fixed shared crystal slots.
    // Keep ordinary discard's whitelist independent of this committed cost path.
    public static byte[] SkillMaterialAccepted(IReadOnlyList<LocalDiscardRow> rows)
    {
        if(rows.Count!=1||rows[0] is not {Count:>0 and <=int.MaxValue} row
            ||row is not {Action:2,Slot:367,Template:3037}
                &&(row.Action is not (3 or 5)||(row.Slot,row.Template) is not
                    ((363,3033) or (364,3034) or (365,3035) or (366,3036) or (367,3037) or (368,3262))))
            throw new ProtocolException("Invalid committed colorless skill cost projection");
        return AcceptedRows(rows);
    }
    private static byte[] AcceptedRows(IReadOnlyList<LocalDiscardRow> rows)
    {
        var message=new List<byte>{8,0};
        foreach(var row in rows)
        {
            var entry=new List<byte>{8};Write(entry,row.Slot);entry.Add(16);Write(entry,row.Count);entry.Add(24);Write(entry,row.Action);
            message.Add(18);Write(message,(uint)entry.Count);message.AddRange(entry);
        }
        message.AddRange([24,0]);var result=new byte[5+message.Count];result[0]=1;
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(1),(uint)message.Count);message.CopyTo(result,5);return result;
    }
    // The native consumer parses protobuf even when the common flag is zero.
    // 成品服差分（174）：C18 拒绝固定回 U16=0x0013 且 protobuf field3=0x13
    // （三种拒绝原因都如此：物品规则不允许、空槽、非法 state）。
    public static byte[] Rejected()=>[0,0x13,0,4,0,0,0,8,0,24,0x13];
    private static uint Varint(ReadOnlySpan<byte> bytes,ref int offset)
    {
        uint value=0;
        for(int shift=0;shift<=28;shift+=7)
        {
            if(offset==bytes.Length)throw new ProtocolException("Truncated inventory discard varint");
            byte part=bytes[offset++];if(shift==28 && (part&0xf0)!=0)throw new ProtocolException("Inventory discard varint overflow");
            value|=(uint)(part&127)<<shift;
            if((part&128)==0)
            {if(shift>0 && part==0)throw new ProtocolException("Noncanonical inventory discard varint");return value;}
        }
        throw new ProtocolException("Unterminated inventory discard varint");
    }
    private static void Write(List<byte> bytes,uint value)
    {while(value>=128){bytes.Add((byte)((value&127)|128));value>>=7;}bytes.Add((byte)value);}
}
