using System.Buffers.Binary;

namespace Dnf100.Multiplayer;

// Main inventory rows differ from the worn rows in USERINFO. Keep these
// private to the owner; only a native-confirmed equip publishes one row.
internal sealed class NativeMainEquipment
{
    private const int RowLength=153;
    private readonly Dictionary<ushort,byte[]> rows=[];

    internal bool Observe(ushort opcode,ReadOnlySpan<byte> body,Action<ushort>? updated=null)
    {
        int header=opcode switch {13=>5,14=>3,_=>0};
        if(header==0 || body.Length<header || body[0]!=0)return false;
        int count=BinaryPrimitives.ReadUInt16LittleEndian(body[(header-2)..]);
        int logical=header+count*RowLength;
        if(count>512 || !NativeWire.HasInventoryPadding(opcode,body,logical))return false;
        var seen=new HashSet<ushort>();
        for(int i=0;i<count;i++)if(!seen.Add(Slot(body.Slice(header+i*RowLength,RowLength))))return false;
        if(opcode==13)rows.Clear();
        for(int i=0;i<count;i++)
        {
            var source=body.Slice(header+i*RowLength,RowLength);
            ushort slot=Slot(source);
            updated?.Invoke(slot);
            if(BinaryPrimitives.ReadInt32LittleEndian(source[2..])>0 && source[93]==255)
                rows[slot]=source.ToArray();
            else rows.Remove(slot);
        }
        return true;
    }

    internal void Clear() => rows.Clear();
    internal void Remove(ushort slot) => rows.Remove(slot);

    internal byte[]? WornRow(ushort sourceSlot,uint item,ushort wornSlot)
    {
        if(wornSlot is <12 or >25 || !rows.TryGetValue(sourceSlot,out var source) ||
            BinaryPrimitives.ReadUInt32LittleEndian(source.AsSpan(2))!=item)return null;
        return ProjectRow(source,wornSlot);
    }

    // The ordinary fields are shared by native avatar and creature rows.
    // Their family-specific bytes are inserted by NativeSpecialEquipment.
    internal static byte[]? ProjectRow(ReadOnlySpan<byte> source,ushort wornSlot)
    {
        if(source.Length<153 || wornSlot>36 || source[13]!=0)return null;
        int sockets=source[60],options=source[71];
        if(sockets>2 || options>3 || source[81]!=0 || source[82]!=(options==0?0:255))return null;
        int extra=sockets*4+(options==0?0:options*3+2);
        var worn=new byte[115+extra];
        worn[0]=(byte)wornSlot;
        source.Slice(2,11).CopyTo(worn.AsSpan(1));
        source.Slice(14,8).CopyTo(worn.AsSpan(22));
        source.Slice(56,4).CopyTo(worn.AsSpan(31));
        worn[35]=(byte)sockets;
        source.Slice(61,sockets*4).CopyTo(worn.AsSpan(36));
        int cursor=38+sockets*4;
        worn[cursor++]=(byte)options;
        for(int i=0;i<options;i++)
        {
            worn[cursor++]=source[72+i];
            worn[cursor++]=source[75+i];
            worn[cursor++]=source[78+i];
        }
        if(options!=0){worn[cursor++]=source[81];worn[cursor]=255;}
        worn[45+extra]=255;
        worn[48+extra]=source[96];
        source.Slice(114,5).CopyTo(worn.AsSpan(74+extra));
        foreach(var (offset,width) in Sections)worn[offset+extra]=width;
        return worn;
    }

    private static readonly (int Offset,byte Width)[] Sections=[(49,4),(57,8),(70,5),(79,1),(84,1),(89,1),(98,4),(106,5)];
    private static ushort Slot(ReadOnlySpan<byte> row) => BinaryPrimitives.ReadUInt16LittleEndian(row);
}
