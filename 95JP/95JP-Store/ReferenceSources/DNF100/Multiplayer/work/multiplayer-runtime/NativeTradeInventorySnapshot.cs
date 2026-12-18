using System.Buffers.Binary;

namespace Dnf100.Multiplayer;

// Private native inventory projection. Trade commands never mutate this authoritative copy.
internal sealed class NativeTradeInventorySnapshot
{
    private readonly SortedDictionary<ushort,byte[]> rows=[];
    private readonly SortedDictionary<ushort,byte[]> auxiliaryRows=[];
    internal int Expansion {get;private set;}
    internal bool Ready {get;private set;}
    internal string? InvalidReason {get;private set;}="No full native snapshot";
    internal IEnumerable<KeyValuePair<ushort,byte[]>> Rows=>rows;

    internal void Clear(string reason="No full native snapshot"){rows.Clear();auxiliaryRows.Clear();Ready=false;InvalidReason=reason;}
    internal void Observe(ushort opcode,ReadOnlySpan<byte> body)
    {
        int header=opcode==13?5:opcode==14?3:0;
        if(header==0||body.Length<header||body[0]!=0){Clear("Native main header differs");return;}
        int count=BinaryPrimitives.ReadUInt16LittleEndian(body[(header-2)..]),logical=header+153*count;
        if(count>512||!NativeWire.HasInventoryPadding(opcode,body,logical)){Clear($"Native inventory framing differs: rows={count}, bytes={body.Length}");return;}
        var pending=new Dictionary<ushort,byte[]>();
        for(int i=0;i<count;i++){
            var row=body.Slice(header+153*i,153);ushort slot=BinaryPrimitives.ReadUInt16LittleEndian(row);
            // Auxiliary UI rows stay available for native refreshes and outside trade quotes.
            if(slot is >=363 and <=374)
            {
                // Native shared-material UI updates may include both a
                // cleared row and a replacement for the same auxiliary slot.
                pending[slot]=row.ToArray();
                continue;
            }
            if(slot>351||!pending.TryAdd(slot,row.ToArray())){Clear($"Native inventory slot invalid or repeated: {slot}");return;}
        }
        if(opcode==13){rows.Clear();auxiliaryRows.Clear();Expansion=BinaryPrimitives.ReadUInt16LittleEndian(body[1..]);Ready=Expansion is 0 or 8 or 16 or 24;InvalidReason=Ready?null:$"Unknown expansion {Expansion}";}
        if(!Ready)return;
        foreach(var (slot,row) in pending){if(slot>351){auxiliaryRows[slot]=row;continue;}if(slot<3||BinaryPrimitives.ReadInt32LittleEndian(row.AsSpan(2))>0)rows[slot]=row;else rows.Remove(slot);}
        if(!rows.TryGetValue(0,out var gold)||BinaryPrimitives.ReadInt32LittleEndian(gold.AsSpan(2))!=0)Clear("Native inventory lacks its gold row");
    }
    internal NativeTradeInventorySnapshot Copy()
    {
        var copy=new NativeTradeInventorySnapshot{Expansion=Expansion,Ready=Ready,InvalidReason=InvalidReason};
        foreach(var (slot,row) in rows)copy.rows.Add(slot,row.ToArray());
        foreach(var (slot,row) in auxiliaryRows)copy.auxiliaryRows.Add(slot,row.ToArray());
        return copy;
    }
    internal bool Same(NativeTradeInventorySnapshot other)=>Ready&&other.Ready&&Expansion==other.Expansion&&rows.Count==other.rows.Count&&
        rows.All(pair=>other.rows.TryGetValue(pair.Key,out var row)&&pair.Value.AsSpan().SequenceEqual(row));

    internal bool MatchesGoldChange(NativeTradeInventorySnapshot other,int delta)
    {
        if(!Ready||!other.Ready||Expansion!=other.Expansion||rows.Count!=other.rows.Count)return false;
        var expected=Copy();
        var gold=expected.rows[0].AsSpan(6,4);
        long amount=(long)BinaryPrimitives.ReadInt32LittleEndian(gold)+delta;
        if(amount is <0 or >int.MaxValue)return false;
        BinaryPrimitives.WriteInt32LittleEndian(gold,(int)amount);
        return expected.Same(other);
    }
    internal byte[] Body()
    {
        if(!Ready)throw new InvalidOperationException("Native trade inventory is not current");
        int count=rows.Count+auxiliaryRows.Count;
        var body=new byte[5+153*count];BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1),checked((ushort)Expansion));
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(3),checked((ushort)count));int offset=5;
        foreach(var row in rows.Values.Concat(auxiliaryRows.Values)){row.CopyTo(body,offset);offset+=153;}return body;
    }
}
