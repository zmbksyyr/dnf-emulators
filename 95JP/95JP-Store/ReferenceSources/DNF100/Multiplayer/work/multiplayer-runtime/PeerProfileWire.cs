using System.Buffers.Binary;

namespace Dnf100.Multiplayer;

// N2 mode 3 uses the public reader at 3752010. It shares the EXP, stat,
// equipment and name-tag readers with mode 1, but skips the private switching
// registration and uses a different header and trailer.
internal static class PeerProfileWire
{
    private const int BindingActorOffset = 26;
    private const int EquipmentOffset = 130;
    private const int EquipmentRowBytes = 115;

    internal static byte[]? ProjectBinding(ReadOnlySpan<byte> binding, ushort actor) => ProjectBinding(binding,actor,out _);

    // When the optional/private suffix is unsupported, publish only independently bounded public fields.
    // All offsets through the stat block are shared by every certified mode-1 binding.
    internal static byte[]? PublicSummary(ReadOnlySpan<byte> binding,ushort actor,byte group,byte channel,bool currentEquipment)
    {
        if(actor is 0 or ushort.MaxValue||binding.Length<EquipmentOffset+1||binding[0]!=1||U16(binding,1)!=1||
           binding[3]!=group||binding[4]!=channel||U16(binding,BindingActorOffset)!=actor||U32(binding,36)!=89)return null;
        int end=EquipmentOffset+1;
        bool equipped=currentEquipment&&TryEquipmentRows(binding,out _,out end);
        byte mask=(byte)(binding[129]&0x3b);
        using var storage=new MemoryStream();using var writer=new BinaryWriter(storage);
        writer.Write((byte)3);writer.Write((ushort)1);writer.Write(group);writer.Write(channel);
        writer.Write(0u);writer.Write((ushort)0);
        foreach(byte bit in new byte[]{8,16,32})writer.Write((byte)((mask&bit)!=0?1:0));
        writer.Write(0u);
        writer.Write(binding[BindingActorOffset..129]);writer.Write(mask);
        if(equipped)writer.Write(binding[EquipmentOffset..end]);else writer.Write((byte)0);
        writer.Write(new byte[6+16]); // No additional equipment lists or name tag.
        writer.Write(byte.MaxValue);writer.Write(new byte[3]); // Empty skill pages and pet level.
        writer.Write(new byte[17+4+2+4+4+2+4+1+1]);
        return storage.ToArray();
    }

    internal static byte[]? ProjectBinding(ReadOnlySpan<byte> binding, ushort actor, out int logicalLength,byte group=1,byte channel=11)
    {
        logicalLength=0;
        if (actor is 0 or ushort.MaxValue || binding.Length is < 176 or > 8192 ||
            binding[0] != 1 || U16(binding, 1) != 1 || binding[3] != group || binding[4] != channel ||
            U16(binding, BindingActorOffset) != actor || U32(binding, 36) != 89)
            return null;

        var slotMask = binding[EquipmentOffset - 1];
        if ((slotMask & ~0x3B) != 0)
            return null;

        if (!TryEquipmentRows(binding,out _,out int at))
            return null;

        if (binding.Length-at<49 || U32(binding,at)!=0)
            return null;
        int runes = binding[at+4];
        if (runes is not (0 or 9) || binding.Length-at<49+runes*4)
            return null;
        int compassCountOffset = at+5+runes*4;
        int compassCount = binding[compassCountOffset];
        if (compassCount>9 || binding.Length-at<49+runes*4+compassCount*21)
            return null;

        // These rows describe fitted Miang items. The inventory list remains private.
        var compassSlots = new HashSet<byte>();
        for (int row = 0; row < compassCount; row++)
        {
            int start = compassCountOffset+1+row*21;
            if (binding[start] is <200 or >208 || !compassSlots.Add(binding[start]) || U32(binding,start+1)==0)
                return null;
        }
        int equipmentEnd = compassCountOffset+1+compassCount*21;
        // A selected BUFF skill is private and does not change the public equipment.
        if (binding[equipmentEnd+2]!=0)
            return null;
        int tagOffset = equipmentEnd + 3;
        int skillOffset = tagOffset + 16;
        at = skillOffset;
        if (binding[at++] != byte.MaxValue)
            return null;
        for (int page = 0; page < 2; page++)
        {
            if (at >= binding.Length)
                return null;
            at += 1 + binding[at] * 3;
        }
        if (binding.Length - at is < 21 or > 36 || binding.Length != ((at+21+15)&~15) ||
            binding.Slice(at + 1, 9).IndexOfAnyExcept((byte)0) >= 0 ||
            binding[(at + 18)..].IndexOfAnyExcept((byte)0) >= 0)
            return null;

        uint adventureLevel = U32(binding, at + 10);
        if (adventureLevel is 0 or > int.MaxValue)
            return null;
        logicalLength=at+21;

        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write((byte)3);
        writer.Write((ushort)1);
        writer.Write(binding.Slice(3, 2));
        writer.Write(adventureLevel);
        writer.Write((ushort)0);
        writer.Write((byte)((slotMask & 8) == 0 ? 0 : 1));
        writer.Write((byte)((slotMask & 16) == 0 ? 0 : 1));
        writer.Write((byte)((slotMask & 32) == 0 ? 0 : 1));
        writer.Write(0u);
        writer.Write(binding[BindingActorOffset..equipmentEnd]);
        writer.Write(binding.Slice(tagOffset, 16));
        writer.Write(binding[skillOffset..(at + 1)]);
        writer.Write(new byte[17]); // Empty PvP record.
        writer.Write(0u);
        writer.Write((ushort)0);    // Empty guild record.
        writer.Write(0u);
        writer.Write(0u);
        writer.Write((ushort)0);
        writer.Write(0u);          // No extra ability IDs.
        writer.Write((byte)0);     // No extended rows.
        writer.Write((byte)0);     // No optional profile extension.
        return stream.ToArray();
    }

