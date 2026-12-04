using System.Buffers.Binary;

namespace Dnf100.Multiplayer;

internal sealed record NativeTradeStock(long Uid,byte List,short Slot,string Core,string? Variants,bool Locked=false,bool Rental=false,bool? ExchangeEligible=null,bool UnmappedDetails=false)
{
    internal byte[] Bytes=>Convert.FromHexString(Core);
    internal int Item=>BinaryPrimitives.ReadInt32LittleEndian(Bytes.AsSpan(1));
}
internal sealed record NativeTradeStockView(ushort Actor,int Expansion,IReadOnlyList<NativeTradeStock> Items);
internal sealed record NativeTradeLine(ushort TradeSlot,long Uid,uint Count);
internal sealed record NativeTradeItemMove(ushort From,ushort To,ushort TradeSlot,NativeTradeStock Original,short Destination,uint Count,string? SourceAfter,string ReceivedCore,bool NeedsIdentity,NativeTradeStock? MergeInto=null);
internal sealed record NativeTradeInventoryPlan(IReadOnlyList<NativeTradeItemMove> Moves)
{
    internal bool RequiresNativeIdentities=>Moves.Any(m=>m.NeedsIdentity);

    // Mirrors ServerS5A9 TradeSettlement's frozen source matching and empty-slot allocation,
    // with the 100 native core's instance value and expansion-dependent slot ranges.
    internal static NativeTradeInventoryPlan Build(NativeTradeStockView first,NativeTradeStockView second,
        IReadOnlyList<NativeTradeLine> firstOffer,IReadOnlyList<NativeTradeLine> secondOffer,Func<int,NativeTradeItemDefinition> resolve)
    {
        if(first.Actor==0||second.Actor==0||first.Actor==second.Actor)throw new InvalidDataException("Trade inventory actors overlap");
        foreach(var view in new[]{first,second})
        {
            if(view.Expansion is not (0 or 8 or 16 or 24)||view.Items.Any(i=>i.Uid<=0||i.Slot<0)||view.Items.Select(i=>i.Uid).Distinct().Count()!=view.Items.Count||view.Items.Select(i=>(i.List,i.Slot)).Distinct().Count()!=view.Items.Count)
                throw new InvalidDataException("Trade inventory has ambiguous native slots");
        }
        if(first.Items.Select(i=>i.Uid).Intersect(second.Items.Select(i=>i.Uid)).Any())throw new InvalidDataException("Native item UID has two owners");
        var a=Validate(first,firstOffer);var b=Validate(second,secondOffer);
        var moves=new List<NativeTradeItemMove>();Allocate(first,second,a,b);Allocate(second,first,b,a);return new(moves);

        List<(NativeTradeLine Line,NativeTradeStock Stock,NativeTradeItemDefinition Definition,uint Total)> Validate(NativeTradeStockView view,IReadOnlyList<NativeTradeLine> lines)
        {
            if(lines.Count>9||lines.Any(l=>l.TradeSlot is <3 or >11||l.Count==0)||lines.Select(l=>l.Uid).Distinct().Count()!=lines.Count||lines.Select(l=>l.TradeSlot).Distinct().Count()!=lines.Count)
                throw new InvalidDataException("Trade offer repeats an item or trade slot");
            var result=new List<(NativeTradeLine,NativeTradeStock,NativeTradeItemDefinition,uint)>();
            foreach(var line in lines)
            {
                var stock=view.Items.SingleOrDefault(i=>i.Uid==line.Uid)??throw new InvalidDataException("Frozen trade item disappeared");
                var (definition,total)=ValidateOffer(stock,view.Expansion,line.Count,resolve,allowFixedStackExpiry:true);
                result.Add((line,stock,definition,total));
            }
            return result;
        }
        void Allocate(NativeTradeStockView from,NativeTradeStockView to,List<(NativeTradeLine Line,NativeTradeStock Stock,NativeTradeItemDefinition Definition,uint Total)> outgoing,List<(NativeTradeLine Line,NativeTradeStock Stock,NativeTradeItemDefinition Definition,uint Total)> otherOutgoing)
        {
            var freed=otherOutgoing.Where(x=>x.Line.Count==x.Total).Select(x=>x.Stock.Uid).ToHashSet();
            var occupied=to.Items.Where(i=>i.List==0&&!freed.Contains(i.Uid)).Select(i=>i.Slot).ToHashSet();
            var unavailable=otherOutgoing.Select(x=>x.Stock.Uid).ToHashSet();
            foreach(var (line,stock,definition,total) in outgoing.OrderBy(x=>x.Line.TradeSlot))
            {
                var (start,end)=Range(definition.Kind,to.Expansion);short destination=-1;
                var received=stock.Bytes;string? sourceAfter=null;bool split=line.Count<total;
                if(!definition.Instance)BinaryPrimitives.WriteUInt32LittleEndian(received.AsSpan(5),line.Count);
                if(split){var left=stock.Bytes;BinaryPrimitives.WriteUInt32LittleEndian(left.AsSpan(5),total-line.Count);sourceAfter=Convert.ToHexStringLower(left);}
                if(definition.Attach.Replace("`","").Trim().Trim('[',']').Trim().Equals("trade limit",StringComparison.OrdinalIgnoreCase))received[9]=(byte)(received[9]-32);
                NativeTradeStock? merge=null;
                if(!definition.Instance&&definition.Kind is 2 or 3 or 4&&stock.ExchangeEligible is null)
                {
                    merge=to.Items.Where(i=>i.List==0&&i.Slot>=start&&i.Slot<=end&&!unavailable.Contains(i.Uid))
                        .OrderBy(i=>i.Slot).FirstOrDefault(i=>FitsStack(i,stock,received,line.Count,definition.StackLimit));
                    if(merge is not null)
                    {
                        destination=merge.Slot;
                        unavailable.Add(merge.Uid);
                        BinaryPrimitives.WriteUInt32LittleEndian(received.AsSpan(5),Quantity(merge.Bytes)+line.Count);
                    }
                }
                if(merge is null)for(short slot=start;slot<=end;slot++)if(occupied.Add(slot)){destination=slot;break;}
                if(destination<0)throw new InvalidDataException("Recipient has no eligible native inventory slot");
                moves.Add(new(from.Actor,to.Actor,line.TradeSlot,stock,destination,line.Count,sourceAfter,Convert.ToHexStringLower(received),split&&merge is null,merge));
            }
        }
    }

