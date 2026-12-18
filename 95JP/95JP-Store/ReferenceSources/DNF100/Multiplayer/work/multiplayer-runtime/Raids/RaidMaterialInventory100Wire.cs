using System.Buffers.Binary;

namespace Dnf100.Multiplayer.Raids;

internal static class RaidMaterialInventory100Wire
{
    internal const byte ListType=44;
    private const int HeaderLength=3,RowLength=153,Capacity=64;
    internal readonly record struct Slot(ushort Index,int Template,int Quantity);

    // N13 for the account raid-material bag omits the main bag's expansion
    // field. r143 confirms the complete row against the native persisted core.
    internal static Slot[] Read(ReadOnlySpan<byte> body)
    {
        if(body.Length<HeaderLength||body[0]!=ListType)
            throw new InvalidDataException("Native raid material list header differs");
        int count=BinaryPrimitives.ReadUInt16LittleEndian(body[1..]),length=HeaderLength+RowLength*count;
        if(count>Capacity||!NativeWire.HasInventoryPadding(13,body,length))
            throw new InvalidDataException("Native raid material list framing differs");
        var slots=new Slot[count];
        var seen=new HashSet<ushort>();
        for(int i=0;i<count;i++)
        {
            var row=body.Slice(HeaderLength+RowLength*i,RowLength);
            ushort index=BinaryPrimitives.ReadUInt16LittleEndian(row);
            int item=BinaryPrimitives.ReadInt32LittleEndian(row[2..]),quantity=BinaryPrimitives.ReadInt32LittleEndian(row[6..]);
            if(index>=Capacity||item<=0||quantity<0||!seen.Add(index))
                throw new InvalidDataException("Native raid material slot differs");
            slots[i]=new(index,item,quantity);
        }
        return slots;
    }
}
