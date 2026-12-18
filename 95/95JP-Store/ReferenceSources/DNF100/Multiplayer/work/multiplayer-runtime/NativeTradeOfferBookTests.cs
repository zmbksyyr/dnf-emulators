using System.Buffers.Binary;
using System.Text.Json;

namespace Dnf100.Multiplayer;

internal static class NativeTradeOfferBookTests
{
    internal static void Run()
    {
        var first=Inventory(3);var second=Inventory(5);var a=Snapshot(3);var b=Snapshot(5);var book=Book(first,second,a,b);
        if(!book.TryMove(0,Move(9,12348,1),out var ack,out var row)||ack.Length!=11||ack[2]!=9||ack[9]!=3)throw new Exception("Native item quote acknowledgement differs");
        var expected=Row(3,first.View.Items[0].Bytes,null);if(!row.AsSpan().SequenceEqual(expected)||row[100]!=203)throw new Exception("Trade row lost original item state");
        if(book.TryMove(0,Move(9,12349,1),out _,out _)||book.TryMove(0,Move(9,12348,2),out _,out _)||book.TryMove(0,Move(9,12348,1),out _,out _))throw new Exception("Forged item, repeated instance or excess quantity accepted");
        if(book.TryMove(0,Move(3,12349,1,true,10),out _,out _))throw new Exception("Trade withdrawal accepted a different item");
        if(!book.TryMove(0,Move(3,12348,1,true,10),out var restored,out var clear)||restored[9]!=9||
            BinaryPrimitives.ReadInt32LittleEndian(clear.AsSpan(2))!=-1||book.HasItems)throw new Exception("Trade withdrawal did not restore its authoritative slot");
        if(!book.TryMove(0,Move(65,77,3,destination:ushort.MaxValue,destinationItem:uint.MaxValue),out var splitAck,out var splitRow)||BinaryPrimitives.ReadUInt32LittleEndian(splitAck.AsSpan(4))!=3||BinaryPrimitives.ReadUInt32LittleEndian(splitRow.AsSpan(6))!=3)throw new Exception("Partial quote amount differs");
        if(!book.TryMove(0,Move(65,77,2),out _,out splitRow)||BinaryPrimitives.ReadUInt32LittleEndian(splitRow.AsSpan(6))!=5)throw new Exception("Repeated stack move did not accumulate");
        if(book.TryMove(0,Move(65,77,10),out _,out _)||book.TryMove(0,Move(3,77,6,true,65),out _,out _))throw new Exception("Partial quote exceeded the remaining source or offer");
        if(!book.TryMove(0,Move(3,77,2,true,65),out _,out splitRow)||BinaryPrimitives.ReadUInt32LittleEndian(splitRow.AsSpan(6))!=3)throw new Exception("Partial withdrawal did not decrease the peer offer");
        if(!book.TryMove(0,Move(3,77,3,true,65),out _,out clear)||BinaryPrimitives.ReadInt32LittleEndian(clear.AsSpan(2))!=-1||book.HasItems)throw new Exception("Final partial withdrawal failed to clear the offer");
        if(!book.TryMove(0,Move(65,77,14),out _,out _)||!book.TryMove(0,Move(9,12348,1),out _,out _)||!book.TryMove(1,Move(9,12350,1),out _,out _))throw new Exception("Whole stack or zero-valued equipment rejected");
        var cancel=book.Cancel(0);
        if(cancel.Length!=12||cancel[0]!=2||cancel[2]!=3||cancel[4]!=0||cancel[5]!=65||cancel[7]!=4||cancel[10]!=9)throw new Exception("Native cancel slot mapping differs");
        if(!book.Current(0,a)||!book.Current(1,b))throw new Exception("Virtual quotes changed the authoritative native inventory");
        var auxiliary=a.Copy();var auxiliaryDelta=new byte[(3+12*153+7)&~7];auxiliaryDelta[1]=12;
        for(int i=0;i<12;i++){int at=3+i*153;BinaryPrimitives.WriteUInt16LittleEndian(auxiliaryDelta.AsSpan(at),(ushort)(363+i));BinaryPrimitives.WriteInt32LittleEndian(auxiliaryDelta.AsSpan(at+2),-1);}
        auxiliary.Observe(14,auxiliaryDelta);if(!book.Current(0,auxiliary))throw new Exception("Native auxiliary empty-slot cleanup invalidated normal item ownership");
        BinaryPrimitives.WriteInt32LittleEndian(auxiliaryDelta.AsSpan(5),12348);auxiliary.Observe(14,auxiliaryDelta);
        if(!book.Current(0,auxiliary)||auxiliary.Rows.Any(row=>row.Key==363)||book.TryMove(0,Move(363,12348,1),out _,out _))
            throw new Exception("An auxiliary row invalidated the main bag or was accepted as trade stock");
        BinaryPrimitives.WriteUInt16LittleEndian(auxiliaryDelta.AsSpan(156),363);
        BinaryPrimitives.WriteInt32LittleEndian(auxiliaryDelta.AsSpan(158),12348);
        auxiliary.Observe(14,auxiliaryDelta);
        if(!book.Current(0,auxiliary))throw new Exception("A repeated auxiliary slot invalidated the native trade bag");
        var refreshed=auxiliary.Body();int auxiliaryAt=5+153*auxiliary.Rows.Count();
        if(BinaryPrimitives.ReadUInt16LittleEndian(refreshed.AsSpan(auxiliaryAt))!=363||
           BinaryPrimitives.ReadInt32LittleEndian(refreshed.AsSpan(auxiliaryAt+2))!=12348)
            throw new Exception("Trade cancellation lost the auxiliary native UI rows");
        _=book.Freeze();var finish=book.Finish(0);
        if(finish.Length!=6||finish[0]!=1||finish[2]!=3||finish[4]!=9)throw new Exception("Incoming native finish mapping differs");
        if(book.TryMove(0,Move(9,12348,1),out _,out _))throw new Exception("Frozen native quote changed");
        var changed=a.Copy();var body=Row(9,first.View.Items[0].Bytes,null);body[100]++;
        var delta=new byte[160];delta[1]=1;body.CopyTo(delta,3);changed.Observe(14,delta);
        if(book.Current(0,changed))throw new Exception("External native item change retained the frozen quote");
        bool mismatch=false;try{_=Book(first,second,changed,b);}catch(InvalidDataException){mismatch=true;}
        if(!mismatch)throw new Exception("Stale persisted inventory opened a trade window");
        var malformed=a.Copy();var duplicate=new byte[312];duplicate[3]=2;a.Rows.First().Value.CopyTo(duplicate,5);a.Rows.First().Value.CopyTo(duplicate,158);malformed.Observe(13,duplicate);
        if(malformed.Ready)throw new Exception("Duplicate native inventory slots were accepted");
        Console.WriteLine(JsonSerializer.Serialize(new{nativeTradeOfferBookPassed=true,full153ByteItemState=true,stableTradeSlots=true,wholeStackAndZeroInstance=true,withdrawalDestinationChecked=true,cancelAndFinishSlotMaps=true,frozenQuoteImmutable=true,staleNativeInventoryRejected=true,incrementalStackMoves=true,partialWithdrawal=true,overQuantityRejected=true}));
    }
    internal static NativeTradeItemDefinition Definition(int item)=>new(item,item==77?(byte)2:(byte)1,"[free]",item!=77,item==77?1000:1,false,false,false,"fixture","fixture",new object());
    internal static NativeItemInventory Inventory(ushort actor)
    {
        NativeTradeStock Make(long uid,short slot,int item,int value){var core=new byte[99];core[0]=Definition(item).Kind;BinaryPrimitives.WriteInt32LittleEndian(core.AsSpan(1),item);BinaryPrimitives.WriteInt32LittleEndian(core.AsSpan(5),value);core[98]=(byte)(200+actor);return new(uid,0,slot,Convert.ToHexStringLower(core),null);}
        return new(new(actor,0,[Make(actor*100,9,12345+actor,0),Make(actor*100+1,65,77,14)]),JsonSerializer.SerializeToElement(Array.Empty<object>()));
    }
    internal static byte[] Row(short slot,byte[] core,byte[]? variants)
    {
        var row=new byte[153];BinaryPrimitives.WriteInt16LittleEndian(row,slot);core.AsSpan(1,8).CopyTo(row.AsSpan(2));row[100]=core[98];return row;
    }
    internal static byte[] Bag(ushort actor,uint gold=100)
    {
        var inventory=Inventory(actor);var rows=new List<byte[]>{NativeGoldSnapshot.Offer(new byte[153],gold)};rows.AddRange(inventory.View.Items.Select(s=>Row(s.Slot,s.Bytes,null)));
        var body=new byte[(5+rows.Count*153+7)&~7];BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(3),(ushort)rows.Count);for(int i=0;i<rows.Count;i++)rows[i].CopyTo(body,5+153*i);return body;
    }
    internal static NativeTradeInventorySnapshot Snapshot(ushort actor){var snapshot=new NativeTradeInventorySnapshot();snapshot.Observe(13,Bag(actor));return snapshot;}
    internal static NativeTradeOfferBook Book(NativeItemInventory a,NativeItemInventory b,NativeTradeInventorySnapshot aw,NativeTradeInventorySnapshot bw)=>new(a,b,aw,bw,Definition,Row,(x,y)=>new(a,b,x,y,null!));
    internal static byte[] Move(ushort slot,uint item,uint count,bool withdraw=false,ushort destination=0,uint destinationItem=0)
    {
        var body=new byte[32];body[0]=withdraw?(byte)4:(byte)0;BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1),slot);BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(3),item);BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(7),count);body[11]=withdraw?(byte)0:(byte)4;BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(12),destination);BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(14),destinationItem);return body;
    }
}
