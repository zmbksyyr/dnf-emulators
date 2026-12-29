using System.Buffers.Binary;

namespace Serve100.Protocol;

public sealed record LocalBagWeaponView(ushort Slot,uint TemplateId,uint QualitySeed,ushort Durability,byte[] Raw119);
public sealed record LocalBagItemView(ushort Slot,uint TemplateId,uint CountOrQuality,ushort Durability,byte[] Raw119,
    bool Equipment=false,byte Reinforcement=0,byte Forge=0,byte AmplificationType=0,ushort AmplificationValue=0,byte Binding=0)
{
    public bool Emblem {get;init;}
    public bool AccountBoundByTrade {get;init;}
    public uint Amalgamation {get;init;}
    public uint ChangeAbility {get;init;}
}

/// <summary>Matched launcher inventory119 grammar; actor equipment continues using its independent56 grammar.</summary>
public static class LocalAssetsPackets
{
    // Native worn replacement carries a fixed 15-slot equipment set.
    // Medal moves use the compact native container form without slot24.
    private static readonly ushort[] OrdinaryWearSlots=[12,13,14,15,16,17,18,19,20,21,22,23,24,25,32];
    private static readonly ushort[] CompactWearSlots=[12,13,14,15,16,17,18,19,20,21,22,23,25,32];
    private static readonly uint[] SharedMaterialTemplates=[3033,3034,3035,3036,3037,3262,10100115,10100116,10099773,10099774,10099775,10158124];
    private static bool BagPosition(LocalBagItemView row)=>row.Slot is >=3 and <=344
        ||row.Slot is >=345 and <=360&&!row.Equipment&&(row.Emblem||row.TemplateId is >=2500000 and <=2500004 or >=2510000 and <=2510004 or >=2520000 and <=2520004 or >=2530000 and <=2530004)
        ||row.Slot is >=363 and <=374&&!row.Equipment&&row.TemplateId==SharedMaterialTemplates[row.Slot-363];
    public static EquipmentMoveRequest ReadMove(ReadOnlySpan<byte> body)=>RequestParser.Move(body);
    // Native33B21E0 success reads U8/U16/U32/U8/U16 after the common result byte.
    public static byte[] MoveAccepted(byte source,ushort sourceSlot,uint count,byte destination,ushort destinationSlot)
        =>new PacketWriter(11).U8(1).U8(source).U16(sourceSlot).U32(count).U8(destination).U16(destinationSlot).Bytes();
    // Common3A4201E reads error U16;33B397A then reads two U8 lists and U32.
    // Error4 uses the verified ordinary rejection branch33B3B0B, which ignores the U32.
    public static byte[] MoveRejected(byte source,byte destination)
        =>new PacketWriter(9).U8(0).U16(4).U8(source).U8(destination).U32(0).Bytes();
    public static byte[] Bag(IReadOnlyList<LocalBagWeaponView> weapons)
    {
        if(weapons.Count>56 || weapons.Select(w=>w.Slot).Distinct().Count()!=weapons.Count
            || weapons.Any(w=>w.Slot is <9 or >64))throw new ProtocolException("Ordinary weapon bag capacity or slot mismatch");
        var writer=new PacketWriter(5+56*ItemCore.Width).U8(0).U16(0).U16(checked((ushort)weapons.Count));
        foreach(var weapon in weapons.OrderBy(w=>w.Slot))writer.Raw(ItemCore.Widen(Row(weapon)));
        return writer.Bytes();
    }
    public static byte[] OrdinaryBag(uint gold,uint coin,IReadOnlyList<LocalBagItemView> items,ushort expansion=0)
    {
        if(expansion is not (0 or 8 or 16 or 24) || items.Count>370 || items.Select(x=>x.Slot).Distinct().Count()!=items.Count || items.Any(x=>!BagPosition(x)))
            throw new ProtocolException("Ordinary inventory capacity or slot mismatch");
        var writer=new PacketWriter(5+(items.Count+2)*ItemCore.Width).U8(0).U16(expansion).U16(checked((ushort)(items.Count+2)));
        // Native checkout reads gold as signed32; the durable uint32 balance remains unchanged.
        writer.Raw(ItemCore.Widen(WalletRow(0,0,Math.Min(gold,int.MaxValue)))).Raw(ItemCore.Widen(WalletRow(1,1,coin)));
        foreach(var item in items.OrderBy(x=>x.Slot))writer.Raw(InventoryRow(item));return writer.Bytes();
    }
    // NOTI14 uses list/count/rows, unlike the complete NOTI13 replacement.
    // Values are absolute; pickup retries never increment the client's wallet.
    public static byte[] OrdinaryBagUpdate(uint? gold,IReadOnlyList<LocalBagItemView> items,uint? coin=null)
    {
        if(items.Count>370 || items.Select(x=>x.Slot).Distinct().Count()!=items.Count
            || items.Any(x=>!BagPosition(x)))
            throw new ProtocolException("Ordinary inventory update capacity or slot mismatch");
        var writer=new PacketWriter(3+(items.Count+(gold is null?0:1)+(coin is null?0:1))*ItemCore.Width)
            .U8(0).U16(checked((ushort)(items.Count+(gold is null?0:1)+(coin is null?0:1))));
        if(gold is {} amount)writer.Raw(ItemCore.Widen(WalletRow(0,0,Math.Min(amount,int.MaxValue))));
        if(coin is {} coins)writer.Raw(ItemCore.Widen(WalletRow(1,1,coins)));
        foreach(var item in items.OrderBy(x=>x.Slot))writer.Raw(InventoryRow(item));return writer.Bytes();
    }
    // Native14 03418CE6..03418CF9 deletes only this slot when template is FFFFFFFF.
    // Keep unrelated inventory objects alive while projecting committed crafting changes.
    public static byte[] OrdinaryBagDelta(uint? gold,IReadOnlyList<LocalBagItemView> items,IReadOnlyList<ushort> clearedSlots,uint? coin=null)
    {
        if(clearedSlots.Count>370 || items.Count>370-clearedSlots.Count
            || clearedSlots.Distinct().Count()!=clearedSlots.Count
            || clearedSlots.Any(slot=>slot is not (>=3 and <=360 or >=363 and <=374))
            || items.Any(item=>clearedSlots.Contains(item.Slot)))
            throw new ProtocolException("Ordinary inventory delta capacity or slot mismatch");
        byte[] updates=OrdinaryBagUpdate(gold,items,coin);
        var body=new byte[updates.Length+clearedSlots.Count*ItemCore.Width];updates.CopyTo(body,0);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1),checked((ushort)(items.Count+clearedSlots.Count+(gold is null?0:1)+(coin is null?0:1))));
        int offset=updates.Length;
        foreach(ushort slot in clearedSlots.Order())
        {
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(offset),slot);
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(offset+2),uint.MaxValue);offset+=ItemCore.Width;
        }
        return body;
    }
    public static byte[] Cargo(byte list,ushort capacity,IReadOnlyList<LocalBagItemView> items,uint gold=0)
    {
        if(list==2 && gold!=0 || gold>int.MaxValue || list is not (2 or 12) || capacity>(list==2?264:256) || items.Count>capacity
            || items.Any(x=>x.Slot>=capacity) || items.Select(x=>x.Slot).Distinct().Count()!=items.Count)
            throw new ProtocolException("Cargo capacity or slot mismatch");
        var writer=new PacketWriter(9+items.Count*ItemCore.Width).U8(list).U16(capacity);
        if(list==12)writer.U32(gold);writer.U16(checked((ushort)items.Count));
        foreach(var item in items.OrderBy(x=>x.Slot))writer.Raw(InventoryRow(item));return list==2?writer.U8(0).Bytes():writer.Bytes();
    }
    public static byte[] OrdinaryWorn(LocalBagItemView? weapon)
    {
        if(weapon is null)return Worn(null);
        if(!weapon.Equipment || weapon.Slot!=12)throw new ProtocolException("Ordinary weapon update requires native slot12");
        return new PacketWriter(3+ItemCore.Native).U8(3).U16(1).Raw(ItemCore.Widen(ItemRow(weapon))).Bytes();
    }
    // A scene refresh lists equipped items only. Empty rows are removal instructions.
    public static byte[] EquippedItems(IReadOnlyList<LocalBagItemView> items)
    {
        if(items.Count>OrdinaryWearSlots.Length||items.Select(row=>row.Slot).Distinct().Count()!=items.Count
            ||items.Any(row=>!row.Equipment||!OrdinaryWearSlots.Contains(row.Slot)))
            throw new ProtocolException("Invalid equipped item update");
        var writer=new PacketWriter(3+items.Count*ItemCore.Native).U8(3).U16(checked((ushort)items.Count));
        foreach(var item in items.OrderBy(row=>row.Slot))writer.Raw(ItemCore.Widen(ItemRow(item)));
        return writer.Bytes();
    }
    public static byte[] OrdinaryWornSet(IReadOnlyList<LocalBagItemView> items,bool compactMedal=false)
    {
        var slots=compactMedal?CompactWearSlots:OrdinaryWearSlots;
        if(items.Count>slots.Length || items.Select(row=>row.Slot).Distinct().Count()!=items.Count
            || items.Any(row=>!row.Equipment || !slots.Contains(row.Slot)))
            throw new ProtocolException("Ordinary worn update requires distinct native equipment slots");
        var w=new PacketWriter(3+slots.Length*ItemCore.Width).U8(3).U16(checked((ushort)slots.Length));
        foreach(ushort slot in slots)
        {
            if(items.SingleOrDefault(row=>row.Slot==slot) is {} item)w.Raw(ItemCore.Widen(ItemRow(item)));
            else {var empty=new byte[ItemCore.Width];BinaryPrimitives.WriteUInt16LittleEndian(empty,slot);
                BinaryPrimitives.WriteUInt32LittleEndian(empty.AsSpan(2),uint.MaxValue);w.Raw(empty);}
        }
        return w.Bytes();
    }
    public static byte[] OrdinaryWornUpdate(ushort slot,LocalBagItemView? item)
    {
        if(!OrdinaryWearSlots.Contains(slot) || item is not null && (!item.Equipment || item.Slot!=slot))
            throw new ProtocolException("Ordinary worn update requires a matching native equipment slot");
        var writer=new PacketWriter(3+ItemCore.Native).U8(3).U16(1);
        if(item is not null)return writer.Raw(ItemCore.Widen(ItemRow(item))).Bytes();
        var empty=new byte[ItemCore.Width];BinaryPrimitives.WriteUInt16LittleEndian(empty,slot);
        BinaryPrimitives.WriteUInt32LittleEndian(empty.AsSpan(2),uint.MaxValue);
        return writer.Raw(empty).Bytes();
    }
    private static byte[] InventoryRow(LocalBagItemView item)
    {
        var row=ItemCore.Widen(ItemRow(item));
        // 原生背包与仓库行的 Core120 为已交易次数。邮件的兼容核心仍为 119 字节。
        if(item.AccountBoundByTrade&&row.Length==ItemCore.Native)row[120]=1;
        return row;
    }
    public static byte[] ItemRow(LocalBagItemView item)
    {
        if(item.TemplateId is 0 or uint.MaxValue || item.CountOrQuality==0 || item.Raw119.Length!=119
            || item.Equipment && item.CountOrQuality>=999999999)throw new ProtocolException("Invalid ordinary inventory row");
        var row=(byte[])item.Raw119.Clone();BinaryPrimitives.WriteUInt16LittleEndian(row,item.Slot);
        BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(2),item.TemplateId);
        BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(6),item.CountOrQuality);
        if(item.Equipment)
        {
            row[10]=item.Reinforcement;BinaryPrimitives.WriteUInt16LittleEndian(row.AsSpan(11),item.Durability);
            row[13]=item.Binding;row[19]=item.AmplificationType;
            BinaryPrimitives.WriteUInt16LittleEndian(row.AsSpan(20),item.AmplificationValue);row[0x57]=item.Forge;
            if(ItemCore.Width==ItemCore.Native&&(item.Amalgamation!=0||item.ChangeAbility!=0))
            {
                row=ItemCore.Widen(row);
                if(item.Amalgamation!=0)row[123]|=4;
                BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(124),item.Amalgamation);
                BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(144),item.ChangeAbility);
            }
        }
        return row;
    }
    private static byte[] WalletRow(ushort slot,uint template,uint amount)
    {var row=new byte[119];BinaryPrimitives.WriteUInt16LittleEndian(row,slot);BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(2),template);
        BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(6),amount);return row;}
    public static byte[] Worn(LocalBagWeaponView? weapon)
    {
        var writer=new PacketWriter(3+ItemCore.Native).U8(3).U16(1);
        if(weapon is not null)
        {
            if(weapon.Slot!=12)throw new ProtocolException("Ordinary weapon update requires native slot12");
            return writer.Raw(ItemCore.Widen(Row(weapon))).Bytes();
        }
        var empty=new byte[ItemCore.Width];BinaryPrimitives.WriteUInt16LittleEndian(empty,12);
        BinaryPrimitives.WriteUInt32LittleEndian(empty.AsSpan(2),uint.MaxValue);
        return writer.Raw(empty).Bytes();
    }
    private static byte[] Row(LocalBagWeaponView weapon)
    {
        if(weapon.TemplateId is 0 or uint.MaxValue || weapon.QualitySeed is 0 or >=999_999_999 || weapon.Raw119.Length!=119)
            throw new ProtocolException("Invalid ordinary weapon row");
        var row=(byte[])weapon.Raw119.Clone();
        BinaryPrimitives.WriteUInt16LittleEndian(row,weapon.Slot);
        BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(2),weapon.TemplateId);
        BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(6),weapon.QualitySeed);
        BinaryPrimitives.WriteUInt16LittleEndian(row.AsSpan(11),weapon.Durability);
        return row;
    }
}
