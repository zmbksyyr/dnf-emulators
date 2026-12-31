using System.Buffers.Binary;

namespace Serve100.Protocol;

public sealed record LocalNpcBuyRequest(uint TemplateId,uint Count,uint Shop,uint Npc,byte Kind=0);
public sealed record LocalSaleRow(byte List,ushort Slot,uint Count,uint Checksum);
public sealed record LocalSaleRequest(uint Npc,uint Shop,LocalSaleRow[] Rows);
public sealed record LocalDisassemblyRequest(byte List,ushort ToolSlot,uint Npc,ushort[] Slots);
public sealed record LocalMailRequest(long[] Ids,ushort State);
public sealed record LocalCommerceItemView(ushort Slot,uint TemplateId,uint CountOrQuality,ushort Durability,byte[] Raw119);
public sealed record LocalCashSelection(uint Commodity,byte AvatarFlag,byte AbilityId,byte PurchaseModel)
{
    public uint CouponTemplate { get; init; }
    public ushort CouponSlot { get; init; }
}
public sealed record LocalGiftBoxChoice(uint TemplateId,byte Option);
public sealed record LocalGiftBoxRequest(ushort Slot,LocalGiftBoxChoice[] Selections);
public sealed record LocalSelectionBoxRequest(ushort Slot,byte Category,byte Subcategory,uint[] Items);
public sealed record LocalSelectionBoxReward(uint TemplateId,uint QuantityOrSeed,byte AttachType);
public sealed record LocalGiftBoxAttribute(uint TemplateId,byte Ability);
public sealed record LocalGiftBoxChoiceSet(uint[] Items,LocalGiftBoxAttribute[] Attributes);
public sealed record LocalGiftBoxUseRequest(ushort Slot,uint OpenCount,byte Category,byte Subcategory,bool Random,
    LocalGiftBoxChoiceSet[] Candidates);