    internal static bool TryEquipmentRows(ReadOnlySpan<byte> binding,out EquipmentRow[] rows,out int end)
    {
        rows=[];
        end=EquipmentOffset+1;
        if(binding.Length<end+49)return false;
        int count=binding[EquipmentOffset];
        if(count>38 || binding.Length-end<count*EquipmentRowBytes+49)return false;
        var slots=new HashSet<byte>();
        var parsed=new EquipmentRow[count];
        for(int i=0;i<count;i++)
        {
            int size=EquipmentRowLength(binding[end..]);
            if(size==0 || !slots.Add(binding[end]))return false;
            parsed[i]=new(binding[end],U32(binding,end+1),end,size);
            end+=size;
        }
        rows=parsed;
        return true;
    }

    internal readonly record struct EquipmentRow(byte Slot,uint Item,int Offset,int Size);

    internal static byte[] ReplaceEquipmentRow(byte[] binding,EquipmentRow[] rows,int end,int logicalLength,byte slot,byte[]? replacement)
    {
        int size=EquipmentOffset+1+logicalLength-end+rows.Where(r=>r.Slot!=slot).Sum(r=>r.Size)+(replacement?.Length??0);
        var result=new byte[(size+15)&~15];
        binding.AsSpan(0,EquipmentOffset).CopyTo(result);
        result[EquipmentOffset]=checked((byte)(rows.Count(r=>r.Slot!=slot)+(replacement is null?0:1)));
        int cursor=EquipmentOffset+1;
        foreach(var row in rows)
        {
            if(row.Slot==slot)continue;
            binding.AsSpan(row.Offset,row.Size).CopyTo(result.AsSpan(cursor));
            cursor+=row.Size;
        }
        if(replacement is not null){replacement.CopyTo(result,cursor);cursor+=replacement.Length;}
        binding.AsSpan(end,logicalLength-end).CopyTo(result.AsSpan(cursor));
        return result;
    }

    private static int EquipmentRowLength(ReadOnlySpan<byte> row)
    {
        if (row.Length<EquipmentRowBytes || U32(row,1)==0)
            return 0;

        // Native worn slot families select auxiliaries before the expiry/socket fields.
        int specialBytes = row[0] switch
        {
            <=11 => 42,                 // Avatar socket, color and appearance.
            26 or 33 => 4,              // Equipped creature or creature skin duration.
            >=12 and <=25 or 27 or 28 or 29 or 32 or 34 or 35 or 36 => 0,
            _ => -1
        };
        if (specialBytes<0 || row.Length<EquipmentRowBytes+specialBytes || row[35+specialBytes]>2)
            return 0;
        if (specialBytes==42 && (U32(row,30)!=30 || U32(row,64)!=4))
            return 0;

        int socketBytes = row[35+specialBytes]*4;
        int optionCountOffset = 38+specialBytes+socketBytes;
        byte optionCount = row[optionCountOffset];
        if (optionCount>3 || U16(row,36+specialBytes+socketBytes)!=0)
            return 0;
        int optionBytes = optionCount==0 ? 0 : optionCount*3+2;
        int extra = specialBytes+socketBytes+optionBytes;
        if (row.Length<EquipmentRowBytes+extra ||
            optionCount!=0 && row[optionCountOffset+optionBytes]!=byte.MaxValue)
            return 0;

        // Verify the typed field boundaries after the variable socket/options sections.
        if (row[45+extra]!=byte.MaxValue || U32(row,49+extra)!=4 || U32(row,57+extra)!=8 || U32(row,70+extra)!=5 ||
            U32(row,79+extra)!=1 || U32(row,84+extra)!=1 || U32(row,89+extra)!=1 || U32(row,98+extra)!=4 || U32(row,106+extra)!=5)
            return 0;
        return EquipmentRowBytes+extra;
    }

    private static ushort U16(ReadOnlySpan<byte> bytes, int at) => BinaryPrimitives.ReadUInt16LittleEndian(bytes[at..]);
    private static uint U32(ReadOnlySpan<byte> bytes, int at) => BinaryPrimitives.ReadUInt32LittleEndian(bytes[at..]);
}
