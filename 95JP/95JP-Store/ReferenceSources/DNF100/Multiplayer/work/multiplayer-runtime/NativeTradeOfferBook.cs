using System.Buffers.Binary;

namespace Dnf100.Multiplayer;

// ServerS5A9's frozen quote and stable trade-slot rules, using native 100 item rows.
internal sealed class NativeTradeOfferBook
{
    private readonly NativeItemInventory[] inventories;
    private readonly NativeTradeInventorySnapshot[] wire;
    private readonly Func<int,NativeTradeItemDefinition> resolve;
    private readonly Func<short,byte[],byte[]?,byte[]> mainRow;
    private readonly Func<NativeTradeLine[],NativeTradeLine[],NativeItemTransaction>? transaction;
    private readonly SortedDictionary<ushort,NativeTradeLine>[] offers=[[],[]];
    private NativeTradeInventoryPlan? plan;

    internal NativeTradeOfferBook(NativeItemInventory first,NativeItemInventory second,
        NativeTradeInventorySnapshot firstWire,NativeTradeInventorySnapshot secondWire,
        Func<int,NativeTradeItemDefinition> resolve,Func<short,byte[],byte[]?,byte[]> mainRow,
        Func<NativeTradeLine[],NativeTradeLine[],NativeItemTransaction>? transaction=null)
    {
        inventories=[first,second];wire=[firstWire.Copy(),secondWire.Copy()];this.resolve=resolve;this.mainRow=mainRow;this.transaction=transaction;
        for(int i=0;i<2;i++){
            if(!wire[i].Ready||wire[i].Expansion!=inventories[i].View.Expansion)throw new InvalidDataException("Native item quote expansion differs");
            var expected=inventories[i].View.Items.Where(s=>s.List==0&&s.Slot>=3&&s.Item>0).ToDictionary(s=>checked((ushort)s.Slot),s=>Row(s,s.Slot));
            var actual=wire[i].Rows.Where(p=>p.Key>=3&&BinaryPrimitives.ReadInt32LittleEndian(p.Value.AsSpan(2))>0).ToArray();
            if(actual.Length!=expected.Count||actual.Any(p=>!expected.TryGetValue(p.Key,out var row)||!p.Value.AsSpan().SequenceEqual(row)))
                throw new InvalidDataException($"Persisted items differ from the current native inventory: actor={inventories[i].View.Actor}, persisted={expected.Count}, native={actual.Length}");
        }
    }
    internal bool Current(int index,NativeTradeInventorySnapshot snapshot)=>wire[index].Same(snapshot);
    internal bool HasItems=>offers.Any(o=>o.Count>0);
    internal bool TryMove(int index,ReadOnlySpan<byte> body,out byte[] ack,out byte[] notice)
        =>TryMove(index,body,out ack,out notice,out _);

