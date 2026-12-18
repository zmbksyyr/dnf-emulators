using System.Buffers.Binary;

namespace Dnf100.Multiplayer;

// Native 100 avatar inventory uses 199-byte rows; creature inventory uses
// 153-byte rows and a different N13 header. These remain owner-private.
internal sealed class NativeSpecialEquipment
{
    private readonly Dictionary<(byte Container,ushort Slot),byte[]> rows=[];

    internal bool Observe(ushort opcode,ReadOnlySpan<byte> body,Action<ushort> updated)
    {
        if(body.IsEmpty || body[0] is not (1 or 7) || opcode is not (13 or 14))return false;
        byte container=body[0];int header=opcode==13&&container==1?5:3;
        int width=container==1?199:153;
        if(body.Length<header)return false;
        int count=U16(body,header-2),logical=header+count*width;
        if(count>512 || !NativeWire.HasInventoryPadding(opcode,body,logical))return false;
        var seen=new HashSet<ushort>();
        for(int i=0;i<count;i++)if(!seen.Add(U16(body,header+i*width)))return false;
        if(opcode==13)Clear(container);
        for(int i=0;i<count;i++)
        {
            var row=body.Slice(header+i*width,width);ushort slot=U16(row,0);
            updated(slot);
            if(U32(row,2) is >0 and <int.MaxValue && row[93]==255)rows[(container,slot)]=row.ToArray();
            else rows.Remove((container,slot));
        }
        return true;
    }

    internal byte[]? WornRow(byte container,ushort sourceSlot,uint item,ushort wornSlot)
    {
        if(!Fits(container,wornSlot) || !rows.TryGetValue((container,sourceSlot),out var row) || U32(row,2)!=item)return null;
        return ProjectRow(row,wornSlot);
    }

    internal static bool Fits(byte container,ushort slot) => container switch {1=>slot<=11,7=>slot is 26 or 33,_=>false};

    internal static byte[]? ProjectRow(ReadOnlySpan<byte> source,ushort slot)
    {
        bool avatar=slot<=11,pet=slot is 26 or 33;
        if(!avatar&&!pet)return null;
        // A nonzero clear-avatar ID needs PVF clone metadata to distinguish
        // its two appearance fields. Do not guess that metadata.
        if(avatar&&(source.Length!=199 || U32(source,153)!=30 || U32(source,187)!=4 || U32(source,195)!=0))return null;
        if(pet&&source.Length!=153)return null;
        var core=NativeMainEquipment.ProjectRow(source,slot);
        if(core is null)return null;
        int extra=avatar?42:4;
        var result=new byte[core.Length+extra];
        core.AsSpan(0,30).CopyTo(result);
        source.Slice(avatar?153:22,extra).CopyTo(result.AsSpan(30));
        core.AsSpan(30).CopyTo(result.AsSpan(30+extra));
        return result;
    }

    internal void Remove(byte container,ushort slot)=>rows.Remove((container,slot));
    internal void Clear(byte container){foreach(var key in rows.Keys.Where(k=>k.Container==container).ToArray())rows.Remove(key);}
    internal void Clear()=>rows.Clear();
    private static ushort U16(ReadOnlySpan<byte> b,int at)=>BinaryPrimitives.ReadUInt16LittleEndian(b[at..]);
    private static uint U32(ReadOnlySpan<byte> b,int at)=>BinaryPrimitives.ReadUInt32LittleEndian(b[at..]);
}