    internal static uint Quantity(ReadOnlySpan<byte> core)=>BinaryPrimitives.ReadUInt32LittleEndian(core[5..]);
    private static bool FitsStack(NativeTradeStock target,NativeTradeStock source,ReadOnlySpan<byte> received,uint count,int limit)
    {
        if(target.Locked||target.Rental||target.ExchangeEligible is not null||target.UnmappedDetails||target.Variants!=source.Variants)return false;
        byte[] current=target.Bytes;
        return current.Length==received.Length&&current.AsSpan(0,5).SequenceEqual(received[..5])&&
            current.AsSpan(9).SequenceEqual(received[9..])&&Quantity(current)>0&&
            (ulong)Quantity(current)+count<=(ulong)limit;
    }

    internal static (NativeTradeItemDefinition Definition,uint Total) ValidateOffer(NativeTradeStock stock,int expansion,uint count,
        Func<int,NativeTradeItemDefinition> resolve,bool allowFixedStackExpiry=false)
    {
        var core=stock.Bytes;if(core.Length!=99)throw new InvalidDataException("Native item core size differs");
        var definition=resolve(stock.Item);
        if(stock.List!=0||definition.DefaultList!=0||core[0]!=definition.Kind||definition.Item!=stock.Item||definition.Kind is not (1 or 2 or 3 or 4 or 9 or 10)||definition.AccountCommon||stock.UnmappedDetails)
            throw new NotSupportedException("Item requires a separate native ownership adapter");
        var (start,end)=Range(definition.Kind,expansion);
        if(!(stock.Slot>=start&&stock.Slot<=end)&&!(definition.Kind==2&&stock.Slot is >=3 and <=8))throw new InvalidDataException("Offered item is outside its native bag range");
        if(stock.Locked||stock.Rental||stock.ExchangeEligible==false||core[80]!=0||core[81]!=0||core[73]!=0||definition.Rental)
            throw new InvalidDataException("Native item transfer is restricted");
        string attach=definition.Attach.Replace("`","").Trim().Trim('[',']').Trim().ToLowerInvariant();
        // Fixed-date ordinary stacks carry the expiry in the same item core as their quantity.
        // Moving or splitting an active free stack preserves that date for both owners.
        int expiry=BinaryPrimitives.ReadInt32LittleEndian(core.AsSpan(41));
        bool transferableExpiry=allowFixedStackExpiry&&attach=="free"&&definition.Lifetime&&
            !definition.Instance&&definition.Kind is 2 or 3 or 4&&expiry<=definition.FixedStackExpiry&&
            expiry>DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if((definition.Lifetime||expiry is not (0 or -1))&&!transferableExpiry)
            throw new InvalidDataException("Native item has an expired or unsupported lifetime");
        bool allowed=attach=="free"||attach is "sealing" or "seal"&&core[12]==1;
        if(attach=="trade limit"&&!definition.Instance&&definition.TradeLimitMax is >=1 and <=7&&core[9]>>5 is >0 and <=7&&core[9]>>5<=definition.TradeLimitMax)allowed=true;
        if(!allowed)throw new InvalidDataException("PVF disallows cross-account transfer");
        int value=BinaryPrimitives.ReadInt32LittleEndian(core.AsSpan(5));uint total=definition.Instance?1:checked((uint)Math.Max(value,0));
        // A native equipment UID identifies the whole instance even when its Value is zero.
        if(value<0||!definition.Instance&&value==0||total==0||total>definition.StackLimit||count==0||count>total)throw new InvalidDataException("Native item quantity differs");
        if(count<total&&stock.ExchangeEligible is not null)throw new NotSupportedException("Split stack has unmapped equipment details");
        return (definition,total);
    }

    internal static (short Start,short End) Range(byte kind,int expansion)
    {
        if(expansion is not (0 or 8 or 16 or 24))throw new InvalidDataException("Unknown native bag expansion stage");
        return kind switch{1=>(9,(short)(40+expansion)),2=>(65,(short)(96+expansion)),3=>(121,(short)(152+expansion)),4=>(177,(short)(208+expansion)),10=>(233,(short)(264+expansion)),9=>(289,351),_=>throw new NotSupportedException("Native inventory family not mapped")};
    }
}
