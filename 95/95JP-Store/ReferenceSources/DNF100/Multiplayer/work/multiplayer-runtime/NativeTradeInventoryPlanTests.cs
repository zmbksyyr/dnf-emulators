using System.Buffers.Binary;
using System.Text.Json;

namespace Dnf100.Multiplayer;

internal static class NativeTradeInventoryPlanTests
{
    internal static void Run()
    {
        NativeTradeItemDefinition Definition(int item)=>new(item,item==1?(byte)1:(byte)2,item==3?"[account]":item==4?"[trade limit]":"[free]",item==1,item==1?1:1000,false,false,false,"fixture","fixture",new object(),3);
        NativeTradeStock Stock(long uid,short slot,int item,int value,byte attr=0)
        {
            var core=new byte[99];core[0]=Definition(item).Kind;BinaryPrimitives.WriteInt32LittleEndian(core.AsSpan(1),item);BinaryPrimitives.WriteInt32LittleEndian(core.AsSpan(5),value);core[9]=attr;
            return new(uid,0,slot,Convert.ToHexStringLower(core),null);
        }
        var a=new NativeTradeStockView(3,0,[Stock(100,9,1,1949763060),Stock(101,65,2,14)]);
        var b=new NativeTradeStockView(5,0,[Stock(200,9,1,1749763060),Stock(201,65,2,4,1)]);
        var swap=NativeTradeInventoryPlan.Build(a,b,[new(3,100,1),new(4,101,14)],[new(3,200,1),new(4,201,4)],Definition);
        if(swap.Moves.Count!=4||swap.RequiresNativeIdentities||swap.Moves.Any(m=>m.SourceAfter is not null||m.Original.Core!=m.ReceivedCore)||swap.Moves.Select(m=>(m.To,m.Destination)).Distinct().Count()!=4)throw new Exception("Whole native item exchange changed instance state or used overlapping slots");
        var split=NativeTradeInventoryPlan.Build(a,b,[new(3,101,3)],[],Definition).Moves.Single();
        if(!split.NeedsIdentity||split.Destination!=66||Value(split.ReceivedCore)!=3||Value(split.SourceAfter!)!=11||a.Items[1].Core!=Stock(101,65,2,14).Core)throw new Exception("Split did not preserve the source and reserve a new native identity");
        var full=new NativeTradeStockView(5,0,Enumerable.Range(65,32).Select(i=>Stock(1000+i,(short)i,2,1,1)).ToArray());
        Reject(()=>NativeTradeInventoryPlan.Build(a,full,[new(3,101,14)],[],Definition));
        var target=Stock(201,65,2,4);
        var compatible=full with{Items=[target,..full.Items.Skip(1)]};
        var merged=NativeTradeInventoryPlan.Build(a,compatible,[new(3,101,3)],[],Definition).Moves.Single();
        if(merged.MergeInto?.Uid!=201||merged.Destination!=65||merged.NeedsIdentity||
            Value(merged.ReceivedCore)!=7||Value(merged.SourceAfter!)!=11)
            throw new Exception("A full bag's compatible stack did not receive the exact split without a new identity");
        var capped=compatible with{Items=[Stock(201,65,2,999),..full.Items.Skip(1)]};
        Reject(()=>NativeTradeInventoryPlan.Build(a,capped,[new(3,101,3)],[],Definition));
        var expanded=NativeTradeInventoryPlan.Build(a,full with{Expansion=8},[new(3,101,14)],[],Definition);
        if(expanded.Moves.Single().Destination!=97)throw new Exception("Native expansion stage was ignored");
        var fullSwap=NativeTradeInventoryPlan.Build(a,full,[new(3,101,14)],[new(3,1065,1)],Definition);
        if(fullSwap.Moves.First().Destination!=65)throw new Exception("A fully outgoing native slot was not reused");
        Reject(()=>NativeTradeInventoryPlan.Build(a,b,[new(3,101,15)],[],Definition));
        Reject(()=>NativeTradeInventoryPlan.Build(a,b,[new(3,101,1),new(4,101,1)],[],Definition));
        Reject(()=>NativeTradeInventoryPlan.Build(a,b,[new(3,100,2)],[],Definition));
        var zeroInstance=Stock(102,10,1,0);
        var zeroPlan=NativeTradeInventoryPlan.Build(a with{Items=[zeroInstance]},b,[new(3,102,1)],[],Definition);
        if(zeroPlan.RequiresNativeIdentities||zeroPlan.Moves.Single().Original.Uid!=102||zeroPlan.Moves.Single().ReceivedCore!=zeroInstance.Core)throw new Exception("Zero-valued native equipment lost its whole-item identity");
        Reject(()=>NativeTradeInventoryPlan.Build(a with{Items=[Stock(101,65,2,0)]},b,[new(3,101,1)],[],Definition));
        Reject(()=>NativeTradeInventoryPlan.Build(a with{Items=[Stock(101,65,3,14)]},b,[new(3,101,1)],[],Definition));
        foreach(var restricted in new[]{a.Items[1] with{Locked=true},a.Items[1] with{Rental=true},a.Items[1] with{ExchangeEligible=false},a.Items[1] with{UnmappedDetails=true}})
            Reject(()=>NativeTradeInventoryPlan.Build(a with{Items=[restricted]},b,[new(3,101,1)],[],Definition));
        var limited=NativeTradeInventoryPlan.Build(a with{Items=[Stock(101,65,4,14,96)]},b,[new(3,101,3)],[],Definition).Moves.Single();
        if(Convert.FromHexString(limited.ReceivedCore)[9]!=64||Convert.FromHexString(limited.SourceAfter!)[9]!=96)throw new Exception("Transfer count changed the retained portion");
        Reject(()=>NativeTradeInventoryPlan.Build(a with{Items=[Stock(101,65,4,14)]},b,[new(3,101,3)],[],Definition));
        int expiry=checked((int)DateTimeOffset.UtcNow.AddDays(2).ToUnixTimeSeconds());
        NativeTradeItemDefinition Timed(int item)=>Definition(item) with{Lifetime=true,FixedStackExpiry=expiry};
        NativeTradeStock WithExpiry(int value)
        {
            var stock=a.Items[1];byte[] core=stock.Bytes;
            BinaryPrimitives.WriteInt32LittleEndian(core.AsSpan(41),value);
            return stock with{Core=Convert.ToHexStringLower(core)};
        }
        var timed=WithExpiry(expiry);
        var timedSplit=NativeTradeInventoryPlan.Build(a with{Items=[timed]},b,[new(3,101,3)],[],Timed).Moves.Single();
        if(Expiry(timedSplit.ReceivedCore)!=expiry||Expiry(timedSplit.SourceAfter!)!=expiry)
            throw new Exception("A dated stack lost its native expiry on split");
        Reject(()=>NativeTradeInventoryPlan.Build(a with{Items=[WithExpiry(expiry+1)]},b,[new(3,101,3)],[],Timed));
        Reject(()=>NativeTradeInventoryPlan.Build(a with{Items=[WithExpiry(expiry-3*86400)]},b,[new(3,101,3)],[],Timed));
        Reject(()=>NativeTradeInventoryPlan.ValidateOffer(timed,0,3,Timed));
        Console.WriteLine(JsonSerializer.Serialize(new{nativeInventoryPlanPassed=true,equipmentInstanceValuePreserved=true,wholeItemUidPreserved=true,splitRequiresNewNativeIdentity=true,sourceQuantityConserved=true,expansionBoundaries=true,fullBagExchangeReusesOutgoingSlot=true,duplicateOffersRejected=true,locksAndBindingChecked=true,tradeCountDecrementsOnlyReceivedPart=true,assetWrites=false}));
    }
    private static int Value(string hex)=>BinaryPrimitives.ReadInt32LittleEndian(Convert.FromHexString(hex).AsSpan(5));
    private static int Expiry(string hex)=>BinaryPrimitives.ReadInt32LittleEndian(Convert.FromHexString(hex).AsSpan(41));
    private static void Reject(Action action){try{action();}catch(Exception e)when(e is InvalidDataException or NotSupportedException){return;}throw new Exception("Invalid native transfer plan accepted");}
}