/// <summary>Serve100 fd59e68 matched100 consumer grammar; inventory119 is not ACK21's native153.</summary>
public static class LocalCommercePackets
{
    // N68 / matched 034245B0. Append preserves other modules' purchase histories.
    public static byte[] PurchasedCodes(IReadOnlyList<uint> codes)
    {
        if(codes.Count is <1 or >4096||codes.Distinct().Count()!=codes.Count||codes.Any(code=>code is 0 or >int.MaxValue))
            throw new ProtocolException("Invalid cash purchased codes");
        var writer=new PacketWriter().U8(0).U16(checked((ushort)codes.Count));
        foreach(uint code in codes)writer.U32(code);
        return writer.Bytes();
    }
    public static LocalGiftBoxUseRequest ReadGiftBoxUse(ReadOnlySpan<byte> body)
    {
        if(body.Length<6 || body.Length>2305)throw new ProtocolException("Gift use length is invalid");
        ushort slot=BinaryPrimitives.ReadUInt16LittleEndian(body);uint opens=BinaryPrimitives.ReadUInt32LittleEndian(body[2..]);
        if(slot is not (>=3 and <=8 or >=64 and <=120) || opens is 0 or >4096)throw new ProtocolException("Gift use source or open count is invalid");
        // Native40954E0 has no category or selection tail for booster/random use.
        // The native 37.9.13 client sends 8 bytes for plain booster use:
        // slot U16 + openCount U32 + two zero tail bytes (e.g. 42 00 01 00 00 00 00 00).
        if(body.Length==6)return new(slot,opens,0,0,true,[]);
        if(body.Length==8 && body[6]==0 && body[7]==0)return new(slot,opens,0,0,true,[]);
        if(opens!=1 || body.Length<14 || body[^1]!=0)throw new ProtocolException("Gift selection header or conditional tail is invalid");
        var candidates=new List<LocalGiftBoxChoiceSet>();
        // The ID count is supplied by the resource category, not encoded on the wire.
        // Preserve structurally valid alternatives; the owner selects the resource's exact count.
        for(int count=1;count<=255 && 10+4*count<=body.Length;count++)
        {
            int at=8+4*count,attributes=body[at];
            if(attributes>count || body.Length!=10+4*count+5*attributes)continue;
            var ids=new uint[count];var unique=new HashSet<uint>();bool valid=true;
            for(int i=0;i<count;i++)
            {
                ids[i]=BinaryPrimitives.ReadUInt32LittleEndian(body[(8+4*i)..]);
                if(ids[i]==uint.MaxValue || !unique.Add(ids[i])){valid=false;break;}
            }
            if(!valid)continue;
            var choices=new LocalGiftBoxAttribute[attributes];var seen=new HashSet<uint>();
            for(int i=0;i<attributes;i++)
            {
                int offset=at+1+5*i;uint id=BinaryPrimitives.ReadUInt32LittleEndian(body[offset..]);
                // C160 uses FF for an avatar with no selectable ability. The PVF owner validates it.
                if(!unique.Contains(id) || !seen.Add(id)){valid=false;break;}
                choices[i]=new(id,body[offset+4]);
            }
            if(valid)candidates.Add(new(ids,choices));
        }
        if(candidates.Count==0)throw new ProtocolException("Gift selection IDs or attribute rows are malformed");
        return new(slot,opens,body[6],body[7],false,candidates.ToArray());
    }
    public static LocalSelectionBoxRequest ReadSelectionBoxOpen(ReadOnlySpan<byte> body)
    {
        // Native160 uses the PVF selection count; there is no count byte before the U32 ID vector.
        // Only the ordinary reward branch (zero attribute rows and zero conditional tail) is admitted.
        if(body.Length<14 || body.Length>1030 || (body.Length-10)%4!=0 || body[^2]!=0 || body[^1]!=0)
            throw new ProtocolException("Selection box requires complete ordinary item choices and zero attribute/tail fields");
        var r=new PacketReader(body);ushort slot=r.U16();uint opens=r.U32();byte category=r.U8(),subcategory=r.U8();
        if(slot is not (>=3 and <=8 or >=65 and <=120) || opens!=1)throw new ProtocolException("Selection box slot or open count is invalid");
        var items=new uint[(body.Length-10)/4];var unique=new HashSet<uint>();
        for(int i=0;i<items.Length;i++)
        {
            items[i]=r.U32();if(items[i] is 0 or uint.MaxValue || !unique.Add(items[i]))throw new ProtocolException("Selection box choice is invalid or duplicated");
        }
        r.U8();r.U8();r.End();return new(slot,category,subcategory,items);
    }
    public static byte[] SelectionBoxOpened(uint box,ushort slot,IReadOnlyList<LocalSelectionBoxReward> rewards,uint openCount=1)
    {
        if(box is 0 or uint.MaxValue || rewards.Count is <1 or >ushort.MaxValue || openCount is 0 or >4096)
            throw new ProtocolException("Selection box result identity or reward count is invalid");
        // ACK160 echoes the number of consumed boxes, independently of the merged reward rows.
        var writer=new PacketWriter().U8(1).U8(0).U32(box).U16(slot).U32(openCount).U32(0).U16((ushort)rewards.Count);
        foreach(var reward in rewards)writer.U32(reward.TemplateId).U32(reward.QuantityOrSeed).U8(0).U8(reward.AttachType);
        return writer.Bytes();
    }
    public static byte[] CargoStageGiftOpened(ushort slot)
    {
        if(slot is not (>=3 and <=8 or >=65 and <=120))throw new ProtocolException("Cargo stage gift source slot is invalid");
        // Native033C8355 accepts zero result rows; capacity is sent in N13.
        return new PacketWriter().U8(1).U8(0).U32(490709682).U16(slot).U32(1).U32(0).U16(0).Bytes();
    }
    public static LocalGiftBoxRequest ReadGiftBoxOpen(ReadOnlySpan<byte> body)
    {
        var reader=new PacketReader(body);ushort slot=reader.U16();byte count=reader.U8();
        if(slot is not (>=3 and <=8 or >=65 and <=120) || body.Length!=3+5*count)throw new ProtocolException("Gift box slot or choice length is invalid");
        var choices=new LocalGiftBoxChoice[count];var ids=new HashSet<uint>();
        for(int i=0;i<count;i++)
        {
            uint id=reader.U32();byte option=reader.U8();
            if(id is 0 or uint.MaxValue || !ids.Add(id))throw new ProtocolException("Gift box item choice is invalid or duplicated");
            choices[i]=new(id,option);
        }
        reader.End();return new(slot,choices);
    }
    public static ushort ReadCashPackageOpen(ReadOnlySpan<byte> body)
    {
        var reader=new PacketReader(body);ushort slot=reader.U16();byte selections=reader.U8();
        if(slot is not (>=3 and <=8 or >=65 and <=120) || selections!=0)throw new ProtocolException("Fixed cash package requires a bag slot and no selections");
        reader.End();return slot;
    }
    public static byte[] CashPackageOpened(ushort slot)=>new PacketWriter().U8(1).U16(slot).Bytes();
    public static LocalNpcBuyRequest ReadBuy(ReadOnlySpan<byte> body)
    {
        if(body.Length!=17)throw new ProtocolException("NPC buy requires 17 bytes");
        var r=new PacketReader(body);uint item=r.U32(),count=r.U32(),shop=r.U32(),npc=r.U32();byte kind=r.U8();r.End();
        if(kind>2 || kind!=0 && shop!=uint.MaxValue || shop==uint.MaxValue && (npc is 0 or uint.MaxValue || count==0))
            throw new ProtocolException("Invalid NPC trading system buy");
        if(item is 0 or uint.MaxValue || count>ushort.MaxValue)throw new ProtocolException("NPC buy identity/count outside native range");
        return new(item,count,shop,npc,kind);
    }
    public static uint ReadTradingNpc(ReadOnlySpan<byte> body)
    {
        if(body.Length!=4)throw new ProtocolException("Trading menu requires a four-byte NPC identifier");
        var r=new PacketReader(body);uint npc=r.U32();r.End();return npc;
    }
    // C885 requests special stock and dynamic pricing. Empty stock plus a
    // zero dynamic price header selects the client's static PVF prices.
    public static byte[] TradingMenu(uint npc)=>new PacketWriter(193).U8(1).U32(npc).Raw(new byte[124+64]).Bytes();
    public static LocalSaleRequest ReadSale(ReadOnlySpan<byte> body)
    {
        if(body.Length<9 || body[8]==0)throw new ProtocolException("Sale batch length/count mismatch");
        int content=9+11*body[8],aligned=(content+7)&~7;
        // Native requests align the row array to eight bytes; older snapshots
        // omit that trailing zero padding. Accept both without reading it.
        if(body.Length!=content && (body.Length!=aligned || body[content..].IndexOfAnyExcept((byte)0)>=0))
            throw new ProtocolException("Sale batch length/count mismatch");
        var r=new PacketReader(body[..content]);uint npc=r.U32(),shop=r.U32();var rows=new LocalSaleRow[r.U8()];var keys=new HashSet<(byte,ushort)>();
        for(int i=0;i<rows.Length;i++)
        {
            byte list=r.U8();ushort slot=r.U16();uint count=r.U32(),checksum=r.U32(),expected=unchecked(((uint)list+slot+count)*2);
            // 列表 46 每格只有一个实例。320 起是已镶嵌的符文，不属于可售背包。
            bool source=list switch
            {
                0=>slot is >=3 and <=344 or >=363 and <=374,
                LocalTalismanPackets.List=>slot<320&&count==1,
                _=>false
            };
            if(!source || count==0 || !keys.Add((list,slot)) || checksum!=expected && checksum!=unchecked(expected+1))
                throw new ProtocolException("Sale source/count/checksum is invalid");
            rows[i]=new(list,slot,count,checksum);
        }
        r.End();return new(npc,shop,rows);
    }
    public static LocalDisassemblyRequest ReadDisassembly(ReadOnlySpan<byte> body)
    {
        if(body.Length<8 || body[0]!=0 || body[7] is <1 or >56)throw new ProtocolException("Disassembly length/count/list mismatch");
        int content=8+2*body[7];
        // Native requests carry a fixed short-slot array padded with zeros; the
        // declared count still bounds the real slot list.
        if(body.Length<content || body[content..].IndexOfAnyExcept((byte)0)>=0)
            throw new ProtocolException("Disassembly length/count/list mismatch");
        var r=new PacketReader(body[..content]);byte list=r.U8();ushort tool=r.U16();uint npc=r.U32();var slots=new ushort[r.U8()];
        for(int i=0;i<slots.Length;i++)slots[i]=r.U16();r.End();
        if(slots.Any(x=>x is <9 or >64) || slots.Distinct().Count()!=slots.Length)throw new ProtocolException("Disassembly source slots are invalid or repeated");
        return new(list,tool,npc,slots);
    }
    public static uint ReadCash(ReadOnlySpan<byte> body)
    {
        var items=ReadCashCart(body);
        if(items.Length!=1)throw new ProtocolException("Single cash purchase requires one product");
        return items[0];
    }
    public static uint[] ReadCashCart(ReadOnlySpan<byte> body)
    {
        var selections=ReadCashSelections(body);
        if(selections.Any(row=>row.AvatarFlag!=0 || row.AbilityId!=255 || row.PurchaseModel is not (0 or 255)
            || row.CouponTemplate!=0 || row.CouponSlot!=0))
            throw new ProtocolException("Ordinary cash products have no avatar ability or purchase-model selection");
        return selections.Select(row=>row.Commodity).ToArray();
    }
    public static LocalCashSelection[] ReadCashSelections(ReadOnlySpan<byte> body)
    {
        if(body.Length<4 || body[0]!=0 || body[1]!=0 || body[2]==0 || body[3]>1 || body.Length!=4+15*body[2])
            throw new ProtocolException("Cash cart length/count/payment/gift/coupon mismatch");
        var items=new LocalCashSelection[body[2]];
        for(int i=0;i<items.Length;i++)
        {
            var row=body.Slice(4+15*i,15);
            if(row[0]>1 || row[7]!=0 || row[8]!=0)
                throw new ProtocolException("Cash cart has unsupported clothing flag, variable detail or coupon fields");
            uint item=BinaryPrimitives.ReadUInt32LittleEndian(row[3..]);
            if(item is 0 or uint.MaxValue)throw new ProtocolException("Cash commodity is invalid");
            uint coupon=BinaryPrimitives.ReadUInt32LittleEndian(row[9..]);ushort slot=BinaryPrimitives.ReadUInt16LittleEndian(row[13..]);
            if(coupon==uint.MaxValue || coupon==0&&slot!=0 || coupon!=0&&(row[0]!=0||slot is not (>=3 and <=8 or >=65 and <=120)))
                throw new ProtocolException("Cash coupon identity or source slot is invalid");
            items[i]=new(item,row[0],row[1],row[2]){CouponTemplate=coupon,CouponSlot=slot};
        }
        if((body[3]==1)!=items.Any(row=>row.CouponTemplate!=0))
            throw new ProtocolException("Cash coupon header differs from its cart rows");
        return items;
    }
    public static LocalMailRequest ReadMail(ReadOnlySpan<byte> body,bool withState)
    {
        if(body.Length<4)throw new ProtocolException("Mail request count is missing");
        var r=new PacketReader(body);uint count=r.U32();
        if(count is <1 or >100 || body.Length!=4+count*8+(withState?2:0))throw new ProtocolException("Mail request length/count mismatch");
        var ids=new long[count];for(int i=0;i<ids.Length;i++){ids[i]=r.I64();if(ids[i]<=0)throw new ProtocolException("Mail identity outside native range");}
        ushort state=withState?r.U16():(ushort)0;r.End();if(ids.Distinct().Count()!=ids.Length)throw new ProtocolException("Mail request duplicates identities");
        return new(ids,state);
    }
    // Reader339CD70: success+fourU32+native153+tail-count. Native fresh153 clears its last34 bytes.
    public static byte[] Bought(uint gold,uint medal,uint cera,LocalCommerceItemView first)
        =>new PacketWriter(171).U8(1).U32(GoldView(gold)).U32(medal).U32(0).U32(cera).Raw(Item119(first)).Raw(new byte[34]).U8(0).Bytes();
    public static byte[] Rejected(ushort error=4)=>new PacketWriter(3).U8(0).U16(error).Bytes();
    public static byte[] Sold(uint gold,IReadOnlyList<LocalSaleRow> rows)
    {
        if(rows.Count is <1 or >255)throw new ProtocolException("Sale reply count invalid");
        var w=new PacketWriter().U8(1).U32(GoldView(gold)).U32((uint)rows.Count);
        foreach(var row in rows)w.U8(row.List).U16(row.Slot).U32(row.Count);return w.Bytes();
    }
    public static byte[] Disassembled(byte list,ushort tool,IReadOnlyList<ushort> slots,IReadOnlyList<(ushort Slot,uint Template,uint Granted)> grants)
    {
        if(slots.Count is <1 or >56 || grants.Count is <1 or >255)throw new ProtocolException("Disassembly reply count invalid");
        var w=new PacketWriter().U8(1).U8((byte)slots.Count);foreach(ushort slot in slots)w.U16(slot);
        w.U8(list).U16(tool).U8((byte)grants.Count);foreach(var row in grants)w.U16(row.Slot).U32(row.Template).U32(row.Granted);return w.Bytes();
    }
    public static byte[] CashBought(uint commodity,uint index=0,uint lastIndex=0,int category=-1)
    {
        if(commodity is 0 or uint.MaxValue || index>lastIndex || lastIndex>=255)throw new ProtocolException("Cash reply cart identity/index is invalid");
        if(category is not (-1 or 0))throw new ProtocolException("Cash reply delivery category is unsupported");
        return new PacketWriter(24).U8(1).U8(0).I32(category).U32(commodity).U32(index).U32(lastIndex).U32(0).U16(0).Bytes();
    }
    public static byte[] CashRejected(uint commodity,ushort error=20)
    {
        if(error is not (4 or 11 or 20 or 21))throw new ProtocolException("Unsupported cash error");
        return new PacketWriter(24).U8(0).U16(error).U8(0).I32(-1).U32(commodity).U32(0).U32(0).U32(0).Bytes();
    }
    // Native33F2C50 (NOTI851) replaces the purchase-limit snapshot; rows use PVF restriction IDs.
    public static byte[] CashPurchaseLimits(IReadOnlyList<(uint Restriction,uint Reset,uint Remaining)> rows)
    {
        if(rows.Count>4096 || rows.Select(row=>row.Restriction).Distinct().Count()!=rows.Count
            || rows.Any(row=>row.Restriction is 0 or >int.MaxValue || row.Reset is 0 or >int.MaxValue || row.Remaining>255))
            throw new ProtocolException("Cash purchase limit snapshot is invalid");
        var writer=new PacketWriter().U32((uint)rows.Count);
        foreach(var row in rows)writer.U32(row.Restriction).U32(row.Reset).U32(row.Remaining);
        return writer.Bytes();
    }
    public static byte[] Claimed(IReadOnlyList<(long Mail,long Claim)> claims)
    {
        if(claims.Count is <1 or >100)throw new ProtocolException("Mail reply count invalid");
        var w=new PacketWriter().U8(1).U32((uint)claims.Count);foreach(var row in claims)w.I64(row.Mail).I64(row.Claim).U32(0);return w.Bytes();
    }
    public static byte[] MailChanged(IReadOnlyList<long> ids,ushort state)
    {
        var w=new PacketWriter().U8(1).U32((uint)ids.Count);foreach(long id in ids)w.I64(id).U16(state);return w.Bytes();
    }
    public static byte[] Item119(LocalCommerceItemView item)
    {
        if(item.TemplateId is 0 or uint.MaxValue || item.CountOrQuality==0 || item.Raw119.Length!=119)throw new ProtocolException("Invalid ordinary commerce row");
        var row=(byte[])item.Raw119.Clone();BinaryPrimitives.WriteUInt16LittleEndian(row,item.Slot);
        BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(2),item.TemplateId);BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(6),item.CountOrQuality);
        BinaryPrimitives.WriteUInt16LittleEndian(row.AsSpan(11),item.Durability);return row;
    }
    public static uint GoldView(uint stored)=>Math.Min(stored,int.MaxValue);
}
