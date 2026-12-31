using System.Buffers.Binary;

namespace Serve100.Protocol;

public sealed record LocalWeiyangCraftRequest(ushort Opcode,(ushort Slot,uint Template)[] Items,
    ushort? MaterialSlot,byte Mode);

public static class LocalWeiyangCraftPackets
{
    private const int CoreSize=153;

    // CN100 042118 / 234256: 12 opaque bytes before the craft fields. Only
    // C1783 carries an extra cost-mode byte. C1823 has a four-byte zero tail;
    // the sacrifice comes from list 47 even though that tail is zero.
    public static LocalWeiyangCraftRequest Read(ushort opcode,ReadOnlySpan<byte> body)
    {
        var (length,padded,count)=opcode switch
        {
            1783=>(34,40,2),
            1784=>(25,32,1),
            1822=>(45,48,4),
            1823=>(29,32,1),
            _=>throw new ProtocolException("Unknown Weiyang craft operation")
        };
        RequireLength(body,length,padded);
        var reader=new PacketReader(body[12..length]);
        byte prefix=reader.U8();
        byte mode=opcode==1783?reader.U8():prefix;
        if(mode>1)throw new ProtocolException("Invalid Weiyang craft mode");
        var items=new (ushort Slot,uint Template)[count];
        uint limit=opcode is 1822 or 1823?100u:200u;
        for(int i=0;i<count;i++)
        {
            uint slot=reader.U32(),template=reader.U32();
            if(slot>=limit||template is 0 or uint.MaxValue)
                throw new ProtocolException("Invalid Weiyang craft item");
            items[i]=((ushort)slot,template);
        }
        if(items.Select(x=>x.Slot).Distinct().Count()!=count
            ||opcode==1783&&items[0].Slot/100!=items[1].Slot/100)
            throw new ProtocolException("Repeated or incompatible Weiyang craft slots");
        ushort? material=null;
        if(opcode!=1822)
        {
            uint slot=reader.U32();
            if(slot>short.MaxValue||opcode==1823&&(slot>=200||reader.U32()!=0))
                throw new ProtocolException("Invalid Weiyang craft material");
            material=(ushort)slot;
        }
        reader.End();
        return new(opcode,items,material,mode);
    }

    public static EquipmentMoveRequest ReadMove(ReadOnlySpan<byte> body)
    {
        RequireLength(body,28,32);
        var move=RequestParser.Move(body[..28]);
        // C19 is an exchange: either endpoint may be the empty one.
        // 成品服 20261221-233256 #2638：司南在容器 48 内换格，规则相同，只有 100 格。
        int last=move.SourceList==48?99:208;
        if(move.SourceList is not (47 or 48)||move.DestinationList!=move.SourceList||move.SourceSlot>last||move.DestinationSlot>last
            ||move.SourceSlot==move.DestinationSlot||move.SourceInstance==0&&move.DestinationInstance==0
            ||move.SourceInstance==uint.MaxValue||move.DestinationInstance==uint.MaxValue
            ||move.Count!=0||move.DestinationStack!=0||move.ActorIndex!=uint.MaxValue||move.State0!=0||move.State1!=0)
            throw new ProtocolException("Invalid Weiyang inventory exchange");
        return move;
    }

    public static LocalDisassemblyRequest ReadDisassembly(ReadOnlySpan<byte> body)
    {
        if(body.Length<8||body[0]!=47||body[7] is <1 or >56)
            throw new ProtocolException("Invalid Weiyang disassembly list or count");
        int length=8+2*body[7];
        // C26 与普通装备共用 56 槽数组，实际个数由第 8 字节给出。
        // 保留末项为 0 的真实槽号，声明范围以外只允许零填充。
        if((body.Length!=length&&body.Length!=((length+7)&~7)&&body.Length!=((length+15)&~15)
            &&body.Length is not (120 or 128))||body[length..].IndexOfAnyExcept((byte)0)>=0)
            throw new ProtocolException("Invalid Weiyang disassembly body length or padding");
        var reader=new PacketReader(body[..length]);
        byte list=reader.U8();
        ushort tool=reader.U16();
        uint npc=reader.U32();
        var slots=new ushort[reader.U8()];
        for(int i=0;i<slots.Length;i++)slots[i]=reader.U16();
        reader.End();
        if(tool!=ushort.MaxValue||slots.Any(s=>s>=200)||slots.Distinct().Count()!=slots.Length)
            throw new ProtocolException("Invalid Weiyang disassembly source");
        return new(list,tool,npc,slots);
    }

    // Probe candidates may truncate real zero-valued slots. Only accept the
    // complete logical payload or the complete native zero-padded block.
    private static void RequireLength(ReadOnlySpan<byte> body,int length,int padded)
    {
        if((body.Length!=length&&body.Length!=padded)||body[length..].IndexOfAnyExcept((byte)0)>=0)
            throw new ProtocolException("Invalid Weiyang body length or padding");
    }

    // N14 is list/count followed by complete 153-byte cores. Do not pass these
    // through an ordinary 119-byte inventory projection: it loses the options.
    public static byte[] Delta(byte list,IReadOnlyList<byte[]> cores)
    {
        int capacity=list switch {47=>209,48=>100,_=>throw new ProtocolException("Invalid Weiyang list")};
        if(cores.Count>capacity)throw new ProtocolException("Too many Weiyang items");
        var writer=new PacketWriter(3+CoreSize*cores.Count).U8(list).U16((ushort)cores.Count);
        var seen=new HashSet<ushort>();
        foreach(var core in cores)
        {
            if(core.Length!=CoreSize)throw new ProtocolException("Invalid Weiyang item core");
            ushort slot=BinaryPrimitives.ReadUInt16LittleEndian(core);
            if(slot>=capacity||!seen.Add(slot))throw new ProtocolException("Invalid or repeated Weiyang item slot");
            writer.Raw(core);
        }
        return writer.Bytes();
    }

    public static byte[] Deleted(ushort slot)
    {
        if(slot>208)throw new ProtocolException("Invalid Weiyang deletion slot");
        var core=new byte[CoreSize];
        BinaryPrimitives.WriteUInt16LittleEndian(core,slot);
        BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(2),uint.MaxValue);
        return core;
    }

    // The common craft ACK keeps success=1 even for a rejected action.
    public static byte[] Reply(ushort slot)=>Result(0,slot);
    public static byte[] Rejected()=>Result(4,-1);
    private static byte[] Result(int error,int slot)
        =>new PacketWriter(16).U8(1).I32(error).I32(slot).Raw(new byte[7]).Bytes();
}
