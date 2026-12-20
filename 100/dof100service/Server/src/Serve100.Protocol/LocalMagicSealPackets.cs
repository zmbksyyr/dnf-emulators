using System.Buffers.Binary;

namespace Serve100.Protocol;

public readonly record struct LocalMagicSealRequest(ushort EquipmentSlot,ushort ScrollSlot);
public readonly record struct LocalMagicSealModifyRequest(ushort EquipmentSlot,byte Index);
public readonly record struct LocalMagicSealModificationView(byte Index,byte Seed,LocalMagicSealOptionView Option);
public readonly record struct LocalMagicSealOptionView(byte Id,byte FirstRatio,byte SecondRatio);

/// <summary>Matched100 command393 and the random-option portion of inventory119.</summary>
public static class LocalMagicSealPackets
{
    // Native03B2CF28..03B2CF61 writes command393 followed by exactly two U16 values.
    public static LocalMagicSealRequest ReadUnseal(ReadOnlySpan<byte> body)
    {
        if(body.Length!=4)throw new ProtocolException("Magic-seal request requires equipment and scroll slots");
        return new(BinaryPrimitives.ReadUInt16LittleEndian(body),BinaryPrimitives.ReadUInt16LittleEndian(body[2..]));
    }

    // 37.9.13 03B49E80..03B49EC8 writes U16 slot, U16 zero, U8 option index.
    public static LocalMagicSealModifyRequest ReadModify(ReadOnlySpan<byte> body)
    {
        if(body.Length!=5||BinaryPrimitives.ReadUInt16LittleEndian(body[2..])!=0||body[4]>2)
            throw new ProtocolException("Invalid magic-seal modification request");
        return new(BinaryPrimitives.ReadUInt16LittleEndian(body),body[4]);
    }

    // Native032D5130 reads count, three parallel option arrays, seed and changed index.
    // The two values are percentages, not the item's level or a final attribute value.
    public static byte[] UnsealedCore(ReadOnlySpan<byte> core,IReadOnlyList<LocalMagicSealOptionView> options,byte seed,
        LocalMagicSealModificationView? modification=null)
    {
        if(core.Length!=119 || options.Count is <1 or >3 || options.Any(o=>o.Id==0 || o.FirstRatio>100 || o.SecondRatio>100)
            || options.Select(o=>o.Id).Distinct().Count()!=options.Count)
            throw new ProtocolException("Magic-seal result requires one to three distinct bounded options");
        // An existing option/change payload is not a sealed source. Do not silently overwrite it.
        if(core.Slice(0x47,16).IndexOfAnyExcept((byte)0)>=0)
            throw new ProtocolException("Magic-seal source already contains option state");
        var result=core.ToArray();result[0x47]=checked((byte)options.Count);
        for(int i=0;i<options.Count;i++)
        {
            result[0x48+i]=options[i].Id;result[0x4B+i]=options[i].FirstRatio;result[0x4E+i]=options[i].SecondRatio;
        }
        result[0x51]=seed;result[0x52]=byte.MaxValue;
        // 032F162E..032F169C marks the original entry and reads its replacement separately.
        if(modification is {} change)
        {
            if(change.Index>=options.Count||change.Option.Id==0||change.Option.FirstRatio>100||change.Option.SecondRatio>100
                ||options.Where((_,i)=>i!=change.Index).Any(o=>o.Id==change.Option.Id))
                throw new ProtocolException("Invalid magic-seal replacement option");
            result[0x52]=change.Index;result[0x53]=change.Seed;result[0x54]=change.Option.Id;
            result[0x55]=change.Option.FirstRatio;result[0x56]=change.Option.SecondRatio;
        }
        return result;
    }
}