    internal bool TryMove(int index,ReadOnlySpan<byte> body,out byte[] ack,out byte[] notice,out string reason)
    {
        ack=[];notice=[];
        reason="Invalid item movement";
        if(plan is not null||body.Length is <28 or >=44||body[28..].IndexOfAnyExcept((byte)0)>=0)return false;
        byte from=body[0],to=body[11];ushort source=U16(body,1),destination=U16(body,12);uint item=U32(body,3),amount=U32(body,7);
        if(item==0||amount==0||amount>int.MaxValue)return false;
        var own=offers[index];var inventory=inventories[index].View;
        if(from==4&&to==0){
            if(!own.TryGetValue(source,out var line)||amount>line.Count)return false;
            var stock=inventory.Items.Single(s=>s.Uid==line.Uid);
            if(stock.Item!=item)return false;
            // The quote did not move the persisted item. Always return it to
            // its existing bag stack, regardless of which bag cell was hovered.
            destination=checked((ushort)stock.Slot);
            uint remaining=line.Count-amount;
            if(remaining==0){own.Remove(source);notice=new byte[153];BinaryPrimitives.WriteUInt16LittleEndian(notice,source);BinaryPrimitives.WriteInt32LittleEndian(notice.AsSpan(2),-1);}
            else{own[source]=line with{Count=remaining};notice=QuoteRow(stock,source,remaining);}
        }
        else if(from==0&&to==4){
            // The client may send its hovered cell or a placeholder. The
            // server always chooses the canonical trade slot for this UID.
            var stock=inventory.Items.SingleOrDefault(s=>s.List==0&&s.Slot==source&&s.Item==item);if(stock is null)return false;
            var existing=own.Values.FirstOrDefault(l=>l.Uid==stock.Uid);
            ushort slot=existing?.TradeSlot??Enumerable.Range(3,9).Select(n=>(ushort)n).FirstOrDefault(n=>!own.ContainsKey(n));
            if(slot==0)return false;
            ulong total=(ulong)(existing?.Count??0)+amount;if(total>int.MaxValue)return false;
            var line=new NativeTradeLine(slot,stock.Uid,(uint)total);
            try{
                // Capacity is checked after both quotes are frozen, so a full bag can swap outgoing slots.
                _=NativeTradeInventoryPlan.ValidateOffer(stock,inventory.Expansion,line.Count,resolve,allowFixedStackExpiry:true);
                notice=QuoteRow(stock,slot,line.Count);
            }catch(Exception e)when(e is InvalidDataException or NotSupportedException or System.Reflection.TargetInvocationException){
                reason=e is System.Reflection.TargetInvocationException?"Native item catalog could not resolve the stock":e.Message;
                return false;
            }
            own[slot]=line;destination=slot;
        }else return false;
        ack=new byte[11];ack[0]=1;ack[1]=from;BinaryPrimitives.WriteUInt16LittleEndian(ack.AsSpan(2),source);
        BinaryPrimitives.WriteUInt32LittleEndian(ack.AsSpan(4),amount);ack[8]=to;BinaryPrimitives.WriteUInt16LittleEndian(ack.AsSpan(9),destination);
        reason="";return true;
    }
    internal NativeItemTransaction? Freeze()
    {
        if(!HasItems)return null;
        plan=NativeTradeInventoryPlan.Build(inventories[0].View,inventories[1].View,offers[0].Values.ToArray(),offers[1].Values.ToArray(),resolve);
        return (transaction??throw new InvalidOperationException("Item settlement has no native store"))(offers[0].Values.ToArray(),offers[1].Values.ToArray());
    }
    internal byte[] Finish(int index)
    {
        var incoming=plan?.Moves.Where(m=>m.To==inventories[index].View.Actor).ToArray()??[];
        var body=new byte[2+4*incoming.Length];BinaryPrimitives.WriteUInt16LittleEndian(body,checked((ushort)incoming.Length));
        for(int i=0;i<incoming.Length;i++){BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2+4*i),incoming[i].TradeSlot);BinaryPrimitives.WriteInt16LittleEndian(body.AsSpan(4+4*i),incoming[i].Destination);}return body;
    }
    internal byte[] Cancel(int index)
    {
        var own=offers[index].Values.ToArray();var body=new byte[2+5*own.Length];BinaryPrimitives.WriteUInt16LittleEndian(body,checked((ushort)own.Length));
        for(int i=0;i<own.Length;i++){
            var stock=inventories[index].View.Items.Single(s=>s.Uid==own[i].Uid);int offset=2+5*i;
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(offset),own[i].TradeSlot);body[offset+2]=stock.List;BinaryPrimitives.WriteInt16LittleEndian(body.AsSpan(offset+3),stock.Slot);
        }return body;
    }
    private byte[] Row(NativeTradeStock stock,short slot)=>mainRow(slot,stock.Bytes,stock.Variants is null?null:Convert.FromHexString(stock.Variants));
    private byte[] QuoteRow(NativeTradeStock stock,ushort slot,uint count)
    {
        var core=stock.Bytes;if(!resolve(stock.Item).Instance)BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(5),count);
        return mainRow(checked((short)slot),core,stock.Variants is null?null:Convert.FromHexString(stock.Variants));
    }
    private static ushort U16(ReadOnlySpan<byte> body,int at)=>BinaryPrimitives.ReadUInt16LittleEndian(body[at..]);
    private static uint U32(ReadOnlySpan<byte> body,int at)=>BinaryPrimitives.ReadUInt32LittleEndian(body[at..]);
}
